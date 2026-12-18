using Approval;
using Xunit;

public class LegacyCriteriaCharacterizationTests
{
    private static Policy Policy(params Criterion[] criteria) =>
        new("Legacy", 0, criteria, new Node(SignatureNodeType.User, "Alice"));

    private static Criterion Amount(CriterionOperator op, decimal value) =>
        new("amount", op, [new FieldValue.Number(value)]);

    [Fact]
    public void EmptyFlatCriteriaMatchEmptyContext()
    {
        Assert.True(Engine.Match(Policy(), new Dictionary<string, FieldValue>()));
    }

    [Fact]
    public void FlatAndShortCircuitsInStoredOrder()
    {
        var context = new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(10) };
        var missing = new Criterion("optional", CriterionOperator.Eq, [new FieldValue.Text("yes")]);
        var falseCriterion = Amount(CriterionOperator.Gt, 20);
        Assert.False(Engine.Match(Policy(falseCriterion, missing), context));
        Assert.Throws<ArgumentException>(() => Engine.Match(Policy(missing, falseCriterion), context));
    }

    [Fact]
    public void DecimalBoundaryIsNotRounded()
    {
        var policy = Policy(Amount(CriterionOperator.Gt, 100000.01m));
        Assert.False(Engine.Match(policy, new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100000.01m) }));
        Assert.True(Engine.Match(policy, new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100000.02m) }));
    }

    [Fact]
    public void SelectionRetainsMatchingHighestPriorityTiesInInputOrder()
    {
        var schema = new Schema("TEST", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Gt], [])]);
        var context = ContextProcessor.Prepare(schema, new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(10) });
        RuleCandidate Rule(int id, int priority, params Criterion[] criteria) =>
            new(new Guid(id, 0, 0, new byte[8]), 1, "TEST", 1, Policy(criteria) with { Priority = priority });
        var lower = Rule(1, 1);
        var first = Rule(2, 5);
        var nonmatching = Rule(3, 10, Amount(CriterionOperator.Gt, 20));
        var second = Rule(4, 5);
        Assert.Equal(new[] { first.Id, second.Id }, Engine.SelectPolicies(context, [lower, first, nonmatching, second]).Select(x => x.Id).ToArray());
    }
}
