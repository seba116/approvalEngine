using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class RequestJournalTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.sqlite");
    private string Connection => $"Data Source={path};Pooling=False;Foreign Keys=True";
    public void Dispose() => File.Delete(path);
    private Store Open() => new(new DbContextOptionsBuilder<Store>().UseSqlite(Connection).Options);
    private static ApprovalRequestService Requests(Store db) => new(new EfApprovalRepository(db));
    private static StartApprovalRequest Payment() => new("PAYMENT_VALIDATION", 1,
        new() { ["amount"] = FieldValue.Number.Parse("100.00"), ["currency"] = new FieldValue.Text("EUR") },
        "inv", "42", "Maker");
    private const string Flow = """
        {"version":1,"minimumDistinctSignatures":2,"root":{"id":"root","type":"Sequence","children":[
          {"id":"first","type":"Approval","requirement":{"type":"USER","target":"Alice"}},
          {"id":"last","type":"Approval","requirement":{"type":"USER","target":"Bob"}}]}}
        """;
    private static Policy PaymentPolicy(Node? expression = null) => new("Ordered", 100, [
        new("amount", CriterionOperator.Between, [new FieldValue.Number(0), new FieldValue.Number(1000)])], expression);

    private async Task<RequestView> Start(bool legacySteps = false)
    {
        await using var db = Open();
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var service = new ApprovalService(new EfApprovalRepository(db));
        RequestWorkflowNodeRow Step(string id, int position, string user) => new()
        {
            Id = id, ParentId = "root", Position = position, Type = WorkflowNodeType.Approval,
            Requirements = WorkflowRequirementRow.Flatten(new(SignatureNodeType.User, user))
        };
        var draft = await service.SaveDraft(new(null, Payment().Code, 1, PaymentPolicy(), "Maker",
            legacySteps ? [new() { Id = "root", Type = WorkflowNodeType.Sequence },
                Step("first", 0, "Alice"), Step("last", 1, "Bob")] : null, legacySteps ? null : Flow));
        Assert.True(draft.Success, draft.Error);
        var rule = Assert.IsType<RuleRow>(draft.Value);
        var published = await service.PublishDraft(rule.Id, rule.Version, new("Checker"));
        Assert.True(published.Success, published.Error);
        return await Requests(db).Start(Payment());
    }

    private static RequestCommand First(RequestView view) =>
        new(Guid.NewGuid(), 1, "sign", "Alice", view.WorkflowStates[1].Id);
    private static RequestCommand Last(RequestView view) =>
        new(Guid.NewGuid(), 2, "sign", "Bob", view.WorkflowStates[2].Id);

    [Fact]
    public async Task OriginalOutcomesSurviveFurtherProgressAndRejectedCommandsCannotBecomeValidOnRetry()
    {
        var start = await Start();
        var premature = Last(start);
        var first = First(start);
        RequestView partial;
        await using (var db = Open())
        {
            var service = Requests(db);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.Apply(start.Id, premature));
            Assert.Contains("Stale", error.Message);
            var before = await service.Get(start.Id);
            Assert.Equal(1, before.Version);
            Assert.Single(before.Events);
            partial = await service.Apply(start.Id, first);
        }

        await using (var db = Open())
        {
            var service = Requests(db);
            var replay = await Assert.ThrowsAsync<InvalidOperationException>(() => service.Apply(start.Id, premature));
            Assert.Contains("Stale", replay.Message);
            Assert.Equal(2, (await service.Get(start.Id)).Version);
            foreach (var different in new[] { first with { ExpectedVersion = 2 }, first with { Action = "reject" },
                first with { Actor = "Bob" }, first with { StepId = premature.StepId } })
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.Apply(start.Id, different));
                Assert.Contains("different payload", error.Message);
            }
            Assert.Equal(RequestStatus.Approved, (await service.Apply(start.Id, Last(start))).Status);
        }

        await using var reopened = Open();
        var requests = Requests(reopened);
        var previous = await requests.Apply(start.Id, first);
        Assert.Equal(partial.Status, previous.Status);
        Assert.Equal(partial.Version, previous.Version);
        Assert.Equal(partial.Events, previous.Events);
        Assert.Equal(partial.WorkflowStates, previous.WorkflowStates);
        Assert.Equal(RequestStatus.Approved, (await requests.Get(start.Id)).Status);
        Assert.Equal(4, await reopened.Set<RequestOutcomeRow>().CountAsync());
        Assert.Equal(1, await reopened.Set<RequestOutcomeRow>().CountAsync(o => !o.Accepted));
    }

    [Theory]
    [InlineData("sign")]
    [InlineData("reject")]
    public async Task RefusalsAreDurableWithoutAdvancingBusinessState(string action)
    {
        var view = await Start();
        var invalid = First(view) with { Action = action, Actor = "Outsider" };
        for (int i = 0; i < 2; i++)
        {
            await using var db = Open();
            var service = Requests(db);
            var error = await Record.ExceptionAsync(() => service.Apply(view.Id, invalid));
            if (action == "sign") Assert.IsType<ArgumentException>(error);
            else Assert.IsType<UnauthorizedAccessException>(error);
            Assert.Equal(view.Events, (await service.Get(view.Id)).Events);
            Assert.Equal(2, await db.Set<RequestOutcomeRow>().CountAsync());
        }
    }

    [Theory]
    [InlineData("sign")]
    [InlineData("reject")]
    public async Task MandatoryEvidenceWriteFailureRollsBackRootEventsAndTracker(string action)
    {
        var start = await Start();
        var command = First(start) with { Action = action };
        await using var db = Open();
        var service = Requests(db);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER Fault BEFORE INSERT ON RequestOutcomes
            BEGIN SELECT RAISE(ABORT,'outcome failure'); END
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => service.Apply(start.Id, command));
        Assert.Equal(start.Events, (await service.Get(start.Id)).Events);
        await using (var fresh = Open())
        {
            var restored = await Requests(fresh).Get(start.Id);
            Assert.Equal(RequestStatus.Pending, restored.Status);
            Assert.Equal(1, restored.Version);
            Assert.Single(restored.Events);
            Assert.Single(await fresh.Set<RequestOutcomeRow>().ToListAsync());
        }
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER Fault");
        var retry = await service.Apply(start.Id, command);
        Assert.Equal(2, retry.Version);
        Assert.Equal(action == "sign" ? RequestStatus.InProgress : RequestStatus.Rejected, retry.Status);
        Assert.Equal(2, await db.Set<RequestOutcomeRow>().CountAsync());
    }

    [Fact]
    public async Task FailedStartCannotLeaveAnOrphanedRequest()
    {
        await using var db = Open();
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER Fault BEFORE INSERT ON RequestOutcomes
            BEGIN SELECT RAISE(ABORT,'start evidence failure'); END
            """);
        await Assert.ThrowsAsync<DbUpdateException>(() => Requests(db).Start(Payment()));
        await using var fresh = Open();
        Assert.Empty(await fresh.Set<ApprovalRequestRow>().ToListAsync());
        Assert.Empty(await fresh.Set<RequestOutcomeRow>().ToListAsync());
    }

    [Theory]
    [InlineData("UPDATE RequestOutcomes SET Document='{{}}'")]
    [InlineData("DELETE FROM RequestOutcomes")]
    [InlineData("UPDATE ApprovalRequests SET ManifestJson=NULL")]
    [InlineData("UPDATE Rules SET ExecutionJson=NULL WHERE ExecutionJson IS NOT NULL")]
    public async Task DatabaseProtectsPersistedEvidence(string sql)
    {
        var view = await Start();
        await using var db = Open();
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync(sql));
        Assert.Equal(view.Events, (await Requests(db).Get(view.Id)).Events);
    }

    [Theory]
    [InlineData("UPDATE RequestContext SET Value='200' WHERE Key='amount'")]
    [InlineData("UPDATE RequestEvents SET Actor='Mallory'")]
    [InlineData("DELETE FROM RequestEvents")]
    [InlineData("UPDATE ApprovalRequests SET Status=2")]
    [InlineData("DROP TRIGGER FreezeOutcome; UPDATE RequestOutcomes SET Document='{}'")]
    [InlineData("DROP TRIGGER KeepOutcome; DELETE FROM RequestOutcomes")]
    public async Task InconsistentEvidenceCannotResumeOrAcceptACommand(string sql)
    {
        var start = await Start();
        await using var db = Open();
        Assert.Equal(start.Events, (await Requests(db).Get(start.Id)).Events);
        await db.Database.ExecuteSqlRawAsync(sql.Replace("{}", "{{}}"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Requests(db).Get(start.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Requests(db).Apply(start.Id, First(start)));
        Assert.Equal(1, (await db.Set<ApprovalRequestRow>().SingleAsync()).Version);
    }

    [Fact]
    public async Task RestartNeedsNoMutablePolicyDataAndSimulationWritesNoOutcomes()
    {
        var start = await Start();
        var first = First(start);
        await using (var db = Open())
        {
            var service = Requests(db);
            var simulated = await service.Simulate(Payment(), null, null, [first, Last(start)]);
            Assert.Equal(RequestStatus.Approved, simulated.Status);
            Assert.Single(await db.Set<RequestOutcomeRow>().ToListAsync());
            await service.Apply(start.Id, first);
            await db.Database.ExecuteSqlRawAsync("UPDATE Rules SET Name='Changed' WHERE Name='Ordered'");
        }
        await using var reopened = Open();
        var result = await Requests(reopened).Apply(start.Id, Last(start));
        Assert.Equal(RequestStatus.Approved, result.Status);
        Assert.Equal("Ordered", Assert.Single(result.Snapshot.Rules).Policy.Name);
        Assert.Equal("100.00", result.Snapshot.Context["amount"].OptionText);
    }

    [Fact]
    public async Task UnorderedMinimumSurvivesBothSimulationAndRestart()
    {
        await using var db = Open();
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var config = new ApprovalService(new EfApprovalRepository(db));
        var expression = new Node(SignatureNodeType.Or, Children: [
            new(SignatureNodeType.User, "John"), new(SignatureNodeType.NOf, "Treasury", 2)]);
        var draft = await config.SaveDraft(new(null, Payment().Code, 1, PaymentPolicy(expression), "Maker",
            ExecutionDocument: """{"version":1,"minimumDistinctSignatures":2}"""));
        Assert.True(draft.Success, draft.Error);
        var rule = Assert.IsType<RuleRow>(draft.Value);
        Assert.True((await config.PublishDraft(rule.Id, 1, new("Checker"))).Success);
        var first = new RequestCommand(Guid.NewGuid(), 1, "sign", "John");
        var service = Requests(db);
        Assert.Equal(RequestStatus.InProgress, (await service.Simulate(Payment(), null, null, [first])).Status);
        var start = await service.Start(Payment());
        Assert.Equal(RequestStatus.InProgress, (await service.Apply(start.Id, first)).Status);
        await using var other = Open();
        var done = await Requests(other).Apply(start.Id, new(Guid.NewGuid(), 2, "sign", "Bob"));
        Assert.Equal(2, Assert.Single(done.Snapshot.Rules).MinimumDistinctSignatures);
        Assert.Equal(RequestStatus.Approved, done.Status);
    }

    [Theory]
    [InlineData("""{"version":2}""")]
    [InlineData("""{"version":1,"minimumDistinctSignatures":-1}""")]
    [InlineData("""{"version":1,"minimumDistinctSignatures":2}""")]
    [InlineData("""{"version":1,"allowApprovalWithoutSignatures":true}""")]
    [InlineData("""{"version":1,"minimumDistinctSignatures":2,"minimumDistinctSignatures":1}""")]
    public async Task InvalidDefinitionsCannotBeStoredOrDowngradedToLegacy(string document)
    {
        await using var db = Open();
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var service = new ApprovalService(new EfApprovalRepository(db));
        var result = await service.SaveDraft(new(null, Payment().Code, 1,
            PaymentPolicy(new(SignatureNodeType.User, "John")), "Maker", ExecutionDocument: document));
        Assert.False(result.Success);
        Assert.Empty(await db.Rules.Where(r => r.Name == "Ordered").ToListAsync());
    }

    [Fact]
    public async Task UpgradeOfPartiallySignedLegacyDatabaseDoesNotInventHistory()
    {
        var start = await Start(legacySteps: true);
        RequestView prior;
        await using (var db = Open())
        {
            prior = await Requests(db).Apply(start.Id, First(start));
            await db.Database.ExecuteSqlRawAsync("""
                DROP TABLE RequestOutcomes;
                DROP TRIGGER FreezeManifest;
                DROP TRIGGER FreezeExecution;
                ALTER TABLE ApprovalRequests DROP COLUMN ManifestJson;
                ALTER TABLE Rules DROP COLUMN ExecutionJson;
                """);
        }
        await using (var db = Open())
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            Assert.Empty(await db.Set<RequestOutcomeRow>().ToListAsync());
            Assert.Null((await db.Set<ApprovalRequestRow>().SingleAsync()).ManifestJson);
            var service = Requests(db);
            var view = await service.Get(start.Id);
            Assert.Equal(prior.WorkflowStates, view.WorkflowStates);
            Assert.Equal(prior.Events, view.Events);
            Assert.Equal(RequestStatus.Approved, (await service.Apply(start.Id, Last(start))).Status);
        }
        await using var reopened = Open();
        Assert.Equal(RequestStatus.Approved, (await Requests(reopened).Get(start.Id)).Status);
        Assert.Equal(3, (await reopened.Set<RequestOutcomeRow>().SingleAsync()).ResultVersion);
    }
}
