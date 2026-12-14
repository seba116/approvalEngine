using Approval;
using Xunit;

public class WorkflowAdmissionTests
{
    [Fact]
    public void FeasibilityRejectsAllocationThatWouldBlockLaterStep()
    {
        var root = new WorkflowNode("root", WorkflowNodeType.Sequence, Children: [
            new("first", WorkflowNodeType.Approval, new Node(SignatureNodeType.NOf, "Treasury")),
            new("last", WorkflowNodeType.Approval, new Node(SignatureNodeType.User, "John"))
        ]);
        var groups = new Dictionary<string, string[]> { ["Treasury"] = ["John", "Alice"] };
        Assert.True(Workflow.CanComplete(root, [], groups));
        Assert.False(Workflow.CanComplete(root, [new("first", "John")], groups));
        Assert.True(Workflow.CanComplete(root, [new("first", "Alice")], groups));
    }

    [Fact]
    public void TreasuryUnlocksCeoOnlyAfterTwoSignatures()
    {
        var root = new WorkflowNode("root", WorkflowNodeType.Sequence, Children: [
            new("treasury", WorkflowNodeType.Approval, new Node(SignatureNodeType.NOf, "Treasury", 2)),
            new("ceo", WorkflowNodeType.Approval, new Node(SignatureNodeType.NOf, "CEO"))
        ]);
        var groups = new Dictionary<string, string[]> {
            ["Treasury"] = ["Alice", "Bob"], ["CEO"] = ["John"]
        };
        Assert.Equal("treasury", Assert.Single(Workflow.ActiveSteps(root, [], groups)).Id);
        Assert.Equal("treasury", Assert.Single(Workflow.ActiveSteps(root, [new("treasury", "Alice")], groups)).Id);
        Assert.Equal("ceo", Assert.Single(Workflow.ActiveSteps(root,
            [new("treasury", "Alice"), new("treasury", "Bob")], groups)).Id);
        Assert.Empty(Workflow.ActiveSteps(root,
            [new("treasury", "Alice"), new("treasury", "Bob"), new("ceo", "John")], groups));
    }

    [Theory]
    [InlineData(WorkflowNodeType.Sequence)]
    [InlineData(WorkflowNodeType.Parallel)]
    public void FeasibilityCannotSkipIntermediateStepClosure(WorkflowNodeType kind)
    {
        var root = new WorkflowNode("root", kind, Children: [
            new("risk", WorkflowNodeType.Approval, new Node(SignatureNodeType.AllOf, "Risk")),
            new("treasury", WorkflowNodeType.Approval, new Node(SignatureNodeType.NOf, "Treasury", 2))
        ]);
        var groups = new Dictionary<string, string[]> {
            ["Risk"] = ["Bob", "David"], ["Treasury"] = ["Bob", "Alice", "Carol"]
        };
        WorkflowSignature[] prefix = [new("risk", "Bob"), new("risk", "David")];
        Assert.True(Workflow.CanComplete(root, prefix, groups));
        Assert.False(Workflow.CanComplete(root, [..prefix, new("treasury", "Bob")], groups));
        Assert.True(Workflow.CanComplete(root, [..prefix, new("treasury", "Alice")], groups));
        Assert.True(Workflow.IsComplete(root, [..prefix, new("treasury", "Alice"), new("treasury", "Carol")], groups));
    }
}
