using Approval;
using Xunit;
using static Approval.CriteriaExpression;
using static Approval.CriteriaTruth;
using static Approval.CriteriaUsage;
using Number = Approval.FieldValue.Number;
using Op = Approval.BooleanComparisonOperator;
using Text = Approval.FieldValue.Text;

public sealed class CriteriaEvaluatorTests
{
    private static readonly Schema Payment = new("PAYMENT", 3, [
        new("amount", "Amount", FieldKind.Number, [], []),
        new("country", "Country", FieldKind.String, [], ["Belgium", "France"], RequiredInContext: false),
        new("risk", "Risk", FieldKind.String, [], ["Low", "High"], RequiredInContext: false)
    ]);

    private static CriteriaSchema Bind(Schema schema) => new(schema, new Dictionary<string, Op[]>
    {
        ["amount"] = [Op.Gt, Op.NotBetween],
        ["country"] = [Op.Eq, Op.Ne],
        ["risk"] = [Op.Eq]
    });

    private static readonly CriteriaSchema Schema = Bind(Payment);
    private static readonly Comparison Large = new("amount", Op.Gt, [new Number(100_000)]);
    private static readonly Comparison Belgium = new("country", Op.Eq, [new Text("Belgium")]);
    private static readonly CriteriaDefinition Unconditional = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional());

    private static CriteriaDefinition Tree(CriteriaExpression expression) =>
        new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression));

    private static Dictionary<string, FieldValue> Values() => new() { ["amount"] = new Number(150_000) };

    [Theory]
    [InlineData(Entry)]
    [InlineData(InFlow)]
    public void ExplanationsIncludeEveryOccurrenceEvenAfterDominance(CriteriaUsage usage)
    {
        var definition = Tree(new Or([Large, new Not(new And([Belgium, Large])), Belgium]));
        var values = Values();
        var evaluation = CriteriaEvaluator.Evaluate(definition, Schema, usage, values);
        var trace = evaluation.Explanation;
        Assert.True(evaluation.Matched);
        Assert.Equal("PAYMENT", trace.SchemaCode);
        Assert.Equal(3, trace.SchemaVersion);
        Assert.Equal(usage, trace.Usage);
        Assert.Equal([
            "$/expression/children/0",
            "$/expression/children/1/child/children/0",
            "$/expression/children/1/child/children/1",
            "$/expression/children/1/child",
            "$/expression/children/1",
            "$/expression/children/2",
            "$/expression"
        ], trace.Nodes.Select(n => n.Path));
        Assert.Equal([True, Unknown, True, Unknown, Unknown, Unknown, True], trace.Nodes.Select(n => n.Result));
        Assert.Equal(trace.Nodes, CriteriaEvaluator.Evaluate(definition, Schema, usage, values).Explanation.Nodes);
        values.Clear();
        Assert.Same(Large, trace.Nodes[0].Expression);
        Assert.Equal(new Number(150_000), trace.Nodes[0].Actual);
        Assert.Same(Large, trace.Nodes[2].Expression);
        Assert.Null(trace.Nodes[1].Actual);
        Assert.Throws<NotSupportedException>(() => ((IList<CriteriaNodeResult>)trace.Nodes).Clear());
    }

    [Theory]
    [InlineData(Entry)]
    [InlineData(InFlow)]
    public void MissingCountryUnderNotThrowsWithCompleteExplanation(CriteriaUsage usage)
    {
        var error = Assert.Throws<IndeterminateCriteriaException>(() =>
            CriteriaEvaluator.Evaluate(Tree(new Not(Belgium)), Schema, usage, Values()));
        var trace = Assert.IsType<CriteriaExplanation>(error.Explanation);
        Assert.Equal(usage, trace.Usage);
        Assert.Equal(Unknown, trace.Result);
        Assert.Equal(new CriteriaNodeResult("$/expression/child", Unknown, Belgium, null), trace.Nodes[0]);
        Assert.Equal("$/expression", trace.Nodes[1].Path);
        Assert.IsType<Not>(trace.Nodes[1].Expression);
    }

    [Fact]
    public void UnknownInsideNegationCanStillProduceADeterminateFalseRoot()
    {
        var missing = new Comparison("country", Op.Ne, [new Text("France")]);
        var outside = new Comparison("amount", Op.NotBetween, [new Number(100_000), new Number(150_000)]);
        var evaluation = CriteriaEvaluator.Evaluate(Tree(new And([new Not(missing), outside])), Schema, Entry, Values());
        Assert.False(evaluation.Matched);
        Assert.Equal([Unknown, Unknown, False, False], evaluation.Explanation.Nodes.Select(n => n.Result));
    }

    [Theory]
    [InlineData(Entry)]
    [InlineData(InFlow)]
    public void InvalidOptionalValuesAreNeverMaskedByTrueOrFalse(CriteriaUsage usage)
    {
        foreach (FieldValue invalid in new FieldValue[] { new Number(1), new Text("belgium"), new Text(null!), null! })
        {
            var values = Values();
            values["country"] = invalid;
            Assert.Throws<ArgumentException>(() =>
                CriteriaEvaluator.Evaluate(Tree(new Or([Large, Belgium])), Schema, usage, values));
            Assert.Throws<ArgumentException>(() =>
                CriteriaEvaluator.Evaluate(Tree(new And([new Not(Large), Belgium])), Schema, usage, values));
        }
    }

    [Theory]
    [InlineData(Entry)]
    [InlineData(InFlow)]
    public void ValidateRequiredAndUnusedFieldsForBothUsages(CriteriaUsage usage)
    {
        var values = new Dictionary<string, FieldValue> { ["country"] = new Text("Belgium") };
        Assert.Throws<ArgumentException>(() =>
            CriteriaEvaluator.Evaluate(Tree(new Or([Belgium, Large])), Schema, usage, values));
        Assert.Throws<ArgumentException>(() => CriteriaEvaluator.Evaluate(Tree(Belgium), Schema, usage, values));
        values["amount"] = new Number(1);
        values["risk"] = new Text("Medium");
        Assert.Throws<ArgumentException>(() => CriteriaEvaluator.Evaluate(Tree(Belgium), Schema, usage, values));
    }

    [Fact]
    public void UnconditionalRequiresValidEntryContextAndExactFieldNames()
    {
        var evaluation = CriteriaEvaluator.Evaluate(Unconditional, Schema, Entry, Values());
        Assert.True(evaluation.Matched);
        Assert.Equal(new CriteriaNodeResult("$", True, null, null), Assert.Single(evaluation.Explanation.Nodes));
        Assert.Throws<ArgumentException>(() =>
            CriteriaEvaluator.Evaluate(Unconditional, Schema, Entry, new Dictionary<string, FieldValue>()));
        var values = new Dictionary<string, FieldValue>(Values(), StringComparer.OrdinalIgnoreCase)
        {
            ["Country"] = new Text("Belgium")
        };
        Assert.Throws<ArgumentException>(() => CriteriaEvaluator.Evaluate(Unconditional, Schema, Entry, values));
        var error = Assert.Throws<CriteriaValidationException>(() =>
            CriteriaEvaluator.Evaluate(Unconditional, Schema, InFlow, Values()));
        Assert.Equal(CriteriaDiagnosticCode.UnconditionalNotAllowed, Assert.Single(error.Validation.Diagnostics).Code);
    }

    [Fact]
    public void MandatoryEntryCoverageHonorsNegationWithoutRestrictingInFlow()
    {
        var fields = Payment.Fields.ToArray();
        fields[0] = fields[0] with { RequiredInRule = true };
        var mandatory = Bind(Payment with { Fields = fields });
        var definition = Tree(new Not(new And([Large, Belgium])));
        var values = Values();
        values["country"] = new Text("France");
        foreach (var invalid in new[] { definition, Unconditional })
        {
            var error = Assert.Throws<CriteriaValidationException>(() =>
                CriteriaEvaluator.Evaluate(invalid, mandatory, Entry, values));
            Assert.Equal(CriteriaDiagnosticCode.RequiredFieldMissing, Assert.Single(error.Validation.Diagnostics).Code);
        }
        Assert.True(CriteriaEvaluator.Evaluate(definition, mandatory, InFlow, values).Matched);
        Assert.False(CriteriaEvaluator.Evaluate(Tree(new Not(new Or([Large, Belgium]))), mandatory, Entry, values).Matched);
    }

    [Fact]
    public void PreparedContextIsBoundToCodeAndVersionAndRevalidatedAgainstExactDomain()
    {
        var definition = Tree(Large);
        var values = Values();
        var prepared = ContextProcessor.Prepare(Payment, values);
        Assert.True(CriteriaEvaluator.Evaluate(definition, Schema, Entry, prepared).Matched);
        foreach (var other in new[] { Payment with { Code = "payment" }, Payment with { Version = 4 } })
            Assert.Throws<ArgumentException>(() => CriteriaEvaluator.Evaluate(definition, Bind(other), Entry, prepared));

        var fields = Payment.Fields.ToArray();
        fields[0] = fields[0] with { Options = ["100000", "150000.00"] };
        var restricted = Bind(Payment with { Fields = fields });
        Assert.Throws<ArgumentException>(() => CriteriaEvaluator.Evaluate(definition, restricted, Entry, prepared));
        values["amount"] = Number.Parse("150000.00");
        Assert.True(CriteriaEvaluator.Evaluate(definition, restricted, Entry, values).Matched);
    }

    [Theory]
    [InlineData(Entry)]
    [InlineData(InFlow)]
    public void ReferenceResolutionIsMandatoryEvenInDominatedBranch(CriteriaUsage usage)
    {
        var reference = new Reference(Guid.NewGuid(), 1);
        var error = Assert.Throws<CriteriaValidationException>(() =>
            CriteriaEvaluator.Evaluate(Tree(new Or([Large, reference])), Schema, usage, Values()));
        Assert.Equal(CriteriaValidationStatus.RequiresReferenceResolution, error.Validation.Status);
        var diagnostic = Assert.Single(error.Validation.Diagnostics);
        Assert.Equal(CriteriaDiagnosticCode.ReferenceResolutionRequired, diagnostic.Code);
        Assert.Equal("$/expression/children/1", diagnostic.Path);
    }

    [Fact]
    public void CompleteValidationRejectsInvalidSiblingsBeforeAnyContextLookup()
    {
        var forbidden = new Comparison("risk", Op.Ne, [new Text("High")]);
        var error = Assert.Throws<CriteriaValidationException>(() =>
            CriteriaEvaluator.Evaluate(Tree(new Or([Large, forbidden, new And([])])), Schema, Entry,
                new Dictionary<string, FieldValue>()));
        Assert.Equal([CriteriaDiagnosticCode.OperatorNotAllowed, CriteriaDiagnosticCode.EmptyGroup],
            error.Validation.Diagnostics.Select(d => d.Code));
        Assert.Equal(["$/expression/children/1", "$/expression/children/2"],
            error.Validation.Diagnostics.Select(d => d.Path));
    }

    [Fact]
    public void LimitsCountOccurrencesBeforeEvaluatingRepeatedSubtrees()
    {
        var group = new Not(Large);
        var definition = Tree(new Or([group, group]));
        CriteriaEvaluation Run(int depth, int nodes, int operands) =>
            CriteriaEvaluator.Evaluate(definition, Schema, Entry, Values(), new(depth, nodes, operands));
        Assert.Equal(5, Run(3, 5, 2).Explanation.Nodes.Count);
        Assert.Equal(CriteriaDiagnosticCode.DepthLimitExceeded,
            Assert.Single(Assert.Throws<CriteriaValidationException>(() => Run(2, 5, 2)).Validation.Diagnostics).Code);
        Assert.Equal(CriteriaDiagnosticCode.NodeLimitExceeded,
            Assert.Single(Assert.Throws<CriteriaValidationException>(() => Run(3, 4, 2)).Validation.Diagnostics).Code);
        Assert.Equal(CriteriaDiagnosticCode.OperandLimitExceeded,
            Assert.Single(Assert.Throws<CriteriaValidationException>(() => Run(3, 5, 1)).Validation.Diagnostics).Code);
    }

    [Fact]
    public void V2DoesNotInterpretAnEmptyLegacyListAsAnUnconditionalRoot()
    {
        var legacy = new CriteriaDefinition.LegacyFlatCriteria([]);
        var error = Assert.Throws<CriteriaValidationException>(() =>
            CriteriaEvaluator.Evaluate(legacy, Schema, Entry, Values()));
        Assert.Equal(CriteriaDiagnosticCode.UnsupportedSemanticsVersion, Assert.Single(error.Validation.Diagnostics).Code);
    }
}
