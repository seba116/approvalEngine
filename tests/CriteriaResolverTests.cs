using Approval;
using Xunit;
using static Approval.CriteriaExpression;
using static Approval.CriteriaUsage;
using Number = Approval.FieldValue.Number;
using Op = Approval.BooleanComparisonOperator;
using Text = Approval.FieldValue.Text;

public sealed class CriteriaResolverTests
{
    private static readonly Schema Payment = new("PAYMENT", 3, [
        new("amount", "Amount", FieldKind.Number, [], []),
        new("country", "Country", FieldKind.String, [], ["Belgium", "France"], RequiredInContext: false)
    ]);

    private static CriteriaSchema Bind(Schema schema, params Op[] countryOperators) =>
        new(schema, new Dictionary<string, Op[]> { ["amount"] = [Op.Gt], ["country"] = countryOperators });

    private static readonly CriteriaSchema Consumer = Bind(Payment, Op.Eq);
    private static readonly Comparison Large = new("amount", Op.Gt, [new Number(100_000)]);
    private static readonly Comparison Belgium = new("country", Op.Eq, [new Text("Belgium")]);
    private static readonly Reference Pin = new(Guid.NewGuid(), 2);

    private static NamedCriteriaVersion Named(Reference pin, CriteriaExpression expression) =>
        new(pin.DefinitionId, pin.Version, "PAYMENT", 1, "Named condition", expression);

    private static CriteriaDefinition.BooleanCriteria Tree(CriteriaExpression expression) =>
        new(new CriteriaRoot.Conditional(expression));

    private static Dictionary<string, FieldValue> Values() => new() { ["amount"] = new Number(150_000) };

    [Fact]
    public void LocalValidationPrecedesLookupAndUnconditionalRemainsEntryOnly()
    {
        NamedCriteriaVersion? Unexpected(Guid id, int version) => throw new InvalidOperationException();
        var unconditional = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional());
        var resolved = CriteriaResolver.Resolve(unconditional, Consumer, Entry, Unexpected);
        Assert.Empty(resolved.References);
        Assert.True(resolved.Evaluate(Values()).Matched);
        Assert.Throws<CriteriaValidationException>(() =>
            CriteriaResolver.Resolve(unconditional, Consumer, InFlow, Unexpected));
        Assert.Throws<CriteriaValidationException>(() =>
            CriteriaResolver.Resolve(Tree(new Or([Pin, new And([])])), Consumer, Entry, Unexpected));
    }

    [Fact]
    public void PinsAreVersionSpecificAndResolvedResultsDoNotFollowCatalogChanges()
    {
        var old = new Reference(Pin.DefinitionId, 1);
        var versions = new Dictionary<int, NamedCriteriaVersion>
        {
            [1] = Named(old, Large) with { Name = "Large" },
            [2] = Named(Pin, new Not(old)) with { Name = "Not large" }
        };
        var resolved = CriteriaResolver.Resolve(Tree(Pin), Consumer, Entry, (id, version) =>
        {
            Assert.Equal(Pin.DefinitionId, id);
            return versions[version];
        });
        versions.Clear();

        Assert.Equal([2, 1], resolved.References.Select(r => r.Version));
        Assert.Equal(["Not large", "Large"], resolved.References.Select(r => r.Name));
        Assert.Equal(["$/expression", "$/expression/child"], resolved.References.Select(r => r.Path));
        Assert.All(resolved.References, r =>
        {
            Assert.Equal(Pin.DefinitionId, r.DefinitionId);
            Assert.Equal(1, r.SchemaVersion);
        });
        Assert.Throws<NotSupportedException>(() => ((IList<CriteriaReferenceUse>)resolved.References).Clear());
        var context = ContextProcessor.Prepare(Payment, Values());
        var result = resolved.Evaluate(context);
        Assert.False(result.Matched);
        Assert.Equal(Payment.Version, result.Explanation.SchemaVersion);
        var wrongVersion = ContextProcessor.Prepare(Payment with { Version = 1 }, Values());
        Assert.Throws<ArgumentException>(() => resolved.Evaluate(wrongVersion));
        Assert.Throws<CriteriaResolutionException>(() =>
            CriteriaResolver.Resolve(Tree(Pin), Consumer, Entry, (_, version) => versions.GetValueOrDefault(version)));
    }

    [Fact]
    public void MissingMismatchedAndMalformedVersionsFailAtTheRequestedPinEvenUnderDominance()
    {
        var definition = Tree(new Or([Large, Pin]));
        var version = Named(Pin, Large);
        foreach (var invalid in new NamedCriteriaVersion?[]
        {
            null, version with { DefinitionId = Guid.NewGuid() }, version with { Version = 3 },
            version with { SchemaCode = "CREDIT" }, version with { SchemaCode = "payment" },
            version with { SchemaVersion = 0 }, version with { Name = " " }, version with { Expression = null! }
        })
        {
            var error = Assert.Throws<CriteriaResolutionException>(() =>
                CriteriaResolver.Resolve(definition, Consumer, Entry, (_, _) => invalid));
            Assert.Equal(Pin.DefinitionId, error.DefinitionId);
            Assert.Equal(Pin.Version, error.Version);
            Assert.Equal("$/expression/children/1", error.Path);
        }
    }

    [Fact]
    public void TheConsumingVersionControlsFieldsKindsPermissionsAndDomains()
    {
        var country = Payment.Fields[1];
        CriteriaSchema WithCountry(Field field) => Bind(Payment with { Fields = [Payment.Fields[0], field] }, Op.Eq);
        void Reject(CriteriaSchema schema, CriteriaDiagnosticCode code)
        {
            var error = Assert.Throws<CriteriaValidationException>(() =>
                CriteriaResolver.Resolve(Tree(new And([Large, Pin])), schema, InFlow, (_, _) => Named(Pin, Belgium)));
            Assert.Contains(error.Validation.Diagnostics, d => d.Code == code &&
                d.Path == "$/expression/children/1" && d.Field == "country");
        }

        Reject(new CriteriaSchema(Payment with { Fields = [Payment.Fields[0]] },
            new Dictionary<string, Op[]> { ["amount"] = [Op.Gt] }), CriteriaDiagnosticCode.UnknownField);
        Reject(WithCountry(country with { Kind = FieldKind.Number, Options = [] }), CriteriaDiagnosticCode.InvalidOperandType);
        Reject(Bind(Payment, Op.Ne), CriteriaDiagnosticCode.OperatorNotAllowed);
        Reject(WithCountry(country with { Options = ["France"] }), CriteriaDiagnosticCode.UnknownOption);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ActivePinsRejectDirectAndIndirectCycles(bool direct)
    {
        var other = new Reference(Guid.NewGuid(), 1);
        NamedCriteriaVersion Lookup(Guid id, int version) => id == Pin.DefinitionId
            ? Named(Pin, new Not(direct ? Pin : other))
            : Named(other, new And([Large, Pin]));
        var error = Assert.Throws<CriteriaResolutionException>(() =>
            CriteriaResolver.Resolve(Tree(Pin), Consumer, InFlow, Lookup));
        Assert.Equal(Pin.DefinitionId, error.DefinitionId);
        Assert.Equal(Pin.Version, error.Version);
        Assert.Equal(direct ? "$/expression/child" : "$/expression/child/children/1", error.Path);
    }

    [Fact]
    public void SharedAcyclicGraphLooksUpOnceButExplainsEveryOccurrence()
    {
        var alias = new Reference(Guid.NewGuid(), 1);
        var calls = new List<Guid>();
        var definition = Tree(new Or([alias, new Not(Pin), alias]));
        var resolved = CriteriaResolver.Resolve(definition, Consumer, Entry, (id, _) =>
        {
            calls.Add(id);
            return id == alias.DefinitionId ? Named(alias, Pin) : Named(Pin, Large);
        });

        Assert.True(resolved.Evaluate(Values()).Matched);
        Assert.Equal([alias.DefinitionId, Pin.DefinitionId], calls);
        Assert.Equal([alias.DefinitionId, Pin.DefinitionId, Pin.DefinitionId, alias.DefinitionId, Pin.DefinitionId],
            resolved.References.Select(r => r.DefinitionId));
        Assert.Equal(["$/expression/children/0", "$/expression/children/0", "$/expression/children/1/child",
            "$/expression/children/2", "$/expression/children/2"], resolved.References.Select(r => r.Path));
        Assert.Equal(CriteriaValidationStatus.Valid,
            CriteriaStructureValidator.ValidateV2(resolved.Definition, Consumer, Entry).Status);
        Assert.Equal(CriteriaValidationStatus.RequiresReferenceResolution,
            CriteriaStructureValidator.ValidateV2(definition, Consumer, Entry).Status);
    }

    [Fact]
    public void TraversalBudgetsIncludeEachPinAndEveryExpansionEvenOnCacheHits()
    {
        // OR, then two occurrences of reference -> NOT -> comparison.
        var definition = Tree(new Or([Pin, Pin]));
        ResolvedCriteria Resolve(int depth, int nodes, int values) => CriteriaResolver.Resolve(
            definition, Consumer, InFlow, (_, _) => Named(Pin, new Not(Large)), new(depth, nodes, values));
        Assert.False(Resolve(4, 7, 2).Evaluate(Values()).Matched);
        Assert.Equal(CriteriaDiagnosticCode.DepthLimitExceeded,
            Assert.Single(Assert.Throws<CriteriaValidationException>(() => Resolve(3, 7, 2)).Validation.Diagnostics).Code);
        Assert.Equal(CriteriaDiagnosticCode.NodeLimitExceeded,
            Assert.Single(Assert.Throws<CriteriaValidationException>(() => Resolve(4, 6, 2)).Validation.Diagnostics).Code);
        Assert.Equal(CriteriaDiagnosticCode.OperandLimitExceeded,
            Assert.Single(Assert.Throws<CriteriaValidationException>(() => Resolve(4, 7, 1)).Validation.Diagnostics).Code);
    }

    [Fact]
    public void RequiredEntryCoverageUsesPolarityAcrossTheReferenceBoundary()
    {
        var mandatory = Bind(Payment with
        {
            Fields = [Payment.Fields[0] with { RequiredInRule = true }, Payment.Fields[1]]
        }, Op.Eq);
        var definition = Tree(new Not(Pin));
        ResolvedCriteria Resolve(CriteriaUsage usage, CriteriaExpression expression) =>
            CriteriaResolver.Resolve(definition, mandatory, usage, (_, _) => Named(Pin, expression));
        var conjunction = new And([Large, Belgium]);
        var error = Assert.Throws<CriteriaValidationException>(() => Resolve(Entry, conjunction));
        Assert.Equal(CriteriaDiagnosticCode.RequiredFieldMissing, Assert.Single(error.Validation.Diagnostics).Code);
        var values = Values();
        values["country"] = new Text("France");
        Assert.True(Resolve(InFlow, conjunction).Evaluate(values).Matched);
        Assert.False(Resolve(Entry, new Or([Large, Belgium])).Evaluate(values).Matched);
        var combined = CriteriaResolver.Resolve(Tree(new And([Large, Pin])), mandatory, Entry, (_, _) => Named(Pin, Belgium));
        Assert.False(combined.Evaluate(values).Matched);
    }

    [Theory]
    [InlineData(Entry)]
    [InlineData(InFlow)]
    public void MissingOptionalDataKeepsItsPathAndThreeValuedSemantics(CriteriaUsage usage)
    {
        ResolvedCriteria Resolve(CriteriaExpression expression) =>
            CriteriaResolver.Resolve(Tree(expression), Consumer, usage, (_, _) => Named(Pin, Belgium));
        var negated = Resolve(new Not(Pin));
        var unknown = Assert.Throws<IndeterminateCriteriaException>(() => negated.Evaluate(Values()));
        var trace = Assert.IsType<CriteriaExplanation>(unknown.Explanation);
        Assert.Equal(Assert.Single(negated.References).Path, trace.Nodes[0].Path);
        Assert.All(trace.Nodes, n => Assert.Equal(CriteriaTruth.Unknown, n.Result));
        var dominated = Resolve(new Or([Large, Pin]));
        Assert.True(dominated.Evaluate(Values()).Matched);
        var invalid = Values();
        invalid["country"] = new Text("Unknown");
        Assert.Throws<ArgumentException>(() => dominated.Evaluate(invalid));
    }
}
