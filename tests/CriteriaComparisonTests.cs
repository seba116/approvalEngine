using Approval;
using Xunit;
using Op = Approval.BooleanComparisonOperator;
using Truth = Approval.CriteriaTruth;
using Number = Approval.FieldValue.Number;
using Text = Approval.FieldValue.Text;
using Flag = Approval.FieldValue.Boolean;

public class CriteriaComparisonTests
{
    private static Schema Source(FieldKind kind, bool required = false, params string[] options) =>
        new("TEST", 1, [new("x", "X", kind, [CriterionOperator.Eq], options, required)]);

    private static CriteriaSchema All(FieldKind kind) =>
        new(Source(kind), new Dictionary<string, Op[]> { ["x"] = Enum.GetValues<Op>() });

    private static Truth Run(CriteriaSchema schema, Op op, FieldValue? actual, params FieldValue[] values) =>
        CriteriaComparison.Evaluate(schema, new("x", op, values), actual);

    [Theory]
    [InlineData(Op.Eq, false, true, false)]
    [InlineData(Op.Ne, true, false, true)]
    [InlineData(Op.In, false, true, false)]
    [InlineData(Op.NotIn, true, false, true)]
    [InlineData(Op.Gt, false, false, true)]
    [InlineData(Op.Gte, false, true, true)]
    [InlineData(Op.Lt, true, false, false)]
    [InlineData(Op.Lte, true, true, false)]
    [InlineData(Op.Between, false, true, true)]
    [InlineData(Op.NotBetween, true, false, false)]
    public void Exact_decimal_boundaries_and_optional_absence(Op op, bool below, bool equal, bool above)
    {
        var schema = All(FieldKind.Number);
        var lower = Number.Parse("1.00");
        var upper = new Number(1.0000000000000000000000000001m);
        FieldValue[] values = op switch
        {
            Op.Between or Op.NotBetween => [lower, upper],
            Op.In or Op.NotIn => [new Number(5), lower],
            _ => [lower]
        };
        bool Matches(Number n) => CriteriaLogic.RequireMatchResult(Run(schema, op, n, values));
        Assert.Equal(below, Matches(new Number(0)));
        Assert.Equal(equal, Matches(new Number(1)));
        Assert.Equal(above, Matches(upper));
        Assert.Equal(Truth.Unknown, Run(schema, op, null, values));
    }

    [Theory]
    [InlineData(Op.Between, Truth.True, Truth.False)]
    [InlineData(Op.NotBetween, Truth.False, Truth.True)]
    public void Ranges(Op op, Truth inside, Truth outside)
    {
        var schema = All(FieldKind.Number);
        var one = new Number(1);
        var two = new Number(2);
        Assert.Equal(inside, Run(schema, op, one, one, one));
        Assert.Equal(outside, Run(schema, op, two, one, one));
        Assert.Equal(inside, Run(schema, op, new Number(decimal.MaxValue), one));
        Assert.Equal(outside, Run(schema, op, one, two));
        Assert.Throws<ArgumentException>(() => Run(schema, op, null, two, one));
    }

    [Fact]
    public void Ordinal_strings_and_typed_booleans()
    {
        var strings = All(FieldKind.String);
        Assert.Equal(Truth.True, Run(strings, Op.Gt, new Text("a"), new Text("Z")));
        Assert.Equal(Truth.True, Run(strings, Op.NotIn, new Text("A"), new Text("a")));
        Assert.Equal(Truth.True, Run(strings, Op.Between, new Text("a"), new Text("Z"), new Text("a")));
        var flags = All(FieldKind.Boolean);
        Assert.Equal(Truth.True, Run(flags, Op.Ne, new Flag(true), new Flag(false)));
        Assert.Equal(Truth.False, Run(flags, Op.NotIn, new Flag(true), new Flag(false), new Flag(true)));
        Assert.Throws<ArgumentException>(() => Run(flags, Op.Lt, new Flag(false), new Flag(true)));
        Assert.Throws<ArgumentException>(() => Run(flags, Op.Eq, new Text("True"), new Flag(true)));
    }

    [Theory]
    [InlineData(Op.Eq, Op.Ne)]
    [InlineData(Op.In, Op.NotIn)]
    [InlineData(Op.Between, Op.NotBetween)]
    public void Permissions_are_independent_and_pinned(Op positive, Op negative)
    {
        var source = Source(FieldKind.Number, true, "1.00");
        var permissions = new Dictionary<string, Op[]> { ["x"] = [positive] };
        var first = new CriteriaSchema(source, permissions);
        permissions["x"][0] = negative;
        var second = new CriteriaSchema(source with { Version = 2 }, permissions);
        source.Fields[0].Options[0] = "2";
        var valid = Number.Parse("1.00");
        var invalid = Number.Parse("1");
        Assert.Equal(Truth.True, Run(first, positive, valid, valid));
        Assert.Throws<ArgumentException>(() => Run(first, negative, valid, valid));
        Assert.Equal(Truth.False, Run(second, negative, valid, valid));
        Assert.Throws<ArgumentException>(() => Run(second, positive, valid, valid));
        Assert.Throws<ArgumentException>(() => Run(second, negative, null, valid));
        Assert.Throws<ArgumentException>(() => Run(second, negative, invalid, valid));
        Assert.Throws<ArgumentException>(() => Run(second, negative, valid, invalid));
    }

    [Fact]
    public void Entry_tree_denies_unlisted_fields_even_when_legacy_allows_eq()
    {
        var field = Source(FieldKind.Number).Fields[0];
        var schema = new CriteriaSchema(new("TEST", 1, [field, field with { Key = "y" }]),
            new Dictionary<string, Op[]> { ["x"] = [Op.Eq] });
        var tree = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(
            new CriteriaExpression.And([
                new CriteriaExpression.Comparison("x", Op.Eq, [new Number(1)]),
                new CriteriaExpression.Comparison("y", Op.Eq, [new Number(1)])
            ])));
        var result = CriteriaStructureValidator.ValidateV2(tree, schema, CriteriaUsage.Entry);
        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(CriteriaDiagnosticCode.OperatorNotAllowed, error.Code);
        Assert.Equal("y", error.Field);
    }
}
