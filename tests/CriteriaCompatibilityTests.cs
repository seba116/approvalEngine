using Approval;
using Approval.Application;
using System.Text.Json;
using Xunit;

public sealed class CriteriaCompatibilityTests
{
    private static readonly JsonSerializerOptions Json = ApprovalJson.CreateOptions();

    private static Policy Round(Policy policy) => policy with
    {
        Criteria = LegacyCriteriaAdapter.ToLegacy(LegacyCriteriaAdapter.FromLegacy(policy.Criteria))
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoredPolicyRoundTripRetainsLegacyOrderTypesAndMode(bool withSignature)
    {
        var policy = new Policy("Review", 12,
            [new("amount", CriterionOperator.Between, [FieldValue.Number.Parse("100.00"), FieldValue.Number.Parse("200.00")]),
             new("amount", CriterionOperator.Gt, [FieldValue.Number.Parse("100.01")]),
             new("band", CriterionOperator.In, [new FieldValue.Text("B"), new FieldValue.Text("A")]),
             new("enabled", CriterionOperator.Eq, [new FieldValue.Boolean(true)])],
            withSignature ? new Node(SignatureNodeType.User, "Alice") : null);
        var row = new RuleRow { Id = Guid.NewGuid(), Version = 3, Status = "Published" };
        row.SetPolicy(policy);
        row.Criteria.Reverse();
        foreach (var criterion in row.Criteria)
            criterion.Values.Reverse();
        var restored = row.ToPolicy();
        var round = Round(restored);
        Assert.Equal(JsonSerializer.Serialize(policy, Json), JsonSerializer.Serialize(round, Json));
        Assert.Equal("100.00", Assert.IsType<FieldValue.Number>(round.Criteria[0].Values[0]).SourceText);
        Assert.Equal("200.00", Assert.IsType<FieldValue.Number>(round.Criteria[0].Values[1]).SourceText);
        Assert.Equal(new[] { "amount", "amount", "band", "enabled" }, round.Criteria.Select(c => c.Key));
        var back = new RuleRow { Id = row.Id, Version = row.Version, Status = row.Status };
        back.SetPolicy(round);
        Assert.Equal(JsonSerializer.Serialize(restored, Json), JsonSerializer.Serialize(back.ToPolicy(), Json));
        Assert.Equal(row.Id, back.Id);
        Assert.Equal(3, back.Version);
        Assert.Equal("Published", back.Status);
    }

    [Fact]
    public void AdapterIsDefensiveAndEmptyStaysLegacy()
    {
        var original = new Criterion("amount", CriterionOperator.Eq, [FieldValue.Number.Parse("1.00")]);
        Criterion[] source = [original];
        var snapshot = LegacyCriteriaAdapter.FromLegacy(source);
        original.Values[0] = new FieldValue.Number(3);
        source[0] = new Criterion("other", CriterionOperator.Eq, [new FieldValue.Number(4)]);
        var copy = LegacyCriteriaAdapter.ToLegacy(snapshot);
        copy[0].Values[0] = new FieldValue.Number(5);
        copy[0] = source[0];
        var fresh = Assert.Single(LegacyCriteriaAdapter.ToLegacy(snapshot));
        Assert.Equal("amount", fresh.Key);
        Assert.Equal("1.00", Assert.IsType<FieldValue.Number>(Assert.Single(fresh.Values)).SourceText);

        var policy = new Policy("Empty", 0, [], null);
        var row = new RuleRow();
        row.SetPolicy(policy);
        var empty = LegacyCriteriaAdapter.FromLegacy(row.ToPolicy().Criteria);
        Assert.Equal(CriteriaSemanticsVersion.LegacyFlatV1, empty.SemanticsVersion);
        Assert.Empty(LegacyCriteriaAdapter.ToLegacy(empty));
        Assert.True(Engine.Match(Round(row.ToPolicy()), new Dictionary<string, FieldValue>()));
    }

    [Fact]
    public void V2CannotBeDowngradedEvenWhenItLooksFlat()
    {
        Assert.Throws<NotSupportedException>(() => LegacyCriteriaAdapter.ToLegacy(
            new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(
                new CriteriaExpression.Comparison("amount", BooleanComparisonOperator.Eq, [new FieldValue.Number(1)])))));
        Assert.Throws<NotSupportedException>(() => LegacyCriteriaAdapter.ToLegacy(
            new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional())));
    }

    [Fact]
    public void MatchRetainsShortCircuitMissingFieldsAndExactDecimalBoundaries()
    {
        Policy Policy(params Criterion[] criteria) => new("Legacy", 0, criteria, null);
        var falseCriterion = new Criterion("amount", CriterionOperator.Gt, [FieldValue.Number.Parse("100000.01")]);
        var missing = new Criterion("optional", CriterionOperator.Eq, [new FieldValue.Text("yes")]);
        var context = new Dictionary<string, FieldValue> { ["amount"] = FieldValue.Number.Parse("100000.01") };
        var firstFalse = Policy(falseCriterion, missing);
        Assert.False(Engine.Match(firstFalse, context));
        Assert.Equal(Engine.Match(firstFalse, context), Engine.Match(Round(firstFalse), context));
        var firstMissing = Policy(missing, falseCriterion);
        Assert.Equal(Assert.Throws<ArgumentException>(() => Engine.Match(firstMissing, context)).Message,
            Assert.Throws<ArgumentException>(() => Engine.Match(Round(firstMissing), context)).Message);
        var decimalPolicy = Policy(falseCriterion);
        Assert.False(Engine.Match(Round(decimalPolicy), context));
        context["amount"] = FieldValue.Number.Parse("100000.02");
        Assert.True(Engine.Match(decimalPolicy, context));
        Assert.Equal(Engine.Match(decimalPolicy, context), Engine.Match(Round(decimalPolicy), context));

        var row = new RuleRow();
        row.SetPolicy(Policy(new Criterion("band", CriterionOperator.Between,
            [new FieldValue.Text("A"), new FieldValue.Text("C")])));
        var storedRange = row.ToPolicy();
        foreach (var band in new[] { "A", "B", "C", "D" })
        {
            var values = new Dictionary<string, FieldValue> { ["band"] = new FieldValue.Text(band) };
            Assert.Equal(band != "D", Engine.Match(storedRange, values));
            Assert.Equal(Engine.Match(storedRange, values), Engine.Match(Round(storedRange), values));
        }
    }

    [Fact]
    public void SelectionAndExplanationRetainPriorityTiesAndPinnedRuleVersions()
    {
        var schema = new Schema("TEST", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Gt], [])]);
        var context = ContextProcessor.Prepare(schema,
            new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(10) });
        RuleCandidate Rule(int id, int priority, params Criterion[] criteria) =>
            new(new Guid(id, 0, 0, new byte[8]), id, "TEST", 1,
                new Policy("Legacy " + id, priority, criteria, id == 2 ? null : new Node(SignatureNodeType.User, "Alice")));
        var original = new[] { Rule(1, 1), Rule(2, 5),
            Rule(3, 10, new Criterion("amount", CriterionOperator.Gt, [new FieldValue.Number(20)])), Rule(4, 5) };
        var round = original.Select(r => r with { Policy = Round(r.Policy) }).ToArray();
        var expected = new[] { (original[1].Id, original[1].Version), (original[3].Id, original[3].Version) };
        Assert.Equal(expected, Engine.SelectPolicies(context, original).Select(r => (r.Id, r.Version)));
        Assert.Equal(expected, Engine.SelectPolicies(context, round).Select(r => (r.Id, r.Version)));
        Assert.Equal(JsonSerializer.Serialize(Engine.ExplainSelection(context, original), Json),
            JsonSerializer.Serialize(Engine.ExplainSelection(context, round), Json));
    }
}
