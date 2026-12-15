using Approval;
using Xunit;

public sealed class CriteriaDomainModelTests
{
    private static CriteriaExpression.Comparison Compare(string field, BooleanComparisonOperator op, params FieldValue[] values) =>
        new(field, op, values);

    [Fact]
    public void RecursiveTreeRetainsOrderedGroupsRepeatedFieldsAndPinnedReference()
    {
        var minimum = Compare("amount", BooleanComparisonOperator.Gt, FieldValue.Number.Parse("100000.01"));
        var maximum = Compare("amount", BooleanComparisonOperator.Lte, new FieldValue.Number(250000m));
        var country = Compare("country", BooleanComparisonOperator.Eq, new FieldValue.Text("BE"));
        var definitionId = Guid.NewGuid();
        var reference = new CriteriaExpression.Reference(definitionId, 3);

        var tree = new CriteriaExpression.And([minimum, new CriteriaExpression.Not(
            new CriteriaExpression.Or([country, maximum, reference]))]);
        CriteriaDefinition definition = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(tree));

        Assert.Equal(CriteriaSemanticsVersion.BooleanTreeV2, definition.SemanticsVersion);
        var conditional = Assert.IsType<CriteriaRoot.Conditional>(
            Assert.IsType<CriteriaDefinition.BooleanCriteria>(definition).Root);
        var group = Assert.IsType<CriteriaExpression.And>(conditional.Expression);
        Assert.Same(minimum, group.Children[0]);
        var negation = Assert.IsType<CriteriaExpression.Not>(group.Children[1]);
        var alternatives = Assert.IsType<CriteriaExpression.Or>(negation.Child);
        Assert.Collection(alternatives.Children,
            c => Assert.Same(country, c),
            c => Assert.Same(maximum, c),
            c => Assert.Same(reference, c));
        Assert.Equal(minimum.FieldKey, maximum.FieldKey);
        Assert.Equal(definitionId, reference.DefinitionId);
        Assert.Equal(3, reference.Version);
        Assert.Equal(100000.01m, Assert.IsType<FieldValue.Number>(Assert.Single(minimum.Values)).Value);
    }

    [Fact]
    public void EmptyLegacyAndExplicitUnconditionalAndEmptyTreeAreDistinct()
    {
        CriteriaDefinition legacy = new CriteriaDefinition.LegacyFlatCriteria([]);
        CriteriaDefinition unconditional = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional());
        CriteriaDefinition emptyTree = new CriteriaDefinition.BooleanCriteria(
            new CriteriaRoot.Conditional(new CriteriaExpression.And([])));

        Assert.Equal(CriteriaSemanticsVersion.LegacyFlatV1, legacy.SemanticsVersion);
        Assert.Empty(Assert.IsType<CriteriaDefinition.LegacyFlatCriteria>(legacy).Criteria);
        Assert.Equal(CriteriaSemanticsVersion.BooleanTreeV2, unconditional.SemanticsVersion);
        Assert.IsType<CriteriaRoot.Unconditional>(Assert.IsType<CriteriaDefinition.BooleanCriteria>(unconditional).Root);
        Assert.Equal(CriteriaSemanticsVersion.BooleanTreeV2, emptyTree.SemanticsVersion);
        var expression = Assert.IsType<CriteriaRoot.Conditional>(
            Assert.IsType<CriteriaDefinition.BooleanCriteria>(emptyTree).Root).Expression;
        Assert.Empty(Assert.IsType<CriteriaExpression.And>(expression).Children);
        Assert.False(typeof(CriteriaExpression).IsAssignableFrom(typeof(CriteriaRoot.Unconditional)));
        Assert.False(typeof(Node).IsAssignableFrom(typeof(CriteriaExpression)));
    }

    [Fact]
    public void LegacySnapshotCopiesCriterionAndValueArraysWithoutChangingOrderOrPrecision()
    {
        var typedNumber = FieldValue.Number.Parse("1.00");
        FieldValue[] firstValues = [typedNumber, new FieldValue.Number(2m)];
        Criterion[] source =
        [
            new("amount", CriterionOperator.Between, firstValues),
            new("amount", CriterionOperator.Gt, [FieldValue.Number.Parse("0.01")]),
            new("country", CriterionOperator.Eq, [new FieldValue.Text("BE")])
        ];
        var snapshot = new CriteriaDefinition.LegacyFlatCriteria(source);

        firstValues[0] = new FieldValue.Number(999m);
        source[1] = new Criterion("other", CriterionOperator.Eq, [new FieldValue.Boolean(true)]);

        Assert.Equal(new[] { "amount", "amount", "country" }, snapshot.Criteria.Select(c => c.Key).ToArray());
        Assert.Equal(new[] { CriterionOperator.Between, CriterionOperator.Gt, CriterionOperator.Eq },
            snapshot.Criteria.Select(c => c.Operator).ToArray());
        var values = snapshot.Criteria[0].Values;
        var number = Assert.IsType<FieldValue.Number>(values[0]);
        Assert.Equal(1.00m, number.Value);
        Assert.Equal("1.00", number.SourceText);
        Assert.Equal(2m, Assert.IsType<FieldValue.Number>(values[1]).Value);
        Assert.Equal("0.01", Assert.IsType<FieldValue.Number>(Assert.Single(snapshot.Criteria[1].Values)).SourceText);
        Assert.Throws<NotSupportedException>(() => { ((IList<FieldValue>)values)[0] = new FieldValue.Number(0m); });
        Assert.Throws<NotSupportedException>(() => { ((IList<LegacyCriterionSnapshot>)snapshot.Criteria)[0] = snapshot.Criteria[1]; });
    }

    [Fact]
    public void BooleanGroupsAndComparisonValuesAreDefensiveReadOnlySnapshots()
    {
        var originalNumber = FieldValue.Number.Parse("100.00");
        FieldValue[] values = [originalNumber, new FieldValue.Number(500m)];
        var comparison = Compare("amount", BooleanComparisonOperator.Between, values);
        var flag = Compare("flag", BooleanComparisonOperator.Eq, new FieldValue.Boolean(false));
        CriteriaExpression[] children = [comparison, flag];
        var and = new CriteriaExpression.And(children);
        var or = new CriteriaExpression.Or(children);

        values[0] = new FieldValue.Number(0m);
        children[0] = flag;

        Assert.Same(comparison, and.Children[0]);
        Assert.Same(comparison, or.Children[0]);
        Assert.Same(flag, and.Children[1]);
        Assert.Equal("100.00", Assert.IsType<FieldValue.Number>(comparison.Values[0]).SourceText);
        Assert.False(Assert.IsType<FieldValue.Boolean>(Assert.Single(flag.Values)).Value);
        Assert.Throws<NotSupportedException>(() => { ((IList<CriteriaExpression>)and.Children)[0] = flag; });
        Assert.Throws<NotSupportedException>(() => { ((IList<CriteriaExpression>)or.Children)[0] = flag; });
        Assert.Throws<NotSupportedException>(() => { ((IList<FieldValue>)comparison.Values)[0] = values[0]; });
    }

    [Fact]
    public void AllTenBooleanOperatorsAreRepresentableWithoutChangingLegacyOperatorIdentity()
    {
        Assert.Equal(new[] { "Eq", "Ne", "In", "NotIn", "Gt", "Gte", "Lt", "Lte", "Between", "NotBetween" },
            Enum.GetNames<BooleanComparisonOperator>());
        Assert.Equal(new[] { "Eq", "In", "Gt", "Gte", "Lt", "Lte", "Between" },
            Enum.GetNames<CriterionOperator>());
        Assert.Equal(Enumerable.Range(0, 7).ToArray(), Enum.GetValues<CriterionOperator>().Select(o => (int)o).ToArray());
        Assert.Equal(1, (int)CriteriaSemanticsVersion.LegacyFlatV1);
        Assert.Equal(2, (int)CriteriaSemanticsVersion.BooleanTreeV2);

        foreach (var op in Enum.GetValues<BooleanComparisonOperator>())
            Assert.Equal(op, Compare("amount", op, new FieldValue.Number(1m)).Operator);
    }

    [Fact]
    public void IncompleteButRepresentableStructureNeverBecomesUnconditional()
    {
        var invalid = new CriteriaExpression.Or([]);
        var blankField = Compare("", BooleanComparisonOperator.Eq);
        var tree = new CriteriaDefinition.BooleanCriteria(
            new CriteriaRoot.Conditional(new CriteriaExpression.And([invalid, blankField])));
        var root = Assert.IsType<CriteriaRoot.Conditional>(tree.Root);
        Assert.Empty(invalid.Children);
        Assert.Equal("", blankField.FieldKey);
        Assert.Empty(blankField.Values);
        Assert.IsType<CriteriaExpression.And>(root.Expression);
        // Model-only slice: the structural validator must reject these in M1.04.4.
    }

    [Fact]
    public void ImpossibleShapesAndUnpinnedReferenceCannotBeConstructed()
    {
        Assert.Throws<ArgumentNullException>(() => new CriteriaDefinition.BooleanCriteria(null!));
        Assert.Throws<ArgumentNullException>(() => new CriteriaRoot.Conditional(null!));
        Assert.Throws<ArgumentNullException>(() => new CriteriaExpression.Not(null!));
        Assert.Throws<ArgumentNullException>(() => new CriteriaExpression.And(null!));
        Assert.Throws<ArgumentException>(() => new CriteriaExpression.Or([null!]));
        Assert.Throws<ArgumentException>(() => Compare("amount", BooleanComparisonOperator.Eq, new FieldValue[] { null! }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Compare("amount", (BooleanComparisonOperator)0, new FieldValue.Number(1m)));
        Assert.Throws<ArgumentException>(() => new CriteriaExpression.Reference(Guid.Empty, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaExpression.Reference(Guid.NewGuid(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaExpression.Reference(Guid.NewGuid(), -1));
    }
}
