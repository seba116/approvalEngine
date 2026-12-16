using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Approval;
using Approval.Application.Security;
using Xunit;

public sealed partial class SecuredApiTests
{
    private const string Analyze = CriteriaApi + "/analyze";

    private static object Opposite(object child) => new { kind = "not", child };
    private static object Both(params object[] children) => new { kind = "and", children };

    private static async Task EditorSchema(HttpClient maker, bool optional = false, bool requiredInRule = false)
    {
        var schema = new Schema("payment", 1, [new Field("amount", "Amount", FieldKind.Number,
            [CriterionOperator.Eq], [], !optional, requiredInRule)]);
        (await maker.PostAsJsonAsync("/api/schemas", schema, Json)).EnsureSuccessStatusCode();
        (await maker.PutAsJsonAsync(CriteriaApi + "/permissions", CriteriaPermissions("payment", 1, "EQ", "NE")))
            .EnsureSuccessStatusCode();
    }

    private static object EntryDraft(Host host, object entry, Criterion[]? legacy = null, object? root = null) =>
        new
        {
            code = "payment", schemaVersion = 1, actor = host.Maker.ToString("D"),
            policy = new Policy("Review", 10, legacy ?? [],
                root is null ? new Node(SignatureNodeType.User, host.Checker.ToString("D")) : null),
            executionDocument = JsonSerializer.Serialize(new { version = 1, entry, root })
        };

    [Theory]
    [InlineData("entry", 0, "False")]
    [InlineData("inFlow", 5, "True")]
    [InlineData("entry", null, "Unknown")]
    public async Task EditorExplainsRuntimeOutcomesAndReturnsVerifiedWitnesses(string usage, int? amount, string expected)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await EditorSchema(maker, optional: true);
        object context = amount is null ? new { } : new { amount };
        var body = new { schemaCode = "payment", schemaVersion = 1, usage, context,
            document = Conditional(Opposite(Opposite(AmountExcept(0)))), compareWith = Conditional(AmountExcept(2)) };
        var result = await CriteriaResult(maker.PostAsJsonAsync(Analyze, body));
        var trace = result.GetProperty("trace").EnumerateArray().ToArray();
        Assert.Equal(3, trace.Length);
        Assert.Equal(expected, trace[^1].GetProperty("result").GetString());
        var findings = result.GetProperty("findings").EnumerateArray().ToArray();
        var overlap = Assert.Single(findings, f => f.GetProperty("kind").GetString() == "Overlap");
        Assert.Equal("Proven", overlap.GetProperty("certainty").GetString());
        Assert.DoesNotContain(overlap.GetProperty("witness").GetProperty("amount").GetDecimal(), new decimal[] { 0, 2 });
        Assert.Contains(findings, f => f.GetProperty("kind").GetString() == "CoverageGap");
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }

    [Fact]
    public async Task EditorChecksSchemaPolicyAndSimulationGrantsIndependently()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        using var outsider = host.Client("outsider", host.A);
        await RegisterCriteriaSchema(maker);
        var body = CriteriaConsumer(AmountExcept(0));
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.PostAsJsonAsync(Analyze, body));
        await host.Write("INSERT INTO SecurityGrants(TenantId,PrincipalId,Permission) VALUES($tenant,$id,$permission)",
            ("$tenant", host.A.ToString("D")), ("$id", host.Checker.ToString("D")), ("$permission", (int)ApprovalPermission.ReadSchema));
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsJsonAsync(Analyze, body));
        await ExpectCriteria(HttpStatusCode.Forbidden, outsider.PostAsJsonAsync(Analyze, body));
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.PostAsJsonAsync(Analyze, new
            { schemaCode = "payment", schemaVersion = 1, usage = "entry", document = Conditional(AmountExcept(0)), context = new { amount = 2 } }));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"amount\":true}")]
    [InlineData("{\"amount\":1,\"amount\":2}")]
    [InlineData("{\"amount\":1,\"unexpected\":0}")]
    public async Task EditorRejectsInvalidTestValues(string context)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await RegisterCriteriaSchema(maker);
        var json = JsonSerializer.Serialize(CriteriaConsumer(AmountExcept(0)))[..^1] + ",\"context\":" + context + "}";
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsync(Analyze,
            new StringContent(json, System.Text.Encoding.UTF8, "application/json")));
    }

    [Fact]
    public async Task PublicationRechecksContradictionsForNamedEntryAndDecision()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Checker });
        var impossible = Both(AmountExcept(0), Opposite(AmountExcept(0)));
        var report = await CriteriaResult(maker.PostAsJsonAsync(Analyze, CriteriaConsumer(impossible)));
        Assert.True(report.GetProperty("blocksPublication").GetBoolean());
        var draft = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(impossible)));
        await ExpectCriteria(HttpStatusCode.BadRequest,
            checker.PostAsync($"{CriteriaApi}/{draft.GetProperty("definitionId")}/1/publish", null));
        foreach (var input in new[] { EntryDraft(host, Conditional(impossible)),
            EntryDraft(host, Conditional(AmountExcept(2)), root: Gate(impossible, host.Checker)),
            EntryDraft(host, Conditional(AmountExcept(0)), root: Gate(Opposite(AmountExcept(0)), host.Checker)) })
        {
            var rule = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", input, Json));
            await ExpectCriteria(HttpStatusCode.BadRequest, checker.PostAsJsonAsync(
                $"/api/rules/{rule.GetProperty("id")}/1/publish", new { name = host.Checker.ToString("D") }));
        }
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM Rules WHERE Status='Published'"));
    }

    [Fact]
    public async Task BooleanEntryRequiresCoverageAndDisallowsMixedOrInaccessibleDefinitions()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await EditorSchema(maker, requiredInRule: true);
        await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Checker });
        object always = new { semanticsVersion = 2, mode = "unconditional" };
        foreach (var draft in new[]
        {
            EntryDraft(host, always), EntryDraft(host, Conditional(Pin(Guid.NewGuid()))),
            EntryDraft(host, Conditional(new { kind = "and", children = Array.Empty<object>() })),
            EntryDraft(host, Conditional(AmountExcept(0)), [new("amount", CriterionOperator.Eq, [new FieldValue.Number(1)])])
        })
            await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync("/api/rules", draft, Json));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM Rules"));
    }

    [Fact]
    public async Task OnePinnedExpressionDrivesBothEntryAndInFlowAndNeverTreatsUnknownAsFalse()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await EditorSchema(maker, optional: true);
        await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Checker });
        var pin = Pin(await PublishFragment(maker, checker, AmountExcept(0)));
        var draft = EntryDraft(host, Conditional(pin), root: Gate(pin, host.Checker));
        var rule = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", draft, Json));
        var id = rule.GetProperty("id").GetGuid();
        (await checker.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        object Input(object context) => new { code = "payment", schemaVersion = 1, context,
            resourceId = "invoice", resourceVersion = "1", actor = host.Maker.ToString("D") };
        using var unknown = await maker.PostAsJsonAsync("/api/approval-requests", Input(new { }));
        Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
        Assert.Contains("Unknown", await unknown.Content.ReadAsStringAsync());
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
        using var started = await maker.PostAsJsonAsync("/api/approval-requests", Input(new { amount = 5 }));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var view = await started.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"{id:N}/1/director", Assert.Single(view.GetProperty("activeStepIds").EnumerateArray()).GetString());
        Assert.Equal(1L, await host.Count("SELECT json_array_length(ManifestJson,'$.policies[0].plan.references') FROM ApprovalRequests"));
    }

    [Fact]
    public async Task EntryPinSurvivesRevisionsDraftSimulationPublicationAndRequestRestore()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await EditorSchema(maker, requiredInRule: true);
        await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Checker });
        var pin = await PublishFragment(maker, checker, AmountExcept(0));
        var entry = Conditional(Both(Pin(pin), Opposite(Opposite(AmountExcept(1)))));
        var rule = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", EntryDraft(host, entry), Json));
        var id = rule.GetProperty("id").GetGuid();
        await PublishFragment(maker, checker, AmountExcept(2), pin);
        var reopened = Assert.Single((await CriteriaResult(maker.GetAsync("/api/rules"))).EnumerateArray());
        var plan = JsonDocument.Parse(reopened.GetProperty("executionDocument").GetString()!).RootElement;
        Assert.Equal(1, plan.GetProperty("entry").GetProperty("expression").GetProperty("children")[0].GetProperty("version").GetInt32());
        var draft = await CriteriaResult(maker.PostAsJsonAsync("/api/simulate", new { code = "payment", schemaVersion = 1,
            context = new { amount = 2 }, draftId = id, draftVersion = 1, signers = new[] { host.Checker } }));
        Assert.True(draft.GetProperty("approved").GetBoolean());
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync("/api/simulate", new { code = "payment", schemaVersion = 1,
            context = new { amount = 2, unexpected = false }, draftId = id, draftVersion = 1, signers = new[] { host.Checker } }));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
        (await checker.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        var noMatch = await CriteriaResult(maker.PostAsJsonAsync("/api/simulate", new { code = "payment", schemaVersion = 1,
            context = new { amount = 0 }, signers = new[] { host.Checker } }));
        Assert.Equal("CriteriaNotMatched", noMatch.GetProperty("selection")[0].GetProperty("reason").GetString());
        using var created = await maker.PostAsJsonAsync("/api/approval-requests", new { code = "payment", schemaVersion = 1,
            context = new { amount = 2 }, resourceId = "invoice", resourceVersion = "1", actor = host.Maker.ToString("D") });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var view = await created.Content.ReadFromJsonAsync<JsonElement>();
        var restored = await CriteriaResult(maker.GetAsync("/api/approval-requests/" + view.GetProperty("id")));
        var trace = restored.GetProperty("snapshot").GetProperty("selection")[0].GetProperty("entryTrace");
        Assert.Equal("True", trace.EnumerateArray().Last().GetProperty("result").GetString());
    }
}
