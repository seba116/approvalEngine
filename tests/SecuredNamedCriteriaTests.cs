using Approval;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class SecuredApiTests
{
    private const string CriteriaApi = "/api/criteria";

    private static object AmountExcept(decimal amount) =>
        new { kind = "comparison", fieldKey = "amount", op = "NE", values = new[] { amount } };

    private static object Pin(Guid definitionId, int version = 1) =>
        new { kind = "reference", definitionId, version };

    private static object Conditional(object expression) =>
        new { semanticsVersion = 2, mode = "conditional", expression };

    private static object CriteriaDraft(object expression, Guid? id = null, string name = "Nonzero") =>
        id is null
            ? new { name, schemaCode = "payment", schemaVersion = 1, document = Conditional(expression) }
            : new { definitionId = id.Value, name, schemaCode = "payment", schemaVersion = 1, document = Conditional(expression) };

    private static object CriteriaConsumer(object expression, int schemaVersion = 1,
        string schemaCode = "payment", string usage = "entry") =>
        new { schemaCode, schemaVersion, usage, document = Conditional(expression) };

    private static object CriteriaPermissions(string schemaCode, int schemaVersion, params string[] operators) =>
        new { schemaCode, schemaVersion, permissions = new { amount = operators } };

    private static async Task ExpectCriteria(HttpStatusCode expected, Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(expected, response.StatusCode);
    }

    private static async Task<JsonElement> CriteriaResult(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task RegisterCriteriaSchema(HttpClient maker, int version = 1,
        string code = "payment", bool allowNe = true)
    {
        var schema = new Schema(code, version,
            [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Eq], [])]);
        using var registration = await maker.PostAsJsonAsync("/api/schemas", schema, Json);
        registration.EnsureSuccessStatusCode();
        var permissions = CriteriaPermissions(code, version, allowNe ? ["EQ", "NE"] : ["EQ"]);
        await ExpectCriteria(HttpStatusCode.NoContent, maker.PutAsJsonAsync(CriteriaApi + "/permissions", permissions));
    }

    [Fact]
    public async Task NamedCriteriaDemandPermissionsAndSeparateMakerFromChecker()
    {
        using var host = new Host();
        await host.Initialize();
        using var anonymous = host.Client();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        using var outsider = host.Client("outsider", host.A);
        await ExpectCriteria(HttpStatusCode.Unauthorized, anonymous.GetAsync(CriteriaApi));
        await RegisterCriteriaSchema(maker);
        var permissions = CriteriaPermissions("payment", 1, "EQ");
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.PutAsJsonAsync(CriteriaApi + "/permissions", permissions));
        await ExpectCriteria(HttpStatusCode.Conflict, maker.PutAsJsonAsync(CriteriaApi + "/permissions", permissions));
        var draft = CriteriaDraft(AmountExcept(0));
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.PostAsJsonAsync(CriteriaApi + "/drafts", draft));
        var created = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", draft));
        var id = created.GetProperty("definitionId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(1, created.GetProperty("version").GetInt32());
        Assert.Equal("Draft", created.GetProperty("status").GetString());
        Assert.Equal(host.Maker, created.GetProperty("makerPrincipalId").GetGuid());
        var path = $"{CriteriaApi}/{id}/1";
        await ExpectCriteria(HttpStatusCode.Forbidden, outsider.GetAsync(CriteriaApi));
        await ExpectCriteria(HttpStatusCode.Forbidden, outsider.GetAsync(path));
        await ExpectCriteria(HttpStatusCode.Forbidden, outsider.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(id))));
        await ExpectCriteria(HttpStatusCode.Forbidden, outsider.PostAsync(path + "/publish", null));
        await ExpectCriteria(HttpStatusCode.Forbidden, maker.PostAsync(path + "/publish", null));
        var pending = await CriteriaResult(checker.GetAsync(path));
        Assert.Equal("Draft", pending.GetProperty("status").GetString());
        var published = await CriteriaResult(checker.PostAsync(path + "/publish", null));
        Assert.Equal("Published", published.GetProperty("status").GetString());
        Assert.Equal(host.Checker, published.GetProperty("checkerPrincipalId").GetGuid());
        await ExpectCriteria(HttpStatusCode.Conflict, checker.PostAsync(path + "/publish", null));
        var summary = Assert.Single((await CriteriaResult(checker.GetAsync(CriteriaApi))).EnumerateArray());
        Assert.Equal(id, summary.GetProperty("definitionId").GetGuid());
        Assert.Equal("Nonzero", summary.GetProperty("name").GetString());
        var events = (await CriteriaResult(maker.GetAsync("/api/audit"))).EnumerateArray()
            .Where(e => e.GetProperty("event").GetString()!.Contains("Criteria", StringComparison.Ordinal))
            .Select(e => e.GetProperty("actorPrincipalId").GetGuid()).ToArray();
        Assert.Contains(host.Maker, events);
        Assert.Contains(host.Checker, events);
    }

    [Fact]
    public async Task NamedCriteriaNeverCrossTenantBoundariesEvenForTheSameMakerAndSchema()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        using var other = host.Client("maker", host.B);
        await RegisterCriteriaSchema(maker);
        await RegisterCriteriaSchema(other);
        var created = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(0))));
        var id = created.GetProperty("definitionId").GetGuid();
        var path = $"{CriteriaApi}/{id}/1";
        await ExpectCriteria(HttpStatusCode.NotFound, other.PostAsync(path + "/publish", null));
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsync(path + "/publish", null));
        await ExpectCriteria(HttpStatusCode.NotFound, other.GetAsync(path));
        Assert.Empty((await CriteriaResult(other.GetAsync(CriteriaApi))).EnumerateArray());
        await ExpectCriteria(HttpStatusCode.BadRequest, other.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(id))));
        await ExpectCriteria(HttpStatusCode.BadRequest, other.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(Pin(id))));
        var audit = (await CriteriaResult(other.GetAsync("/api/audit"))).EnumerateArray();
        Assert.DoesNotContain(audit, e => e.GetProperty("actorPrincipalId").GetGuid() == host.Checker);
    }

    [Fact]
    public async Task PublishedLinksKeepTheirPinnedVersionAndTraceAfterNewPublication()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        var first = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(0.00m))));
        var id = first.GetProperty("definitionId").GetGuid();
        var linked = CriteriaDraft(new { kind = "not", child = Pin(id) }, name: "Zero");
        await ExpectCriteria(HttpStatusCode.BadRequest, checker.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(id))));
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(CriteriaApi + "/drafts", linked));
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsync($"{CriteriaApi}/{id}/1/publish", null));
        var dependent = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", linked));
        var linkedId = dependent.GetProperty("definitionId").GetGuid();
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsync($"{CriteriaApi}/{linkedId}/1/publish", null));
        var revision = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(5), id)));
        Assert.Equal(id, revision.GetProperty("definitionId").GetGuid());
        Assert.Equal(2, revision.GetProperty("version").GetInt32());
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsync($"{CriteriaApi}/{id}/2/publish", null));

        var historical = await CriteriaResult(checker.GetAsync($"{CriteriaApi}/{id}/1"));
        Assert.Equal("Published", historical.GetProperty("status").GetString());
        Assert.Equal("0.00", historical.GetProperty("document").GetProperty("expression").GetProperty("values")[0].GetRawText());
        var linkedVersion = await CriteriaResult(checker.GetAsync($"{CriteriaApi}/{linkedId}/1"));
        var originalPin = linkedVersion.GetProperty("document").GetProperty("expression").GetProperty("child");
        Assert.Equal(id, originalPin.GetProperty("definitionId").GetGuid());
        Assert.Equal(1, originalPin.GetProperty("version").GetInt32());
        var resolved = await CriteriaResult(checker.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(linkedId))));
        var expression = resolved.GetProperty("document").GetProperty("expression");
        Assert.Equal("not", expression.GetProperty("kind").GetString());
        Assert.Equal("NE", expression.GetProperty("child").GetProperty("op").GetString());
        Assert.Equal("0.00", expression.GetProperty("child").GetProperty("values")[0].GetRawText());
        var uses = resolved.GetProperty("references").EnumerateArray().ToArray();
        Assert.Equal([linkedId, id], uses.Select(x => x.GetProperty("definitionId").GetGuid()));
        Assert.Equal(["$/expression", "$/expression/child"], uses.Select(x => x.GetProperty("path").GetString()));
        Assert.All(uses, x => Assert.Equal(1, x.GetProperty("version").GetInt32()));
        var latest = await CriteriaResult(checker.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(id, 2))));
        Assert.Equal(5m, latest.GetProperty("document").GetProperty("expression").GetProperty("values")[0].GetDecimal());
        await ExpectCriteria(HttpStatusCode.BadRequest, checker.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(id, 3))));
    }

    [Fact]
    public async Task PublishedVersionStillResolvesAfterSecureHostRestart()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        var first = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(12))));
        var id = first.GetProperty("definitionId").GetGuid();
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsync($"{CriteriaApi}/{id}/1/publish", null));

        // A separate application and service provider use the same SQLite file.
        using var second = host.WithWebHostBuilder(_ => { });
        using var reader = second.CreateClient();
        reader.DefaultRequestHeaders.Authorization = checker.DefaultRequestHeaders.Authorization;
        reader.DefaultRequestHeaders.Add("X-Approval-Tenant", host.A.ToString("D"));
        var result = await CriteriaResult(reader.PostAsJsonAsync(CriteriaApi + "/resolve", CriteriaConsumer(Pin(id))));
        Assert.Equal(12, result.GetProperty("document").GetProperty("expression").GetProperty("values")[0].GetInt32());
        Assert.Equal(id, Assert.Single(result.GetProperty("references").EnumerateArray()).GetProperty("definitionId").GetGuid());
    }

    [Fact]
    public async Task NamedCriteriaUseTheExactConsumingSchemaAndExplicitOperatorPermissions()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        await RegisterCriteriaSchema(maker, 2, allowNe: false);
        await RegisterCriteriaSchema(maker, 3);
        await RegisterCriteriaSchema(maker, code: "credit");
        var draft = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(0))));
        var id = draft.GetProperty("definitionId").GetGuid();
        await ExpectCriteria(HttpStatusCode.OK, checker.PostAsync($"{CriteriaApi}/{id}/1/publish", null));
        var path = CriteriaApi + "/resolve";
        await ExpectCriteria(HttpStatusCode.BadRequest, checker.PostAsJsonAsync(path, CriteriaConsumer(Pin(id), 2)));
        await ExpectCriteria(HttpStatusCode.BadRequest, checker.PostAsJsonAsync(path, CriteriaConsumer(Pin(id), schemaCode: "credit")));
        var result = await CriteriaResult(checker.PostAsJsonAsync(path, CriteriaConsumer(Pin(id), 3, usage: "inFlow")));
        var use = Assert.Single(result.GetProperty("references").EnumerateArray());
        Assert.Equal(1, use.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("Nonzero", use.GetProperty("name").GetString());
    }

    [Fact]
    public async Task OnlyValidConditionalV2DocumentsCanCreateNamedCriteria()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await RegisterCriteriaSchema(maker);
        object[] invalid =
        [
            new { semanticsVersion = 1, criteria = Array.Empty<object>() },
            new { semanticsVersion = 2, mode = "unconditional" },
            Conditional(new { kind = "and", children = Array.Empty<object>() }),
            Conditional(new { kind = "reference", definitionId = Guid.NewGuid() }),
            Conditional(new { kind = "comparison", fieldKey = "amount", op = "GT", values = new[] { 0 } }),
            Conditional(new { kind = "comparison", fieldKey = "amount", op = "EQ", values = new[] { "0" } }),
            Conditional(new { kind = "comparison", fieldKey = "amount", op = "EQ", values = new[] { 0 }, extra = true }),
            JsonSerializer.Deserialize<JsonElement>("""{"semanticsVersion":2,"semanticsVersion":2,"mode":"conditional","expression":{"kind":"comparison","fieldKey":"amount","op":"EQ","values":[0]}}""")
        ];
        foreach (var document in invalid)
            await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(CriteriaApi + "/drafts",
                new { name = "Invalid", schemaCode = "payment", schemaVersion = 1, document }));
        Assert.Empty((await CriteriaResult(maker.GetAsync(CriteriaApi))).EnumerateArray());
    }

    [Fact]
    public async Task PermissionsRejectAmbiguityAndFreezeOnlyTheConfiguredVersion()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        var schema = new Schema("payment", 1,
            [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Eq], []),
             new Field("priority", "Priority", FieldKind.Boolean, [CriterionOperator.Eq], [])]);
        await ExpectCriteria(HttpStatusCode.OK, maker.PostAsJsonAsync("/api/schemas", schema, Json));
        var path = CriteriaApi + "/permissions";
        var query = path + "?schemaCode=payment&schemaVersion=1";
        foreach (var fields in new[]
        {
            """{"amount":["EQ"],"amount":["NE"]}""", """{"amount":["EQ","EQ"]}""", """{"amount":[]}""",
            """{"amount":["eq"]}""", """{"unknown":["EQ"]}""", """{"priority":["GT"]}""", "{}"
        })
        {
            var json = """{"schemaCode":"payment","schemaVersion":1,"permissions":""" + fields + "}";
            using var input = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            await ExpectCriteria(HttpStatusCode.BadRequest, maker.PutAsync(path, input));
        }
        await ExpectCriteria(HttpStatusCode.NotFound, maker.GetAsync(query));
        await ExpectCriteria(HttpStatusCode.NoContent, maker.PutAsJsonAsync(path, CriteriaPermissions("payment", 1, "NE")));
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.GetAsync(query));
        var actual = (await CriteriaResult(maker.GetAsync(query))).GetProperty("permissions");
        Assert.Equal("NE", Assert.Single(actual.GetProperty("amount").EnumerateArray()).GetString());
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PutAsJsonAsync("/api/schemas", schema with { Fields = [] }, Json));
        await ExpectCriteria(HttpStatusCode.OK, maker.PostAsJsonAsync("/api/schemas", schema with { Version = 2 }, Json));
        await ExpectCriteria(HttpStatusCode.OK, maker.PutAsJsonAsync("/api/schemas", schema with { Version = 2, Fields = [] }, Json));
    }

    [Fact]
    public async Task DuplicateDocumentsAndActorOverridesCannotCreateDrafts()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await RegisterCriteriaSchema(maker);
        var draft = JsonSerializer.Serialize(CriteriaDraft(AmountExcept(1)));
        foreach (var extra in new[] { "\"document\":{},", "\"name\":\"other\",", "\"actor\":\"checker\"," })
        {
            using var input = new StringContent(draft.Insert(1, extra), System.Text.Encoding.UTF8, "application/json");
            await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsync(CriteriaApi + "/drafts", input));
        }
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM NamedCriteriaVersions"));
    }

    [Fact]
    public async Task PublicationRechecksStoredDependenciesBeforeChangingStateOrAuditing()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        var draft = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(0))));
        var id = draft.GetProperty("definitionId").GetGuid();
        var count = await host.Count("SELECT COUNT(*) FROM Audit");
        // Simulate a corrupt stored graph. A new publication must not certify a self-reference.
        await host.Write("UPDATE NamedCriteriaVersions SET Document=$doc", ("$doc", JsonSerializer.Serialize(Conditional(Pin(id)))));
        await ExpectCriteria(HttpStatusCode.BadRequest, checker.PostAsync($"{CriteriaApi}/{id}/1/publish", null));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM NamedCriteriaVersions WHERE CheckerPrincipalId IS NOT NULL"));
        Assert.Equal(count, await host.Count("SELECT COUNT(*) FROM Audit"));
    }
}
