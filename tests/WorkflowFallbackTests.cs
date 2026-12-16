using Approval;
using Xunit;
using static Approval.WorkflowPhase;
using static Approval.WorkflowSelection;
using Op = Approval.BooleanComparisonOperator;
using Type = Approval.WorkflowNodeType;

public sealed class WorkflowFallbackTests
{
    private static readonly Schema Payment = new("PAYMENT", 1, [
        new("amount", "Amount", FieldKind.Number, [], []),
        new("risk", "Risk", FieldKind.Boolean, [], [], RequiredInContext: false)
    ]);
    private static readonly CriteriaSchema Schema = new(Payment,
        new Dictionary<string, Op[]> { ["amount"] = [Op.Gt], ["risk"] = [Op.Eq] });
    private static readonly Dictionary<string, string[]> Groups = new();
    private static readonly WorkflowFallback Skip = new(NoMatchAction.Skip);
    private static readonly WorkflowFallback Fail = new(NoMatchAction.Error);

    private static WorkflowNode Step(string id, string? actor = null) =>
        new(id, Type.Approval, new(SignatureNodeType.User, actor ?? id));

    private static WorkflowFallback Use(WorkflowNode workflow) => new(NoMatchAction.Workflow, workflow);

    private static WorkflowNode Composite(string id, Type type, WorkflowFallback? fallback, params WorkflowNode[] children) =>
        new(id, type, Children: children) { OnAllChildrenSkipped = fallback };

    private static WorkflowNode When(string id, CriteriaExpression condition, WorkflowNode step, WorkflowFallback otherwise)
    {
        var resolved = CriteriaResolver.Resolve(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(condition)),
            Schema, CriteriaUsage.InFlow, (_, _) => null);
        return new(id, Type.Decision) { Decision = new(DecisionStrategy.FirstMatch, [new(resolved, step)], otherwise) };
    }

    private static WorkflowNode Above(decimal amount, string id, WorkflowFallback? otherwise = null) =>
        When("if-" + id, new CriteriaExpression.Comparison("amount", Op.Gt, [new FieldValue.Number(amount)]),
            Step(id), otherwise ?? Skip);

    private static WorkflowNode Financial() => Composite("financial", Type.Parallel, Use(Step("officer")),
        Above(50000, "manager"), Above(100000, "director"), Above(300000, "cfo"));

    private static ApprovalContext Input(decimal amount) => ContextProcessor.PrepareInitial(Payment,
        new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(amount) });

    private static WorkflowNodeState State(WorkflowExecution run, string id) => Assert.Single(run.States, s => s.Id == id);

    [Theory]
    [InlineData("25000", "officer")]
    [InlineData("50000", "officer")]
    [InlineData("75000", "manager")]
    [InlineData("100000", "manager")]
    [InlineData("150000", "manager,director")]
    [InlineData("300000", "manager,director")]
    [InlineData("350000", "manager,director,cfo")]
    public void FinancialThresholdsSelectExactlyTheRequiredSigners(string amount, string expected)
    {
        var root = Financial();
        var input = Input(FieldValue.Number.Parse(amount).Value);
        var required = expected.Split(',');
        var run = Workflow.Evaluate(root, [], Groups, input);
        Assert.Equal(required, run.ActiveSteps.Select(s => s.Id));
        Assert.False(run.IsComplete);
        Assert.Equal(expected == "officer" ? Selected : NotSelected, State(run, "officer").Selection);
        Assert.Equal(expected == "officer", run.Fallbacks.Any(f => f.NodeId == "financial"));
        Assert.True(Workflow.CanComplete(root, [], Groups, context: input));

        var signatures = required.Select(s => new WorkflowSignature(s, s)).ToArray();
        Assert.True(Workflow.IsComplete(root, signatures, Groups, context: input));
        foreach (var missing in required)
        {
            var partial = signatures.Where(s => s.StepId != missing).ToArray();
            Assert.False(Workflow.IsComplete(root, partial, Groups, context: input));
        }
    }

    [Theory]
    [InlineData(Type.Sequence)]
    [InlineData(Type.Parallel)]
    [InlineData(Type.Alternative)]
    public void OnlyAllExplicitSkipsInvokeTheDedicatedFallback(Type type)
    {
        var root = Composite("parent", type, Use(Step("backup")), Above(10, "legal"), Above(20, "audit"));
        Assert.Equal(2, root.Children!.Length);
        Assert.Equal(3, root.Subworkflows().Count());
        var low = Workflow.Evaluate(root, [], Groups, Input(10));
        Assert.Equal("backup", Assert.Single(low.ActiveSteps).Id);
        Assert.Equal(Skipped, State(low, "if-legal").Phase);
        Assert.Equal(Skipped, State(low, "if-audit").Phase);
        Assert.Equal(new FallbackActivation("parent", FallbackTrigger.AllChildrenSkipped,
            NoMatchAction.Workflow, "backup"), Assert.Single(low.Fallbacks, f => f.NodeId == "parent"));
        var signed = Workflow.Evaluate(root, [new("backup", "backup")], Groups, Input(10));
        Assert.True(signed.IsComplete);
        Assert.Empty(signed.FallbacksSince(low.Fallbacks));

        var normal = Workflow.Evaluate(root, [new("backup", "backup")], Groups, Input(20));
        Assert.Equal("legal", Assert.Single(normal.ActiveSteps).Id);
        Assert.Equal(NotSelected, State(normal, "backup").Selection);
        Assert.False(normal.IsComplete);
        Assert.DoesNotContain(normal.Fallbacks, f => f.NodeId == "parent");
        Assert.True(Workflow.IsComplete(root, [new("legal", "legal")], Groups, context: Input(20)));
    }

    [Theory]
    [InlineData(Type.Sequence)]
    [InlineData(Type.Parallel)]
    [InlineData(Type.Alternative)]
    public void SkippedRootAndErrorsCannotApproveOrInventWork(Type type)
    {
        var root = Composite("parent", type, Skip, Above(10, "legal"));
        var input = Input(0);
        var skipped = Workflow.Evaluate(root, [], Groups, input);
        Assert.Equal(Skipped, skipped.States[0].Phase);
        Assert.Empty(skipped.ActiveSteps);
        Assert.False(skipped.IsComplete);
        Assert.False(Workflow.CanComplete(root, [], Groups, context: input));

        var error = Workflow.Evaluate(root with { OnAllChildrenSkipped = Fail }, [], Groups, input);
        Assert.Equal("AllChildrenSkipped", error.ErrorCode);
        Assert.Equal(NoMatchAction.Error, error.Fallbacks[^1].Action);
        Assert.Empty(error.ActiveSteps);
        Assert.False(error.IsComplete);
        var missing = Workflow.Evaluate(root with { OnAllChildrenSkipped = null }, [], Groups, input);
        Assert.Equal("MissingCollectiveFallback", missing.ErrorCode);
        Assert.DoesNotContain(missing.Fallbacks, f => f.NodeId == "parent");
    }

    [Fact]
    public void NestedSequenceWaitsForRiskThenTheLocalFallbackThenOperations()
    {
        var root = Composite("flow", Type.Sequence, Use(Step("global")), Step("risk"), Financial(), Step("operations"));
        WorkflowExecution Run(params WorkflowSignature[] history) => Workflow.Evaluate(root, history, Groups, Input(25000));
        var pending = Run();
        Assert.Equal("risk", Assert.Single(pending.ActiveSteps).Id);
        Assert.Equal(AwaitingSelection, State(pending, "officer").Selection);
        Assert.Empty(pending.Fallbacks);
        var risk = new WorkflowSignature("risk", "risk");
        var officer = new WorkflowSignature("officer", "officer");
        var operations = new WorkflowSignature("operations", "operations");
        var local = Run(risk);
        Assert.Equal("officer", Assert.Single(local.ActiveSteps).Id);
        Assert.Equal(Inactive, State(local, "operations").Phase);
        Assert.Equal("operations", Assert.Single(Run(risk, officer).ActiveSteps).Id);
        Assert.False(Run(risk, operations).IsComplete);
        Assert.False(Run(officer, risk, operations).IsComplete);
        var complete = Run(risk, officer, operations);
        Assert.True(complete.IsComplete);
        Assert.Equal(NotSelected, State(complete, "global").Selection);
        Assert.Empty(complete.FallbacksSince(local.Fallbacks));
    }

    [Fact]
    public void SkippedFallbackPropagatesToItsParentExactlyOnce()
    {
        var inner = Composite("inner", Type.Sequence, Use(Above(30, "second")), Above(20, "first"));
        var outer = Composite("outer", Type.Alternative, Use(Step("review")), inner, Above(10, "third"));
        var run = Workflow.Evaluate(outer, [], Groups, Input(0));
        Assert.Equal(Skipped, State(run, "inner").Phase);
        Assert.Equal(Selected, State(run, "if-second").Selection);
        Assert.Equal(Skipped, State(run, "if-second").Phase);
        Assert.Equal(new[] { "if-first", "inner", "if-second", "if-third", "outer" }, run.Fallbacks.Select(f => f.NodeId));
        Assert.Equal("review", Assert.Single(run.ActiveSteps).Id);
        var complete = Workflow.Evaluate(outer, [new("review", "review")], Groups, Input(0));
        Assert.True(complete.IsComplete);
        Assert.Empty(complete.FallbacksSince(run.Fallbacks));
    }

    [Fact]
    public void ANoMatchWorkflowCanSkipAndDelegateToTheEnclosingComposite()
    {
        var optional = Above(5, "high", Use(Composite("checks", Type.Parallel, Skip, Above(10, "low"))));
        var root = Composite("outer", Type.Sequence, Use(Step("review")), optional);
        var run = Workflow.Evaluate(root, [], Groups, Input(0));
        Assert.Equal(new[] { "if-high", "if-low", "checks", "outer" }, run.Fallbacks.Select(f => f.NodeId));
        Assert.Equal(FallbackTrigger.NoMatch, run.Fallbacks[0].Trigger);
        Assert.Equal("checks", run.Fallbacks[0].WorkflowId);
        Assert.Equal(Skipped, State(run, "if-high").Phase);
        Assert.Equal("review", Assert.Single(run.ActiveSteps).Id);
    }

    [Fact]
    public void SkippedAlternativeCannotWinAndCannotUnlockTheNextStep()
    {
        var directors = new WorkflowNode("directors", Type.Approval, new(SignatureNodeType.NOf, "board", 2));
        var choice = Composite("choice", Type.Alternative, Use(Step("backup")), Above(10, "cfo"), directors);
        var flow = Composite("flow", Type.Sequence, null, choice, Step("ceo"));
        var groups = new Dictionary<string, string[]> { ["board"] = ["A", "B"] };
        WorkflowExecution Run(params WorkflowSignature[] history) => Workflow.Evaluate(flow, history, groups, Input(5));
        var a = new WorkflowSignature("directors", "A");
        var b = new WorkflowSignature("directors", "B");
        var partial = Run(a, new("cfo", "cfo"));
        Assert.Equal("directors", Assert.Single(partial.ActiveSteps).Id);
        Assert.Equal(Inactive, State(partial, "ceo").Phase);
        Assert.DoesNotContain(partial.Fallbacks, f => f.NodeId == "choice");
        Assert.Equal("ceo", Assert.Single(Run(a, b).ActiveSteps).Id);
        Assert.True(Run(a, b, new("ceo", "ceo")).IsComplete);
    }

    [Theory]
    [InlineData(Type.Sequence)]
    [InlineData(Type.Parallel)]
    [InlineData(Type.Alternative)]
    public void PendingUnavailableClosedAndFailedChildrenNeverTriggerCollectiveFallback(Type type)
    {
        var unavailable = new WorkflowNode("unavailable", Type.Approval, new(SignatureNodeType.AllOf, "empty"));
        var parent = Composite("parent", type, Use(Step("backup")), Above(50, "optional"), unavailable);
        var input = Input(0);
        var pending = Workflow.Evaluate(parent, [], Groups, input);
        Assert.Equal("unavailable", Assert.Single(pending.ActiveSteps).Id);
        Assert.False(Workflow.CanComplete(parent, [], Groups, context: input));
        Assert.DoesNotContain(pending.Fallbacks, f => f.NodeId == "parent");
        var closed = Workflow.Evaluate(parent, [], Groups, input, closed: true);
        Assert.Empty(closed.ActiveSteps);
        Assert.Equal(Closed, State(closed, "unavailable").Phase);
        Assert.Equal(NotSelected, State(closed, "backup").Selection);
        Assert.Empty(closed.FallbacksSince(pending.Fallbacks));

        var unknown = When("unknown", new CriteriaExpression.Comparison("risk", Op.Eq, [new FieldValue.Boolean(true)]),
            Step("risk"), Skip);
        foreach (var failure in new[] { unknown, Above(50, "error", Fail) })
        {
            var run = Workflow.Evaluate(parent with { Children = [Above(50, "optional"), failure] }, [], Groups, input);
            Assert.Equal(failure == unknown ? "UnknownCriteria" : "NoMatch", run.ErrorCode);
            Assert.DoesNotContain(run.Fallbacks, f => f.NodeId == "parent");
            Assert.Equal(NotSelected, State(run, "backup").Selection);
            Assert.Empty(run.ActiveSteps);
        }
    }

    [Fact]
    public void FallbackMustRespectDisjointAllocationAndFinalRequirement()
    {
        var parent = Composite("parent", Type.Parallel, null, Step("mandatory", "A"),
            Composite("checks", Type.Sequence, Use(Step("fallback", "A")), Above(10, "legal")));
        Assert.False(Workflow.CanComplete(parent, [], Groups, context: Input(0)));
        Assert.False(Workflow.IsComplete(parent, [new("mandatory", "A"), new("fallback", "A")], Groups, context: Input(0)));
        Assert.False(Workflow.IsComplete(Financial(), [new("officer", "officer")], Groups,
            new(SignatureNodeType.User, "director"), Input(0)));
    }

    [Fact]
    public void ConfigurationValidatesTheEntireFallbackTreeWithoutCountingItAsANormalChild()
    {
        var root = Composite("root", Type.Sequence, Skip, Above(10, "check"));
        foreach (var bad in new[] { Use(null!), new WorkflowFallback(default), Use(Step("check")),
            new(NoMatchAction.Skip, Step("illegal")), new(NoMatchAction.Error, Step("illegal")) })
            Assert.Throws<ArgumentException>(() => Workflow.Validate(root with { OnAllChildrenSkipped = bad }));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Step("step") with { OnAllChildrenSkipped = Skip }));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Above(10, "step") with { OnAllChildrenSkipped = Fail }));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(root with { Children = [], OnAllChildrenSkipped = Use(Step("x")) }));
        var twelve = Enumerable.Range(1, 12).Select(i => Above(10, "step" + i)).ToArray();
        Workflow.Validate(root with { Children = twelve, OnAllChildrenSkipped = Use(Step("backup")) });
        var deep = Step("last");
        for (int i = 0; i < 8; i++) deep = Composite("depth" + i, Type.Sequence, null, deep);
        Assert.Throws<ArgumentException>(() => Workflow.Validate(root with { OnAllChildrenSkipped = Use(deep) }));
    }
}
