using System.Text.Json;

namespace Approval.Application;

internal sealed record FrozenPolicy(RuleCandidate Rule, ExecutionPlan? Plan);

/// <summary>Versioned, immutable definitions. Existing relational context, groups and legacy
/// steps stay authoritative. Their canonical digest binds them to this particular manifest.</summary>
internal sealed record RequestManifest(int Version, int ContextRevision, Schema Schema,
    FrozenPolicy[] Policies, bool AllowApprovalWithoutSignatures, string InputHash)
{
    internal static string Inputs(ApprovalRequestRow row, bool omitRequestId = false) => ExecutionJson.Hash(ExecutionJson.Write(new
    {
        Id = omitRequestId ? Guid.Empty : row.Id, row.Customer, row.ResourceId, row.ResourceVersion, row.Code, row.SchemaVersion, row.SelectionJson,
        Context = row.Context.OrderBy(c => c.Key, StringComparer.Ordinal),
        Groups = row.Groups.OrderBy(g => g.Name, StringComparer.Ordinal).Select(g => new
            { g.Name, Members = g.Members.Select(m => m.Name).Order(StringComparer.Ordinal) }),
        Rules = row.Rules.OrderBy(r => r.RuleId).ThenBy(r => r.RuleVersion).Select(r => new
        {
            r.RuleId, r.RuleVersion,
            Steps = r.WorkflowNodes.OrderBy(n => n.Id, StringComparer.Ordinal).Select(n => new
            {
                n.Id, n.ParentId, n.Position, n.Type, n.ExpressionPath,
                Requirements = n.Requirements.OrderBy(x => x.Position)
            })
        })
    }));

    internal static RequestManifest? Read(ApprovalRequestRow row)
    {
        if (row.ManifestJson is null) return null;
        var manifest = ExecutionJson.Read<RequestManifest>(row.ManifestJson);
        if (manifest.Version != 1 || manifest.ContextRevision != RequestSnapshot.InitialRevision ||
            manifest.Schema.Code != row.Code || manifest.Schema.Version != row.SchemaVersion ||
            manifest.InputHash != Inputs(row) || manifest.Policies.Length != row.Rules.Count ||
            manifest.Policies.Any(p => p.Rule.Code != row.Code || p.Rule.SchemaVersion != row.SchemaVersion ||
                p.Rule.MinimumDistinctSignatures != p.Plan?.Definition.MinimumDistinctSignatures) ||
            !manifest.Policies.Select(p => (p.Rule.Id, p.Rule.Version)).ToHashSet()
                .SetEquals(row.Rules.Select(r => (r.RuleId, r.RuleVersion))))
            throw new InvalidOperationException("Request manifest or frozen inputs do not match.");
        return manifest;
    }
}

public sealed class RequestOutcomeRow
{
    public Guid RequestId { get; init; }
    public Guid CommandId { get; init; }
    public int ResultVersion { get; init; }
    public bool Accepted { get; init; }
    public required string Document { get; init; }
    public required string Digest { get; init; }
}

internal sealed record CommandOutcome(int Format, Guid RequestId, RequestCommand Command, DateTimeOffset At,
    int Version, RequestStatus Status, string? Failure, string? Message, string? PreviousHash, JsonElement? Evidence)
{
    internal RequestOutcomeRow ToRow()
    {
        var document = ExecutionJson.Write(this);
        return new()
        {
            RequestId = RequestId, CommandId = Command.CommandId, ResultVersion = Version,
            Accepted = Failure is null, Document = document, Digest = ExecutionJson.Hash(document)
        };
    }

    internal RequestView Replay(RequestView current, RequestCommand command)
    {
        if (Command != command || Command.Action == "start")
            throw new InvalidOperationException("Command ID reused with different payload");
        if (Failure is null)
        {
            var index = Array.FindIndex(current.Events, e => e.CommandId == command.CommandId);
            if (index < 0) throw new InvalidOperationException("Missing original command event.");
            return current with { Version = Version, Status = Status, Events = current.Events[..(index + 1)] };
        }
        Exception refusal = Failure switch
        {
            nameof(ArgumentException) => new ArgumentException(Message),
            nameof(UnauthorizedAccessException) => new UnauthorizedAccessException(Message),
            nameof(InvalidOperationException) => new InvalidOperationException(Message),
            _ => new InvalidOperationException("Unsupported command outcome.")
        };
        throw refusal;
    }
}

/// <summary>One outcome per submitted command. Only accepted commands extend the business history.</summary>
internal sealed class RequestJournal
{
    private readonly Dictionary<Guid, CommandOutcome> outcomes = [];
    private string? head;

    internal CommandOutcome? Find(Guid commandId) => outcomes.GetValueOrDefault(commandId);

    internal static RequestJournal Start(ApprovalRequestRow row) =>
        new() { head = row.ManifestJson is null ? null : ExecutionJson.Hash(row.ManifestJson) };

    internal static RequestJournal Restore(ApprovalRequestRow row, RequestView view,
        IReadOnlyList<RequestOutcomeRow> records, bool forUpdate)
    {
        var journal = Start(row);
        int? last = null;
        CommandOutcome? latest = null;
        var events = row.Events.ToDictionary(e => e.Position);
        var activations = new Dictionary<string, FallbackActivation>(StringComparer.Ordinal);
        if (row.ManifestJson is not null && events.Keys.Any(position => position < 0 || position >= row.Version))
            throw Invalid();
        foreach (var record in records.OrderBy(r => r.ResultVersion).ThenByDescending(r => r.Accepted))
        {
            if (record.Digest != ExecutionJson.Hash(record.Document)) throw Invalid();
            var outcome = ExecutionJson.Read<CommandOutcome>(record.Document);
            var command = outcome.Command;
            if (outcome.Format != 1 || outcome.RequestId != view.Id || command.CommandId != record.CommandId ||
                outcome.Version != record.ResultVersion || outcome.Version > view.Version ||
                record.Accepted != (outcome.Failure is null) || outcome.PreviousHash != journal.head ||
                !journal.outcomes.TryAdd(command.CommandId, outcome)) throw Invalid();
            if (!record.Accepted) continue;

            if (outcome.Evidence is not { } evidence || outcome.Version != command.ExpectedVersion + 1 ||
                (last.HasValue && outcome.Version != last + 1) ||
                (last is null && row.ManifestJson is not null && outcome.Version != 1)) throw Invalid();
            if (events.TryGetValue(outcome.Version - 1, out var item))
            {
                if (item.CommandId != command.CommandId || item.Actor != command.Actor || item.Action != command.Action ||
                    item.At != outcome.At || item.StepId != command.StepId) throw Invalid();
            }
            // Legacy read-only reconstruction may lack start provenance. Never infer it from another event.
            else if (forUpdate || command.Action != "start" || view.Snapshot.Rules.Any(r => r.MinimumDistinctSignatures.HasValue))
                throw Invalid();
            foreach (var activation in evidence.GetProperty("activatedFallbacks").EnumerateArray())
            {
                var fallback = ExecutionJson.Read<FallbackActivation>(activation.GetRawText());
                if (!activations.TryAdd(fallback.NodeId, fallback)) throw Invalid();
            }
            journal.head = record.Digest;
            last = outcome.Version;
            latest = outcome;
        }
        if (row.ManifestJson is not null && (latest is null ||
            view.Fallbacks.Any(f => !activations.Remove(f.NodeId, out var saved) || f != saved) ||
            activations.Count != 0)) throw Invalid();
        if (latest is not null && (last != view.Version || latest.Status != view.Status ||
            latest.Evidence?.GetProperty("stateHash").GetString() != StateHash(RequestExecution.EvaluateWorkflows(view)))) throw Invalid();
        return journal;

        static InvalidOperationException Invalid() => new("Request history or execution evidence is inconsistent.");
    }

    private static string StateHash(IEnumerable<WorkflowExecution> executions) => ExecutionJson.Hash(ExecutionJson.Write(
        executions.Select(w => new
        {
            w.States, w.Fallbacks, w.Completion,
            Decisions = w.Decisions.Select(d => new { d.Id, d.Mode, d.Outcome, d.SelectedId })
        })));

    internal RequestOutcomeRow Accepted(RequestView view, RequestExecution.Transition transition)
    {
        var accepted = view.Events[^1];
        var command = new RequestCommand(accepted.CommandId, view.Version - 1, accepted.Action, accepted.Actor, accepted.StepId);
        return new CommandOutcome(1, view.Id, command, accepted.At, view.Version, view.Status, null, null, head,
            Evidence(view, transition)).ToRow();
    }

    internal static JsonElement Evidence(RequestView view, RequestExecution.Transition transition)
    {
        var executions = RequestExecution.EvaluateWorkflows(view).ToArray();
        var document = ExecutionJson.Write(new
        {
            ContextRevision = view.Snapshot.ContextRevision, StateHash = StateHash(executions),
            States = executions.SelectMany(w => w.States),
            Decisions = executions.SelectMany(w => w.Decisions).Select(d => new
            {
                d.Id, d.Mode, d.Outcome, d.SelectedId,
                Branches = d.Branches.Select(b => new
                {
                    b.Id, b.References, Result = b.Explanation?.Result,
                    Nodes = b.Explanation?.Nodes.Select(n => new { n.Path, n.Result })
                })
            }),
            transition.ActivatedFallbacks, transition.Approval
        });
        return ExecutionJson.Read<JsonElement>(document);
    }

    internal RequestOutcomeRow Refused(RequestView view, RequestCommand command, Exception error) =>
        new CommandOutcome(1, view.Id, command, DateTimeOffset.UtcNow, view.Version, view.Status,
            error.GetType().Name, error.Message, head, null).ToRow();
}
