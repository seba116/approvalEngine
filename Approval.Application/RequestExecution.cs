namespace Approval.Application;

/// <summary>Decide a command against a detached request. The caller authorizes the actor and commits the event.</summary>
internal static class RequestExecution
{
    internal sealed record PolicyCompletion(Guid RuleId, int Version, CompletionEvidence Evidence);

    internal sealed record Transition(RequestStatus Status, bool IsReplay = false)
    {
        internal IReadOnlyList<FallbackActivation> ActivatedFallbacks { get; init; } = [];
        internal PolicyCompletion? Approval { get; init; }
    }

    internal static string Prefix(Guid id, int version) => $"{id:N}/{version}/";

    private static RuleCandidate Owner(RequestSnapshot snapshot, string rootId) =>
        snapshot.Rules.Single(rule => rootId.StartsWith(Prefix(rule.Id, rule.Version), StringComparison.Ordinal));

    private static WorkflowExecution Evaluate(RequestSnapshot snapshot, WorkflowNode root,
        WorkflowSignature[] history, bool closed = false)
    {
        var rule = Owner(snapshot, root.Id);
        return Workflow.Evaluate(root, history, snapshot.Groups, snapshot, rule.Policy.Expression, closed,
            rule.BindCompletion(snapshot.AllowApprovalWithoutSignatures));
    }

    private static WorkflowExecution RequireValidRoute(WorkflowExecution execution) =>
        execution.ErrorCode is { } code
            ? throw new InvalidOperationException("Workflow routing error: " + code)
            : execution;

    private static bool CanComplete(RequestSnapshot snapshot, WorkflowNode root, WorkflowSignature[] history)
    {
        var rule = Owner(snapshot, root.Id);
        return Workflow.CanComplete(root, history, snapshot.Groups, rule.Policy.Expression, snapshot,
            rule.BindCompletion(snapshot.AllowApprovalWithoutSignatures));
    }

    // Every selected route must be checked before an automatic approval can take effect.
    internal static Transition Start(RequestSnapshot snapshot, IReadOnlyList<WorkflowNode> workflows)
    {
        var current = workflows.Select(root => RequireValidRoute(Evaluate(snapshot, root, []))).ToArray();
        var combinations = Combinations(snapshot, workflows).ToArray();
        var result = Finish(snapshot, current, combinations, [], RequestStatus.Pending);
        if (result.Approval is null)
        {
            var available = snapshot.Groups.Values.SelectMany(x => x).ToHashSet();
            if (!combinations.Any(rule => Completion.Evaluate(rule.Policy.Expression!, available, snapshot.Groups,
                    rule.BindCompletion(snapshot.AllowApprovalWithoutSignatures)) is not null) &&
                !workflows.Any(root => CanComplete(snapshot, root, [])))
                throw new InvalidOperationException("No selected policy has a feasible approval path");
        }
        return result with { ActivatedFallbacks = current.SelectMany(w => w.Fallbacks).ToArray() };
    }

    internal static IEnumerable<WorkflowExecution> EvaluateWorkflows(RequestView view)
    {
        if (view.Workflows is not { Length: > 0 }) yield break;
        var history = History(view);
        bool closed = view.Status is not (RequestStatus.Pending or RequestStatus.InProgress);
        foreach (var root in view.Workflows)
            yield return Evaluate(view.Snapshot, root, history, closed);
    }

    internal static Transition Decide(RequestView view, RequestCommand command, bool requireEligibleRejection)
    {
        if (command.CommandId == Guid.Empty || string.IsNullOrWhiteSpace(command.Actor))
            throw new ArgumentException("Command ID and actor required");
        var previous = view.Events.FirstOrDefault(e => e.CommandId == command.CommandId);
        if (previous is not null)
        {
            if (previous.Actor != command.Actor || previous.Action != command.Action || previous.StepId != command.StepId)
                throw new InvalidOperationException("Command ID reused with different payload");
            return new(view.Status, IsReplay: true);
        }
        if (view.Version != command.ExpectedVersion)
            throw new InvalidOperationException("Stale request version");
        if (view.Status is not (RequestStatus.Pending or RequestStatus.InProgress) ||
            view.Events.Any(e => e.Action == "reject"))
            throw new InvalidOperationException("Request is terminal");

        return command.Action switch
        {
            "sign" => Sign(view, command),
            "reject" when (requireEligibleRejection || view.Snapshot.Rules.Any(r => r.MinimumDistinctSignatures.HasValue))
                && !CanReject(view, command) =>
                throw new UnauthorizedAccessException("Actor is not eligible to reject this request."),
            "reject" => new(RequestStatus.Rejected),
            "cancel" => new(RequestStatus.Cancelled),
            "expire" => new(RequestStatus.Expired),
            _ => throw new ArgumentException("Unknown command")
        };
    }

    private static Transition Sign(RequestView view, RequestCommand command)
    {
        var groups = view.Snapshot.Groups;
        var workflows = view.Workflows ?? [];
        var combinations = Combinations(view.Snapshot, workflows).ToArray();
        var history = History(view);
        var signers = view.Events.Where(e => e.Action == "sign" && e.StepId is null)
            .Select(e => e.Actor).ToHashSet(StringComparer.Ordinal);

        // A routing error in a selected policy cannot be bypassed by signing a tied policy.
        var current = workflows.ToDictionary(root => root.Id,
            root => RequireValidRoute(Evaluate(view.Snapshot, root, history)), StringComparer.Ordinal);
        IReadOnlyList<FallbackActivation> activated = [];

        if (command.StepId is null)
        {
            if (!combinations.Any(rule => Eligible(rule.Policy.Expression!, command.Actor, groups)))
                throw new ArgumentException("Actor is not eligible for an unordered policy");
            if (!signers.Add(command.Actor)) throw new InvalidOperationException("Actor already signed");
        }
        else
        {
            var branch = workflows.SingleOrDefault(root => current[root.Id].ActiveSteps
                .Any(n => n.Id == command.StepId && Eligible(n.Requirement!, command.Actor, groups)));
            if (branch is null) throw new ArgumentException("Step is not active or actor is ineligible");
            if (history.Any(e => e.StepId == command.StepId && e.Signer == command.Actor))
                throw new InvalidOperationException("Actor already signed this step");
            history = [.. history, new WorkflowSignature(command.StepId, command.Actor)];
            // Report routing errors at newly reached Decisions before the look-ahead check.
            var next = RequireValidRoute(Evaluate(view.Snapshot, branch, history));
            if (!next.IsComplete && !CanComplete(view.Snapshot, branch, history))
                throw new InvalidOperationException("Signature would leave no feasible completion in this policy");
            activated = next.FallbacksSince(current[branch.Id].Fallbacks);
            current[branch.Id] = next;
        }

        return Finish(view.Snapshot, current.Values, combinations, signers, RequestStatus.InProgress)
            with { ActivatedFallbacks = activated };
    }

    // Show only the allocation that can justify this terminal approval. A local
    // step or a tied losing policy cannot contribute additional signatures.
    internal static PolicyCompletion? ApprovalFor(RequestView view, WorkflowExecution[] executions)
    {
        if (view.Status != RequestStatus.Approved) return null;
        var signers = view.Events.Where(e => e.Action == "sign" && e.StepId is null)
            .Select(e => e.Actor).ToHashSet(StringComparer.Ordinal);
        return Finish(view.Snapshot, executions, Combinations(view.Snapshot, view.Workflows ?? []).ToArray(),
            signers, view.Status).Approval;
    }

    // Tied policies are independent. Require a single proof from one selected version.
    private static Transition Finish(RequestSnapshot snapshot, IEnumerable<WorkflowExecution> workflows,
        RuleCandidate[] combinations, HashSet<string> signers, RequestStatus otherwise)
    {
        foreach (var rule in combinations)
            if (Completion.Evaluate(rule.Policy.Expression!, signers, snapshot.Groups,
                    rule.BindCompletion(snapshot.AllowApprovalWithoutSignatures)) is { } evidence)
                return Approved(rule, evidence);
        foreach (var workflow in workflows)
            if (workflow.Completion is { } evidence)
                return Approved(Owner(snapshot, workflow.States[0].Id), evidence);
        return new(otherwise);

        static Transition Approved(RuleCandidate rule, CompletionEvidence evidence) =>
            new(RequestStatus.Approved) { Approval = new(rule.Id, rule.Version, evidence) };
    }

    private static bool CanReject(RequestView view, RequestCommand command)
    {
        var groups = view.Snapshot.Groups;
        if (command.StepId is null && Combinations(view.Snapshot, view.Workflows ?? [])
            .Any(rule => Eligible(rule.Policy.Expression!, command.Actor, groups)))
            return true;
        return EvaluateWorkflows(view).Any(result => result.ActiveSteps
            .Any(n => (command.StepId is null || n.Id == command.StepId) && Eligible(n.Requirement!, command.Actor, groups)));
    }

    private static IEnumerable<RuleCandidate> Combinations(RequestSnapshot snapshot, IReadOnlyList<WorkflowNode> workflows)
    {
        foreach (var rule in snapshot.Rules)
        {
            string prefix = Prefix(rule.Id, rule.Version);
            if (workflows.Any(root => root.Id.StartsWith(prefix, StringComparison.Ordinal))) continue;
            if (rule.Policy.Expression is null) throw new InvalidOperationException("Missing policy requirement");
            yield return rule;
        }
    }

    private static WorkflowSignature[] History(RequestView view) =>
        view.Events.Where(e => e.Action == "sign" && e.StepId != null)
            .Select(e => new WorkflowSignature(e.StepId!, e.Actor)).ToArray();

    private static bool Eligible(Node node, string actor, IReadOnlyDictionary<string, string[]> groups) =>
        node.Type switch
        {
            SignatureNodeType.User => node.Target == actor,
            SignatureNodeType.NOf or SignatureNodeType.AllOf =>
                node.Target is not null && groups.TryGetValue(node.Target, out var members) && members.Contains(actor),
            _ => (node.Children ?? []).Any(child => Eligible(child, actor, groups))
        };
}
