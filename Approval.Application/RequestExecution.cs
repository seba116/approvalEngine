namespace Approval.Application;

/// <summary>Decide a command against a detached request. The caller authorizes the actor and commits the event.</summary>
internal static class RequestExecution
{
    internal sealed record Transition(RequestStatus Status, bool IsReplay = false)
    {
        internal IReadOnlyList<FallbackActivation> ActivatedFallbacks { get; init; } = [];
    }

    internal static string Prefix(Guid id, int version) => $"{id:N}/{version}/";

    internal static IEnumerable<WorkflowExecution> EvaluateWorkflows(RequestView view)
    {
        if (view.Workflows is not { Length: > 0 }) yield break;
        var history = History(view);
        bool closed = view.Status is not (RequestStatus.Pending or RequestStatus.InProgress);
        foreach (var root in view.Workflows)
            yield return Workflow.Evaluate(root, history, view.Snapshot.Groups, view.Snapshot, closed: closed);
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
        if (view.Status is not (RequestStatus.Pending or RequestStatus.InProgress))
            throw new InvalidOperationException("Request is terminal");

        return command.Action switch
        {
            "sign" => Sign(view, command),
            "reject" when requireEligibleRejection && !CanReject(view, command) =>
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
        var combinations = Combinations(view).ToArray();
        var workflows = view.Workflows ?? [];
        Node? Final(WorkflowNode root) => view.Snapshot.Rules.Single(rule =>
            root.Id.StartsWith(Prefix(rule.Id, rule.Version), StringComparison.Ordinal)).Policy.Expression;
        var history = History(view);
        var signers = view.Events.Where(e => e.Action == "sign" && e.StepId is null)
            .Select(e => e.Actor).ToHashSet(StringComparer.Ordinal);

        WorkflowExecution Evaluate(WorkflowNode root)
        {
            var execution = Workflow.Evaluate(root, history, groups, view.Snapshot, Final(root));
            if (execution.ErrorCode is { } code)
                throw new InvalidOperationException("Workflow routing error: " + code);
            return execution;
        }

        // A routing error in a selected policy cannot be bypassed by signing a tied policy.
        var current = workflows.ToDictionary(root => root.Id, Evaluate, StringComparer.Ordinal);
        IReadOnlyList<FallbackActivation> activated = [];

        if (command.StepId is null)
        {
            if (!combinations.Any(expr => Eligible(expr, command.Actor, groups)))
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
            var next = Evaluate(branch);
            if (!next.IsComplete && !Workflow.CanComplete(branch, history, groups, Final(branch), view.Snapshot))
                throw new InvalidOperationException("Signature would leave no feasible completion in this policy");
            activated = next.FallbacksSince(current[branch.Id].Fallbacks);
            current[branch.Id] = next;
        }

        // Legacy tied policies are independent alternatives. Final requirements still
        // apply to historical workflows attached to a combination expression.
        bool complete = combinations.Any(expr => Engine.Resolve(expr, signers, groups).Any()) ||
            current.Values.Any(result => result.IsComplete);
        return new(complete ? RequestStatus.Approved : RequestStatus.InProgress) { ActivatedFallbacks = activated };
    }

    private static bool CanReject(RequestView view, RequestCommand command)
    {
        var groups = view.Snapshot.Groups;
        if (command.StepId is null && Combinations(view).Any(expr => Eligible(expr, command.Actor, groups)))
            return true;
        var history = History(view);
        return (view.Workflows ?? []).Any(root => Workflow.ActiveSteps(root, history, groups, view.Snapshot)
            .Any(n => (command.StepId is null || n.Id == command.StepId) && Eligible(n.Requirement!, command.Actor, groups)));
    }

    private static IEnumerable<Node> Combinations(RequestView view)
    {
        foreach (var rule in view.Snapshot.Rules)
        {
            string prefix = Prefix(rule.Id, rule.Version);
            if (view.Workflows?.Any(root => root.Id.StartsWith(prefix, StringComparison.Ordinal)) == true) continue;
            yield return rule.Policy.Expression ?? throw new InvalidOperationException("Missing policy requirement");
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
