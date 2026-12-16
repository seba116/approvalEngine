using Approval;
using Approval.Application.Security;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class SecuredApiTests
{
    private const string InspectRoute = "/api/workflows/inspect";

    private static async Task PrepareDesigner(Host host, HttpClient maker, bool optional = false)
    {
        await EditorSchema(maker, optional);
        (await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Maker, host.Checker })).EnsureSuccessStatusCode();
    }

    private static string WorkflowDocument(object root, int minimumDistinctSignatures = 1) =>
        JsonSerializer.Serialize(new { version = 1, minimumDistinctSignatures, root });

    private static object RouteTest(object root, object context, int minimum = 1) =>
        new { schemaCode = "payment", schemaVersion = 1, executionDocument = WorkflowDocument(root, minimum), context };

    private static JsonElement PreviewNode(JsonElement preview, string id) =>
        Assert.Single(preview.GetProperty("nodes").EnumerateArray(), n => n.GetProperty("id").GetString() == id);

    private static async Task CheckPublication(Host host, HttpClient maker, object root, bool allowed)
    {
        using var checker = host.Client("checker", host.A);
        var draft = await CriteriaResult(maker.PostAsJsonAsync("/api/rules", new
        {
            code = "payment", schemaVersion = 1, policy = new Policy("Review", 10, [], null),
            actor = host.Maker.ToString("D"), executionDocument = WorkflowDocument(root)
        }, Json));
        var id = draft.GetProperty("id").GetGuid();
        var response = await checker.PostAsJsonAsync($"/api/rules/{id}/1/publish", new { name = host.Checker.ToString("D") });
        if (allowed) response.EnsureSuccessStatusCode();
        else Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("FirstMatch", false)]
    [InlineData("FirstMatch", true)]
    [InlineData("ExclusiveMatch", false)]
    public async Task DesignerPreviewsTheOrderedRouteAndEnforcesOverlapAtPublish(string mode, bool reverse)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await PrepareDesigner(host, maker);
        var branches = new[] {
            new { condition = Conditional(AmountExcept(0)), workflow = ApprovalStep("a", host.Checker) },
            new { condition = Conditional(AmountExcept(1)), workflow = ApprovalStep("b", host.Maker) }
        };
        if (reverse) Array.Reverse(branches);
        var root = new { id = "gate", type = "Decision", decision = new { mode, branches, onNoMatch = new { kind = "Error" } } };
        var result = await CriteriaResult(maker.PostAsJsonAsync(InspectRoute, RouteTest(root, new { amount = 2 })));
        bool exclusive = mode == "ExclusiveMatch";
        Assert.Equal(exclusive, result.GetProperty("blocksPublication").GetBoolean());
        var overlap = Assert.Single(result.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "Overlap");
        Assert.Equal(exclusive ? "BlockPublication" : "Warning", overlap.GetProperty("severity").GetString());
        Assert.Equal("Proven", overlap.GetProperty("certainty").GetString());
        Assert.Equal(exclusive ? "AmbiguousDecision" : "Active", result.GetProperty("outcome").GetString());
        Assert.Equal(exclusive ? "True" : "NotEvaluated", PreviewNode(result, reverse ? "a" : "b").GetProperty("condition").GetString());
        if (!exclusive) Assert.Equal(reverse ? "b" : "a", PreviewNode(result, "gate").GetProperty("selectedId").GetString());
        await CheckPublication(host, maker, root, !exclusive);
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }

    [Theory]
    [InlineData("Parallel")]
    [InlineData("Sequence")]
    [InlineData("Alternative")]
    public async Task DesignerSeparatesDecisionSkipAndCollectiveFallback(string type)
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await PrepareDesigner(host, maker);
        var children = new[] { Gate(AmountExcept(0), host.Checker) };
        var missing = new { id = "checks", type, children };
        var context = new { amount = 0 };
        var gap = await CriteriaResult(maker.PostAsJsonAsync(InspectRoute, RouteTest(missing, context)));
        Assert.True(gap.GetProperty("blocksPublication").GetBoolean());
        Assert.Equal("MissingCollectiveFallback", gap.GetProperty("outcome").GetString());
        Assert.Contains(gap.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "CollectiveGap");
        await CheckPublication(host, maker, missing, false);

        var root = new { id = "checks", type, children,
            onAllChildrenSkipped = new { kind = "Workflow", workflow = ApprovalStep("backup", host.Maker) } };
        var routed = await CriteriaResult(maker.PostAsJsonAsync(InspectRoute, RouteTest(root, context)));
        Assert.False(routed.GetProperty("blocksPublication").GetBoolean());
        Assert.Equal("NoMatch", PreviewNode(routed, "gate").GetProperty("fallbackTrigger").GetString());
        Assert.Equal("Skipped", PreviewNode(routed, "gate").GetProperty("phase").GetString());
        Assert.Equal("AllChildrenSkipped", PreviewNode(routed, "checks").GetProperty("fallbackTrigger").GetString());
        Assert.Equal("Active", PreviewNode(routed, "backup").GetProperty("phase").GetString());
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(InspectRoute, RouteTest(root, context, 2)));
        await CheckPublication(host, maker, root, true);
    }

    [Fact]
    public async Task DesignerAnalyzesNestedPathsInTheLegacyEntryScope()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await PrepareDesigner(host, maker);
        var root = new { id = "outer", type = "Decision", decision = new {
            mode = "FirstMatch",
            branches = new[] { new { condition = Conditional(AmountExcept(1)), workflow = ApprovalStep("fast", host.Checker) } },
            onNoMatch = new { kind = "Workflow", workflow = Gate(AmountExcept(1), host.Checker) }
        }};
        var executionDocument = WorkflowDocument(root);
        var flatCriteria = new[] { new Criterion("amount", CriterionOperator.Eq, [new FieldValue.Number(1)]) };
        var result = await CriteriaResult(maker.PostAsJsonAsync(InspectRoute, new {
            schemaCode = "payment", schemaVersion = 1, executionDocument, flatCriteria, context = new { amount = 2 }
        }, Json));
        Assert.Equal("EntryNotMatched", result.GetProperty("outcome").GetString());
        Assert.Empty(result.GetProperty("nodes").EnumerateArray());
        var unreachable = result.GetProperty("findings").EnumerateArray()
            .Where(f => f.GetProperty("kind").GetString() == "UnreachableBranch")
            .Select(f => f.GetProperty("subject").GetString()).ToArray();
        Assert.Contains("fast", unreachable);
        Assert.Contains("director", unreachable);
        Assert.True(result.GetProperty("blocksPublication").GetBoolean());
    }

    [Fact]
    public async Task DesignerRequiresExplicitFallbackAndSeparateSimulationPermission()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var other = host.Client("maker", host.B);
        await PrepareDesigner(host, maker, optional: true);
        var missing = new { id = "gate", type = "Decision", decision = new { mode = "FirstMatch", branches =
            new[] { new { condition = Conditional(AmountExcept(0)), workflow = ApprovalStep("a", host.Maker) } } } };
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(InspectRoute, RouteTest(missing, new { })));
        var root = Gate(AmountExcept(0), host.Maker);
        var input = RouteTest(root, new { });
        var result = await CriteriaResult(maker.PostAsJsonAsync(InspectRoute, input));
        Assert.Equal("UnknownCriteria", result.GetProperty("outcome").GetString());
        Assert.Equal("Unknown", PreviewNode(result, "director").GetProperty("condition").GetString());
        await ExpectCriteria(HttpStatusCode.NotFound, other.PostAsJsonAsync(InspectRoute, input));
        await host.Write("DELETE FROM SecurityGrants WHERE TenantId=$tenant AND PrincipalId=$id AND Permission=$permission",
            ("$tenant", host.A.ToString("D")), ("$id", host.Maker.ToString("D")), ("$permission", (int)ApprovalPermission.Simulate));
        await ExpectCriteria(HttpStatusCode.Forbidden, maker.PostAsJsonAsync(InspectRoute, input));
        await ExpectCriteria(HttpStatusCode.OK, maker.PostAsJsonAsync(InspectRoute,
            new { schemaCode = "payment", schemaVersion = 1, executionDocument = WorkflowDocument(root) }));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }

    [Fact]
    public async Task DesignerExplainsIndependentParallelMatchesAndRepeatedRequirements()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await PrepareDesigner(host, maker);
        object Check(string id) => new { id, type = "Decision", decision = new {
            mode = "ExclusiveMatch", onNoMatch = new { kind = "Skip" },
            branches = new[] { new { condition = Conditional(AmountExcept(0)), workflow = ApprovalStep(id + "-step", host.Checker) } }
        }};
        var root = new { id = "parallel", type = "Parallel", children = new[] { Check("risk"), Check("audit") },
            onAllChildrenSkipped = new { kind = "Error" } };
        var result = await CriteriaResult(maker.PostAsJsonAsync(InspectRoute, RouteTest(root, new { amount = 5 })));
        Assert.False(result.GetProperty("blocksPublication").GetBoolean());
        var findings = result.GetProperty("findings").EnumerateArray().ToArray();
        Assert.Contains(findings, f => f.GetProperty("kind").GetString() == "Overlap" &&
            f.GetProperty("severity").GetString() == "Information");
        Assert.Contains(findings, f => f.GetProperty("kind").GetString() == "RepeatedRequirement" &&
            f.GetProperty("severity").GetString() == "Warning");
        Assert.Equal("Active", PreviewNode(result, "risk-step").GetProperty("phase").GetString());
        Assert.Equal("Active", PreviewNode(result, "audit-step").GetProperty("phase").GetString());
        Assert.Equal("Infeasible", result.GetProperty("feasibility").GetString());
    }

    [Fact]
    public async Task DesignerRejectsDuplicateStepIdsUnknownFlatFieldsAndUnpublishedPins()
    {
        using var host = new Host();
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        await PrepareDesigner(host, maker);
        var duplicate = new { id = "director", type = "Sequence", children = new[] { Gate(AmountExcept(0), host.Maker) } };
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(InspectRoute, RouteTest(duplicate, new { amount = 2 })));
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(InspectRoute, new {
            schemaCode = "payment", schemaVersion = 1, executionDocument = WorkflowDocument(Gate(AmountExcept(0), host.Maker)),
            flatCriteria = new[] { new { key = "unknown", op = "EQ", values = new[] { 1 } } }
        }));
        var draft = await CriteriaResult(maker.PostAsJsonAsync(CriteriaApi + "/drafts", CriteriaDraft(AmountExcept(0))));
        var unpublished = Gate(Pin(draft.GetProperty("definitionId").GetGuid()), host.Maker);
        await ExpectCriteria(HttpStatusCode.BadRequest, maker.PostAsJsonAsync(InspectRoute, RouteTest(unpublished, new { amount = 2 })));
        Assert.Equal(0L, await host.Count("SELECT COUNT(*) FROM ApprovalRequests"));
    }
}
