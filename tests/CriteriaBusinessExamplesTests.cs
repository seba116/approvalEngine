using Approval;
using Xunit;
using static Approval.CriteriaExpression;
using Number = Approval.FieldValue.Number;
using Op = Approval.BooleanComparisonOperator;
using Text = Approval.FieldValue.Text;

public sealed class CriteriaBusinessExamplesTests
{
    private static readonly CriteriaSchema Payment = new(
        new Schema("PAYMENT", 1, [
            new("amount", "Amount", FieldKind.Number, [], []),
            new("country", "Country", FieldKind.String, [], ["Belgium", "France"], RequiredInContext: false),
            new("risk", "Risk", FieldKind.String, [], ["Low", "High"], RequiredInContext: false)
        ]),
        new Dictionary<string, Op[]>
        {
            ["amount"] = [Op.Gt, Op.Lt, Op.Between],
            ["country"] = [Op.Eq],
            ["risk"] = [Op.Eq]
        });

    private static readonly Comparison HighAmount = new("amount", Op.Gt, [new Number(100_000)]);
    private static readonly Comparison Belgium = new("country", Op.Eq, [new Text("Belgium")]);
    private static readonly Comparison HighRisk = new("risk", Op.Eq, [new Text("High")]);

    private static bool Matches(CriteriaUsage usage, CriteriaExpression expression, decimal amount,
        string? country = null, string? risk = null)
    {
        var values = new Dictionary<string, FieldValue> { ["amount"] = new Number(amount) };
        if (country != null) values.Add("country", new Text(country));
        if (risk != null) values.Add("risk", new Text(risk));
        var definition = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression));
        return CriteriaEvaluator.Evaluate(definition, Payment, usage, values).Matched;
    }

    [Theory]
    [InlineData(CriteriaUsage.Entry)]
    [InlineData(CriteriaUsage.InFlow)]
    public void HighAmountExcludesOnlyLowRiskBelgianPayments(CriteriaUsage usage)
    {
        var lowRisk = new Comparison("risk", Op.Eq, [new Text("Low")]);
        var condition = new And([HighAmount, new Not(new And([Belgium, lowRisk]))]);

        Assert.False(Matches(usage, condition, 150_000, "Belgium", "Low"));
        Assert.True(Matches(usage, condition, 150_000, "Belgium", "High"));
        Assert.True(Matches(usage, condition, 150_000, "France", "Low"));
        Assert.False(Matches(usage, condition, 100_000, "France", "High"));
    }

    [Theory]
    [InlineData(CriteriaUsage.Entry)]
    [InlineData(CriteriaUsage.InFlow)]
    public void RepeatedAmountSelectsTwoDisjointRanges(CriteriaUsage usage)
    {
        var condition = new Or([
            new Comparison("amount", Op.Between, [new Number(10_000), new Number(50_000)]),
            new Comparison("amount", Op.Gt, [new Number(200_000)])
        ]);

        Assert.False(Matches(usage, condition, 9_999.99m));
        Assert.True(Matches(usage, condition, 10_000));
        Assert.True(Matches(usage, condition, 50_000));
        Assert.False(Matches(usage, condition, 50_000.01m));
        Assert.False(Matches(usage, condition, 200_000));
        Assert.True(Matches(usage, condition, 200_000.01m));
    }

    [Theory]
    [InlineData(CriteriaUsage.Entry)]
    [InlineData(CriteriaUsage.InFlow)]
    public void HighAmountDominatesMissingOptionalRisk(CriteriaUsage usage)
    {
        Assert.True(Matches(usage, new Or([HighAmount, HighRisk]), 150_000));
        Assert.True(Matches(usage, new Or([HighRisk, HighAmount]), 150_000));
    }

    [Theory]
    [InlineData(CriteriaUsage.Entry)]
    [InlineData(CriteriaUsage.InFlow)]
    public void OverlapWitnessSatisfiesBothConditions(CriteriaUsage usage)
    {
        var france = new Comparison("country", Op.Eq, [new Text("France")]);
        var belowLimit = new Comparison("amount", Op.Lt, [new Number(200_000)]);
        var a = new And([HighAmount, new Or([france, HighRisk])]);
        var b = new And([belowLimit, new Not(Belgium), HighRisk]);

        Assert.True(Matches(usage, a, 150_000, "France", "High"));
        Assert.True(Matches(usage, b, 150_000, "France", "High"));
    }
}
