using Approval;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class SecuredApiTests
{
    private const string Simulations = "/api/approval-simulations";
    private static readonly Guid Officer = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid Director = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid Cfo = Guid.Parse("10000000-0000-4000-8000-000000000003");

    private static async Task<Guid> FinancialDraft(Host host, HttpClient maker, bool nested = false)
    {
        var schema = new Schema("payment", 1, [new Field("amount", "Amount", FieldKind.Number, [CriterionOperator.Gt], [])]);
        (await maker.PostAsJsonAsync("/api/schemas", schema, Json)).EnsureSuccessStatusCode();
        (await maker.PutAsJsonAsync(CriteriaApi + "/permissions", CriteriaPermissions("payment", 1, "GT"))).EnsureSuccessStatusCode();
        (await maker.PutAsJsonAsync("/api/groups/signers",
            new[] { host.Maker, host.Checker, host.Outsider, Officer, Director, Cfo })).EnsureSuccessStatusCode();
        object Threshold(string role, int amount, Guid actor) => new
        {
            id = "if-" + role, type = "Decision", decision = new
            {
                mode = "FirstMatch",
                branches = new[] { new {
                    condition = Conditional(new { kind = "comparison", fieldKey = "amount", op = "GT", values = new[] { amount } }),
                    workflow = ApprovalStep(role, actor) } },
                onNoMatch = new { kind = "Skip" }
            }
        };
        var financial = new
        {
            id = "financial", type = "Parallel", children = new[] {
                Threshold("manager", 50000, host.Checker), Threshold("director", 100000, Director), Threshold("cfo", 300000, Cfo) },
            onAllChildrenSkipped = new { kind = "Workflow", workflow = ApprovalStep("officer", nested ? host.Checker : Officer) }
        };
        object root = nested ? new { id = "flow", type = "Sequence", children = new[] {
            ApprovalStep("risk", host.Maker), financial, ApprovalStep("operations", host.Outsider) } } : financial;
        var draft = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", new {
            code = "payment", schemaVersion = 1, policy = new Policy("Financial limits", 10, [], null),
            actor = host.Maker.ToString("D"), executionDocument = WorkflowDocument(root)
        }, Json));
        return draft.GetProperty("id").GetGuid();
    }

    private static object Sample(Host host, decimal amount) => new
    {
        code = "payment", schemaVersion = 1, actor = host.Maker.ToString("D"),
        context = new { amount }, resourceId = "invoice", resourceVersion = "1"
    };

    private static object Signature(Guid actor, string stepId, int version) =>
        new { action = "sign", actor = actor.ToString("D"), stepId, expectedVersion = version, commandId = Guid.NewGuid() };

    private static async Task PublishFinancial(Host host, HttpClient checker, Guid id) =>
        (await checker.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = host.Checker.ToString("D") })).EnsureSuccessStatusCode();

    private static string[] OpenSteps(JsonElement view) =>
        view.GetProperty("activeStepIds").EnumerateArray().Select(e => e.GetString()!).ToArray();

    // Explicit owner examples. Each column gives the exact expected active set
    // below, at and above the reference value. No expected result comes from a run.
    [Theory]
    [InlineData(25000, "officer", "officer", "officer")]
    [InlineData(50000, "officer", "officer", "manager")]
    [InlineData(75000, "manager", "manager", "manager")]
    [InlineData(100000, "manager", "manager", "manager,director")]
    [InlineData(150000, "manager,director", "manager,director", "manager,director")]
    [InlineData(300000, "manager,director", "manager,director", "manager,director,cfo")]
    [InlineData(350000, "manager,director,cfo", "manager,director,cfo", "manager,director,cfo")]
    public async Task SimulationMatchesExactFinancialNeighboursInDraftAndPublished(int amount, string below, string at, string above)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        var draftId = await FinancialDraft(host, maker);
        string Step(string role) => $"{draftId:N}/1/{role}";
        var actors = new Dictionary<string, Guid> {
            ["officer"] = Officer, ["manager"] = host.Checker, ["director"] = Director, ["cfo"] = Cfo };
        // Highest scale that fits the 96-bit decimal coefficient on both sides.
        var unit = amount <= 75000 ? 1e-24m : 1e-23m;
        foreach (bool draft in new[] { true, false })
        {
            if (!draft) await PublishFinancial(host, checker, draftId);
            foreach (var (value, expected) in new[] { (amount - unit, below), (amount + 0m, at), (amount + unit, above) })
            {
                var roles = expected.Split(',');
                var input = Sample(host, value);
                var commands = roles.Select((role, i) => Signature(actors[role], Step(role), i + 1)).ToArray();
                var result = await CriteriaResult(maker.PostAsJsonAsync(Simulations, new {
                    input, draftId = draft ? (Guid?)draftId : null, draftVersion = draft ? (int?)1 : null, commands }));
                Assert.Equal(value, result.GetProperty("snapshot").GetProperty("context").GetProperty("amount").GetDecimal());
                var replay = result.GetProperty("replay");
                Assert.Equal(draft ? "Draft" : "Published", replay.GetProperty("mode").GetString());
                var frames = replay.GetProperty("frames");
                Assert.Equal(roles.Length + 1, frames.GetArrayLength());
                for (int i = 0; i <= roles.Length; i++)
                {
                    Assert.Equal(roles.Skip(i).Select(Step), OpenSteps(frames[i]));
                    Assert.Equal(i == 0 ? "Pending" : i == roles.Length ? "Approved" : "InProgress",
                        frames[i].GetProperty("status").GetString());
                }
                var evidence = result.GetProperty("routing");
                var decisions = evidence.GetProperty("decisions").EnumerateArray().ToArray();
                Assert.Equal(3, decisions.Length);
                foreach (var route in decisions)
                {
                    var branch = route.GetProperty("branches")[0];
                    bool match = roles.Select(Step).Contains(branch.GetProperty("id").GetString());
                    Assert.Equal(match ? "True" : "False", branch.GetProperty("result").GetString());
                    Assert.Equal(match ? "Branch" : "Skip", route.GetProperty("outcome").GetString());
                }
                var fallbacks = evidence.GetProperty("fallbacks").EnumerateArray();
                Assert.Equal(expected == "officer", fallbacks.Any(f => f.GetProperty("trigger").GetString() == "AllChildrenSkipped"));
                Assert.Equal(roles.Select(r => actors[r]).Order(), evidence.GetProperty("approval").GetProperty("signers")
                    .EnumerateArray().Select(s => s.GetGuid()).Order());
                await ExpectCriteria(HttpStatusCode.NotFound, maker.GetAsync("/api/approval-requests/" + result.GetProperty("id")));
            }
        }
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM RequestOutcomes"));
    }

    [Theory]
    [InlineData(50000, "officer")]
    [InlineData(75000, "manager")]
    public async Task SimulationMatchesLiveReloadAndVerifiedHistoryAtEveryTransition(int amount, string second)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        using var operations = host.Client("outsider", host.A);
        using var other = host.Client("maker", host.B);
        var id = await FinancialDraft(host, maker, nested: true);
        await PublishFinancial(host, checker, id);
        var input = Sample(host, amount);
        var prefix = $"{id:N}/1/";
        var commands = new[] { Signature(host.Maker, prefix + "risk", 1), Signature(host.Checker, prefix + second, 2),
            Signature(host.Outsider, prefix + "operations", 3) };
        var clients = new[] { maker, checker, operations };
        var expected = new[] { "risk", second, "operations" };
        using var start = await maker.PostAsJsonAsync("/api/approval-requests", input);
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var live = await start.Content.ReadFromJsonAsync<JsonElement>();
        var path = "/api/approval-requests/" + live.GetProperty("id");
        string? basis = null;
        for (int i = 0; i <= commands.Length; i++)
        {
            if (i > 0) live = await CriteriaResult(clients[i - 1].PostAsJsonAsync(path + "/commands", commands[i - 1]));
            var simulated = await CriteriaResult(maker.PostAsJsonAsync(Simulations, new { input, commands = commands[..i], expectedBasis = basis }));
            var reloaded = await CriteriaResult(maker.GetAsync(path));
            var historical = await CriteriaResult(maker.PostAsync(path + "/replay", null));
            basis ??= simulated.GetProperty("replay").GetProperty("basis").GetString();
            Assert.Equal(i == 0 ? "Pending" : i == 3 ? "Approved" : "InProgress", simulated.GetProperty("status").GetString());
            Assert.Equal(i == 3 ? [] : new[] { prefix + expected[i] }, OpenSteps(simulated));
            foreach (var field in new[] { "status", "version", "routing", "activeStepIds", "workflowStates" })
                foreach (var actual in new[] { simulated, reloaded, historical })
                    Assert.True(JsonElement.DeepEquals(live.GetProperty(field), actual.GetProperty(field)), field);
            var timeline = historical.GetProperty("replay").GetProperty("frames");
            Assert.Equal(i + 1, timeline.GetArrayLength());
            for (int j = 0; j <= i; j++)
            {
                var frame = timeline[j];
                Assert.Equal(second == "officer" && j == 1 ? 4 : second == "manager" && j == 1 ? 2 : 0,
                    frame.GetProperty("activatedFallbacks").GetArrayLength());
                if (j > 0) Assert.True(JsonElement.DeepEquals(frame, simulated.GetProperty("replay").GetProperty("frames")[j]));
            }
        }
        Assert.Equal(3, live.GetProperty("routing").GetProperty("approval").GetProperty("signers").GetArrayLength());
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.PostAsync(path + "/replay", null));
        await ExpectCriteria(HttpStatusCode.NotFound, other.PostAsync(path + "/replay", null));
        (await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Maker, host.Checker, host.Outsider, Director, Cfo })).EnsureSuccessStatusCode();
        await ExpectCriteria(HttpStatusCode.Conflict, maker.PostAsJsonAsync(Simulations, new { input, commands, expectedBasis = basis }));
        var frozen = await CriteriaResult(maker.PostAsync(path + "/replay", null));
        Assert.Equal("Historical", frozen.GetProperty("replay").GetProperty("mode").GetString());
        Assert.Equal(4L, await host.Count("SELECT COUNT(*) FROM RequestOutcomes"));
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }

    [Fact]
    public async Task SimulationRefusalsNeverAdvanceOrReactivateAndDuplicatePayloadsAreChecked()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        var draftId = await FinancialDraft(host, maker, nested: true);
        var input = Sample(host, 25000);
        var prefix = $"{draftId:N}/1/";
        var wrong = Signature(host.Outsider, prefix + "operations", 1);
        var right = Signature(host.Maker, prefix + "risk", 1);
        var reject = new { action = "reject", actor = host.Checker.ToString("D"), commandId = Guid.NewGuid(),
            expectedVersion = 2, stepId = prefix + "officer" };
        object Request(params object[] commands) => new { input, draftId, draftVersion = 1, captureRefusals = true, commands };
        await ExpectCriteria(HttpStatusCode.Forbidden, checker.PostAsJsonAsync(Simulations, Request()));
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(Simulations, new {
            input, draftId, draftVersion = 1, commands = new[] { wrong } }));
        var result = await CriteriaResult(maker.PostAsJsonAsync(Simulations, Request(wrong, right, right, reject, wrong)));
        var frames = result.GetProperty("replay").GetProperty("frames");
        Assert.Equal(6, frames.GetArrayLength());
        Assert.False(frames[1].GetProperty("accepted").GetBoolean());
        Assert.Equal(1, frames[1].GetProperty("version").GetInt32());
        Assert.Equal(4, frames[2].GetProperty("activatedFallbacks").GetArrayLength());
        Assert.True(frames[3].GetProperty("duplicate").GetBoolean());
        Assert.Empty(frames[3].GetProperty("activatedFallbacks").EnumerateArray());
        Assert.True(frames[5].GetProperty("duplicate").GetBoolean());
        Assert.Equal("Rejected", result.GetProperty("status").GetString());
        Assert.Equal(3, result.GetProperty("events").GetArrayLength());
        await ExpectCriteria(HttpStatusCode.Conflict, maker.PostAsJsonAsync(Simulations,
            Request(right, reject, reject with { expectedVersion = 3 })));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM RequestOutcomes"));
    }

    [Fact]
    public async Task SimulationRegressionKeepsReviewedExpectationsAndIsolatedEvidence()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        var draftId = await FinancialDraft(host, maker, nested: true);
        var input = new { code = "payment", schemaVersion = 1, context = new { amount = 50000 }, signers = Array.Empty<string>() };
        object Action(Guid actor, string stepId, string expectedStatus, bool expectedAccepted = true) =>
            new { actor = actor.ToString("D"), stepId, action = "sign", expectedStatus, expectedAccepted };
        foreach (bool correct in new[] { true, false })
        {
            var commands = new[] {
                Action(host.Outsider, "operations", "Pending", false),
                Action(host.Maker, "risk", correct ? "InProgress" : "Approved"),
                Action(host.Checker, "officer", "InProgress"),
                Action(host.Outsider, "operations", "Approved")
            };
            await CriteriaResult(maker.PostAsJsonAsync("/api/test-cases", new { name = correct ? "reviewed" : "wrong",
                suite = "financial", input, expectedApproved = true, workflowActions = commands }));
        }
        foreach (bool draft in new[] { true, false })
        {
            if (!draft) await PublishFinancial(host, checker, draftId);
            var results = await CriteriaResult(maker.PostAsJsonAsync("/api/test-executions", new {
                suite = "financial", draftId = draft ? (Guid?)draftId : null, draftVersion = draft ? (int?)1 : null }));
            Assert.Equal(2, results.GetArrayLength());
            foreach (var run in results.EnumerateArray())
            {
                using var details = JsonDocument.Parse(run.GetProperty("json").GetString()!);
                var test = details.RootElement.GetProperty("test");
                Assert.Equal(test.GetProperty("name").GetString() == "reviewed", run.GetProperty("passed").GetBoolean());
                var workflow = details.RootElement.GetProperty("workflow");
                Assert.Equal(4, workflow.GetProperty("checks").GetArrayLength());
                var view = workflow.GetProperty("view");
                Assert.Equal(draft ? "Draft" : "Published", view.GetProperty("replay").GetProperty("mode").GetString());
                Assert.Equal(4, view.GetProperty("routing").GetProperty("fallbacks").GetArrayLength());
                Assert.Equal(3, view.GetProperty("routing").GetProperty("approval").GetProperty("signers").GetArrayLength());
            }
        }
        Assert.Equal(4, (await CriteriaResult(maker.GetAsync("/api/test-executions"))).GetArrayLength());
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM RequestOutcomes"));
    }

    [Fact]
    public async Task ReplayRefusesIncorrectBranchEvidenceEvenWhenTheStoredStateMatches()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await PrepareDesigner(host, maker);
        await PublishPlan(host, maker, checker, Gate(AmountExcept(0), host.Checker), 1);
        using var start = await maker.PostAsJsonAsync("/api/approval-requests", Sample(host, 5));
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var path = "/api/approval-requests/" + (await start.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id");

        // A consistent digest and final state cannot establish the truth of each recorded condition.
        await using var db = new Microsoft.Data.Sqlite.SqliteConnection(host.Cs);
        await db.OpenAsync();
        await using var read = db.CreateCommand();
        read.CommandText = "SELECT json_replace(Document, '$.evidence.decisions[0].branches[0].result', 'False') FROM RequestOutcomes";
        var changed = Assert.IsType<string>(await read.ExecuteScalarAsync());
        // Simulate storage corruption in this disposable database only.
        await host.Write("DROP TRIGGER FreezeOutcome; UPDATE RequestOutcomes SET Document=$doc, Digest=$digest",
            ("$doc", changed), ("$digest", Approval.Application.ExecutionJson.Hash(changed)));
        await CriteriaResult(maker.GetAsync(path));
        await ExpectCriteria(HttpStatusCode.Conflict, maker.PostAsync(path + "/replay", null));
        Assert.Equal(1L, await host.Count("SELECT COUNT(*) FROM RequestOutcomes"));
    }

    [Fact]
    public async Task SimulationSelectsOneDraftRevisionAndKeepsThePublishedBaseline()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await PrepareDesigner(host, maker);
        var pin = await PublishFragment(maker, checker, AmountExcept(0));
        var id = await PublishPlan(host, maker, checker, Gate(Pin(pin), host.Checker), 1);
        var alternate = new { id = "gate", type = "Decision", decision = new
        {
            mode = "FirstMatch",
            branches = new[] {
                new { condition = Conditional(Pin(pin)), workflow = ApprovalStep("manager", host.Maker) },
                new { condition = Conditional(Opposite(AmountExcept(0))), workflow = ApprovalStep("zero", host.Checker) }
            },
            onNoMatch = new { kind = "Error" }
        }};
        var draft = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", new {
            id, code = "payment", schemaVersion = 1, policy = new Policy("Revision", 10, [], null),
            actor = host.Maker.ToString("D"), executionDocument = WorkflowDocument(alternate)
        }, Json));
        Assert.Equal(2, draft.GetProperty("version").GetInt32());
        var input = Sample(host, 10);
        var commands = Array.Empty<object>();
        var published = await CriteriaResult(maker.PostAsJsonAsync(Simulations, new { input, commands }));
        var changed = await CriteriaResult(maker.PostAsJsonAsync(Simulations, new { input, commands, draftId = id, draftVersion = 2 }));
        Assert.Equal($"{id:N}/1/director", Assert.Single(OpenSteps(published)));
        Assert.Equal($"{id:N}/2/manager", Assert.Single(OpenSteps(changed)));
        var branches = changed.GetProperty("routing").GetProperty("decisions")[0].GetProperty("branches");
        Assert.Equal("NotEvaluated", branches[1].GetProperty("result").GetString());
        Assert.Equal(pin, branches[0].GetProperty("references")[0].GetProperty("definitionId").GetGuid());
        var expectedBasis = changed.GetProperty("replay").GetProperty("basis").GetString();
        await ExpectCriteria(HttpStatusCode.Conflict, maker.PostAsJsonAsync(Simulations, new { input, commands, expectedBasis }));
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(Simulations, new { input, commands, draftId = id }));
        var rows = await CriteriaResult(maker.GetAsync("/api/rules"));
        Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("status").GetString() == "Published");
        Assert.Contains(rows.EnumerateArray(), r => r.GetProperty("status").GetString() == "Draft");
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }
}
