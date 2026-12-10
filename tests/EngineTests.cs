using Approval;
using System.Text.Json;
using Xunit;

public class EngineTests
{
    static Dictionary<string, string[]> Groups() => new()
    {
        {
            "A",
            ["John", "Alice"]
        },
        {
            "B",
            ["John", "David"]
        },
        {
            "Empty",
            []
        },
        {
            "Duplicate",
            ["John", "John"]
        }
    };
    static HashSet<string> Signers(params string[] users) => users.ToHashSet();
    static Node Both() => new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "A"), new(SignatureNodeType.NOf, "B")]);
    static Policy P(params Criterion[] c) => new("test", 0, c, new(SignatureNodeType.NOf, "A"));
    static Criterion C(string key, CriterionOperator op, params object[] values) => new(key, op, values.Select(v => JsonSerializer.SerializeToElement(v)).ToArray());
    static Dictionary<string, JsonElement> Context(params (string, object)[] values) => values.ToDictionary(x => x.Item1, x => JsonSerializer.SerializeToElement(x.Item2));
    static Schema S() => new("TEST", 1, [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Gt, CriterionOperator.Between, CriterionOperator.Eq], [])]);
    [Fact]
    public void BacktracksInsteadOfGreedyAllocation()
    {
        var r = Engine.Resolve(Both(), Signers("John", "Alice"), Groups()).First();
        Assert.True(r.SetEquals(["John", "Alice"]));
    }

    [Fact]
    public void SharedMemberCannotCountTwice() => Assert.Empty(Engine.Resolve(Both(), Signers("John"), Groups()));
    [Fact]
    public void OrderDoesNotChangeExistence()
    {
        var n = new Node(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "B"), new(SignatureNodeType.NOf, "A")]);
        Assert.NotEmpty(Engine.Resolve(n, Signers("John", "Alice"), Groups()));
    }

    [Fact]
    public void NestedOrBacktracksAcrossAnd()
    {
        var n = new Node(SignatureNodeType.And, Children: [new(SignatureNodeType.Or, Children: [new(SignatureNodeType.User, "John"), new(SignatureNodeType.User, "Alice")]), new(SignatureNodeType.User, "John")]);
        Assert.NotEmpty(Engine.Resolve(n, Signers("John", "Alice"), Groups()));
    }

    [Fact]
    public void IndividualUserMustSign() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.User, "John"), Signers("Alice"), Groups()));
    [Fact]
    public void AllOfRequiresEveryMember() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.AllOf, "A"), Signers("John"), Groups()));
    [Fact]
    public void AllOfSucceedsWithAllMembers() => Assert.NotEmpty(Engine.Resolve(new(SignatureNodeType.AllOf, "A"), Signers("John", "Alice"), Groups()));
    [Fact]
    public void EmptyAllOfDoesNotApprove() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.AllOf, "Empty"), Signers(), Groups()));
    [Fact]
    public void DuplicateMembershipDoesNotCountTwice() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.NOf, "Duplicate", 2), Signers("John"), Groups()));
    [Fact]
    public void AllOfConsumesEveryMember() => Assert.Empty(Engine.Resolve(new(SignatureNodeType.And, Children: [new(SignatureNodeType.AllOf, "A"), new(SignatureNodeType.User, "John")]), Signers("John", "Alice"), Groups()));
    [Theory]
    [InlineData(99999, false)]
    [InlineData(100000, false)]
    [InlineData(100001, true)]
    public void StrictPaymentThreshold(int amount, bool expected) => Assert.Equal(expected, Engine.Match(P(C("amount", CriterionOperator.Gt, 100000)), Context(("amount", amount))));
    [Theory]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void BetweenInclusive(int amount, bool expected) => Assert.Equal(expected, Engine.Match(P(C("amount", CriterionOperator.Between, 10, 20)), Context(("amount", amount))));
    [Fact]
    public void DocumentMetadataMatches() => Assert.True(Engine.Match(P(C("documentType", CriterionOperator.Eq, "CONTRACT"), C("legalReview", CriterionOperator.Eq, true)), Context(("documentType", "CONTRACT"), ("legalReview", true))));
    [Fact]
    public void MissingAttributeThrows() => Assert.Throws<ArgumentException>(() => Engine.Match(P(C("amount", CriterionOperator.Gt, 100)), Context()));
    [Fact]
    public void InvalidOperatorRejected() => Assert.Throws<ArgumentException>(() => Engine.Validate(P(C("amount", CriterionOperator.In, 1)), S(), Groups()));
    [Fact]
    public void WrongValueTypeRejected() => Assert.Throws<ArgumentException>(() => Engine.Validate(P(C("amount", CriterionOperator.Eq, "100")), S(), Groups()));
    [Fact]
    public void UnsatisfiableExpressionRejected() => Assert.Throws<ArgumentException>(() => Engine.Validate(P()with { Expression = new(SignatureNodeType.And, Children: [new(SignatureNodeType.User, "John"), new(SignatureNodeType.User, "John")]) }, S(), Groups()));
    [Fact]
    public void EmptyAndRejected() => Assert.Throws<ArgumentException>(() => Engine.Validate(P()with { Expression = new(SignatureNodeType.And, Children: []) }, S(), Groups()));
    [Fact]
    public void ExpressionJsonRoundTrip()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        const string json = """
            {"type":"AND","children":[{"type":"N_OF","target":"A"},{"type":"ALL_OF","target":"B"}]}
            """;
        var node = JsonSerializer.Deserialize<Node>(json, options)!;
        var serialized = JsonSerializer.SerializeToElement(node, options);

        Assert.Equal("AND", serialized.GetProperty("type").GetString());
        Assert.Equal("N_OF", serialized.GetProperty("children")[0].GetProperty("type").GetString());
        Assert.Equal("ALL_OF", serialized.GetProperty("children")[1].GetProperty("type").GetString());
        Assert.NotEmpty(Engine.Resolve(node, Signers("John", "Alice", "David"), Groups()));
    }

    [Theory]
    [InlineData("""{"type":"N-OF","target":"A"}""")]
    [InlineData("""{"type":1,"target":"A"}""")]
    [InlineData("""{"type":"USER, N_OF","target":"A"}""")]
    [InlineData("""{"target":"A"}""")]
    public void InvalidNodeTypeIsRejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Node>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void RequiredRuleCriterionCannotBeOmitted()
    {
        var s = new Schema("T", 1, [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [], true, true)]);
        Assert.Throws<ArgumentException>(() => Engine.Validate(P(), s, Groups()));
        Engine.Validate(P(C("amount", CriterionOperator.Between, 0, 100)), s, Groups());
    }

    [Fact]
    public void RequiredContextIndependentOfRule()
    {
        var s = new Schema("T", 1, [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Eq], [], true, false), new("note", "Note", FieldKind.String, [CriterionOperator.Eq], [], false, false)]);
        Engine.Validate(P(), s, Groups());
        Assert.Throws<ArgumentException>(() => Engine.ValidateContext(s, Context()));
        Engine.ValidateContext(s, Context(("amount", 10)));
        Assert.Throws<ArgumentException>(() => Engine.ValidateContext(s, Context(("amount", "10"))));
    }

    [Fact]
    public void ReversedRangeRejected() => Assert.Throws<ArgumentException>(() => Engine.Validate(P(C("amount", CriterionOperator.Between, 100, 0)), S(), Groups()));
}
