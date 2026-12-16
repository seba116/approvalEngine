using Approval;
using Approval.Analysis;
using Approval.Analysis.Z3;
using Xunit;
using Number = Approval.FieldValue.Number;
using Op = Approval.BooleanComparisonOperator;
using Text = Approval.FieldValue.Text;
using static Approval.CriteriaTruth;

public sealed class ConstraintDomainTests
{
    private static CriteriaSchema Schema(FieldKind kind, params string[] options) =>
        new(new Schema("EXACT", 1, [new("x", "X", kind, [], options, RequiredInContext: true)]),
            new Dictionary<string, Op[]> { ["x"] = [Op.Eq, Op.Ne, Op.Gt, Op.Lt] });

    private static CriteriaCondition Condition(Op op, FieldValue value, CriteriaTruth expected = True) =>
        new(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(
            new CriteriaExpression.Comparison("x", op, [value]))), CriteriaUsage.Entry, expected);

    private static FieldValue? Check(CriteriaSchema schema, SolverStatus expected, params CriteriaCondition[] conditions)
    {
        var result = new CriteriaAnalysisService(new Z3ConstraintSolver()).Check(schema, conditions);
        Assert.Equal(expected, result.Status);
        Assert.Equal(SolverReason.None, result.Reason);
        if (expected == SolverStatus.Unsatisfiable)
        {
            Assert.Null(result.Witness);
            return null;
        }

        Assert.NotNull(result.Witness);
        foreach (var condition in conditions)
            Assert.True(CriteriaEvaluator.Evaluate(condition.Definition, schema, condition.Usage, result.Witness).Matched);
        return result.Witness["x"];
    }

    // Each triple is consecutive in System.Decimal, including where the coefficient
    // reaches 2^96 - 1 and the next step changes scale.
    [Theory]
    [InlineData("1", "1.0000000000000000000000000001", "1.0000000000000000000000000002")]
    [InlineData("-1.0000000000000000000000000002", "-1.0000000000000000000000000001", "-1")]
    [InlineData("-1e-28", "0", "1e-28")]
    [InlineData("7.9228162514264337593543950334", "7.9228162514264337593543950335", "7.922816251426433759354395034")]
    [InlineData("-7.922816251426433759354395034", "-7.9228162514264337593543950335", "-7.9228162514264337593543950334")]
    [InlineData("7922816251426433759354395033.5", "7922816251426433759354395034", "7922816251426433759354395035")]
    [InlineData("-7922816251426433759354395035", "-7922816251426433759354395034", "-7922816251426433759354395033.5")]
    public void StrictDecimalIntervalsHaveExactlyTheRepresentableInterior(string low, string middle, string high)
    {
        var schema = Schema(FieldKind.Number);
        var a = Number.Parse(low);
        var b = Number.Parse(middle);
        var c = Number.Parse(high);
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Gt, a), Condition(Op.Lt, b));
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Gt, b), Condition(Op.Lt, c));
        var witness = Check(schema, SolverStatus.Satisfiable, Condition(Op.Gt, a), Condition(Op.Lt, c));
        Assert.Equal(b.Value, Assert.IsType<Number>(witness).Value);
    }

    [Fact]
    public void DecimalExtremaAreReachableAndCannotBeExceeded()
    {
        var schema = Schema(FieldKind.Number);
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Gt, new Number(decimal.MaxValue)));
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Lt, new Number(decimal.MinValue)));
        var upper = Check(schema, SolverStatus.Satisfiable, Condition(Op.Gt, new Number(decimal.MaxValue - 1)));
        var lower = Check(schema, SolverStatus.Satisfiable, Condition(Op.Lt, new Number(decimal.MinValue + 1)));
        Assert.Equal(decimal.MaxValue, Assert.IsType<Number>(upper).Value);
        Assert.Equal(decimal.MinValue, Assert.IsType<Number>(lower).Value);
    }

    [Fact]
    public void DecimalEqualityIsIndependentOfScale()
    {
        var schema = Schema(FieldKind.Number);
        var one = Condition(Op.Eq, Number.Parse("1"));
        var scaled = Number.Parse("1.0000000000000000000000000000");
        Check(schema, SolverStatus.Satisfiable, one, Condition(Op.Eq, scaled));
        Check(schema, SolverStatus.Unsatisfiable, one, Condition(Op.Ne, scaled));
    }

    [Fact]
    public void EquivalentNumericOptionsShareOneRankAndRetainAnAllowedSpelling()
    {
        string[] options = ["1.00", "1E+0"];
        var schema = Schema(FieldKind.Number, options);
        var fixedPoint = Condition(Op.Eq, Number.Parse(options[0]));
        var exponent = Number.Parse(options[1]);
        var actual = Check(schema, SolverStatus.Satisfiable, fixedPoint, Condition(Op.Eq, exponent));
        Assert.Contains(Assert.IsType<Number>(actual).OptionText, options);
        Check(schema, SolverStatus.Unsatisfiable, fixedPoint, Condition(Op.Ne, exponent));
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Gt, exponent));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Z")]
    [InlineData("é")]
    public void OrdinalStringsHaveAnImmediateNullCharacterSuccessor(string prefix)
    {
        var schema = Schema(FieldKind.String);
        var above = Condition(Op.Gt, new Text(prefix));
        Check(schema, SolverStatus.Unsatisfiable, above, Condition(Op.Lt, new Text(prefix + "\0")));
        var witness = Check(schema, SolverStatus.Satisfiable, above, Condition(Op.Lt, new Text(prefix + "\0\0")));
        Assert.Equal(new Text(prefix + "\0"), witness);
    }

    [Fact]
    public void OrdinalOrderingPreservesCaseAndTheEmptyStringMinimum()
    {
        var schema = Schema(FieldKind.String);
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Lt, new Text("")));
        var letter = Condition(Op.Eq, new Text("a"));
        Check(schema, SolverStatus.Satisfiable, letter, Condition(Op.Gt, new Text("Z")));
        Check(schema, SolverStatus.Unsatisfiable, letter, Condition(Op.Eq, new Text("A")));
    }

    [Fact]
    public void RequiredValueCannotBeAbsentEvenWhenNegated()
    {
        var schema = Schema(FieldKind.Number);
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Eq, new Number(0), Unknown));
        Check(schema, SolverStatus.Unsatisfiable, Condition(Op.Ne, new Number(0), Unknown));
    }
}
