using Approval;
using Xunit;
using Op = Approval.BooleanComparisonOperator;

public sealed class DecisionCompositionTests
{
    // Independent oracle. One flag per mandatory role. No flags requires
    // Finance. Enumerate every offered signer set including superfluous users.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void ParallelDecisionsAreEquivalentToIndependentRequirements(int size)
    {
        var ids = Enumerable.Range(0, size).Select(i => "role-" + i).ToArray();
        var schema = new Schema("flags", 1, ids.Select(key => new Field(key, key, FieldKind.Boolean, [], [])).ToArray());
        var permissions = new CriteriaSchema(schema, ids.ToDictionary(key => key, _ => new[] { Op.Eq }));
        WorkflowNode Step(string id) => new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, id));
        WorkflowNode Gate(string key)
        {
            var expression = new CriteriaExpression.Comparison(key, Op.Eq, [new FieldValue.Boolean(true)]);
            var condition = CriteriaResolver.Resolve(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression)),
                permissions, CriteriaUsage.InFlow, (_, _) => null);
            return new("if-" + key, WorkflowNodeType.Decision)
            {
                Decision = new(DecisionStrategy.FirstMatch, [new(condition, Step(key))], new(NoMatchAction.Skip))
            };
        }
        var root = new WorkflowNode("all", WorkflowNodeType.Parallel, Children: ids.Select(Gate).ToArray())
        {
            OnAllChildrenSkipped = new(NoMatchAction.Workflow, Step("finance"))
        };
        var users = ids.Append("finance").ToArray();
        var groups = new Dictionary<string, string[]> { ["all"] = users };
        var limit = 1 << size;
        for (int flags = 0; flags < limit; flags++)
        {
            var values = ids.Select((key, i) => (key, set: (flags & (1 << i)) != 0))
                .ToDictionary(p => p.key, p => (FieldValue)new FieldValue.Boolean(p.set));
            var context = ContextProcessor.PrepareInitial(schema, values);
            int required = flags == 0 ? limit : flags;
            string[] Expected(int mask) => users.Where((_, i) => (mask & (1 << i)) != 0).ToArray();
            var initial = Workflow.Evaluate(root, [], groups, context);
            Assert.Equal(Expected(required), initial.ActiveSteps.Select(n => n.Id));
            Assert.Equal(size, initial.Decisions.Count);
            for (int offered = 0; offered < 2 * limit; offered++)
            {
                var history = Expected(offered).Reverse().Select(u => new WorkflowSignature(u, u)).ToArray();
                var result = Workflow.Evaluate(root, history, groups, context);
                Assert.Equal((offered & required) == required, result.IsComplete);
                if (result.IsComplete)
                    Assert.Equal(Expected(required).Order(StringComparer.Ordinal), result.Completion!.Signers);
            }
        }
    }
}
