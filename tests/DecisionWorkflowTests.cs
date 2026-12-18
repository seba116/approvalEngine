using Approval;
using Approval.Application;
using Xunit;
using static Approval.DecisionStrategy;
using static Approval.WorkflowPhase;
using static Approval.WorkflowNodeType;
using Op = Approval.BooleanComparisonOperator;

public sealed class DecisionWorkflowTests
{
    private static readonly Schema Payment = new("PAYMENT", 1, [new("amount", "Amount", FieldKind.Number, [], [])]);
    private static readonly CriteriaSchema Schema = new(Payment, new Dictionary<string, Op[]> { ["amount"] = [Op.Gt] });
    private static readonly Dictionary<string, string[]> Groups = new() { ["team"] = ["A", "B", "C"] };
    private static readonly WorkflowFallback Fail = new(NoMatchAction.Error);
    private static readonly WorkflowFallback Skip = new(NoMatchAction.Skip);
    private static WorkflowNode Step(string id, string actor) =>
        new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, actor));
    private static WorkflowNode Route(string id, DecisionStrategy mode, WorkflowFallback fallback,
        params (decimal Above, WorkflowNode Node)[] branches) =>
        new(id, Decision)
        {
            Decision = new(mode, branches.Select(b => new DecisionBranch(CriteriaResolver.Resolve(
                new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(
                    new CriteriaExpression.Comparison("amount", Op.Gt, [new FieldValue.Number(b.Above)]))),
                Schema, CriteriaUsage.InFlow, (_, _) => null), b.Node)), fallback)
        };
    private static ApprovalContext Amount(decimal value) => ContextProcessor.PrepareInitial(Payment,
        new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(value) });

    [Fact]
    public void SequenceEntersOnlyTheChosenNestedWorkflowWhenReached()
    {
        var conflict = Route("unreached", ExclusiveMatch, Fail, (10, Step("x", "X")), (20, Step("y", "Y")));
        var inner = Route("inner", ExclusiveMatch, Fail, (100, Step("director", "B")));
        var financial = new WorkflowNode("financial", WorkflowNodeType.Parallel, Children: [
            inner, new("oneOf", Alternative, Children: [Step("finance", "C"), Step("legal", "D")])
        ]);
        var decision = Route("decision", FirstMatch, Fail, (100, financial), (0, conflict));
        var root = new WorkflowNode("flow", Sequence, Children: [Step("risk", "A"), decision, Step("end", "E")]);
        var context = Amount(101);
        WorkflowExecution Run(params WorkflowSignature[] history) => Workflow.Evaluate(root, history, Groups, context);

        var initial = Run();
        Assert.Empty(initial.Decisions);
        Assert.Equal("risk", Assert.Single(initial.ActiveSteps).Id);
        Assert.Equal(WorkflowSelection.AwaitingSelection, initial.States.Single(s => s.Id == "financial").Selection);
        Assert.True(Workflow.CanComplete(root, [], Groups, context: context));
        var risk = new WorkflowSignature("risk", "A");
        var open = Run(risk);
        Assert.Equal(new[] { "decision", "inner" }, open.Decisions.Select(t => t.Id));
        Assert.Equal(new[] { "director", "finance", "legal" }, open.ActiveSteps.Select(t => t.Id));
        Assert.Equal(WorkflowSelection.NotSelected, open.States.Single(s => s.Id == "unreached").Selection);
        Assert.Equal(Inactive, open.States.Single(s => s.Id == "x").Phase);
        var finance = new WorkflowSignature("finance", "C");
        var partial = Run(risk, finance);
        Assert.Equal(Closed, partial.States.Single(s => s.Id == "legal").Phase);
        Assert.Equal("director", Assert.Single(partial.ActiveSteps).Id);
        var director = new WorkflowSignature("director", "B");
        Assert.Equal("end", Assert.Single(Run(risk, finance, director).ActiveSteps).Id);
        Assert.True(Run(risk, finance, director, new("end", "E")).IsComplete);
        Assert.False(Run(finance, risk, director, new("end", "E")).IsComplete);
    }

    [Fact]
    public void NestedFallbackIsDedicatedAndCannotRunForAMatchedButSkippedBranch()
    {
        var fallback = Route("fallback", FirstMatch, Fail, (10, Step("backup", "B")));
        var optional = Route("optional", ExclusiveMatch, Skip, (200, Step("high", "H")));
        var root = Route("root", FirstMatch, new(NoMatchAction.Workflow, fallback), (100, optional));
        var low = Workflow.Evaluate(root, [], Groups, Amount(50));
        Assert.Equal(new[] { DecisionOutcome.FallbackWorkflow, DecisionOutcome.Branch }, low.Decisions.Select(t => t.Outcome));
        Assert.Equal("optional", Assert.Single(low.Decisions[0].Branches).Id);
        Assert.Equal("backup", Assert.Single(low.ActiveSteps).Id);
        Assert.True(Workflow.IsComplete(root, [new("backup", "B")], Groups, context: Amount(50)));

        var middle = Workflow.Evaluate(root, [], Groups, Amount(120));
        Assert.Equal(new[] { DecisionOutcome.Branch, DecisionOutcome.Skip }, middle.Decisions.Select(t => t.Outcome));
        Assert.Equal(Skipped, middle.States[0].Phase);
        Assert.Equal(WorkflowSelection.NotSelected, middle.States.Single(s => s.Id == "fallback").Selection);
        Assert.Empty(middle.ActiveSteps);
        Assert.False(middle.IsComplete);
    }

    [Theory]
    [InlineData(WorkflowNodeType.Parallel)]
    [InlineData(Alternative)]
    public void LocalRoutingErrorsCloseSiblingWorkAndCannotBeBypassed(WorkflowNodeType type)
    {
        var conflict = Route("local", ExclusiveMatch, new(NoMatchAction.Workflow, Step("backup", "B")),
            (0, Step("low", "L")), (20, Step("high", "H")));
        var root = new WorkflowNode("root", type, Children: [Step("other", "A"), conflict]);
        var input = Amount(50);
        var failed = Workflow.Evaluate(root, [], Groups, input);
        Assert.Equal("AmbiguousDecision", failed.States[0].ErrorCode);
        Assert.Equal(Closed, failed.States[1].Phase);
        Assert.Empty(failed.ActiveSteps);
        Assert.False(Workflow.IsComplete(root, [new("other", "A")], Groups, context: input));
        Assert.False(Workflow.CanComplete(root, [], Groups, context: input));
    }

    [Fact]
    public void ParallelDecisionsAreLocallyExclusiveAndShareGlobalSignerAllocation()
    {
        var flexible = new WorkflowNode("choice", WorkflowNodeType.Approval, new(SignatureNodeType.NOf, "team"));
        var root = new WorkflowNode("parallel", WorkflowNodeType.Parallel, Children: [
            Route("one", ExclusiveMatch, Fail, (50, flexible)),
            Route("two", ExclusiveMatch, Fail, (100, Step("fixed", "A")))
        ]);
        var input = Amount(101);
        Assert.Equal(new[] { "choice", "fixed" }, Workflow.ActiveSteps(root, [], Groups, input).Select(s => s.Id));
        Assert.False(Workflow.CanComplete(root, [new("choice", "A")], Groups, context: input));
        Assert.True(Workflow.CanComplete(root, [new("choice", "B")], Groups, context: input));
        Assert.False(Workflow.IsComplete(root, [new("choice", "A"), new("fixed", "A")], Groups, context: input));
        WorkflowSignature[] valid = [new("fixed", "A"), new("choice", "B")];
        Assert.True(Workflow.IsComplete(root, valid, Groups, context: input));
        Assert.False(Workflow.IsComplete(root, valid, Groups, new(SignatureNodeType.User, "C"), input));
    }

    [Fact]
    public void RequestCommandsAndRejectionUseOnlyQualifiedActiveStepsFromTheFrozenSnapshot()
    {
        var fallback = new WorkflowFallback(NoMatchAction.Workflow, Step("fallback", "C"));
        var node = Route("decision", FirstMatch, fallback,
            (100, new WorkflowNode("sequence", Sequence, Children: [Step("first", "A"), Step("last", "B")])),
            (0, Step("other", "C")));
        var view = Request(node, 101);
        var prefix = RequestExecution.Prefix(view.Snapshot.Rules[0].Id, 3);
        RequestCommand Command(string action, string actor, string step, int version = 1) =>
            new(Guid.NewGuid(), version, action, actor, prefix + step);
        var active = Assert.Single(view.WorkflowStates, s => s.Type == WorkflowNodeType.Approval && s.Phase == Active);
        Assert.Equal(prefix + "first", active.Id);
        foreach (var alternative in new[] { "other", "fallback" })
        {
            Assert.Throws<ArgumentException>(() => RequestExecution.Decide(view, Command("sign", "C", alternative), true));
            Assert.Throws<UnauthorizedAccessException>(() => RequestExecution.Decide(view, Command("reject", "C", alternative), true));
        }
        Assert.Equal(RequestStatus.Rejected, RequestExecution.Decide(view, Command("reject", "A", "first"), true).Status);
        var first = Command("sign", "A", "first");
        var result = RequestExecution.Decide(view, first, true);
        Assert.Equal(RequestStatus.InProgress, result.Status);
        var updated = view with
        {
            Version = 2, Status = result.Status,
            Events = [new(first.CommandId, first.Action, first.Actor, DateTimeOffset.UnixEpoch, first.StepId)]
        };
        Assert.True(RequestExecution.Decide(updated, first, true).IsReplay);
        Assert.Equal(RequestStatus.Approved, RequestExecution.Decide(updated, Command("sign", "B", "last", 2), true).Status);
        Assert.Equal(RequestStatus.Approved, RequestExecution.Decide(Request(node, 0), Command("sign", "C", "fallback"), true).Status);
    }

    [Fact]
    public void AmbiguityReachedByASignatureReportsTheCauseAndDoesNotMutateTheRequest()
    {
        var conflict = Route("decision", ExclusiveMatch, Skip, (0, Step("first", "A")), (20, Step("last", "B")));
        var view = Request(new("root", Sequence, Children: [Step("risk", "C"), conflict]), 101);
        var step = Assert.Single(view.WorkflowStates, s => s.Type == WorkflowNodeType.Approval && s.Phase == Active);
        var command = new RequestCommand(Guid.NewGuid(), view.Version, "sign", "C", step.Id);
        var error = Assert.Throws<InvalidOperationException>(() => RequestExecution.Decide(view, command, true));
        Assert.Contains("AmbiguousDecision", error.Message);
        Assert.Empty(view.Events);
        Assert.Equal(RequestStatus.Pending, view.Status);
        Assert.Equal(step, view.WorkflowStates.Single(s => s.Id == step.Id));
    }

    [Fact]
    public void UnorderedTieCannotHideAnAmbiguousDecision()
    {
        var node = Route("decision", ExclusiveMatch, Skip, (0, Step("first", "A")), (20, Step("last", "B")));
        var view = Request(node, 101, withTie: true);
        var command = new RequestCommand(Guid.NewGuid(), 1, "sign", "C");
        var error = Assert.Throws<InvalidOperationException>(() => RequestExecution.Decide(view, command, true));
        Assert.Contains("AmbiguousDecision", error.Message);
        Assert.Empty(view.Events);
    }

    private static RequestView Request(WorkflowNode root, decimal amount, bool withTie = false)
    {
        var id = Guid.Parse("96efb9b8-d776-440c-975e-fa54e4a948af");
        var workflow = new RuleCandidate(id, 3, Payment.Code, 1, new("Workflow", 10, [], null));
        var tie = new RuleCandidate(Guid.NewGuid(), 1, Payment.Code, 1, new("Tie", 10, [], new(SignatureNodeType.User, "C")));
        var values = new Dictionary<string, FieldValue>(Amount(amount).Values);
        var snapshot = new RequestSnapshot(Payment.Code, 1, values, withTie ? [workflow, tie] : [workflow], Groups);
        values.Clear();
        return new(Guid.NewGuid(), "payment", "1", 1, RequestStatus.Pending, snapshot, [],
            [ApprovalRequestService.Qualify(root, id, 3)]);
    }
}
