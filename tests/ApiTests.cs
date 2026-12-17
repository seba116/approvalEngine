using Approval.Application;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Approval;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public class ApiTests
{
    sealed class Host : WebApplicationFactory<Program>
    {
        readonly string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(
                new Dictionary<string, string?> { { "Approval:Mode", "Demo" }, { "ConnectionStrings:DemoApproval", "Data Source=" + path + ";Pooling=False" } }));
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
                File.Delete(path);
        }
    }

    static async Task<JsonElement> Sim(HttpClient c, string code, object context, params string[] signers)
    {
        var r = await c.PostAsJsonAsync("/api/simulate", new { code, schemaVersion = 1, context, signers });
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task WorkflowStateAndContextRevisionFollowTheSameStepAcrossReplayAndLiveCommands()
    {
        using var host = new Host();
        using var client = host.CreateClient();
        var saved = await client.PostAsJsonAsync("/api/rules", new
        {
            code = "PAYMENT_VALIDATION", schemaVersion = 1, actor = "Maker",
            policy = new { name = "Review", priority = 100, criteria = new[] {
                new { key = "amount", op = "BETWEEN", values = new[] { 0, 1000 } }
            } },
            workflow = new[] { new { id = "review", position = 0, type = "Approval",
                requirement = new { type = "USER", target = "Alice" } } }
        });
        saved.EnsureSuccessStatusCode();
        var id = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = "Checker" })).EnsureSuccessStatusCode();
        var input = new { code = "PAYMENT_VALIDATION", schemaVersion = 1, actor = "Maker",
            context = new { amount = 100, currency = "EUR" }, resourceId = "invoice-1", resourceVersion = "1" };
        var created = await client.PostAsJsonAsync("/api/approval-requests", input);
        created.EnsureSuccessStatusCode();
        var initial = await created.Content.ReadFromJsonAsync<JsonElement>();
        var step = Assert.Single(initial.GetProperty("workflowStates").EnumerateArray());
        var stepId = Assert.Single(initial.GetProperty("activeStepIds").EnumerateArray()).GetString();
        Assert.Equal(stepId, step.GetProperty("id").GetString());
        Assert.Equal("Active", step.GetProperty("phase").GetString());
        Assert.Equal("NotApplicable", step.GetProperty("selection").GetString());
        var command = new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "sign", actor = "Alice", stepId };
        var simulation = await client.PostAsJsonAsync("/api/approval-simulations", new { input, commands = new[] { command } });
        simulation.EnsureSuccessStatusCode();
        var preview = await simulation.Content.ReadFromJsonAsync<JsonElement>();
        var requestId = initial.GetProperty("id").GetGuid();
        var signed = await client.PostAsJsonAsync($"/api/approval-requests/{requestId}/commands", command);
        signed.EnsureSuccessStatusCode();
        var final = await signed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Approved", final.GetProperty("status").GetString());
        Assert.Empty(final.GetProperty("activeStepIds").EnumerateArray());
        Assert.Equal("StructurallyComplete", final.GetProperty("workflowStates")[0].GetProperty("phase").GetString());
        Assert.Equal(preview.GetProperty("workflowStates").GetRawText(), final.GetProperty("workflowStates").GetRawText());
        Assert.Equal("Simulation", preview.GetProperty("snapshot").GetProperty("contextProvenance")[0].GetProperty("source").GetString());
        Assert.Equal("DemoRequest", final.GetProperty("snapshot").GetProperty("contextProvenance")[0].GetProperty("source").GetString());
        Assert.All(final.GetProperty("events").EnumerateArray(), e => Assert.Equal(1, e.GetProperty("contextRevision").GetInt32()));
    }

    [Fact]
    public async Task HighValuePaymentCannotFallBack()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var r = await Sim(c, "PAYMENT_VALIDATION", new { amount = 150000, currency = "EUR" }, "John");
        Assert.False(r.GetProperty("approved").GetBoolean());
        Assert.Equal(20, r.GetProperty("selected")[0].GetProperty("priority").GetInt32());
    }

    [Fact]
    public async Task HighValueAlternativeWorks()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var r = await Sim(c, "PAYMENT_VALIDATION", new { amount = 150000, currency = "EUR" }, "John", "Alice", "Bob");
        Assert.True(r.GetProperty("approved").GetBoolean());
    }

    [Fact]
    public async Task BoundaryUsesStandardRule()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var r = await Sim(c, "PAYMENT_VALIDATION", new { amount = 100000, currency = "EUR" }, "John");
        Assert.True(r.GetProperty("approved").GetBoolean());
        Assert.Equal(0, r.GetProperty("selected")[0].GetProperty("priority").GetInt32());
    }

    [Fact]
    public async Task UnsupportedCurrencyHasNoRule()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var r = await Sim(c, "PAYMENT_VALIDATION", new { amount = 150000, currency = "USD" }, "John", "Sarah");
        Assert.False(r.GetProperty("approved").GetBoolean());
        Assert.Equal(0, r.GetProperty("selected").GetArrayLength());
    }

    [Fact]
    public async Task DocumentRequiresDistinctLegalSigner()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var ctx = new
        {
            documentType = "CONTRACT",
            contractValue = 750000,
            legalReview = true
        };
        Assert.False((await Sim(c, "DOCUMENT_SIGNATURE", ctx, "John", "David")).GetProperty("approved").GetBoolean());
        Assert.True((await Sim(c, "DOCUMENT_SIGNATURE", ctx, "John", "David", "Emma")).GetProperty("approved").GetBoolean());
    }

    [Fact]
    public async Task MissingContextRejected()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var r = await c.PostAsJsonAsync("/api/simulate", new { code = "PAYMENT_VALIDATION", schemaVersion = 1, context = new { currency = "EUR" }, signers = new[] { "John" } });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
    }

    [Fact]
    public async Task NumericContextRejectsQuotedNumbers()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var result = await c.PostAsJsonAsync("/api/simulate", new
        {
            code = "PAYMENT_VALIDATION",
            schemaVersion = 1,
            context = new { amount = "150000", currency = "EUR" },
            signers = new[] { "John", "Sarah" }
        });

        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Contains("Invalid context type: amount", await result.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DemoCannotReadOrConfigureTheSecureCriteriaCatalog()
    {
        using var host = new Host();
        using var client = host.CreateClient();
        using var list = await client.GetAsync("/api/criteria");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        using var configure = await client.PutAsJsonAsync("/api/criteria/permissions", new
        {
            schemaCode = "PAYMENT_VALIDATION", schemaVersion = 1, permissions = new { amount = new[] { "EQ" } }
        });
        Assert.Equal(HttpStatusCode.Forbidden, configure.StatusCode);
    }

    [Fact]
    public async Task DemoOffersTypedInlineOperatorsWithoutChangingTheLegacySchema()
    {
        using var host = new Host();
        using var client = host.CreateClient();
        const string permissions = "/api/criteria/permissions?schemaVersion=1&schemaCode=";
        var payment = await client.GetFromJsonAsync<JsonElement>(permissions + "PAYMENT_VALIDATION");
        Assert.Contains(payment.GetProperty("permissions").GetProperty("amount").EnumerateArray(), op => op.GetString() == "GT");
        var document = await client.GetFromJsonAsync<JsonElement>(permissions + "DOCUMENT_SIGNATURE");
        Assert.Equal(new[] { "EQ", "IN", "NE", "NOT_IN" }, document.GetProperty("permissions")
            .GetProperty("legalReview").EnumerateArray().Select(op => op.GetString()).Order(StringComparer.Ordinal));
        var invalid = await client.PostAsJsonAsync("/api/criteria/resolve", new {
            schemaCode = "DOCUMENT_SIGNATURE", schemaVersion = 1, usage = "inFlow",
            document = new { semanticsVersion = 2, mode = "conditional",
                expression = new { kind = "comparison", fieldKey = "legalReview", op = "GT", values = new[] { false } } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var schemas = await client.GetFromJsonAsync<Schema[]>("/api/schemas", ApprovalJson.CreateOptions());
        var schema = schemas!.Single(s => s.Code == "PAYMENT_VALIDATION");
        Assert.Equal(new[] { CriterionOperator.Between }, schema.Fields.Single(f => f.Key == "amount").Operators);
        (await client.PutAsJsonAsync("/api/schemas", schema, ApprovalJson.CreateOptions())).EnsureSuccessStatusCode();
    }

    static string DemoRoute(object condition)
    {
        object Step(string id, string target) =>
            new { id, type = "Approval", requirement = new { type = "N_OF", target, n = 1 } };
        var root = new { id = "gate", type = "Decision", decision = new {
            mode = "FirstMatch",
            branches = new[] { new { condition, workflow = Step("executive", "CEO") } },
            onNoMatch = new { kind = "Workflow", workflow = Step("standard", "Treasury") }
        }};
        return JsonSerializer.Serialize(new { version = 1, root });
    }

    [Fact]
    public async Task DemoRejectsNamedReferencesInTheEditorAndExecutionPlan()
    {
        using var host = new Host();
        using var client = host.CreateClient();
        var document = new { semanticsVersion = 2, mode = "conditional",
            expression = new { kind = "reference", definitionId = Guid.NewGuid(), version = 1 } };
        var editor = new { schemaCode = "PAYMENT_VALIDATION", schemaVersion = 1, usage = "inFlow", document };
        foreach (var endpoint in new[] { "resolve", "analyze" })
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/criteria/" + endpoint, editor)).StatusCode);
        var draft = await client.PostAsJsonAsync("/api/rules", new {
            code = "PAYMENT_VALIDATION", schemaVersion = 1, actor = "Maker", executionDocument = DemoRoute(document),
            policy = new { name = "Review", priority = 100, criteria = new[] {
                new { key = "amount", op = "BETWEEN", values = new[] { 0, 100000 } }
            } }
        });
        Assert.Equal(HttpStatusCode.BadRequest, draft.StatusCode);
    }

    [Fact]
    public async Task DemoPreviewsAndPublishesTheSameDecisionAndProtectsItsSchema()
    {
        using var host = new Host();
        using var client = host.CreateClient();
        async Task<JsonElement> Post(string url, object body)
        {
            using var result = await client.PostAsJsonAsync(url, body);
            result.EnsureSuccessStatusCode();
            return await result.Content.ReadFromJsonAsync<JsonElement>();
        }

        const string code = "PAYMENT_VALIDATION";
        var document = new { semanticsVersion = 2, mode = "conditional",
            expression = new { kind = "comparison", fieldKey = "amount", op = "GT", values = new[] { 50000 } } };
        var context = new { amount = 50000, currency = "EUR" };
        var entry = await client.PostAsJsonAsync("/api/criteria/resolve", new { schemaCode = code, schemaVersion = 1, usage = "entry", document });
        Assert.Equal(HttpStatusCode.BadRequest, entry.StatusCode);
        var resolved = await Post("/api/criteria/resolve", new { schemaCode = code, schemaVersion = 1, usage = "inFlow", document });
        Assert.Empty(resolved.GetProperty("references").EnumerateArray());
        var analysis = await Post("/api/criteria/analyze", new { schemaCode = code, schemaVersion = 1, usage = "inFlow", document, context });
        Assert.Equal("False", Assert.Single(analysis.GetProperty("trace").EnumerateArray()).GetProperty("result").GetString());

        var executionDocument = DemoRoute(document);
        var criteria = new[] { new { key = "amount", op = "BETWEEN", values = new[] { 0, 100000 } } };
        var preview = await Post("/api/workflows/inspect", new { schemaCode = code, schemaVersion = 1,
            executionDocument, flatCriteria = criteria, context });
        Assert.False(preview.GetProperty("blocksPublication").GetBoolean());
        Assert.Contains(preview.GetProperty("nodes").EnumerateArray(), node =>
            node.GetProperty("id").GetString() == "standard" && node.GetProperty("phase").GetString() == "Active");

        var saved = await Post("/api/rules", new { code, schemaVersion = 1, actor = "Maker", executionDocument,
            policy = new { name = "Review", priority = 100, criteria } });
        var id = saved.GetProperty("id").GetGuid();
        var schemas = await client.GetFromJsonAsync<Schema[]>("/api/schemas", ApprovalJson.CreateOptions());
        var schema = schemas!.Single(s => s.Code == code);
        schema.Fields[0] = schema.Fields[0] with { Label = "Changed" };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync("/api/schemas", schema, ApprovalJson.CreateOptions())).StatusCode);
        (await client.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = "Checker" })).EnsureSuccessStatusCode();
        foreach (var (amount, step) in new[] { (50000m, "standard"), (50000.01m, "executive") })
        {
            var input = new { code, schemaVersion = 1, actor = "Maker", resourceId = "invoice", resourceVersion = "1",
                context = new { amount, currency = "EUR" } };
            var simulation = await Post("/api/approval-simulations", new { input, commands = Array.Empty<object>() });
            Assert.Equal($"{id:N}/1/{step}", Assert.Single(simulation.GetProperty("activeStepIds").EnumerateArray()).GetString());
        }
    }

    [Fact]
    public async Task WorkflowLabelsAreVersionedWithoutChangingStepIdentityOrHistoricalReplay()
    {
        using var host = new Host();
        using var client = host.CreateClient();
        const string code = "PAYMENT_VALIDATION";
        var criteria = new[] { new { key = "amount", op = "BETWEEN", values = new[] { 0, 100000 } } };
        Task<HttpResponseMessage> Save(Guid? id, string? label)
        {
            var step = new { id = "step-1", type = "Approval", label, requirement = new { type = "USER", target = "Alice" } };
            var root = new { id = "root", type = "Sequence", children = new[] { step } };
            return client.PostAsJsonAsync("/api/rules", new {
                id, code, schemaVersion = 1, actor = "Maker", policy = new { name = "Review", priority = 100, criteria },
                executionDocument = JsonSerializer.Serialize(new { version = 1, root })
            });
        }

        const string initialLabel = "Trésorerie · Alice";
        using var first = await Save(null, initialLabel);
        first.EnsureSuccessStatusCode();
        var id = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = "Checker" })).EnsureSuccessStatusCode();
        using var start = await client.PostAsJsonAsync("/api/approval-requests", new {
            code, schemaVersion = 1, actor = "Maker", resourceId = "invoice", resourceVersion = "1",
            context = new { amount = 100, currency = "EUR" }
        });
        start.EnsureSuccessStatusCode();
        var request = await start.Content.ReadFromJsonAsync<JsonElement>();
        var stepId = $"{id:N}/1/step-1";
        Assert.Equal(stepId, Assert.Single(request.GetProperty("activeStepIds").EnumerateArray()).GetString());

        foreach (var invalid in new[] { "", "   ", new string('x', 81) })
        {
            using var refused = await Save(id, invalid);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        var revisedLabel = new string('x', 80);
        using var revised = await Save(id, revisedLabel);
        revised.EnsureSuccessStatusCode();
        using var cleared = await Save(id, null);
        cleared.EnsureSuccessStatusCode();
        var rules = await client.GetFromJsonAsync<JsonElement>("/api/rules");
        var versions = rules.EnumerateArray().Where(r => r.GetProperty("id").GetGuid() == id)
            .ToDictionary(r => r.GetProperty("version").GetInt32(), r =>
                JsonElement.Parse(r.GetProperty("executionDocument").GetString()!).GetProperty("root"));
        Assert.Equal(3, versions.Count);
        Assert.All(versions.Values, root => {
            Assert.False(root.TryGetProperty("label", out _));
            Assert.Equal("step-1", root.GetProperty("children")[0].GetProperty("id").GetString());
        });
        Assert.Equal(initialLabel, versions[1].GetProperty("children")[0].GetProperty("label").GetString());
        Assert.Equal(revisedLabel, versions[2].GetProperty("children")[0].GetProperty("label").GetString());
        Assert.False(versions[3].GetProperty("children")[0].TryGetProperty("label", out _));

        using var replay = await client.PostAsync("/api/approval-requests/" + request.GetProperty("id") + "/replay", null);
        replay.EnsureSuccessStatusCode();
        var historical = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(stepId, Assert.Single(historical.GetProperty("activeStepIds").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task OpenApiExposesTheSimulationContextValueSchema()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var document = await c.GetFromJsonAsync<JsonElement>("/openapi.json");
        var schemas = document.GetProperty("components").GetProperty("schemas");
        var context = schemas.GetProperty("SimulationRequest").GetProperty("properties").GetProperty("context");

        Assert.Equal("object", context.GetProperty("type").GetString());
        Assert.Equal(JsonValueKind.Object, context.GetProperty("additionalProperties").ValueKind);
        Assert.Empty(context.GetProperty("additionalProperties").EnumerateObject());
        Assert.False(schemas.TryGetProperty("FieldValue", out _));
        Assert.Empty(schemas.GetProperty("Criterion").GetProperty("properties").GetProperty("values").GetProperty("items").EnumerateObject());
    }

    [Fact]
    public async Task OpenApiServesTheContractAsYaml()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        using var response = await c.GetAsync("/openapi.yaml");

        response.EnsureSuccessStatusCode();
        Assert.Equal("application/yaml", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("openapi: \"3.0.3\"", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DraftPublicationRequiresSeparateCheckerAndSupersedes()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var rows = await c.GetFromJsonAsync<JsonElement>("/api/rules");
        var old = rows.EnumerateArray().First(x => x.GetProperty("code").GetString() == "PAYMENT_VALIDATION");
        var id = old.GetProperty("id").GetGuid();
        var p = JsonSerializer.Deserialize<Policy>(old.GetProperty("json").GetString()!, ApprovalJson.CreateOptions())!;
        var draft = await c.PostAsJsonAsync("/api/rules", new { id, code = "PAYMENT_VALIDATION", schemaVersion = 1, policy = p, actor = "maker" }, ApprovalJson.CreateOptions());
        draft.EnsureSuccessStatusCode();
        var row = await draft.Content.ReadFromJsonAsync<JsonElement>();
        var v = row.GetProperty("version").GetInt32();
        var url = $"/api/rules/{id}/{v}/publish";
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync(url, new { name = "maker" })).StatusCode);
        (await c.PostAsJsonAsync(url, new { name = "checker" })).EnsureSuccessStatusCode();
        rows = await c.GetFromJsonAsync<JsonElement>("/api/rules");
        var versions = rows.EnumerateArray().Where(x => x.GetProperty("id").GetGuid() == id).ToArray();
        Assert.Single(versions.Where(x => x.GetProperty("status").GetString() == "Published"));
        Assert.Contains(versions, x => x.GetProperty("status").GetString() == "Superseded");
    }

    [Fact]
    public async Task PaymentAmountRequiresBetween()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        var schemas = await c.GetFromJsonAsync<Schema[]>("/api/schemas", ApprovalJson.CreateOptions());
        var amount = schemas!.Single(x => x.Code == "PAYMENT_VALIDATION").Fields.Single(x => x.Key == "amount");
        Assert.True(amount.RequiredInContext);
        Assert.True(amount.RequiredInRule);
        Assert.Equal(new[] { CriterionOperator.Between }, amount.Operators);
        foreach (var criteria in new Criterion[][]
        {
            [],
            [new("amount", CriterionOperator.Gt, [new FieldValue.Number(100)])]
        }

        )
        {
            var policy = new Policy("invalid", 0, criteria, new(SignatureNodeType.NOf, "CEO"));
            var r = await c.PostAsJsonAsync("/api/rules", new { code = "PAYMENT_VALIDATION", schemaVersion = 1, policy, actor = "maker" }, ApprovalJson.CreateOptions());
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }

        var result = await Sim(c, "PAYMENT_VALIDATION", new { amount = 100000.01m, currency = "EUR" }, "John", "Sarah");
        Assert.True(result.GetProperty("approved").GetBoolean());
        Assert.Equal(20, result.GetProperty("selected")[0].GetProperty("priority").GetInt32());
    }

    [Theory]
    [InlineData("\"numbr\"", "\"EQ\"")]
    [InlineData("1", "\"EQ\"")]
    [InlineData("\"number\"", "\"BETWEN\"")]
    [InlineData("\"number\"", "0")]
    [InlineData("\"string\"", "\"BETWEEN\"")]
    [InlineData("\"boolean\"", "\"GT\"")]
    public async Task SchemaRegistrationRejectsInvalidKindsAndOperators(string kind, string op)
    {
        using var h = new Host();
        using var c = h.CreateClient();
        using var body = new StringContent($$"""
            {
              "code": "INVALID_SCHEMA",
              "version": 1,
              "fields": [{ "key": "value", "label": "Value", "kind": {{kind}}, "operators": [{{op}}], "options": [] }]
            }
            """, Encoding.UTF8, "application/json");

        var response = await c.PostAsync("/api/schemas", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LegacyStringRangeStillEvaluates()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        using (var scope = h.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Store>();
            db.Schemas.Add(SchemaRow.FromSchema(new("LEGACY", 1,
                [new("band", "Band", FieldKind.String, [CriterionOperator.Between], [])])));
            var rule = new RuleRow { Id = Guid.NewGuid(), Version = 1, Customer = "demo", Code = "LEGACY", SchemaVersion = 1, Status = "Published" };
            rule.SetPolicy(new("Legacy band", 0,
                [new("band", CriterionOperator.Between, [new FieldValue.Text("A"), new FieldValue.Text("C")])],
                new(SignatureNodeType.NOf, "CEO")));
            db.Rules.Add(rule);
            await db.SaveChangesAsync();
        }

        Assert.True((await Sim(c, "LEGACY", new { band = "B" }, "John")).GetProperty("approved").GetBoolean());
        Assert.False((await Sim(c, "LEGACY", new { band = "D" }, "John")).GetProperty("approved").GetBoolean());
    }

    [Fact]
    public async Task ReplacingGroupMembershipKeepsTheRequestedOrderAndUniqueMembers()
    {
        using var h = new Host();
        using var c = h.CreateClient();
        using var response = await c.PutAsJsonAsync("/api/groups/CEO", new[] { "Sarah", "Alice", "Sarah" });
        response.EnsureSuccessStatusCode();

        var groups = await c.GetFromJsonAsync<Dictionary<string, string[]>>("/api/groups");
        Assert.Equal(new[] { "Sarah", "Alice" }, groups!["CEO"]);
    }
}
