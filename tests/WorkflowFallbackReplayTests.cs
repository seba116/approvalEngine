using System.Text.Json;
using Approval;
using Approval.Application;
using Xunit;
using static Approval.WorkflowNodeType;

public sealed class WorkflowFallbackReplayTests
{
    private static readonly Guid PolicyId = Guid.Parse("1bdb9ac8-3b64-42b9-bc8f-c50b6557ad01");
    private static readonly string Prefix = RequestExecution.Prefix(PolicyId, 3);

    // Every call rebinds the pinned definition and context with fresh objects.
    private static RequestView Open(Guid requestId, RequestEvent[] events, RequestStatus status, decimal amount = 0)
    {
        var schema = new Schema("PAYMENT", 2, [new("amount", "Amount", FieldKind.Number, [], [])]);
        var binding = new CriteriaSchema(schema, new Dictionary<string, BooleanComparisonOperator[]>
            { ["amount"] = [BooleanComparisonOperator.Gt] });
        var large = new CriteriaExpression.Comparison("amount", BooleanComparisonOperator.Gt, [new FieldValue.Number(50)]);
        var condition = CriteriaResolver.Resolve(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(large)),
            binding, CriteriaUsage.InFlow, (_, _) => null);
        WorkflowNode Step(string id) => new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, id));
        var decision = new WorkflowNode("threshold", Decision)
        {
            Decision = new(DecisionStrategy.FirstMatch, [new(condition, Step("manager"))], new(NoMatchAction.Skip))
        };
        var backup = new WorkflowNode("backup", Sequence, Children: [Step("finance"), Step("audit")]);
        var checks = new WorkflowNode("checks", WorkflowNodeType.Parallel, Children: [decision])
        {
            OnAllChildrenSkipped = new(NoMatchAction.Workflow, backup)
        };
        var root = new WorkflowNode("flow", Sequence, Children: [Step("risk"), checks, Step("operations")]);
        var rule = new RuleCandidate(PolicyId, 3, schema.Code, schema.Version, new("Payment", 1, [], null));
        var values = new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(amount) };
        var snapshot = new RequestSnapshot(schema.Code, schema.Version, values, [rule], new());
        return new(requestId, "payment", "1", events.Length + 1, status, snapshot, events,
            [ApprovalRequestService.Qualify(root, PolicyId, rule.Version)]);
    }

    private static RequestCommand Command(RequestView view, string actor, string action = "sign") =>
        new(Guid.NewGuid(), view.Version, action, actor, Prefix + actor);

    private static RequestView Commit(RequestView view, RequestCommand command, RequestExecution.Transition transition)
    {
        Assert.False(transition.IsReplay);
        var accepted = new RequestEvent(command.CommandId, command.Action, command.Actor, DateTimeOffset.UnixEpoch, command.StepId);
        return view with
        {
            Version = view.Version + 1, Status = transition.Status, Events = [.. view.Events, accepted]
        };
    }

    private static WorkflowExecution Restore(RequestView view, FallbackActivation[] checkpoint) =>
        Workflow.Restore(Assert.Single(view.Workflows!), view.Events.Where(e => e.Action == "sign")
            .Select(e => new WorkflowSignature(e.StepId!, e.Actor)).ToArray(), view.Snapshot.Groups, checkpoint,
            view.Snapshot, closed: view.Status is not (RequestStatus.Pending or RequestStatus.InProgress));

    [Fact]
    public void ReopeningPartwayThroughAFallbackKeepsItsProgressAndEmitsNoDuplicateActions()
    {
        var initial = Open(Guid.NewGuid(), [], RequestStatus.Pending);
        Assert.Empty(initial.Fallbacks);
        var risk = Command(initial, "risk");
        var first = RequestExecution.Decide(initial, risk, true);
        Assert.Equal(new FallbackActivation[] {
            new(Prefix + "threshold", FallbackTrigger.NoMatch, NoMatchAction.Skip, null),
            new(Prefix + "checks", FallbackTrigger.AllChildrenSkipped, NoMatchAction.Workflow, Prefix + "backup")
        }, first.ActivatedFallbacks);
        var view = Commit(initial, risk, first);
        Assert.Equal(first.ActivatedFallbacks, view.Fallbacks);
        var finance = Command(view, "finance");
        var paid = RequestExecution.Decide(view, finance, true);
        Assert.Empty(paid.ActivatedFallbacks);
        view = Commit(view, finance, paid);

        var checkpoint = JsonSerializer.Deserialize<FallbackActivation[]>(JsonSerializer.Serialize(view.Fallbacks))!;
        var events = JsonSerializer.Deserialize<RequestEvent[]>(JsonSerializer.Serialize(view.Events))!;
        var reopened = Open(initial.Id, events, view.Status);
        var restored = Restore(reopened, checkpoint);
        Assert.Equal(Prefix + "audit", Assert.Single(restored.ActiveSteps).Id);
        Assert.Equal(view.WorkflowStates, restored.States);
        Assert.Empty(restored.FallbacksSince(checkpoint));
        foreach (var retry in new[] { risk, finance })
        {
            var replay = RequestExecution.Decide(reopened, retry, true);
            Assert.True(replay.IsReplay);
            Assert.Empty(replay.ActivatedFallbacks);
        }
        Assert.Throws<ArgumentException>(() => RequestExecution.Decide(reopened, Command(reopened, "finance"), true));
        Assert.Throws<InvalidOperationException>(() => RequestExecution.Decide(reopened, finance with { Actor = "audit" }, true));

        foreach (var actor in new[] { "audit", "operations" })
        {
            var command = Command(reopened, actor);
            var transition = RequestExecution.Decide(reopened, command, true);
            Assert.Empty(transition.ActivatedFallbacks);
            reopened = Commit(reopened, command, transition);
        }
        Assert.Equal(RequestStatus.Approved, reopened.Status);
        Assert.True(Restore(reopened, checkpoint).IsComplete);
        Assert.Equal(4, reopened.Events.Length);
    }

    [Fact]
    public void MissingDuplicateOrConflictingActivationEvidenceBlocksRestoration()
    {
        var start = Open(Guid.NewGuid(), [], RequestStatus.Pending);
        var risk = Command(start, "risk");
        var view = Commit(start, risk, RequestExecution.Decide(start, risk, true));
        var records = view.Fallbacks;
        Assert.Throws<InvalidOperationException>(() => Restore(view, [records[0]]));
        Assert.Throws<InvalidOperationException>(() => Restore(view, [records[0], records[0], records[1]]));
        Assert.Throws<InvalidOperationException>(() => Restore(view, [records[0], records[1] with { WorkflowId = "other" }]));
        Assert.Throws<InvalidOperationException>(() => Restore(view, [records[0], records[1] with { Trigger = FallbackTrigger.NoMatch }]));
        Assert.Throws<InvalidOperationException>(() => Restore(start, records.ToArray()));
        Assert.Throws<InvalidOperationException>(() => Restore(Open(view.Id, view.Events, view.Status, 100), records.ToArray()));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 100)]
    public void RejectionClosesWorkWithoutInvokingOrRepeatingFallback(bool afterRisk, int amount)
    {
        var view = Open(Guid.NewGuid(), [], RequestStatus.Pending, amount);
        if (afterRisk)
        {
            var risk = Command(view, "risk");
            view = Commit(view, risk, RequestExecution.Decide(view, risk, true));
        }
        string active = !afterRisk ? "risk" : amount == 0 ? "finance" : "manager";
        string inactive = active == "finance" ? "manager" : "finance";
        var rejection = Command(view, active, "reject");
        Assert.Throws<UnauthorizedAccessException>(() =>
            RequestExecution.Decide(view, Command(view, inactive, "reject"), true));
        var rejected = RequestExecution.Decide(view, rejection, true);
        Assert.Equal(RequestStatus.Rejected, rejected.Status);
        Assert.Empty(rejected.ActivatedFallbacks);
        var terminal = Commit(view, rejection, rejected);
        Assert.Equal(view.Fallbacks, terminal.Fallbacks);
        Assert.Equal(afterRisk && amount == 0 ? 2 : 0, terminal.Fallbacks.Count);
        Assert.Empty(Restore(terminal, view.Fallbacks.ToArray()).ActiveSteps);
        Assert.Throws<InvalidOperationException>(() => RequestExecution.Decide(terminal, Command(terminal, active), true));
        Assert.True(RequestExecution.Decide(terminal, rejection, true).IsReplay);
    }
}
