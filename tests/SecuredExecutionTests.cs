using Approval;
using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class SecuredApiTests
{
    private static async Task<Guid> PublishFragment(HttpClient maker, HttpClient checker, object expression, Guid? id = null)
    {
        var created = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(expression, id)));
        var key = created.GetProperty("definitionId").GetGuid();
        var version = created.GetProperty("version").GetInt32();
        await CriteriaResult(checker.PostAsync($"{CriteriaApi}/{key}/{version}/publish", null));
        return key;
    }

    private static object ApprovalStep(string id, Guid actor) =>
        new { id, type = "Approval", requirement = new { type = "USER", target = actor.ToString("D") } };

    private static object Gate(object condition, Guid actor) => new
    {
        id = "gate", type = "Decision",
        decision = new
        {
            mode = "FirstMatch",
            branches = new[] { new { condition = Conditional(condition), workflow = ApprovalStep("director", actor) } },
            onNoMatch = new { kind = "Skip" }
        }
    };

    private static async Task<ApprovalRequestService> Reopen(Host host, TenantBusinessStore db, bool allow = false)
    {
        var principal = new TrustedPrincipal(host.Maker, Issuer, "maker", PrincipalKind.Human);
        var tenant = await TenantContext.ResolveAsync(principal, host.A, new SqliteTenantMembershipSource(host.Cs));
        var scope = ApprovalExecutionScope.ForTenant(tenant!);
        return new(new TenantApprovalRepository(db, scope), scope, new(allow));
    }

    private static async Task<Guid> PublishPlan(Host host, HttpClient maker, HttpClient checker, object root, int minimum)
    {
        var executionDocument = JsonSerializer.Serialize(new { version = 1, minimumDistinctSignatures = minimum, root });
        var policy = new Policy("Review", 10, [], null);
        var draft = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", new
        {
            code = "payment", schemaVersion = 1, policy, actor = host.Maker.ToString("D"), executionDocument
        }, Json));
        var id = draft.GetProperty("id").GetGuid();
        Assert.Equal(minimum, JsonDocument.Parse(draft.GetProperty("executionDocument").GetString()!)
            .RootElement.GetProperty("minimumDistinctSignatures").GetInt32());
        (await checker.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = host.Checker.ToString("D") }))
            .EnsureSuccessStatusCode();
        return id;
    }

    [Theory]
    [InlineData(0, "backup")]
    [InlineData(5, "director")]
    public async Task DecisionManifestRestoresPinnedCriteriaAndOneTimeFallbackAcrossConnections(int amount, string last)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        using var other = host.Client("maker", host.B);
        await RegisterCriteriaSchema(maker);
        (await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Maker, host.Checker })).EnsureSuccessStatusCode();
        var leaf = await PublishFragment(maker, checker, AmountExcept(0));
        var alias = await PublishFragment(maker, checker, Pin(leaf));
        var checks = new
        {
            id = "checks", type = "Parallel", children = new[] { Gate(Pin(alias), host.Checker) },
            onAllChildrenSkipped = new { kind = "Workflow", workflow = ApprovalStep("backup", host.Checker) }
        };
        var flow = new { id = "flow", type = "Sequence", children = new[] { ApprovalStep("risk", host.Maker), checks } };
        var id = await PublishPlan(host, maker, checker, flow, 2);
        var prefix = $"{id:N}/1/";
        var input = new { code = "payment", schemaVersion = 1, context = new { amount },
            resourceId = "invoice", resourceVersion = "1", actor = host.Maker.ToString("D") };
        var started = await maker.PostAsJsonAsync("/api/approval-requests", input);
        started.EnsureSuccessStatusCode();
        var view = await started.Content.ReadFromJsonAsync<JsonElement>();
        var requestId = view.GetProperty("id").GetGuid();
        var url = $"/api/approval-requests/{requestId}";
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(url)).StatusCode);
        Assert.Equal(2, view.GetProperty("snapshot").GetProperty("rules")[0].GetProperty("minimumDistinctSignatures").GetInt32());
        var first = new { commandId = Guid.NewGuid(), expectedVersion = 1, action = "sign",
            actor = host.Maker.ToString("D"), stepId = prefix + "risk" };
        await PublishFragment(maker, checker, AmountExcept(5), leaf);
        var signed = await CriteriaResult(maker.PostAsJsonAsync(url + "/commands", first));
        Assert.Equal(prefix + last, Assert.Single(signed.GetProperty("activeStepIds").EnumerateArray()).GetString());
        (await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Maker })).EnsureSuccessStatusCode();

        var options = new DbContextOptionsBuilder<TenantBusinessStore>().UseSqlite(host.Cs).Options;
        await using (var db = new TenantBusinessStore(options))
        {
            var service = await Reopen(host, db);
            var restored = await service.Get(requestId);
            Assert.Equal(RequestStatus.InProgress, restored.Status);
            Assert.Equal(amount == 0 ? 2 : 0, restored.Fallbacks.Count);
            var route = Assert.Single(Assert.Single(RequestExecution.EvaluateWorkflows(restored)).Decisions);
            Assert.Equal(new[] { alias, leaf }, route.Branches[0].References.Select(p => p.DefinitionId));
            Assert.All(route.Branches[0].References, pin => Assert.Equal(1, pin.Version));
            Assert.Equal(amount == 0 ? DecisionOutcome.Skip : DecisionOutcome.Branch, route.Outcome);
        }
        var final = await CriteriaResult(checker.PostAsJsonAsync(url + "/commands", new
        {
            commandId = Guid.NewGuid(), expectedVersion = 2, action = "sign",
            actor = host.Checker.ToString("D"), stepId = prefix + last
        }));
        Assert.Equal("Approved", final.GetProperty("status").GetString());
        var replay = await CriteriaResult(maker.PostAsJsonAsync(url + "/commands", first));
        Assert.Equal(signed.GetRawText(), replay.GetRawText());
        Assert.Equal(3, (await CriteriaResult(maker.GetAsync(url))).GetProperty("version").GetInt32());
        Assert.Equal(3L, await host.Count("SELECT COUNT(*) FROM RequestOutcomes"));
        Assert.Equal(amount == 0 ? 2L : 0L, await host.Count("""
            SELECT SUM(json_array_length(Document,'$.evidence.activatedFallbacks')) FROM RequestOutcomes
            """));
        Assert.Equal(2L, await host.Count("""
            SELECT json_array_length(Document,'$.evidence.approval.evidence.signers')
            FROM RequestOutcomes WHERE ResultVersion=3
            """));
    }

    [Fact]
    public async Task RootSkipPersistsBothSettingsAndAutomaticJustificationAfterEngineDefaultChanges()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        (await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Maker })).EnsureSuccessStatusCode();
        await PublishPlan(host, maker, checker, Gate(AmountExcept(0), host.Maker), 0);
        var input = new StartApprovalRequest("payment", 1, new() { ["amount"] = new FieldValue.Number(0) },
            "auto", "1", host.Maker.ToString("D"));
        var options = new DbContextOptionsBuilder<TenantBusinessStore>().UseSqlite(host.Cs).Options;
        Guid id;
        await using (var db = new TenantBusinessStore(options))
        {
            var denied = await Reopen(host, db);
            await Assert.ThrowsAsync<InvalidOperationException>(() => denied.Start(input));
            var enabled = await Reopen(host, db, true);
            var view = await enabled.Start(input);
            Assert.Equal(RequestStatus.Approved, view.Status);
            id = view.Id;
        }
        await using var reopened = new TenantBusinessStore(options);
        var service = await Reopen(host, reopened);
        var restored = await service.Get(id);
        Assert.True(restored.Snapshot.AllowApprovalWithoutSignatures);
        Assert.Equal(0, Assert.Single(restored.Snapshot.Rules).MinimumDistinctSignatures);
        Assert.Equal(RequestStatus.Approved, restored.Status);
        Assert.Single(restored.Events);
        Assert.Equal(1L, await host.Count("""
            SELECT COUNT(*) FROM RequestOutcomes
            WHERE json_extract(Document,'$.evidence.approval.evidence.automaticReason')='RootSkipped'
            """));
    }
}
