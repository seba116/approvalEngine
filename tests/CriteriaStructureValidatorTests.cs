using Approval;
using System.Text.Json;
using Xunit;

public sealed class CriteriaStructureValidatorTests
{
    private static readonly Schema Basic = new("TEST", 1,
        [new("amount", "Amount", FieldKind.Number, Enum.GetValues<CriterionOperator>(), []),
         new("country", "Country", FieldKind.String, [CriterionOperator.Eq, CriterionOperator.In, CriterionOperator.Gt], ["BE", "FR"]),
         new("flag", "Flag", FieldKind.Boolean, [CriterionOperator.Eq, CriterionOperator.In], []),
         new("moneyOption", "Money option", FieldKind.Number, [CriterionOperator.Eq], ["1.00"]),
         new("boolOption", "Boolean option", FieldKind.Boolean, [CriterionOperator.In], ["True"])]);

    private static CriteriaDefinition.BooleanCriteria Tree(CriteriaExpression expression) =>
        new(new CriteriaRoot.Conditional(expression));

    private static CriteriaExpression.Comparison Compare(string key, BooleanComparisonOperator op, params FieldValue[] values) =>
        new(key, op, values);

    private static CriteriaExpression.Comparison Amount(BooleanComparisonOperator op = BooleanComparisonOperator.Eq, params FieldValue[] values) =>
        Compare("amount", op, values.Length == 0 ? [new FieldValue.Number(1)] : values);

    private static CriteriaStructureValidationResult Validate(CriteriaExpression expression, Schema? schema = null,
        CriteriaUsage usage = CriteriaUsage.Entry, CriteriaTraversalLimits? limits = null) =>
        CriteriaStructureValidator.Validate(Tree(expression), schema ?? Basic, usage, limits);

    private static void Valid(CriteriaStructureValidationResult result)
    {
        Assert.Equal(CriteriaValidationStatus.Valid, result.Status);
        Assert.Empty(result.Diagnostics);
    }

    private static CriteriaDiagnostic Invalid(CriteriaStructureValidationResult result, CriteriaDiagnosticCode code)
    {
        Assert.Equal(CriteriaValidationStatus.Invalid, result.Status);
        return Assert.Single(result.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void MixedNestedGroupsRepeatedKeysUnaryGroupsAndNotAreValidWithoutRewriting()
    {
        var repeated = Amount(BooleanComparisonOperator.Gt, FieldValue.Number.Parse("100.01"));
        var second = Amount(BooleanComparisonOperator.Lte, FieldValue.Number.Parse("200.00"));
        var country = Compare("country", BooleanComparisonOperator.Eq, new FieldValue.Text("BE"));
        var flag = Compare("flag", BooleanComparisonOperator.In, new FieldValue.Boolean(true), new FieldValue.Boolean(false));
        var root = new CriteriaExpression.And([repeated, new CriteriaExpression.Or([second, new CriteriaExpression.Not(country)]),
            new CriteriaExpression.Not(new CriteriaExpression.Not(flag)), new CriteriaExpression.And([repeated])]);
        var document = Tree(root);
        var before = CriteriaDefinitionJson.Serialize(document);
        Valid(CriteriaStructureValidator.Validate(document, Basic, CriteriaUsage.Entry));
        Assert.Equal(before, CriteriaDefinitionJson.Serialize(document));
        Assert.Same(repeated, root.Children[0]);
        Assert.Same(repeated, Assert.IsType<CriteriaExpression.And>(root.Children[3]).Children[0]);
    }

    [Fact]
    public void RepresentableEmptyGroupsFailAndNeverMeanUnconditional()
    {
        foreach (var group in new CriteriaExpression[] { new CriteriaExpression.And([]), new CriteriaExpression.Or([]) })
        {
            var decoded = CriteriaDefinitionJson.Deserialize(CriteriaDefinitionJson.Serialize(Tree(group)));
            var result = CriteriaStructureValidator.Validate(decoded, Basic, CriteriaUsage.Entry);
            Assert.Equal("$/expression", Invalid(result, CriteriaDiagnosticCode.EmptyGroup).Path);
        }
    }

    [Theory]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"not"}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"not","child":null}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"not","children":[]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"and","children":[null]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"and","children":[{"kind":"unconditional"}]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"unknown"}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"reference","definitionId":"00000000-0000-0000-0000-000000000000","version":1}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"reference","definitionId":"bcc9be09-2d46-46e7-9e15-d1c99ed7ec60","version":0}}""")]
    public void ImpossibleShapesFailBeforeReachingStructuralValidation(string json) =>
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Deserialize(json));

    [Fact]
    public void LegacyAndUnknownUsageCannotBeCertifiedAsV2()
    {
        Invalid(CriteriaStructureValidator.Validate(LegacyCriteriaAdapter.FromLegacy([]), Basic, CriteriaUsage.Entry),
            CriteriaDiagnosticCode.UnsupportedSemanticsVersion);
        Invalid(Validate(Amount(), usage: (CriteriaUsage)0), CriteriaDiagnosticCode.InvalidUsage);
    }

    [Fact]
    public void FieldAndOperatorMustBeAllowedByExactSchemaVersionAndCase()
    {
        Assert.Equal("", Invalid(Validate(Compare("", BooleanComparisonOperator.Eq, new FieldValue.Number(1))),
            CriteriaDiagnosticCode.MissingFieldKey).Field);
        Assert.Equal("Amount", Invalid(Validate(Compare("Amount", BooleanComparisonOperator.Eq, new FieldValue.Number(1))),
            CriteriaDiagnosticCode.UnknownField).Field);
        var narrowed = Basic with { Version = 2, Fields = [Basic.Fields[0] with { Operators = [CriterionOperator.Eq] }] };
        var comparison = Amount(BooleanComparisonOperator.Gt);
        Valid(Validate(comparison, Basic));
        Invalid(Validate(comparison, narrowed), CriteriaDiagnosticCode.OperatorNotAllowed);
        Invalid(Validate(Compare("country", BooleanComparisonOperator.Lt, new FieldValue.Text("BE"))), CriteriaDiagnosticCode.OperatorNotAllowed);
    }

    [Fact]
    public void AllCurrentlyAllowedPositiveOperatorsAndTypedMembershipAreAccepted()
    {
        foreach (var op in new[] { BooleanComparisonOperator.Eq, BooleanComparisonOperator.Gt, BooleanComparisonOperator.Gte,
            BooleanComparisonOperator.Lt, BooleanComparisonOperator.Lte })
            Valid(Validate(Amount(op)));
        Valid(Validate(Amount(BooleanComparisonOperator.In, new FieldValue.Number(1), new FieldValue.Number(2))));
        Valid(Validate(Amount(BooleanComparisonOperator.Between, FieldValue.Number.Parse("100.00"))));
        Valid(Validate(Amount(BooleanComparisonOperator.Between, FieldValue.Number.Parse("100.01"), FieldValue.Number.Parse("100.01"))));
        Valid(Validate(Compare("country", BooleanComparisonOperator.Gt, new FieldValue.Text("FR"))));
        Valid(Validate(Compare("country", BooleanComparisonOperator.In, new FieldValue.Text("FR"), new FieldValue.Text("BE"))));
        Valid(Validate(Compare("flag", BooleanComparisonOperator.Eq, new FieldValue.Boolean(false))));
        Valid(Validate(Compare("flag", BooleanComparisonOperator.In, new FieldValue.Boolean(true), new FieldValue.Boolean(false))));
    }

    [Theory]
    [InlineData(BooleanComparisonOperator.Ne, 1)]
    [InlineData(BooleanComparisonOperator.NotIn, 2)]
    [InlineData(BooleanComparisonOperator.NotBetween, 2)]
    public void NegativeLeafOperatorsAreRepresentableButNeverImplicitlyEnabled(BooleanComparisonOperator op, int count)
    {
        var operands = Enumerable.Repeat<FieldValue>(new FieldValue.Number(1), count).ToArray();
        var result = Validate(Compare("amount", op, operands));
        Assert.Equal(CriteriaDiagnosticCode.OperatorNotEnabled, Assert.Single(result.Diagnostics).Code);
        Assert.Equal(CriteriaValidationStatus.Invalid, result.Status);
        // Operand shape remains checked even when an operator is not enabled.
        var malformed = Validate(Compare("amount", op));
        Invalid(malformed, CriteriaDiagnosticCode.OperatorNotEnabled);
        Invalid(malformed, CriteriaDiagnosticCode.InvalidOperandCount);
    }

    [Theory]
    [InlineData(BooleanComparisonOperator.Eq, 0)]
    [InlineData(BooleanComparisonOperator.Eq, 2)]
    [InlineData(BooleanComparisonOperator.Gt, 0)]
    [InlineData(BooleanComparisonOperator.Gte, 2)]
    [InlineData(BooleanComparisonOperator.Lt, 2)]
    [InlineData(BooleanComparisonOperator.Lte, 0)]
    [InlineData(BooleanComparisonOperator.In, 0)]
    [InlineData(BooleanComparisonOperator.Between, 0)]
    [InlineData(BooleanComparisonOperator.Between, 3)]
    public void OperandCardinalityIsValidated(BooleanComparisonOperator op, int count)
    {
        var operands = Enumerable.Repeat<FieldValue>(new FieldValue.Number(1), count).ToArray();
        var result = Validate(Compare("amount", op, operands));
        Assert.Equal("amount", Invalid(result, CriteriaDiagnosticCode.InvalidOperandCount).Field);
    }

    [Fact]
    public void ExactTypesAndOrdinalOptionsAreCheckedWithoutCoercion()
    {
        Invalid(Validate(Compare("amount", BooleanComparisonOperator.Eq, new FieldValue.Text("1"))),
            CriteriaDiagnosticCode.InvalidOperandType);
        Invalid(Validate(Compare("country", BooleanComparisonOperator.In, new FieldValue.Text("BE"), new FieldValue.Boolean(true))),
            CriteriaDiagnosticCode.InvalidOperandType);
        Invalid(Validate(Compare("flag", BooleanComparisonOperator.Eq, new FieldValue.Text("true"))),
            CriteriaDiagnosticCode.InvalidOperandType);
        Invalid(Validate(Compare("country", BooleanComparisonOperator.Eq, new FieldValue.Text(null!))),
            CriteriaDiagnosticCode.InvalidOperandType);
        Invalid(Validate(Compare("country", BooleanComparisonOperator.Eq, new FieldValue.Text("be"))),
            CriteriaDiagnosticCode.UnknownOption);
        Valid(Validate(Compare("moneyOption", BooleanComparisonOperator.Eq, FieldValue.Number.Parse("1.00"))));
        Invalid(Validate(Compare("moneyOption", BooleanComparisonOperator.Eq, FieldValue.Number.Parse("1"))),
            CriteriaDiagnosticCode.UnknownOption);
        Valid(Validate(Compare("boolOption", BooleanComparisonOperator.In, new FieldValue.Boolean(true))));
        Invalid(Validate(Compare("boolOption", BooleanComparisonOperator.In, new FieldValue.Boolean(false))),
            CriteriaDiagnosticCode.UnknownOption);
    }

    [Fact]
    public void OrderedComparisonAndRangeRulesRespectHistoricalStringCompatibility()
    {
        var reversed = Amount(BooleanComparisonOperator.Between, FieldValue.Number.Parse("100000.02"), FieldValue.Number.Parse("100000.01"));
        Invalid(Validate(reversed), CriteriaDiagnosticCode.InvalidRange);
        var historical = new Schema("TEST", 3, [new("band", "Band", FieldKind.String, [CriterionOperator.Between], [])]);
        var bounded = Compare("band", BooleanComparisonOperator.Between, new FieldValue.Text("A"), new FieldValue.Text("C"));
        Valid(Validate(bounded, historical));
        Invalid(Validate(Compare("band", BooleanComparisonOperator.Between, new FieldValue.Text("C"), new FieldValue.Text("A")), historical),
            CriteriaDiagnosticCode.InvalidRange);
        Invalid(Validate(Compare("band", BooleanComparisonOperator.Between, new FieldValue.Text("A")), historical),
            CriteriaDiagnosticCode.InvalidOperandCount);
        // New registration remains closed to string BETWEEN.
        Assert.Throws<ArgumentException>(() => SchemaValidator.Validate(historical));
        var badBoolAllowlist = new Schema("TEST", 4, [new("flag", "Flag", FieldKind.Boolean, [CriterionOperator.Gt, CriterionOperator.Between], [])]);
        Invalid(Validate(Compare("flag", BooleanComparisonOperator.Gt, new FieldValue.Boolean(true)), badBoolAllowlist),
            CriteriaDiagnosticCode.IncompatibleOperator);
        Invalid(Validate(Compare("flag", BooleanComparisonOperator.Between, new FieldValue.Boolean(false), new FieldValue.Boolean(true)), badBoolAllowlist),
            CriteriaDiagnosticCode.IncompatibleOperator);
    }

    [Fact]
    public void ReferenceResolutionIsPendingAndOtherErrorsDominate()
    {
        var reference = new CriteriaExpression.Reference(Guid.NewGuid(), 2);
        var entry = Validate(new CriteriaExpression.Not(reference));
        Assert.Equal(CriteriaValidationStatus.RequiresReferenceResolution, entry.Status);
        Assert.Equal("$/expression/child", Assert.Single(entry.Diagnostics).Path);
        Assert.Equal(CriteriaDiagnosticCode.ReferenceResolutionRequired, Assert.Single(entry.Diagnostics).Code);
        Assert.Equal(CriteriaValidationStatus.RequiresReferenceResolution, Validate(reference, usage: CriteriaUsage.InFlow).Status);
        var invalid = Validate(new CriteriaExpression.And([reference, new CriteriaExpression.Or([])]));
        Invalid(invalid, CriteriaDiagnosticCode.EmptyGroup);
        Invalid(invalid, CriteriaDiagnosticCode.ReferenceResolutionRequired);
    }

    [Fact]
    public void DiagnosticsHaveStableTraversalPathsAndAreImmutable()
    {
        var expression = new CriteriaExpression.And([new CriteriaExpression.Or([]),
            new CriteriaExpression.Not(Compare("missing", BooleanComparisonOperator.Eq, new FieldValue.Text("yes"))),
            Compare("country", BooleanComparisonOperator.Eq, new FieldValue.Text("XX"))]);
        var result = Validate(expression);
        Assert.Equal(CriteriaValidationStatus.Invalid, result.Status);
        Assert.Collection(result.Diagnostics,
            first => { Assert.Equal(CriteriaDiagnosticCode.EmptyGroup, first.Code); Assert.Equal("$/expression/children/0", first.Path); },
            second => { Assert.Equal(CriteriaDiagnosticCode.UnknownField, second.Code); Assert.Equal("$/expression/children/1/child", second.Path); Assert.Equal("missing", second.Field); },
            third => { Assert.Equal(CriteriaDiagnosticCode.UnknownOption, third.Code); Assert.Equal("$/expression/children/2", third.Path); Assert.Equal("country", third.Field); });
        Assert.Equal(result.Diagnostics.ToArray(), Validate(expression).Diagnostics.ToArray());
        Assert.Throws<NotSupportedException>(() => { ((IList<CriteriaDiagnostic>)result.Diagnostics)[0] = result.Diagnostics[1]; });
    }

    [Fact]
    public void ExactDefaultTraversalLimitsAndOneBeyondAreEnforced()
    {
        var leaf = Amount();
        CriteriaExpression chain = leaf;
        for (int i = 1; i < CriteriaTraversalLimits.DefaultDepth; i++)
            chain = new CriteriaExpression.Not(chain);
        Valid(Validate(chain));
        Invalid(Validate(new CriteriaExpression.Not(chain)), CriteriaDiagnosticCode.DepthLimitExceeded);
        Valid(Validate(new CriteriaExpression.Or(Enumerable.Repeat<CriteriaExpression>(leaf, CriteriaTraversalLimits.DefaultNodes - 1))));
        Invalid(Validate(new CriteriaExpression.Or(Enumerable.Repeat<CriteriaExpression>(leaf, CriteriaTraversalLimits.DefaultNodes))),
            CriteriaDiagnosticCode.NodeLimitExceeded);

        var values = Enumerable.Repeat<FieldValue>(new FieldValue.Number(1), CriteriaTraversalLimits.DefaultValues + 1).ToArray();
        Valid(Validate(Amount(BooleanComparisonOperator.In, values[..^1])));
        Invalid(Validate(Amount(BooleanComparisonOperator.In, values)), CriteriaDiagnosticCode.OperandLimitExceeded);
    }

    [Fact]
    public void SmallerLimitsAreCumulativeAcrossRepeatedOccurrencesAndStopTraversal()
    {
        var leaf = Amount();
        var limits = new CriteriaTraversalLimits(maxDepth: 2, maxNodes: 3, maxValues: 2);
        Valid(Validate(new CriteriaExpression.And([leaf, leaf]), limits: limits));
        var depth = Invalid(Validate(new CriteriaExpression.Not(new CriteriaExpression.Not(leaf)), limits: limits),
            CriteriaDiagnosticCode.DepthLimitExceeded);
        Assert.Equal("$/expression/child/child", depth.Path);
        // Third occurrence exceeds the node budget; later invalid nodes must not be inspected.
        var exhausted = Validate(new CriteriaExpression.And([leaf, leaf, leaf, new CriteriaExpression.Or([])]), limits: limits);
        Assert.Equal("$/expression/children/2", Assert.Single(exhausted.Diagnostics).Path);
        Invalid(exhausted, CriteriaDiagnosticCode.NodeLimitExceeded);
        var budget = new CriteriaTraversalLimits(maxDepth: 2, maxNodes: 4, maxValues: 2);
        var operands = Validate(new CriteriaExpression.And([leaf, Amount(BooleanComparisonOperator.In, new FieldValue.Number(1), new FieldValue.Number(2)),
            new CriteriaExpression.Or([])]), limits: budget);
        Assert.Equal("$/expression/children/1", Assert.Single(operands.Diagnostics).Path);
        Invalid(operands, CriteriaDiagnosticCode.OperandLimitExceeded);
    }

    [Fact]
    public void InvalidConsumingSchemaCannotProduceAValidResult()
    {
        Invalid(Validate(Amount(), Basic with { Version = 0 }), CriteriaDiagnosticCode.InvalidSchema);
        Invalid(Validate(Amount(), Basic with { Fields = [Basic.Fields[0], Basic.Fields[0]] }), CriteriaDiagnosticCode.InvalidSchema);
    }
}
