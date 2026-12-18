using Approval;
using Xunit;
using static Approval.WorkflowPhase;
using static Approval.WorkflowNodeType;

public sealed class WorkflowExecutionStateTests
{
    private static readonly Dictionary<string, string[]> Groups = new();
    private static WorkflowNode Step(string id, string actor) =>
        new(id, WorkflowNodeType.Approval, new Node(SignatureNodeType.User, actor));

    [Fact]
    public void SelectionIsFinalAndOnlySelectedBranchesCanActivate()
    {
        var waiting = WorkflowNodeState.Initial(Step("risk", "Alice"), requiresSelection: true);
        Assert.Equal(WorkflowSelection.AwaitingSelection, waiting.Selection);
        Assert.Throws<InvalidOperationException>(() => waiting.Activate());
        Assert.Throws<InvalidOperationException>(() => waiting.Skip());
        var excluded = waiting.Select(false);
        Assert.Equal(WorkflowSelection.NotSelected, excluded.Selection);
        Assert.Equal(Inactive, excluded.Phase);
        Assert.Throws<InvalidOperationException>(() => excluded.Activate());
        Assert.Throws<InvalidOperationException>(() => excluded.Select(true));
        Assert.Throws<InvalidOperationException>(() => excluded.CompleteStructure());

        var selected = waiting.Select(true);
        Assert.Equal(WorkflowSelection.Selected, selected.Selection);
        Assert.Equal(Inactive, selected.Phase);
        Assert.Equal(Active, selected.Activate().Phase);
        Assert.Throws<InvalidOperationException>(() => selected.Select(false));
        Assert.Equal(WorkflowSelection.AwaitingSelection, waiting.Selection);
    }

    [Fact]
    public void NodeOutcomesAreDistinctTerminalAndCannotBeReopened()
    {
        var initial = WorkflowNodeState.Initial(Step("risk", "Alice"));
        Assert.Equal(WorkflowSelection.NotApplicable, initial.Selection);
        Assert.Throws<InvalidOperationException>(() => initial.Select(true));
        Assert.Throws<InvalidOperationException>(() => initial.CompleteStructure());
        var active = initial.Activate();
        Assert.Throws<InvalidOperationException>(() => active.Activate());
        Assert.Throws<ArgumentException>(() => active.Fail(" "));
        var finished = new[] { active.Skip(), active.Fail("UnknownCriteria"), active.CompleteStructure(), active.Close() };
        Assert.Equal(new[] { Skipped, Error, StructurallyComplete, Closed }, finished.Select(s => s.Phase));
        Assert.Equal("UnknownCriteria", finished[1].ErrorCode);
        Assert.Null(finished[0].ErrorCode);
        foreach (var state in finished)
        {
            Assert.Throws<InvalidOperationException>(() => state.Activate());
            Assert.Throws<InvalidOperationException>(() => state.Skip());
            Assert.Throws<InvalidOperationException>(() => state.CompleteStructure());
            Assert.Throws<InvalidOperationException>(() => state.Fail("error"));
            Assert.Throws<InvalidOperationException>(() => state.Close());
        }
        Assert.Equal(Active, active.Phase);
    }

    [Fact]
    public void NestedAlternativeClosesItsSiblingAndSequenceWaitsForEveryParallelRequirement()
    {
        var root = new WorkflowNode("root", Sequence, Children: [
            new("checks", WorkflowNodeType.Parallel, Children: [
                Step("risk", "Alice"),
                new("choice", Alternative, Children: [Step("legal", "Bob"), Step("audit", "Carol")])
            ]),
            Step("final", "David")
        ]);
        void Verify(WorkflowSignature[] history, WorkflowPhase[] expected, string[] active)
        {
            var states = Workflow.Inspect(root, history, Groups);
            Assert.Equal(new[] { "root", "checks", "risk", "choice", "legal", "audit", "final" }, states.Select(s => s.Id));
            Assert.Equal(expected, states.Select(s => s.Phase));
            Assert.Equal(active, states.Where(s => s.Type == WorkflowNodeType.Approval && s.Phase == Active).Select(s => s.Id));
            Assert.Equal(active, Workflow.ActiveSteps(root, history, Groups).Select(s => s.Id));
            Assert.Equal(expected[0] == StructurallyComplete, Workflow.IsComplete(root, history, Groups));
        }

        Verify([], [Active, Active, Active, Active, Active, Active, Inactive], ["risk", "legal", "audit"]);
        WorkflowSignature[] choice = [new("audit", "Carol")];
        Verify(choice, [Active, Active, Active, StructurallyComplete, Closed, StructurallyComplete, Inactive], ["risk"]);
        WorkflowSignature[] checks = [.. choice, new("risk", "Alice")];
        Verify(checks, [Active, StructurallyComplete, StructurallyComplete, StructurallyComplete,
            Closed, StructurallyComplete, Active], ["final"]);
        Verify([.. checks, new("final", "David")], [StructurallyComplete, StructurallyComplete, StructurallyComplete,
            StructurallyComplete, Closed, StructurallyComplete, StructurallyComplete], []);
    }

    [Theory]
    [InlineData(WorkflowNodeType.Parallel)]
    [InlineData(Sequence)]
    public void LocalCompletionCannotOverrideOrderOrSignerAllocation(WorkflowNodeType type)
    {
        var root = new WorkflowNode("root", type, Children: [Step("a", "Alice"), Step("b", "Alice")]);
        WorkflowSignature[] duplicates = [new("a", "Alice"), new("b", "Alice")];
        var states = Workflow.Inspect(root, duplicates, Groups);
        Assert.Equal(Active, states[0].Phase);
        Assert.All(states.Skip(1), s => Assert.Equal(StructurallyComplete, s.Phase));
        Assert.False(Workflow.IsComplete(root, duplicates, Groups));
        Assert.Empty(Workflow.ActiveSteps(root, duplicates, Groups));

        var distinct = root with { Children = [Step("a", "Alice"), Step("b", "Bob")] };
        WorkflowSignature[] reversed = [new("b", "Bob"), new("a", "Alice")];
        Assert.Equal(type == Sequence ? Active : StructurallyComplete, Workflow.Inspect(distinct, reversed, Groups)[0].Phase);
    }

    [Fact]
    public void HistoricalFinalExpressionStillRestrictsAnOtherwiseCompleteStep()
    {
        var root = Step("a", "Alice");
        WorkflowSignature[] history = [new("a", "Alice")];
        Assert.Equal(StructurallyComplete, Assert.Single(Workflow.Inspect(root, history, Groups)).Phase);
        Assert.False(Workflow.IsComplete(root, history, Groups, new Node(SignatureNodeType.User, "Bob")));
    }

    [Fact]
    public void ClosedRequestPreservesCompletionsAndDoesNotActivateFutureSteps()
    {
        var root = new WorkflowNode("flow", Sequence, Children: [Step("a", "A"), Step("b", "B"), Step("c", "C")]);
        var states = Workflow.Inspect(root, [new("a", "A")], Groups, closed: true);
        Assert.Equal(new[] { Closed, StructurallyComplete, Closed, Inactive }, states.Select(s => s.Phase));
    }
}
