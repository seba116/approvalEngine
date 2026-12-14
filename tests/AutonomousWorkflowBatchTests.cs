using Approval;
using Xunit;

public class AutonomousWorkflowBatchTests
{
    private static WorkflowNode Step(string id, string user) =>
        new(id, WorkflowNodeType.Approval, new Node(SignatureNodeType.User, user));
    private static WorkflowNode Composite(string id, WorkflowNodeType type, params WorkflowNode[] children) =>
        new(id, type, Children: children);
    private static Dictionary<string, string[]> Groups() => new();
    private static WorkflowNode Complex() => Composite("root", WorkflowNodeType.Sequence,
        Composite("parallel", WorkflowNodeType.Parallel,
            Step("risk", "Alice"),
            Composite("choice", WorkflowNodeType.Alternative, Step("legal", "Bob"), Step("audit", "Carol"))),
        Step("final", "David"));

    [Fact]
    public void AUT01_NestedWorkflowCompletesWithoutGlobalExpression()
    {
        Assert.True(Workflow.IsComplete(Complex(),
            [new("legal", "Bob"), new("risk", "Alice"), new("final", "David")], Groups()));
    }

    [Fact]
    public void AUT02_AlternativeBranchCompletesIndependently()
    {
        Assert.True(Workflow.IsComplete(Complex(),
            [new("risk", "Alice"), new("audit", "Carol"), new("final", "David")], Groups()));
    }

    [Fact]
    public void AUT03_FinalStepCannotPrecedeParallelClosure()
    {
        Assert.False(Workflow.IsComplete(Complex(),
            [new("risk", "Alice"), new("final", "David"), new("legal", "Bob")], Groups()));
    }

    [Fact]
    public void AUT04_ActiveStepsReflectNestedClosure()
    {
        var root = Complex();
        Assert.Equal(new[] { "audit", "legal", "risk" },
            Workflow.ActiveSteps(root, [], Groups()).Select(x => x.Id).OrderBy(x => x).ToArray());
        Assert.Equal("final", Assert.Single(Workflow.ActiveSteps(root,
            [new("risk", "Alice"), new("audit", "Carol")], Groups())).Id);
    }

    [Fact]
    public void AUT05_ParallelBranchesCannotReuseSigner()
    {
        var root = Composite("root", WorkflowNodeType.Parallel, Step("a", "Alice"), Step("b", "Alice"));
        Assert.False(Workflow.IsComplete(root, [new("a", "Alice"), new("b", "Alice")], Groups()));
        Assert.False(Workflow.CanComplete(root, [], Groups()));
    }

    [Fact]
    public void AUT06_LocalCombinationRuleRequiresDistinctUsers()
    {
        var groups = new Dictionary<string, string[]> { ["Risk"] = ["Alice", "Bob"] };
        var root = new WorkflowNode("root", WorkflowNodeType.Approval,
            new Node(SignatureNodeType.And, Children: [
                new Node(SignatureNodeType.NOf, "Risk"),
                new Node(SignatureNodeType.User, "Alice")]));
        Assert.False(Workflow.IsComplete(root, [new("root", "Alice"), new("root", "Alice")], groups));
        Assert.True(Workflow.IsComplete(root, [new("root", "Alice"), new("root", "Bob")], groups));
    }

    [Fact]
    public void AUT07_UnknownStepAndUnauthorizedSignerDoNotComplete()
    {
        var root = Step("approval", "Alice");
        Assert.False(Workflow.IsComplete(root, [new("unknown", "Alice"), new("approval", "Bob")], Groups()));
    }

    [Fact]
    public void AUT08_InvalidWorkflowStructureRejected()
    {
        Assert.Throws<ArgumentException>(() => Workflow.Validate(
            Composite("root", WorkflowNodeType.Sequence, Step("duplicate", "Alice"), Step("duplicate", "Bob"))));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Composite("root", WorkflowNodeType.Parallel)));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(new WorkflowNode("root", WorkflowNodeType.Approval)));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(new WorkflowNode("root", WorkflowNodeType.Sequence,
            new Node(SignatureNodeType.User, "Alice"), [Step("child", "Bob")])));
    }
}
