using Approval;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed class CriteriaDefinitionJsonTests
{
    private static CriteriaDefinition.BooleanCriteria Tree(CriteriaExpression expression) =>
        new(new CriteriaRoot.Conditional(expression));

    private static CriteriaExpression.Comparison Leaf(params FieldValue[] values) =>
        new("amount", BooleanComparisonOperator.In, values);

    [Fact]
    public void LegacyEnvelopeRetainsExactTypedValuesAndOrder()
    {
        const string input = """{"semanticsVersion":1,"criteria":[{"key":"amount","op":"BETWEEN","values":[100.00,200.00]},{"key":"amount","op":"GT","values":[100.01]},{"key":"band","op":"IN","values":["B","A"]},{"key":"enabled","op":"EQ","values":[true]}]}""";
        var legacy = Assert.IsType<CriteriaDefinition.LegacyFlatCriteria>(CriteriaDefinitionJson.Deserialize(input));
        Assert.Equal(input, CriteriaDefinitionJson.Serialize(legacy));
        var criteria = LegacyCriteriaAdapter.ToLegacy(legacy);
        Assert.Equal("100.00", Assert.IsType<FieldValue.Number>(criteria[0].Values[0]).SourceText);
        Assert.Equal("B", Assert.IsType<FieldValue.Text>(criteria[2].Values[0]).Value);
        Assert.True(Assert.IsType<FieldValue.Boolean>(criteria[3].Values[0]).Value);
        const string empty = """{"semanticsVersion":1,"criteria":[]}""";
        var result = Assert.IsType<CriteriaDefinition.LegacyFlatCriteria>(CriteriaDefinitionJson.Deserialize(empty));
        Assert.Empty(result.Criteria);
        Assert.Equal(empty, CriteriaDefinitionJson.Serialize(result));
    }

    [Fact]
    public void BooleanEnvelopePreservesNestedOrderRepeatedFieldsAllOperatorNamesAndPinnedReference()
    {
        var operators = new[] { BooleanComparisonOperator.Eq, BooleanComparisonOperator.Ne,
            BooleanComparisonOperator.In, BooleanComparisonOperator.NotIn, BooleanComparisonOperator.Gt,
            BooleanComparisonOperator.Gte, BooleanComparisonOperator.Lt, BooleanComparisonOperator.Lte,
            BooleanComparisonOperator.Between, BooleanComparisonOperator.NotBetween };
        var expectedNames = new[] { "EQ", "NE", "IN", "NOT_IN", "GT", "GTE", "LT", "LTE", "BETWEEN", "NOT_BETWEEN" };
        var id = Guid.Parse("bcc9be09-2d46-46e7-9e15-d1c99ed7ec60");
        var comparisons = operators.Select(op => (CriteriaExpression)new CriteriaExpression.Comparison("amount", op,
            [FieldValue.Number.Parse("100.00"), new FieldValue.Text("BE"), new FieldValue.Boolean(false)]));
        var definition = Tree(new CriteriaExpression.And([new CriteriaExpression.Or(comparisons),
            new CriteriaExpression.Not(new CriteriaExpression.Reference(id, 7)), Leaf()]));
        var json = CriteriaDefinitionJson.Serialize(definition);
        using var doc = JsonDocument.Parse(json);
        var children = doc.RootElement.GetProperty("expression").GetProperty("children");
        Assert.Equal(expectedNames, children[0].GetProperty("children").EnumerateArray().Select(c => c.GetProperty("op").GetString()));
        Assert.Equal(id, children[1].GetProperty("child").GetProperty("definitionId").GetGuid());
        Assert.Equal(7, children[1].GetProperty("child").GetProperty("version").GetInt32());
        var decoded = Assert.IsType<CriteriaDefinition.BooleanCriteria>(CriteriaDefinitionJson.Deserialize(json));
        var conjunction = Assert.IsType<CriteriaExpression.And>(Assert.IsType<CriteriaRoot.Conditional>(decoded.Root).Expression);
        var disjunction = Assert.IsType<CriteriaExpression.Or>(conjunction.Children[0]);
        Assert.Equal(operators, disjunction.Children.Cast<CriteriaExpression.Comparison>().Select(x => x.Operator));
        Assert.All(disjunction.Children.Cast<CriteriaExpression.Comparison>(), x =>
        {
            Assert.Equal("amount", x.FieldKey);
            Assert.Equal("100.00", Assert.IsType<FieldValue.Number>(x.Values[0]).SourceText);
            Assert.Equal("BE", Assert.IsType<FieldValue.Text>(x.Values[1]).Value);
            Assert.False(Assert.IsType<FieldValue.Boolean>(x.Values[2]).Value);
        });
        var reference = Assert.IsType<CriteriaExpression.Reference>(Assert.IsType<CriteriaExpression.Not>(conjunction.Children[1]).Child);
        Assert.Equal(id, reference.DefinitionId);
        Assert.Equal(7, reference.Version);
        Assert.Equal(json, CriteriaDefinitionJson.Serialize(decoded));
    }

    [Fact]
    public void UnconditionalIsExplicitAndRepresentableInvalidGroupsStayConditional()
    {
        const string unconditional = """{"semanticsVersion":2,"mode":"unconditional"}""";
        var result = Assert.IsType<CriteriaDefinition.BooleanCriteria>(CriteriaDefinitionJson.Deserialize(unconditional));
        Assert.IsType<CriteriaRoot.Unconditional>(result.Root);
        Assert.Equal(unconditional, CriteriaDefinitionJson.Serialize(result));
        foreach (var expression in new CriteriaExpression[] { new CriteriaExpression.And([]), new CriteriaExpression.Or([]), Leaf() })
        {
            var json = CriteriaDefinitionJson.Serialize(Tree(expression));
            var round = Assert.IsType<CriteriaDefinition.BooleanCriteria>(CriteriaDefinitionJson.Deserialize(json));
            Assert.IsType<CriteriaRoot.Conditional>(round.Root);
            Assert.Equal(json, CriteriaDefinitionJson.Serialize(round));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("""{"criteria":[]}""")]
    [InlineData("""{"semanticsVersion":3,"criteria":[]}""")]
    [InlineData("""{"semanticsVersion":"1","criteria":[]}""")]
    [InlineData("""{"semanticsVersion":1,"criteria":[],"mode":"unconditional"}""")]
    [InlineData("""{"semanticsVersion":1,"semanticsVersion":1,"criteria":[]}""")]
    [InlineData("""{"semanticsVersion":1,"criteria":null}""")]
    [InlineData("""{"semanticsVersion":1,"criteria":[{"key":"a","op":1,"values":[]}]}""")]
    [InlineData("""{"semanticsVersion":1,"criteria":[{"key":"a","op":"EQ","values":[null]}]}""")]
    [InlineData("""{"semanticsVersion":1,"criteria":[{"key":"a","op":"EQ","values":[{}]}]}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"unconditional","criteria":[]}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"unconditional","expression":null}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional"}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":null}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"unknown"}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"unknown"}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"and","kind":"or","children":[]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"and","children":[{"kind":"unconditional"}]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"not","children":[]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"and","children":{} }}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"comparison","fieldKey":"a","op":"eq","values":[]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"comparison","fieldKey":"a","op":1,"values":[]}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"comparison","fieldKey":"a","op":"EQ","values":42}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"reference","definitionId":"00000000-0000-0000-0000-000000000000","version":1}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"reference","definitionId":"bcc9be09-2d46-46e7-9e15-d1c99ed7ec60","version":0}}""")]
    [InlineData("""{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"reference","definitionId":"bcc9be09-2d46-46e7-9e15-d1c99ed7ec60","version":1,"latest":true}}""")]
    public void MalformedOrAmbiguousDocumentsAreRejected(string json) =>
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Deserialize(json));

    [Fact]
    public void ConfigurableLimitsAreEnforcedOnBothReadAndWrite()
    {
        var bounded = new CriteriaCodecLimits(new CriteriaTraversalLimits(maxDepth: 2, maxNodes: 3, maxValues: 2));
        var within = Tree(new CriteriaExpression.And([Leaf(new FieldValue.Number(1)), Leaf(new FieldValue.Number(2))]));
        var json = CriteriaDefinitionJson.Serialize(within, bounded);
        Assert.Equal(json, CriteriaDefinitionJson.Serialize(CriteriaDefinitionJson.Deserialize(json, bounded), bounded));
        foreach (var invalid in new[]
        {
            Tree(new CriteriaExpression.Not(new CriteriaExpression.Not(Leaf()))),
            Tree(new CriteriaExpression.And([Leaf(), Leaf(), Leaf()])),
            Tree(Leaf(new FieldValue.Number(1), new FieldValue.Number(2), new FieldValue.Number(3)))
        })
        {
            var encoded = CriteriaDefinitionJson.Serialize(invalid);
            Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Serialize(invalid, bounded));
            Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Deserialize(encoded, bounded));
        }
        var bytes = Encoding.UTF8.GetByteCount(json);
        var exact = new CriteriaCodecLimits(maxDocumentBytes: bytes);
        Assert.Equal(json, CriteriaDefinitionJson.Serialize(within, exact));
        Assert.NotNull(CriteriaDefinitionJson.Deserialize(json, exact));
        var smaller = new CriteriaCodecLimits(maxDocumentBytes: bytes - 1);
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Serialize(within, smaller));
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Deserialize(json, smaller));
        Assert.ThrowsAny<JsonException>(() => CriteriaDefinitionJson.Deserialize(json, new CriteriaCodecLimits(maxJsonDepth: 2)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaTraversalLimits(maxDepth: 17));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaTraversalLimits(maxNodes: 1025));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaTraversalLimits(maxValues: 4097));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaCodecLimits(maxDocumentBytes: 256 * 1024 + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CriteriaCodecLimits(maxJsonDepth: 65));
    }

    [Fact]
    public void DefaultTraversalLimitsAllowBoundaryAndRejectOneMore()
    {
        var leaf = Leaf();
        CriteriaExpression chain = leaf;
        for (var i = 1; i < CriteriaTraversalLimits.DefaultDepth; i++)
            chain = new CriteriaExpression.Not(chain);
        Assert.NotNull(CriteriaDefinitionJson.Deserialize(CriteriaDefinitionJson.Serialize(Tree(chain))));
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Serialize(Tree(new CriteriaExpression.Not(chain))));
        var nodes = Tree(new CriteriaExpression.Or(Enumerable.Repeat<CriteriaExpression>(leaf, 1023)));
        var encoded = CriteriaDefinitionJson.Serialize(nodes);
        Assert.NotNull(CriteriaDefinitionJson.Deserialize(encoded));
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Serialize(Tree(new CriteriaExpression.Or(Enumerable.Repeat<CriteriaExpression>(leaf, 1024)))));
        var values = Enumerable.Repeat<FieldValue>(new FieldValue.Number(1), 4097).ToArray();
        Assert.NotNull(CriteriaDefinitionJson.Deserialize(CriteriaDefinitionJson.Serialize(Tree(Leaf(values[..4096])))));
        Assert.Throws<JsonException>(() => CriteriaDefinitionJson.Serialize(Tree(Leaf(values))));
    }
}
