using Approval;
using Xunit;

public class WorkflowAdmissionTests
{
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
}
