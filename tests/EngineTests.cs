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
    static Criterion C(string key, CriterionOperator op, params FieldValue[] values) => new(key, op, values);
    static Dictionary<string, FieldValue> Context(params (string, FieldValue)[] values) => values.ToDictionary(x => x.Item1, x => x.Item2);
    static Schema S() => new("TEST", 1, [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Gt, CriterionOperator.Between, CriterionOperator.Eq], [])]);
    [Theory]
    [InlineData(99999, false)]
    [InlineData(100000, true)]
    [InlineData(2147483647, true)]
    public void UnboundedNumericBetween(int amount, bool expected)
    {
        var policy = P(C("amount", CriterionOperator.Between, new FieldValue.Number(100000)));
        PolicyValidator.Validate(policy, S(), Groups());
        Assert.Equal(expected, Engine.Match(policy, Context(("amount", new FieldValue.Number(amount)))));
    }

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
    public void StrictPaymentThreshold(int amount, bool expected) =>
        Assert.Equal(expected, Engine.Match(P(C("amount", CriterionOperator.Gt, new FieldValue.Number(100000))), Context(("amount", new FieldValue.Number(amount)))));
    [Theory]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void BetweenInclusive(int amount, bool expected) =>
        Assert.Equal(expected, Engine.Match(P(C("amount", CriterionOperator.Between, new FieldValue.Number(10), new FieldValue.Number(20))), Context(("amount", new FieldValue.Number(amount)))));
    [Fact]
    public void DocumentMetadataMatches() => Assert.True(Engine.Match(
        P(C("documentType", CriterionOperator.Eq, new FieldValue.Text("CONTRACT")), C("legalReview", CriterionOperator.Eq, new FieldValue.Boolean(true))),
        Context(("documentType", new FieldValue.Text("CONTRACT")), ("legalReview", new FieldValue.Boolean(true)))));
    [Fact]
    public void MissingAttributeThrows() => Assert.Throws<ArgumentException>(() => Engine.Match(P(C("amount", CriterionOperator.Gt, new FieldValue.Number(100))), Context()));
    [Fact]
    public void InvalidOperatorRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P(C("amount", CriterionOperator.In, new FieldValue.Number(1))), S(), Groups()));
    [Fact]
    public void WrongValueTypeRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P(C("amount", CriterionOperator.Eq, new FieldValue.Text("100"))), S(), Groups()));
    [Fact]
    public void UnsatisfiableExpressionRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P()with { Expression = new(SignatureNodeType.And, Children: [new(SignatureNodeType.User, "John"), new(SignatureNodeType.User, "John")]) }, S(), Groups()));
    [Fact]
    public void EmptyAndRejected() => Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P()with { Expression = new(SignatureNodeType.And, Children: []) }, S(), Groups()));
    [Fact]
    public void ExpressionJsonRoundTrip()
    {
        var options = ApprovalJson.CreateOptions();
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
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Node>(json, ApprovalJson.CreateOptions()));
    }

    [Fact]
    public void CriterionJsonRoundTripsScalarValues()
    {
        var options = ApprovalJson.CreateOptions();
        const string json = """{"key":"sample","op":"IN","values":[100000.010,"EUR",true]}""";
        var criterion = JsonSerializer.Deserialize<Criterion>(json, options)!;

        Assert.Equal(100000.010m, Assert.IsType<FieldValue.Number>(criterion.Values[0]).Value);
        Assert.Equal("EUR", Assert.IsType<FieldValue.Text>(criterion.Values[1]).Value);
        Assert.True(Assert.IsType<FieldValue.Boolean>(criterion.Values[2]).Value);
        Assert.Equal(json, JsonSerializer.Serialize(criterion, options));
    }

    [Fact]
    public void RequiredRuleCriterionCannotBeOmitted()
    {
        var s = new Schema("T", 1, [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [], true, true)]);
        Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(P(), s, Groups()));
        PolicyValidator.Validate(P(C("amount", CriterionOperator.Between, new FieldValue.Number(0), new FieldValue.Number(100))), s, Groups());
    }

    [Fact]
    public void RequiredContextIndependentOfRule()
    {
        var s = new Schema("T", 1, [new("amount", "Amount", FieldKind.Number, [CriterionOperator.Eq], [], true, false), new("note", "Note", FieldKind.String, [CriterionOperator.Eq], [], false, false)]);
        PolicyValidator.Validate(P(), s, Groups());
        Assert.Throws<ArgumentException>(() => ContextProcessor.Prepare(s, Context()));
        ContextProcessor.Prepare(s, Context(("amount", new FieldValue.Number(10))));
        Assert.Throws<ArgumentException>(() => ContextProcessor.Prepare(s, Context(("amount", new FieldValue.Text("10")))));
    }

    [Fact]
    public void PrepareContextKeepsOnlySchemaFields()
    {
        var context = ContextProcessor.Prepare(S(), Context(
            ("amount", new FieldValue.Number(100)),
            ("unrelated", new FieldValue.Text("ignored"))));

        Assert.Equal("TEST", context.Code);
        Assert.Equal(1, context.SchemaVersion);
        Assert.Equal(new FieldValue.Number(100), Assert.Single(context.Values).Value);
    }

    [Fact]
    public void EvaluateConsidersTiedRulesIndependentlyAtTheHighestPriority()
    {
        var context = ContextProcessor.Prepare(S(), Context(("amount", new FieldValue.Number(100))));
        var lower = new RuleCandidate(Guid.NewGuid(), 1, "TEST", 1, P() with { Name = "Lower" });
        var first = lower with
        {
            Id = Guid.NewGuid(),
            Policy = P() with { Name = "Needs Alice", Priority = 10, Expression = new(SignatureNodeType.User, "Alice") }
        };
        var second = lower with { Id = Guid.NewGuid(), Policy = P() with { Name = "Group A", Priority = 10 } };

        var decision = Engine.Evaluate(context, [lower, first, second], Signers("John"), Groups());

        Assert.True(decision.Approved);
        Assert.Collection(decision.Selected,
            rule =>
            {
                Assert.Equal(first.Id, rule.Id);
                Assert.Null(rule.Used);
            },
            rule =>
            {
                Assert.Equal(second.Id, rule.Id);
                Assert.Equal("John", Assert.Single(rule.Used!));
            });
    }

    [Fact]
    public void EvaluateRejectsRulesForADifferentSchemaVersion()
    {
        var context = ContextProcessor.Prepare(S(), Context(("amount", new FieldValue.Number(100))));
        var rule = new RuleCandidate(Guid.NewGuid(), 1, "TEST", 2, P());

        Assert.Throws<ArgumentException>(() => Engine.Evaluate(context, [rule], Signers("John"), Groups()));
    }

    [Fact]
    public void ReversedRangeRejected() => Assert.Throws<ArgumentException>(() =>
        PolicyValidator.Validate(P(C("amount", CriterionOperator.Between, new FieldValue.Number(100), new FieldValue.Number(0))), S(), Groups()));
    [Fact]
    public void SelectionExplainsPriorityCriteriaAndTiedAlternatives()
    {
        var context = ContextProcessor.Prepare(S(), Context(("amount", new FieldValue.Number(100))));
        RuleCandidate Rule(string name, int priority, decimal threshold, bool workflow = false) =>
            new(Guid.NewGuid(), 1, "TEST", 1, P(C("amount", CriterionOperator.Gt, new FieldValue.Number(threshold))) with
            { Name = name, Priority = priority, Expression = workflow ? null : P().Expression });
        var rules = new[] { Rule("First", 10, 50), Rule("Workflow", 10, 50, true),
            Rule("Lower", 5, 50), Rule("Mismatch", 20, 100) };
        var explanation = Engine.ExplainSelection(context, rules);
        Assert.Equal(new[] { "Selected", "Selected", "LowerPriority", "CriteriaNotMatched" }, explanation.Select(x => x.Reason));
        Assert.False(explanation[3].Criteria.Single().Matched);
        Assert.Equal(new FieldValue.Number(100), explanation[3].Criteria.Single().Actual);
        Assert.Equal(Engine.SelectPolicies(context, rules).Select(x => x.Id), explanation.Where(x => x.Reason == "Selected").Select(x => x.Id));
    }
}
