using Approval;
using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Xunit;

public sealed partial class SecuredApiTests
{
    private const string Issuer = "https://identity.example.test";
    private const string Audience = "approval-api";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("test-only-signing-key-with-at-least-32-bytes!"));
    private static readonly System.Text.Json.JsonSerializerOptions Json = ApprovalJson.CreateOptions();

    private sealed class Host(string? postgres = null) : WebApplicationFactory<Program>
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        public string Cs => postgres ?? new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        public Guid A { get; } = Guid.NewGuid();
        public Guid B { get; } = Guid.NewGuid();
        public Guid Maker { get; } = Guid.NewGuid();
        public Guid Checker { get; } = Guid.NewGuid();
        public Guid Outsider { get; } = Guid.NewGuid();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Approval:Mode"] = "Secure", ["ConnectionStrings:Approval"] = Cs,
                ["Approval:DatabaseProvider"] = postgres is null ? "SQLite" : "PostgreSQL",
                ["Approval:Authority"] = Issuer, ["Approval:Issuer"] = Issuer,
                ["Approval:Audience"] = Audience, ["Approval:StudioClientId"] = "approval-studio"
            }));
            // Real JWT handler and signature/issuer/audience validation; replace
            // only discovery with local deterministic test metadata/signing key.
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
                {
                    var metadata = new OpenIdConnectConfiguration { Issuer = Issuer,
                        AuthorizationEndpoint = Issuer + "/authorize", TokenEndpoint = Issuer + "/token" };
                    metadata.SigningKeys.Add(Key);
                    o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                });
                services.PostConfigure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme, o =>
                {
                    var config = new OpenIdConnectConfiguration { Issuer = Issuer };
                    config.SigningKeys.Add(Key);
                    o.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(config);
                    o.TokenValidationParameters.IssuerSigningKey = Key;
                    o.TokenValidationParameters.ValidAlgorithms = [SecurityAlgorithms.HmacSha256];
                });
            });
        }

        public async Task Initialize()
        {
            using var start = CreateClient();
            foreach (var tenant in new[] { A, B })
                await Write("""INSERT INTO "SecurityTenants"("Id","Name") VALUES (@id,@id)""", ("@id", tenant.ToString("D")));
            foreach (var (id, subject) in new[] { (Maker, "maker"), (Checker, "checker"), (Outsider, "outsider") })
                await Write("""INSERT INTO "SecurityPrincipals"("Id","Issuer","Subject","Kind") VALUES (@id,@issuer,@subject,1)""",
                    ("@id", id.ToString("D")), ("@issuer", Issuer), ("@subject", subject));
            await Grant(Maker, A, Enum.GetValues<ApprovalPermission>());
            await Grant(Maker, B, Enum.GetValues<ApprovalPermission>());
            await Grant(Checker, A, [ApprovalPermission.ReadPolicy, ApprovalPermission.PublishPolicy,
                ApprovalPermission.RetirePolicy, ApprovalPermission.ReadRequest, ApprovalPermission.SignRequest, ApprovalPermission.RejectRequest]);
            await Grant(Outsider, A, [ApprovalPermission.ReadRequest, ApprovalPermission.SignRequest, ApprovalPermission.RejectRequest]);
        }

        private async Task Grant(Guid principal, Guid tenant, IEnumerable<ApprovalPermission> grants)
        {
            await Write("""INSERT INTO "SecurityMemberships"("TenantId","PrincipalId","Active") VALUES(@tenant,@id,1)""",
                ("@tenant", tenant.ToString("D")), ("@id", principal.ToString("D")));
            foreach (var grant in grants)
                await Write("""INSERT INTO "SecurityGrants"("TenantId","PrincipalId","Permission") VALUES(@tenant,@id,@permission)""",
                    ("@tenant", tenant.ToString("D")), ("@id", principal.ToString("D")), ("@permission", (int)grant));
        }

        public HttpClient Client(string? subject = null, Guid? tenant = null, string issuer = Issuer, string audience = Audience,
            SecurityKey? key = null)
        {
            var c = CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false, HandleCookies = false });
            if (subject is not null)
            {
                var token = new JwtSecurityToken(issuer, audience, [new Claim("sub", subject)],
                    DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
                    new SigningCredentials(key ?? Key, SecurityAlgorithms.HmacSha256));
                c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
            }
            if (tenant.HasValue) c.DefaultRequestHeaders.Add("X-Approval-Tenant", tenant.Value.ToString("D"));
            return c;
        }

        public async Task<long> Count(string sql)
        {
            await using var db = SecurityCatalogue.CreateConnection(Cs, postgres is not null);
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        public async Task Write(string sql, params (string Name, object Value)[] parameters)
        {
            await using var db = SecurityCatalogue.CreateConnection(Cs, postgres is not null);
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in parameters) SecurityCatalogue.AddParameter(cmd, name, value);
            await cmd.ExecuteNonQueryAsync();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing && postgres is null) File.Delete(path);
        }
    }

    [Fact]
    public async Task LegacyDraftRejectsVersionedCriteriaMarkersWithoutRejectingOtherExtensionFields()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        var schema = new Schema("compatibility", 1,
            [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [])]);
        (await maker.PostAsJsonAsync("/api/schemas", schema, Json)).EnsureSuccessStatusCode();
        (await maker.PutAsJsonAsync("/api/groups/reviewers", new[] { host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        var policy = new Policy("Legacy", 0, [], new Node(SignatureNodeType.User, host.Checker.ToString("D")));
        var input = new { code = schema.Code, schemaVersion = 1, policy, actor = host.Maker.ToString("D") };
        System.Text.Json.Nodes.JsonObject Draft() => JsonSerializer.SerializeToNode(input, Json)!.AsObject();
        System.Text.Json.Nodes.JsonNode Expression() => System.Text.Json.Nodes.JsonNode.Parse(
            """{"semanticsVersion":2,"mode":"conditional","expression":{"kind":"comparison","fieldKey":"amount","op":"GT","values":[100]}}""")!;
        var root = Draft();
        root["criteriaDefinition"] = Expression();
        var mixed = Draft();
        mixed["policy"]!.AsObject()["criteriaDefinition"] = Expression();
        var uppercase = Draft();
        uppercase["policy"]!.AsObject()["CRITERIASEMANTICSVERSION"] = 2;
        var direct = Draft();
        direct["policy"]!.AsObject().Remove("criteria");
        direct["policy"]!.AsObject()["semanticsVersion"] = 2;
        direct["policy"]!.AsObject()["mode"] = "unconditional";
        var nullMarker = Draft();
        nullMarker["criteriaSemanticsVersion"] = null;
        var duplicate = JsonSerializer.Serialize(input, Json).Insert(1, "\"PoLiCy\":{\"semanticsVersion\":2},");
        var payloads = new[] { root.ToJsonString(), mixed.ToJsonString(), uppercase.ToJsonString(),
            direct.ToJsonString(), nullMarker.ToJsonString(), duplicate };
        foreach (var payload in payloads)
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await maker.PostAsync("/api/rules", content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM Rules"));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));

        var legacy = Draft();
        legacy["clientNote"] = "Unrelated extension";
        legacy["policy"]!.AsObject()["clientNote"] = "Unrelated extension";
        using var legacyContent = new StringContent(legacy.ToJsonString(), Encoding.UTF8, "application/json");
        using var created = await maker.PostAsync("/api/rules", legacyContent);
        created.EnsureSuccessStatusCode();
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM Rules"));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }

    [Fact]
    public async Task NativeSqliteVersionIncludesCve20256965Fix()
    {
        await using var db = new SqliteConnection("Data Source=:memory:");
        await db.OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        var version = (string)(await command.ExecuteScalarAsync())!;
        Assert.True(Version.Parse(version) >= new Version(3, 50, 2), "Unsafe native SQLite version: " + version);
    }

    [Fact]
    public void MissingSecureIdentityConfigurationAndDemoProductionConnectionFailClosed()
    {
        using var host = new Host();
        using var missing = host.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Approval:Issuer"] = "" })));
        var missingError = Record.Exception(() => { using var client = missing.CreateClient(); });
        Assert.NotNull(missingError);
        Assert.Contains("Secure OIDC issuer", missingError.ToString());
        using var unsafeDemo = host.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) =>
            c.AddInMemoryCollection(new Dictionary<string, string?> { ["Approval:Mode"] = "Demo" })));
        var demoError = Record.Exception(() => { using var client = unsafeDemo.CreateClient(); });
        Assert.NotNull(demoError);
        Assert.Contains("production Approval is forbidden", demoError.ToString());
    }

    [Fact]
    public async Task ServicePrincipalHasOnlyItsExplicitTenantGrants()
    {
        using var host = new Host();
        await host.Initialize();
        var service = Guid.NewGuid();
        await host.Write("INSERT INTO SecurityPrincipals(Id,Issuer,Subject,Kind) VALUES($id,$issuer,$subject,$kind)",
            ("$id", service.ToString("D")), ("$issuer", Issuer), ("$subject", "integration-service"), ("$kind", (int)PrincipalKind.Service));
        await host.Write("INSERT INTO SecurityMemberships(TenantId,PrincipalId,Active) VALUES($tenant,$id,1)",
            ("$tenant", host.A.ToString("D")), ("$id", service.ToString("D")));
        await host.Write("INSERT INTO SecurityGrants(TenantId,PrincipalId,Permission) VALUES($tenant,$id,$permission)",
            ("$tenant", host.A.ToString("D")), ("$id", service.ToString("D")), ("$permission", (int)ApprovalPermission.ReadSchema));
        using var caller = host.Client("integration-service", host.A);
        Assert.Equal(HttpStatusCode.OK, (await caller.GetAsync("/api/schemas")).StatusCode);
        var session = await caller.GetFromJsonAsync<JsonElement>("/auth/session");
        Assert.Equal(service, session.GetProperty("principalId").GetGuid());
        Assert.Single(session.GetProperty("tenants").EnumerateArray());
        var schema = new Schema("service", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [])]);
        Assert.Equal(HttpStatusCode.Forbidden, (await caller.PostAsJsonAsync("/api/schemas", schema, Json)).StatusCode);
        using var wrongTenant = host.Client("integration-service", host.B);
        Assert.Equal(HttpStatusCode.Forbidden, (await wrongTenant.GetAsync("/api/schemas")).StatusCode);
    }

    [Fact]
    public async Task SecureHostRejectsAnonymousWrongTokenAndWrongTenant()
    {
        using var host = new Host();
        await host.Initialize();
        using var anonymous = host.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/schemas")).StatusCode);
        using var badIssuer = host.Client("maker", host.A, "https://wrong.example.test");
        Assert.Equal(HttpStatusCode.Unauthorized, (await badIssuer.GetAsync("/api/schemas")).StatusCode);
        using var badAudience = host.Client("maker", host.A, audience: "approval-studio");
        Assert.Equal(HttpStatusCode.Unauthorized, (await badAudience.GetAsync("/api/schemas")).StatusCode);
        using var badSignature = host.Client("maker", host.A, key: new SymmetricSecurityKey(new byte[64]));
        Assert.Equal(HttpStatusCode.Unauthorized, (await badSignature.GetAsync("/api/schemas")).StatusCode);
        using var unknown = host.Client("unregistered", host.A);
        Assert.Equal(HttpStatusCode.Forbidden, (await unknown.GetAsync("/api/schemas")).StatusCode);
        using var missingTenant = host.Client("maker");
        Assert.Equal(HttpStatusCode.Forbidden, (await missingTenant.GetAsync("/api/schemas")).StatusCode);
        using var wrongMembership = host.Client("checker", host.B);
        Assert.Equal(HttpStatusCode.Forbidden, (await wrongMembership.GetAsync("/api/rules")).StatusCode);
        using var valid = host.Client("maker", host.A);
        Assert.Empty((await valid.GetFromJsonAsync<JsonElement>("/api/schemas")).EnumerateArray());
        var session = await valid.GetFromJsonAsync<JsonElement>("/auth/session");
        Assert.Equal(host.Maker.ToString("D"), session.GetProperty("principalId").GetString());
        Assert.Equal(2, session.GetProperty("tenants").GetArrayLength());
        Assert.True(await host.Count("SELECT COUNT(*) FROM SecurityRefusals") >= 7);
    }

    [Fact]
    public async Task AuthenticatedPolicyAndRequestLifecyclePreservesScopeAndSeparation()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        using var outsider = host.Client("outsider", host.A);
        using var other = host.Client("maker", host.B);
        var schema = new Schema("invoice", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [])]);
        (await maker.PostAsJsonAsync("/api/schemas", schema, Json)).EnsureSuccessStatusCode();
        (await other.PostAsJsonAsync("/api/schemas", schema with { Fields = [new Field("amount", "Other", FieldKind.Number, [CriterionOperator.Between], [])] }, Json)).EnsureSuccessStatusCode();
        (await maker.PutAsJsonAsync("/api/groups/reviewers", new[] { host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        var policy = new Policy("Review", 0, [], new Node(SignatureNodeType.User, host.Checker.ToString("D")));
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.PostAsJsonAsync("/api/rules",
            new { code = schema.Code, schemaVersion = 1, policy, actor = host.Checker.ToString("D") }, Json)).StatusCode);
        var created = await maker.PostAsJsonAsync("/api/rules",
            new { code = schema.Code, schemaVersion = 1, policy, actor = host.Maker.ToString("D") }, Json);
        created.EnsureSuccessStatusCode();
        var draft = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = draft.GetProperty("id").GetGuid();
        var publish = $"/api/rules/{id}/1/publish";
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsJsonAsync(publish, new { name = host.Maker.ToString("D") })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await maker.PostAsJsonAsync(publish, new { name = host.Maker.ToString("D") })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync(publish, new { name = host.Outsider.ToString("D") })).StatusCode);
        (await checker.PostAsJsonAsync(publish, new { name = host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/api/rules")).EnumerateArray());
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM Rules WHERE Status='Published' AND MakerPrincipalId IS NOT NULL AND CheckerPrincipalId IS NOT NULL"));

        var input = new { code = schema.Code, schemaVersion = 1, context = new { amount = 5 },
            resourceId = "invoice-1", resourceVersion = "1", actor = host.Maker.ToString("D") };
        var start = await maker.PostAsJsonAsync("/api/approval-requests", input);
        start.EnsureSuccessStatusCode();
        var view = await start.Content.ReadFromJsonAsync<JsonElement>();
        var requestId = view.GetProperty("id").GetGuid();
        var snapshot = view.GetProperty("snapshot");
        Assert.Equal(1, snapshot.GetProperty("contextRevision").GetInt32());
        var origin = Assert.Single(snapshot.GetProperty("contextProvenance").EnumerateArray());
        Assert.Equal("amount", origin.GetProperty("key").GetString());
        Assert.Equal("AuthenticatedRequest", origin.GetProperty("source").GetString());
        Assert.Equal(host.Maker, origin.GetProperty("actor").GetGuid());
        Assert.Equal(view.GetProperty("events")[0].GetProperty("commandId").GetGuid(), origin.GetProperty("commandId").GetGuid());
        Assert.Empty(view.GetProperty("workflowStates").EnumerateArray());
        var url = $"/api/approval-requests/{requestId}";
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);
        var cmdUrl = url + "/commands";
        Assert.Equal(HttpStatusCode.NotFound, (await other.PostAsJsonAsync(cmdUrl,
            new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "sign", actor = host.Maker.ToString("D") })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync(cmdUrl,
            new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "reject", actor = host.Outsider.ToString("D") })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync(cmdUrl,
            new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "sign", actor = host.Checker.ToString("D") })).StatusCode);
        foreach (var action in new[] { "cancel", "expire" })
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.PostAsJsonAsync(cmdUrl,
                new { commandId = Guid.NewGuid(), expectedVersion = 1, action, actor = host.Outsider.ToString("D") })).StatusCode);
        var signed = await checker.PostAsJsonAsync(cmdUrl,
            new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "sign", actor = host.Checker.ToString("D") });
        signed.EnsureSuccessStatusCode();
        var completed = await signed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Approved", completed.GetProperty("status").GetString());
        Assert.Equal(1, completed.GetProperty("events")[1].GetProperty("contextRevision").GetInt32());
        Assert.Equal(origin.GetRawText(), completed.GetProperty("snapshot").GetProperty("contextProvenance")[0].GetRawText());

        var simulation = await maker.PostAsJsonAsync("/api/simulate", new { code = schema.Code, schemaVersion = 1,
            context = new { amount = 5 }, signers = new[] { host.Checker.ToString("D") } });
        simulation.EnsureSuccessStatusCode();
        Assert.True((await simulation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approved").GetBoolean());
        var foreignSimulation = await other.PostAsJsonAsync("/api/simulate", new { code = schema.Code, schemaVersion = 1,
            context = new { amount = 5 }, signers = new[] { host.Checker.ToString("D") } });
        foreignSimulation.EnsureSuccessStatusCode();
        Assert.False((await foreignSimulation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("approved").GetBoolean());
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));

        // The persistent regression catalogue and its results are tenant-scoped;
        // simulated signers cannot create operational requests or signatures.
        var testInput = new { code = schema.Code, schemaVersion = 1, context = new { amount = 5 }, signers = new[] { host.Checker.ToString("D") } };
        var savedTest = await maker.PostAsJsonAsync("/api/test-cases", new { name = "isolated case", suite = "security", input = testInput, expectedApproved = true });
        savedTest.EnsureSuccessStatusCode();
        var runs = await maker.PostAsJsonAsync("/api/test-executions", new { suite = "security" });
        runs.EnsureSuccessStatusCode();
        Assert.True(Assert.Single((await runs.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()).GetProperty("passed").GetBoolean());
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/api/test-cases")).EnumerateArray());
        Assert.Empty((await other.GetFromJsonAsync<JsonElement>("/api/test-executions")).EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync("/api/test-cases")).StatusCode);
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
        await host.Write("DELETE FROM SecurityGrants WHERE TenantId=$tenant AND PrincipalId=$principal AND Permission=$permission",
            ("$tenant", host.A.ToString("D")), ("$principal", host.Checker.ToString("D")), ("$permission", (int)ApprovalPermission.RetirePolicy));
        Assert.Equal(HttpStatusCode.Forbidden, (await checker.PostAsJsonAsync($"/api/rules/{id}/1/retire",
            new { name = host.Checker.ToString("D") })).StatusCode);
        (await maker.PostAsJsonAsync($"/api/rules/{id}/1/retire", new { name = host.Maker.ToString("D") })).EnsureSuccessStatusCode();
        Assert.True(await host.Count("SELECT COUNT(*) FROM Audit WHERE ActorPrincipalId IS NOT NULL") >= 6);
        Assert.True(await host.Count("SELECT COUNT(*) FROM SecurityRefusals") >= 6);
        var ownAudit = (await maker.GetFromJsonAsync<JsonElement>("/api/audit")).EnumerateArray().ToArray();
        Assert.Contains(ownAudit, a => a.GetProperty("actorPrincipalId").GetGuid() == host.Checker && a.TryGetProperty("ruleId", out var auditedRule) && auditedRule.ValueKind == JsonValueKind.String && auditedRule.GetGuid() == id);
        var otherAudit = (await other.GetFromJsonAsync<JsonElement>("/api/audit")).EnumerateArray().ToArray();
        Assert.Single(otherAudit); // only B's schema creation
        Assert.Equal(host.Maker, otherAudit[0].GetProperty("actorPrincipalId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync("/api/audit")).StatusCode);
        await host.Write("UPDATE SecurityMemberships SET Active=0 WHERE TenantId=$tenant AND PrincipalId=$principal",
            ("$tenant", host.A.ToString("D")), ("$principal", host.Checker.ToString("D")));
        Assert.Equal(HttpStatusCode.Forbidden, (await checker.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task HistoricalActorTextCannotGrantAuthorityAndReauthoringPreservesVersions()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        var schema = new Schema("historical", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [])]);
        (await maker.PostAsJsonAsync("/api/schemas", schema, Json)).EnsureSuccessStatusCode();
        (await maker.PutAsJsonAsync("/api/groups/reviewers", new[] { host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        var policy = new Policy("Review", 0, [], new Node(SignatureNodeType.User, host.Checker.ToString("D")));
        var draft = await maker.PostAsJsonAsync("/api/rules", new { code = schema.Code, schemaVersion = 1, policy, actor = host.Maker.ToString("D") }, Json);
        draft.EnsureSuccessStatusCode();
        var id = (await draft.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        // Mimic migration preservation: text looks like a canonical ID, but
        // authenticated provenance was not available at the time of creation.
        await host.Write("UPDATE Rules SET MakerPrincipalId=NULL");
        Assert.Equal(HttpStatusCode.Forbidden, (await checker.PostAsJsonAsync($"/api/rules/{id}/1/publish",
            new { name = host.Checker.ToString("D") })).StatusCode);
        await host.Write("UPDATE Rules SET Status='Published',Checker=$checker", ("$checker", host.Checker.ToString("D")));
        var input = new { code = schema.Code, schemaVersion = 1, context = new { amount = 5 }, resourceId = "historical-1", resourceVersion = "1", actor = host.Maker.ToString("D") };
        Assert.Equal(HttpStatusCode.Conflict, (await maker.PostAsJsonAsync("/api/approval-requests", input)).StatusCode);
        var revision = await maker.PostAsJsonAsync("/api/rules", new { id, code = schema.Code, schemaVersion = 1, policy, actor = host.Maker.ToString("D") }, Json);
        revision.EnsureSuccessStatusCode();
        Assert.Equal(2, (await revision.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32());
        (await checker.PostAsJsonAsync($"/api/rules/{id}/2/publish", new { name = host.Checker.ToString("D") })).EnsureSuccessStatusCode();
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM Rules WHERE Status='Superseded' AND MakerPrincipalId IS NULL"));
        var start = await maker.PostAsJsonAsync("/api/approval-requests", input);
        start.EnsureSuccessStatusCode();
        var requestId = (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await host.Write("UPDATE ApprovalRequests SET TrustedIdentity=0");
        var url = $"/api/approval-requests/{requestId}";
        Assert.Equal(HttpStatusCode.OK, (await checker.GetAsync(url)).StatusCode);
        var restored = await checker.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal("Legacy", restored.GetProperty("snapshot").GetProperty("contextProvenance")[0].GetProperty("source").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await checker.PostAsJsonAsync(url + "/commands",
            new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "sign", actor = host.Checker.ToString("D") })).StatusCode);
    }

    [Fact]
    public async Task ClassicBookmarksOpenOnlyStudioAndLeaveSecureApiAuthorizationIntact()
    {
        using var host = new Host();
        await host.Initialize();
        using var browser = host.Client();
        const string query = "?legacy=1&returnUrl=https%3A%2F%2Fexample.org";
        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
        {
            using var response = await browser.SendAsync(new HttpRequestMessage(method, "/index.html" + query));
            Assert.Equal(HttpStatusCode.PermanentRedirect, response.StatusCode);
            Assert.Equal("/studio.html" + query, response.Headers.Location?.OriginalString);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
        var studio = await browser.GetStringAsync("/studio.html");
        Assert.Contains("id='studioNav'", studio);
        Assert.Equal(studio, await browser.GetStringAsync("/"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await browser.PostAsync("/index.html", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/missing.html")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/rules")).StatusCode);
    }

    [Fact]
    public async Task StudioLoginChallengesConfiguredIssuerUsingAuthorizationCodeAndPkce()
    {
        using var host = new Host();
        await host.Initialize();
        using var browser = host.Client();
        var result = await browser.GetAsync("/auth/login");
        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        var location = result.Headers.Location!;
        Assert.Equal(Issuer + "/authorize", location.GetLeftPart(UriPartial.Path));
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
        Assert.Equal("approval-studio", query["client_id"].ToString());
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.NotEmpty(query["code_challenge"].ToString());
        Assert.NotEmpty(query["state"].ToString());
    }

    [Fact]
    public async Task CookieCommandsRequireAntiforgeryEvenForAnAuthenticatedPrincipal()
    {
        using var host = new Host();
        await host.Initialize();
        using var cookie = host.Client(tenant: host.A);
        var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var options = host.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        var identity = new ClaimsIdentity([new Claim("approval:issuer", Issuer), new Claim("approval:subject", "maker")], scheme);
        var ticket = options.TicketDataFormat.Protect(new AuthenticationTicket(new ClaimsPrincipal(identity),
            new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(5) }, scheme));
        cookie.DefaultRequestHeaders.Add("Cookie", options.Cookie.Name + "=" + ticket);
        Assert.Equal(HttpStatusCode.OK, (await cookie.GetAsync("/api/schemas")).StatusCode);
        var schema = new Schema("forged", 1, []);
        Assert.Equal(HttpStatusCode.Forbidden, (await cookie.PostAsJsonAsync("/api/schemas", schema, Json)).StatusCode);
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM Schemas"));
        var session = await cookie.GetAsync("/auth/session");
        session.EnsureSuccessStatusCode();
        var csrf = (await session.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("csrf").GetString()!;
        var csrfCookie = session.Headers.GetValues("Set-Cookie").Single(h => h.StartsWith("__Host-Approval-CSRF=", StringComparison.Ordinal)).Split(';')[0];
        cookie.DefaultRequestHeaders.Remove("Cookie");
        cookie.DefaultRequestHeaders.Add("Cookie", options.Cookie.Name + "=" + ticket + "; " + csrfCookie);
        cookie.DefaultRequestHeaders.Add("X-Approval-CSRF", csrf);
        var validSchema = new Schema("authenticated", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Between], [])]);
        (await cookie.PostAsJsonAsync("/api/schemas", validSchema, Json)).EnsureSuccessStatusCode();
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM Schemas"));
    }
}
