using Approval.Application.Security;
using System.Text.Json;

namespace Approval.Application;

public sealed record BranchEvidence(string Id, string Result, CriteriaTrace[] Trace, IReadOnlyList<CriteriaReferenceUse> References);
public sealed record DecisionEvidence(string Id, string Mode, string Outcome, string? SelectedId, BranchEvidence[] Branches);
public sealed record FallbackEvidence(string NodeId, string Trigger, string Action, string? WorkflowId)
{
    internal static FallbackEvidence From(FallbackActivation f) =>
        new(f.NodeId, f.Trigger.ToString(), f.Action.ToString(), f.WorkflowId);
}
public sealed record ApprovalEvidence(Guid RuleId, int Version, int EffectiveMinimum, IReadOnlyList<string> Signers,
    IReadOnlyList<AlternativeWinner> Winners, string? AutomaticReason);

public sealed record RoutingEvidence(DecisionEvidence[] Decisions, FallbackEvidence[] Fallbacks, ApprovalEvidence? Approval)
{
    public static RoutingEvidence From(RequestView view, WorkflowExecution[] runs)
    {
        var proof = RequestExecution.ApprovalFor(view, runs);
        return new(runs.SelectMany(w => w.Decisions).Select(d => new DecisionEvidence(d.Id, d.Mode.ToString(),
            d.Outcome.ToString(), d.SelectedId, d.Branches.Select(b => new BranchEvidence(b.Id,
                b.Explanation?.Result.ToString() ?? "NotEvaluated",
                b.Explanation is null ? [] : CriteriaTrace.From(b.Explanation), b.References)).ToArray())).ToArray(),
            runs.SelectMany(w => w.Fallbacks).Select(FallbackEvidence.From).ToArray(),
            proof is null ? null : new(proof.RuleId, proof.Version, proof.Evidence.Rules.EffectiveMinimum,
                proof.Evidence.Signers, proof.Evidence.Winners, proof.Evidence.AutomaticReason));
    }
}

// One frame per attempt, including refusals. Only accepted transitions change
// the business history. Detailed immutable condition traces are returned once.
public sealed record ReplayFrame(Guid CommandId, string Action, string Actor, string? StepId, int Version,
    string Status, bool Accepted, bool Duplicate, string? Error, string[] ActiveStepIds,
    string[] SkippedIds, string[] SelectedIds, FallbackEvidence[] ActivatedFallbacks);
public sealed record ReplayTrace(string Mode, string Basis, ReplayFrame[] Frames);

public sealed partial class ApprovalRequestService
{
    private static void CheckDraft(Guid? id, int? version)
    {
        if (id.HasValue != version.HasValue || version is <= 0)
            throw new ArgumentException("Draft identity and positive version must be supplied together");
    }

    private async Task<Scenario> BeginScenario(StartApprovalRequest input, Guid? draftId, int? draftVersion,
        ContextSource source, string? expectedBasis = null)
    {
        CheckDraft(draftId, draftVersion);
        // Read a consistent set of definitions and memberships, then release the
        // transaction before replaying commands against the detached snapshot.
        await using var tx = await repository.BeginTransactionAsync();
        var (row, start) = await Prepare(input, draftId, draftVersion, requireAuthenticatedPolicy: Scope.Secured);
        var view = await View(row, source);
        await tx.CommitAsync();
        var manifest = RequestManifest.Read(row)!;
        var basis = ExecutionJson.Hash(ExecutionJson.Write(new
        {
            draftId, draftVersion, input.Actor,
            Manifest = manifest with { InputHash = RequestManifest.Inputs(row, omitRequestId: true) }
        }));
        if (expectedBasis is not null && expectedBasis != basis)
            throw new InvalidOperationException("Configuration changed during simulation. Start a new simulation.");
        return new(view, start, draftId.HasValue ? "Draft" : "Published", basis);
    }

    public async Task<RequestView> Simulate(StartApprovalRequest input, Guid? draftId, int? draftVersion,
        RequestCommand[] commands, string? expectedBasis = null, bool captureRefusals = false)
    {
        Scope.Demand(ApprovalPermission.Simulate);
        if (commands.Length > 100) throw new ArgumentException("At most 100 simulation commands");
        var scenario = await BeginScenario(input, draftId, draftVersion, ContextSource.Simulation, expectedBasis);
        foreach (var command in commands) scenario.Apply(command, captureRefusals);
        return scenario.Result();
    }

    // Reconstruction (Get) checks the stored projection. Historical replay
    // independently re-executes each accepted event on the original bindings.
    public async Task<RequestView> ReplayHistory(Guid id)
    {
        Scope.Demand(ApprovalPermission.ReadRequest);
        Scope.Demand(ApprovalPermission.Simulate);
        await using var tx = await repository.BeginTransactionAsync();
        var row = await Find(id);
        if (row.ManifestJson is null || row.Events.Count != row.Version || row.Events.Count > 101 ||
            !row.Events.Any(e => e.Position == 0 && e.Action == "start"))
            throw new InvalidOperationException("Replay requires a frozen manifest and up to 100 accepted commands.");
        var original = await View(row);
        var journal = RequestJournal.Restore(row, original,
            await repository.List<RequestOutcomeRow>(r => r.RequestId == id), false);
        await tx.CommitAsync();
        var start = RequestExecution.Start(original.Snapshot, original.Workflows ?? []);
        var initial = original with { Events = [original.Events[0]], Version = 1, Status = start.Status };
        var scenario = new Scenario(initial, start, "Historical", ExecutionJson.Hash(row.ManifestJson));
        Verify(start);
        foreach (var item in original.Events.Skip(1))
        {
            var command = new RequestCommand(item.CommandId, scenario.View.Version, item.Action, item.Actor, item.StepId);
            Verify(scenario.Apply(command, false, item));
        }
        return scenario.Result();

        void Verify(RequestExecution.Transition transition)
        {
            var current = scenario.View;
            var recorded = journal.Find(current.Events[^1].CommandId);
            var evidence = RequestJournal.Evidence(current, transition);
            if (recorded?.Status != current.Status || recorded.Version != current.Version ||
                recorded.Evidence is not { } expected || !JsonElement.DeepEquals(expected, evidence))
                throw new InvalidOperationException("Historical replay differs at version " + current.Version);
        }
    }

    public async Task<WorkflowTestResult> RunScenario(StartApprovalRequest input, Guid? draftId, int? draftVersion,
        WorkflowTestAction[] actions)
    {
        Scope.Demand(ApprovalPermission.RunTests);
        if (actions.Length > 100) throw new ArgumentException("Maximum 100 scenario actions");
        var scenario = await BeginScenario(input, draftId, draftVersion, ContextSource.Regression);
        var checks = new List<WorkflowTestCheck>();
        foreach (var action in actions)
        {
            var before = scenario.View;
            var step = action.StepId;
            if (step is not null && !step.Contains('/'))
            {
                var matches = before.WorkflowStates.Where(n => n.Type == WorkflowNodeType.Approval &&
                    n.Id.EndsWith("/" + step, StringComparison.Ordinal)).ToArray();
                if (matches.Length != 1) throw new ArgumentException("Scenario step is missing or ambiguous: " + step);
                step = matches[0].Id;
            }
            scenario.Apply(new(Guid.NewGuid(), before.Version, action.Action, action.Actor, step), true);
            var frame = scenario.Frames[^1];
            var passed = frame.Accepted == action.ExpectedAccepted && frame.Status == action.ExpectedStatus &&
                (frame.Accepted || frame.Version == before.Version);
            checks.Add(new(action, frame.Accepted, frame.Status, frame.Version, frame.Error, passed));
        }
        return new(scenario.Result(), checks.ToArray());
    }

    private sealed class Scenario
    {
        private readonly string mode, basis;
        private readonly Dictionary<Guid, (RequestCommand Command, ReplayFrame Frame)> attempts = [];
        internal RequestView View { get; private set; }
        internal List<ReplayFrame> Frames { get; } = [];

        internal Scenario(RequestView initial, RequestExecution.Transition start, string mode, string basis)
        {
            this.mode = mode;
            this.basis = basis;
            View = initial;
            var first = initial.Events[0];
            Record(new(first.CommandId, 0, "start", first.Actor), start, null);
        }

        internal RequestView Result() => View with { Replay = new(mode, basis, Frames.ToArray()) };

        internal RequestExecution.Transition Apply(RequestCommand command, bool captureRefusals, RequestEvent? recorded = null)
        {
            if (attempts.TryGetValue(command.CommandId, out var previous))
            {
                if (previous.Command != command || command.Action == "start")
                    throw new InvalidOperationException("Command ID reused with different payload");
                Frames.Add(previous.Frame with { Duplicate = true, ActivatedFallbacks = [] });
                return new(View.Status, IsReplay: true);
            }
            RequestExecution.Transition transition;
            try
            {
                transition = RequestExecution.Decide(View, command, requireEligibleRejection: true);
            }
            catch (Exception e) when (captureRefusals && command.CommandId != Guid.Empty &&
                e is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {
                Record(command, null, e.Message);
                return new(View.Status);
            }
            var item = recorded ?? new RequestEvent(command.CommandId, command.Action, command.Actor,
                DateTimeOffset.UtcNow, command.StepId);
            View = View with { Version = View.Version + 1, Status = transition.Status, Events = [.. View.Events, item] };
            Record(command, transition, null);
            return transition;
        }

        private void Record(RequestCommand command, RequestExecution.Transition? transition, string? error)
        {
            var states = View.WorkflowStates;
            var frame = new ReplayFrame(command.CommandId, command.Action, command.Actor, command.StepId,
                View.Version, View.Status.ToString(), error is null, false, error,
                states.Where(n => n.Type == WorkflowNodeType.Approval && n.Phase == WorkflowPhase.Active).Select(n => n.Id).ToArray(),
                states.Where(n => n.Phase == WorkflowPhase.Skipped).Select(n => n.Id).ToArray(),
                states.Where(n => n.Selection == WorkflowSelection.Selected).Select(n => n.Id).ToArray(),
                transition?.ActivatedFallbacks.Select(FallbackEvidence.From).ToArray() ?? []);
            Frames.Add(frame);
            attempts.Add(command.CommandId, (command, frame));
        }
    }
}
