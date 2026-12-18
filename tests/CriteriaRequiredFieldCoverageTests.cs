using Approval;
using Xunit;

public sealed class CriteriaRequiredFieldCoverageTests
{
    private static readonly Schema RequiredAmount = new("TEST", 1,
        [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Gt, CriterionOperator.Lte], [], RequiredInRule: true),
         new("country", "Country", FieldKind.String, [CriterionOperator.Eq], ["BE", "FR"]),
         new("risk", "Risk", FieldKind.String, [CriterionOperator.Eq], ["High", "Low"])]);

    private static CriteriaExpression.Comparison HighAmount() =>
        new("amount", BooleanComparisonOperator.Gt, [FieldValue.Number.Parse("100.00")]);
    private static CriteriaExpression.Comparison LowAmount() =>
        new("amount", BooleanComparisonOperator.Lte, [FieldValue.Number.Parse("100.00")]);
    private static CriteriaExpression.Comparison Country() =>
        new("country", BooleanComparisonOperator.Eq, [new FieldValue.Text("BE")]);
    private static CriteriaExpression.Comparison Risk() =>
        new("risk", BooleanComparisonOperator.Eq, [new FieldValue.Text("High")]);
    private static CriteriaExpression.And And(params CriteriaExpression[] children) => new(children);
    private static CriteriaExpression.Or Or(params CriteriaExpression[] children) => new(children);
    private static CriteriaExpression.Not Not(CriteriaExpression child) => new(child);
    private static CriteriaDefinition.BooleanCriteria Tree(CriteriaExpression expression) => new(new CriteriaRoot.Conditional(expression));

    private static CriteriaStructureValidationResult Validate(CriteriaExpression expression,
        Schema? schema = null, CriteriaUsage usage = CriteriaUsage.Entry) =>
        CriteriaStructureValidator.Validate(Tree(expression), schema ?? RequiredAmount, usage);

    [Theory]
    [InlineData(1, true)]  // AND(Amount > 100, Country=BE)
    [InlineData(2, false)] // OR(Amount > 100, Country=BE)
    [InlineData(3, true)]  // OR(AND(Amount>100,Country=BE),AND(Amount<=100,Risk=High))
    [InlineData(4, false)] // NOT(AND(Amount>100,Country=BE))
    [InlineData(5, true)]  // NOT(OR(Amount>100,Country=BE))
    [InlineData(6, true)]  // NOT(NOT(Amount>100))
    [InlineData(7, false)] // OR(AND(Amount>100,Country=BE),Risk=High)
    public void OwnerApprovedRequiredAmountCoverageExamples(int example, bool valid)
    {
        CriteriaExpression tree = example switch
        {
            1 => And(HighAmount(), Country()),
            2 => Or(HighAmount(), Country()),
            3 => Or(And(HighAmount(), Country()), And(LowAmount(), Risk())),
            4 => Not(And(HighAmount(), Country())),
            5 => Not(Or(HighAmount(), Country())),
            6 => Not(Not(HighAmount())),
            7 => Or(And(HighAmount(), Country()), Risk()),
            _ => throw new ArgumentOutOfRangeException(nameof(example))
        };
        var result = Validate(tree);
        if (valid)
        {
            Assert.Equal(CriteriaValidationStatus.Valid, result.Status);
            Assert.Empty(result.Diagnostics);
        }
        else
        {
            Assert.Equal(CriteriaValidationStatus.Invalid, result.Status);
            var missing = Assert.Single(result.Diagnostics);
            Assert.Equal(CriteriaDiagnosticCode.RequiredFieldMissing, missing.Code);
            Assert.Equal("amount", missing.Field);
            Assert.Equal("$/expression", missing.Path);
        }
    }

    [Fact]
    public void MultipleRequiredFieldsCombineByPolarityAndReportInSchemaOrder()
    {
        var multiple = RequiredAmount with { Fields = [RequiredAmount.Fields[0],
            RequiredAmount.Fields[1] with { RequiredInRule = true }, RequiredAmount.Fields[2]] };

        var pass = Or(And(HighAmount(), Country()), Not(Or(LowAmount(), Not(Country()))));
        Assert.Equal(CriteriaValidationStatus.Valid, Validate(pass, multiple).Status);

        // A negative AND behaves structurally as OR, so its alternative
        // containing only Risk cannot establish the mandatory Country field.
        var missingCountry = Not(Or(HighAmount(), And(Country(), Risk())));
        var result = Validate(missingCountry, multiple);
        Assert.Equal(CriteriaValidationStatus.Invalid, result.Status);
        Assert.Equal("country", Assert.Single(result.Diagnostics).Field);

        // Presence anywhere is insufficient: this OR bypasses either required field.
        var missingBoth = Validate(Or(HighAmount(), Country()), multiple);
        Assert.Equal(CriteriaValidationStatus.Invalid, missingBoth.Status);
        Assert.All(missingBoth.Diagnostics, d => Assert.Equal(CriteriaDiagnosticCode.RequiredFieldMissing, d.Code));
        Assert.Equal(new[] { "amount", "country" }, missingBoth.Diagnostics.Select(d => d.Field));
    }

    [Fact]
    public void StructuralCoverageDoesNotClaimSatisfiabilityOrMeaningfulRestriction()
    {
        // Both contradiction and tautology mention Amount in their structural alternatives.
        Assert.Equal(CriteriaValidationStatus.Valid, Validate(And(HighAmount(), LowAmount())).Status);
        Assert.Equal(CriteriaValidationStatus.Valid, Validate(Or(HighAmount(), Not(HighAmount()))).Status);
    }

    [Fact]
    public void UnconditionalIsEntryOnlyAndInvalidForAnyMandatoryField()
    {
        var root = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional());
        var optional = RequiredAmount with { Fields = RequiredAmount.Fields.Select(f => f with { RequiredInRule = false }).ToArray() };
        var allow = CriteriaStructureValidator.Validate(root, optional, CriteriaUsage.Entry);
        Assert.Equal(CriteriaValidationStatus.Valid, allow.Status);
        Assert.Empty(allow.Diagnostics);
        var required = CriteriaStructureValidator.Validate(root, RequiredAmount, CriteriaUsage.Entry);
        Assert.Equal(CriteriaValidationStatus.Invalid, required.Status);
        var missing = Assert.Single(required.Diagnostics);
        Assert.Equal(CriteriaDiagnosticCode.RequiredFieldMissing, missing.Code);
        Assert.Equal("amount", missing.Field);
        Assert.Equal("$", missing.Path);
        foreach (var schema in new[] { optional, RequiredAmount })
        {
            var inFlow = CriteriaStructureValidator.Validate(root, schema, CriteriaUsage.InFlow);
            Assert.Equal(CriteriaValidationStatus.Invalid, inFlow.Status);
            Assert.Equal(CriteriaDiagnosticCode.UnconditionalNotAllowed, Assert.Single(inFlow.Diagnostics).Code);
        }
    }

    [Fact]
    public void InFlowDoesNotReimposeRequiredEntryFieldsButContextAndSchemaStillApply()
    {
        var entry = Validate(Country());
        Assert.Equal(CriteriaValidationStatus.Invalid, entry.Status);
        Assert.Equal("amount", Assert.Single(entry.Diagnostics).Field);
        var inFlow = Validate(Country(), usage: CriteriaUsage.InFlow);
        Assert.Equal(CriteriaValidationStatus.Valid, inFlow.Status);
        Assert.Empty(inFlow.Diagnostics);
        var unknown = Validate(new CriteriaExpression.Comparison("other", BooleanComparisonOperator.Eq,
            [new FieldValue.Text("BE")]), usage: CriteriaUsage.InFlow);
        Assert.Equal(CriteriaValidationStatus.Invalid, unknown.Status);
        Assert.Equal(CriteriaDiagnosticCode.UnknownField, Assert.Single(unknown.Diagnostics).Code);
        // Existing context processor still requires Amount.
        Assert.Throws<ArgumentException>(() => ContextProcessor.Prepare(RequiredAmount,
            new Dictionary<string, FieldValue> { ["country"] = new FieldValue.Text("BE"), ["risk"] = new FieldValue.Text("High") }));
    }

    [Fact]
    public void UnresolvedReferenceNeverCertifiesOrInventsMandatoryCoverage()
    {
        var reference = new CriteriaExpression.Reference(Guid.NewGuid(), 7);
        foreach (var expression in new CriteriaExpression[] { reference, And(HighAmount(), reference),
            Or(HighAmount(), reference), Not(reference) })
        {
            var result = Validate(expression);
            Assert.Equal(CriteriaValidationStatus.RequiresReferenceResolution, result.Status);
            Assert.Equal(CriteriaDiagnosticCode.ReferenceResolutionRequired, Assert.Single(result.Diagnostics).Code);
        }
        var invalid = Validate(And(reference, new CriteriaExpression.Or([])));
        Assert.Equal(CriteriaValidationStatus.Invalid, invalid.Status);
        Assert.Contains(invalid.Diagnostics, d => d.Code == CriteriaDiagnosticCode.ReferenceResolutionRequired);
        Assert.Contains(invalid.Diagnostics, d => d.Code == CriteriaDiagnosticCode.EmptyGroup);
        Assert.DoesNotContain(invalid.Diagnostics, d => d.Code == CriteriaDiagnosticCode.RequiredFieldMissing);
    }

    [Fact]
    public void WideNestedAlternativesDoNotNeedExpansionIntoDisjunctiveNormalForm()
    {
        // 30 independent binary ORs would have over one billion DNF combinations.
        // Each guarantees Amount coverage; the bounded structural traversal visits just 91 nodes.
        var expression = And(Enumerable.Range(0, 30)
            .Select(_ => (CriteriaExpression)Or(HighAmount(), LowAmount())).ToArray());
        var result = Validate(expression);
        Assert.Equal(CriteriaValidationStatus.Valid, result.Status);
        Assert.Empty(result.Diagnostics);
    }
}
