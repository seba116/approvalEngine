using Approval;
using Xunit;

public class WorkflowTests
{
    private static readonly Dictionary<string, string[]> Groups = new()
    {
        ["CEO"] = ["John", "Sarah"],
        ["Treasury"] = ["John", "Alice", "Bob"]
    };

    private static readonly WorkflowNode Root = new("root", WorkflowNodeType.Sequence,
        Children: [
            new("treasury", WorkflowNodeType.Approval, new Node(SignatureNodeType.NOf, "Treasury", 2)),
            new("ceo", WorkflowNodeType.Approval, new Node(SignatureNodeType.NOf, "CEO"))
        ]);

    [Fact]
    public void AcceptsOrderedDistinctSigners() => Assert.True(Workflow.IsComplete(Root,
        [new("treasury", "Alice"), new("treasury", "Bob"), new("ceo", "John")], Groups));

    [Fact]
    public void RejectsEarlyCeo() => Assert.False(Workflow.IsComplete(Root,
        [new("ceo", "John"), new("treasury", "Alice"), new("treasury", "Bob")], Groups));

    [Fact]
    public void RejectsReuseAcrossSteps() => Assert.False(Workflow.IsComplete(Root,
        [new("treasury", "John"), new("treasury", "Alice"), new("ceo", "John")], Groups));

    [Fact]
    public void BacktracksAcrossSteps() => Assert.True(Workflow.IsComplete(Root,
        [new("treasury", "John"), new("treasury", "Alice"), new("treasury", "Bob"),
         new("ceo", "John")], Groups));

    [Fact]
    public void ParallelDoesNotRequireOrdering()
    {
        var parallel = Root with { Type = WorkflowNodeType.Parallel };
        Assert.True(Workflow.IsComplete(parallel,
            [new("ceo", "John"), new("treasury", "Alice"), new("treasury", "Bob")], Groups));
    }

    [Fact]
    public void AlternativeAcceptsOneBranch()
    {
        var alternative = new WorkflowNode("alternative", WorkflowNodeType.Alternative,
            Children: [Root, new("direct", WorkflowNodeType.Approval,
                new Node(SignatureNodeType.NOf, "CEO", 2))]);
        Assert.True(Workflow.IsComplete(alternative,
            [new("direct", "John"), new("direct", "Sarah")], Groups));
    }
}
