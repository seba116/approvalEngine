using Approval;
using Approval.Analysis;
using Approval.Analysis.Z3;
using System.Diagnostics;
using Xunit;
using static Approval.CriteriaExpression;
using static Approval.CriteriaTruth;
using Number = Approval.FieldValue.Number;
using Op = Approval.BooleanComparisonOperator;
using Text = Approval.FieldValue.Text;

public sealed class Z3ConformanceTests : ConstraintConformanceTests
{
    protected override IConstraintSolver Solver { get; } = new Z3ConstraintSolver();
}

public sealed class ExhaustiveConformanceTests : ConstraintConformanceTests
{
    protected override IConstraintSolver Solver { get; } = new ExhaustiveSolver();

    // Test adapter for tiny domains. Enumerate missing as a separate choice, then replay
    // complete contexts through the production evaluator without translating any operators.
    private sealed class ExhaustiveSolver : IConstraintSolver
    {
        public SolverResult Solve(ConstraintProblem problem, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            var clock = Stopwatch.StartNew();
            var values = new Dictionary<string, FieldValue>(StringComparer.Ordinal);
            int remaining = 512;
            return Search(0) ?? SolverResult.Unsatisfiable();

            SolverResult? Search(int index)
            {
                if (cancellationToken.IsCancellationRequested) return SolverResult.Inconclusive(SolverReason.Cancelled);
                if (clock.Elapsed >= timeout) return SolverResult.Inconclusive(SolverReason.Timeout);
                if (--remaining < 0) return SolverResult.Inconclusive(SolverReason.ResourceLimit);
                if (index == problem.Fields.Count)
                    return problem.Conditions.All(c => c.Accepts(Replay(problem.Schema, c, values)))
                        ? SolverResult.Satisfiable(values) : null;

                var field = problem.Fields[index];
                foreach (var value in field.Values)
                {
                    values[field.Key] = value;
                    if (Search(index + 1) is { } result) return result;
                }
                values.Remove(field.Key);
                return field.Required ? null : Search(index + 1);
            }
        }
    }
}

/// <summary>Every adapter must satisfy the same truth, domain and witness contract.</summary>
public abstract class ConstraintConformanceTests
{
    protected abstract IConstraintSolver Solver { get; }

    private static CriteriaCondition Condition(CriteriaExpression expression, CriteriaTruth expected = True,
        CriteriaUsage usage = CriteriaUsage.InFlow) =>
        new(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression)), usage, expected);

    protected static CriteriaTruth Replay(CriteriaSchema schema, CriteriaCondition condition,
        IReadOnlyDictionary<string, FieldValue> witness)
    {
        try
        {
            return CriteriaEvaluator.Evaluate(condition.Definition, schema, condition.Usage, witness).Explanation.Result;
        }
        catch (IndeterminateCriteriaException error) when (error.Explanation?.Result == Unknown)
        {
            return Unknown;
        }
    }

    private SolverResult Check(CriteriaSchema schema, bool satisfiable, params CriteriaCondition[] conditions)
    {
        var result = new CriteriaAnalysisService(Solver).Check(schema, conditions);
        Assert.Equal(satisfiable ? SolverStatus.Satisfiable : SolverStatus.Unsatisfiable, result.Status);
        Assert.Equal(SolverReason.None, result.Reason);
        if (satisfiable)
        {
            Assert.NotNull(result.Witness);
            foreach (var condition in conditions)
                Assert.True(condition.Accepts(Replay(schema, condition, result.Witness)));
        }
        else Assert.Null(result.Witness);
        return result;
    }

    private static readonly CriteriaSchema Flags = new(new Schema("FLAGS", 1, [
        new("x", "X", FieldKind.Boolean, [], [], RequiredInContext: false),
        new("y", "Y", FieldKind.Boolean, [], [], RequiredInContext: false)
    ]), new Dictionary<string, Op[]> { ["x"] = [Op.Eq], ["y"] = [Op.Eq] });

    private static readonly Comparison X = new("x", Op.Eq, [new FieldValue.Boolean(true)]);
    private static readonly Comparison Y = new("y", Op.Eq, [new FieldValue.Boolean(true)]);

    [Theory]
    [InlineData(False, False, False, False)]
    [InlineData(False, Unknown, False, Unknown)]
    [InlineData(False, True, False, True)]
    [InlineData(Unknown, False, False, Unknown)]
    [InlineData(Unknown, Unknown, Unknown, Unknown)]
    [InlineData(Unknown, True, Unknown, True)]
    [InlineData(True, False, False, True)]
    [InlineData(True, Unknown, Unknown, True)]
    [InlineData(True, True, True, True)]
    public void BinaryTruthTables(CriteriaTruth x, CriteriaTruth y, CriteriaTruth expectedAnd, CriteriaTruth expectedOr)
    {
        foreach (var target in Enum.GetValues<CriteriaTruth>())
        {
            Check(Flags, target == expectedAnd, Condition(X, x), Condition(Y, y), Condition(new And([X, Y]), target));
            Check(Flags, target == expectedOr, Condition(X, x), Condition(Y, y), Condition(new Or([X, Y]), target));
        }
    }

    [Theory]
    [InlineData(True, False)]
    [InlineData(False, True)]
    [InlineData(Unknown, Unknown)]
    public void NotTruthTable(CriteriaTruth x, CriteriaTruth expected)
    {
        foreach (var target in Enum.GetValues<CriteriaTruth>())
            Check(Flags, target == expected, Condition(X, x), Condition(new Not(X), target));
    }

    [Theory]
    [InlineData(True)]
    [InlineData(False)]
    [InlineData(Unknown)]
    public void ExcludingAnOutcomeKeepsTheOtherTwo(CriteriaTruth excluded)
    {
        foreach (var target in Enum.GetValues<CriteriaTruth>())
            Check(Flags, target != excluded, Condition(X, target), Condition(X, excluded) with { ExcludeExpected = true });
    }

    [Fact]
    public void UnresolvedCoverageIsDistinctFromAnAllFalseGap()
    {
        Check(Flags, false, Condition(X, False), Condition(new Not(X), False));
        var unresolved = Check(Flags, true, Condition(X, Unknown), Condition(new Not(X), Unknown));
        Assert.DoesNotContain("x", unresolved.Witness!.Keys);
        Check(Flags, true, Condition(X, False), Condition(Y, False));
    }

    [Theory]
    [InlineData(Op.Eq, false, true, false, false)]
    [InlineData(Op.Ne, true, false, true, true)]
    [InlineData(Op.In, false, true, true, false)]
    [InlineData(Op.NotIn, true, false, false, true)]
    [InlineData(Op.Gt, false, false, true, true)]
    [InlineData(Op.Gte, false, true, true, true)]
    [InlineData(Op.Lt, true, false, false, false)]
    [InlineData(Op.Lte, true, true, false, false)]
    [InlineData(Op.Between, false, true, true, false)]
    [InlineData(Op.NotBetween, true, false, false, true)]
    public void TypedComparisonsIncludeBothBoundariesAndPreserveAbsence(Op op, bool below, bool lower, bool upper, bool above)
    {
        var schema = new CriteriaSchema(new("TEST", 1, [new("n", "N", FieldKind.Number, [], [], false)]),
            new Dictionary<string, Op[]> { ["n"] = Enum.GetValues<Op>() });
        var test = new Comparison("n", op, op is Op.In or Op.NotIn or Op.Between or Op.NotBetween
            ? [new Number(1), new Number(2)] : [new Number(1)]);
        foreach (var (amount, expected) in new[] { (0, below), (1, lower), (2, upper), (3, above) })
        {
            var exact = new Comparison("n", Op.Eq, [new Number(amount)]);
            Check(schema, true, Condition(exact), Condition(test, expected ? True : False));
        }
        Check(schema, true, Condition(new Comparison("n", Op.Eq, [new Number(1)]), Unknown), Condition(test, Unknown));
        if (op is Op.Between or Op.NotBetween)
        {
            var openEnded = new Comparison("n", op, [new Number(1)]);
            var beyond = new Comparison("n", Op.Gt, [new Number(2)]);
            Check(schema, true, Condition(beyond), Condition(openEnded, op == Op.Between ? True : False));
        }
    }

    [Fact]
    public void OverlapWitnessSatisfiesBothPaymentConditions()
    {
        var schema = new CriteriaSchema(new("PAYMENT", 1, [
            new("amount", "Amount", FieldKind.Number, [], []),
            new("country", "Country", FieldKind.String, [], ["Belgium", "France"], false),
            new("risk", "Risk", FieldKind.String, [], ["Low", "High"], false)
        ]), new Dictionary<string, Op[]> { ["amount"] = [Op.Gt, Op.Lt], ["country"] = [Op.Eq], ["risk"] = [Op.Eq] });
        var france = new Comparison("country", Op.Eq, [new Text("France")]);
        var belgium = new Comparison("country", Op.Eq, [new Text("Belgium")]);
        var highRisk = new Comparison("risk", Op.Eq, [new Text("High")]);
        var a = new And([new Comparison("amount", Op.Gt, [new Number(100_000)]), new Or([france, highRisk])]);
        var b = new And([new Comparison("amount", Op.Lt, [new Number(200_000)]), new Not(belgium), highRisk]);
        var witness = Check(schema, true, Condition(a, True, CriteriaUsage.Entry), Condition(b)).Witness!;
        var amount = Assert.IsType<Number>(witness["amount"]).Value;
        Assert.True(amount is > 100_000m and < 200_000m);
        Assert.Equal(new Text("France"), witness["country"]);
        Assert.Equal(new Text("High"), witness["risk"]);
    }

    [Fact]
    public void OptionsRestrictWitnessesAndUnusedRequiredValuesKeepTheirSpelling()
    {
        var schema = new CriteriaSchema(new("OPTIONS", 1, [
            new("code", "Code", FieldKind.String, [], ["Z", "a"]),
            new("rate", "Rate", FieldKind.Number, [], ["1.00"]),
            new("active", "Active", FieldKind.Boolean, [], ["False"])
        ]), new Dictionary<string, Op[]> { ["code"] = [Op.Ne, Op.Gt] });
        var other = new Comparison("code", Op.Ne, [new Text("Z")]);
        var witness = Check(schema, true, Condition(other)).Witness!;
        Assert.Equal(new Text("a"), witness["code"]);
        Assert.Equal("1.00", witness["rate"].OptionText);
        Assert.Equal(new FieldValue.Boolean(false), witness["active"]);
        Check(schema, false, Condition(other), Condition(new Comparison("code", Op.Ne, [new Text("a")])));
        Check(schema, false, Condition(new Comparison("code", Op.Gt, [new Text("a")])));
    }
}
