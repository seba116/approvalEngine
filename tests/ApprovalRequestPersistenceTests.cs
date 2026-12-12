using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class ApprovalRequestPersistenceTests
{
    [Fact]
    public async Task TiedWorkflowAndLegacyPolicyRemainIndependentAlternatives()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        await using var db = new Store(options);
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var repository = new EfApprovalRepository(db);
        var configuration = new ApprovalService(repository);
        var service = new ApprovalRequestService(repository);
        var policy = new Policy("Ordered alternative", 0, [new Criterion("amount", CriterionOperator.Between, [new FieldValue.Number(0), new FieldValue.Number(100000)])],
            new Node(SignatureNodeType.And, Children: [
                new Node(SignatureNodeType.User, "Alice"), new Node(SignatureNodeType.User, "Bob")]));
        var draft = await configuration.SaveDraft(new DraftRequest(null, "PAYMENT_VALIDATION", 1, policy, "Maker"));
        Assert.True(draft.Success, draft.Error);
        var rule = Assert.IsType<RuleRow>(draft.Value);
        await service.ConfigureWorkflow(rule.Id, rule.Version, [
            new() { Id = "root", Type = WorkflowNodeType.Sequence },
            new() { Id = "first", ParentId = "root", Position = 0, Type = WorkflowNodeType.Approval, ExpressionPath = "0" },
            new() { Id = "last", ParentId = "root", Position = 1, Type = WorkflowNodeType.Approval, ExpressionPath = "1" }
        ]);
        Assert.True((await configuration.PublishDraft(rule.Id, rule.Version, new PublishRequest("Checker"))).Success);
        var request = await service.Start(new("PAYMENT_VALIDATION", 1,
            new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100),
                ["currency"] = new FieldValue.Text("EUR") }, "payment-tied", "1", "Maker"));
        Assert.Equal(2, request.Snapshot.Rules.Length);
        var workflow = Assert.Single(request.Workflows!);
        var first = workflow.Children![0].Id;
        var last = workflow.Children[1].Id;
        await Assert.ThrowsAsync<ArgumentException>(() => service.Apply(request.Id,
            new(Guid.NewGuid(), 1, "sign", "Bob", last)));
        var partial = await service.Apply(request.Id, new(Guid.NewGuid(), 1, "sign", "Alice", first));
        Assert.Equal(RequestStatus.InProgress, partial.Status);
        var approved = await service.Apply(request.Id, new(Guid.NewGuid(), 2, "sign", "Bob", last));
        Assert.Equal(RequestStatus.Approved, approved.Status);
    }

    [Fact]
    public async Task RequestSurvivesReloadAndUsesFrozenMembership()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        Guid id;
        await using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            var service = new ApprovalRequestService(new EfApprovalRepository(db));
            var request = await service.Start(new("PAYMENT_VALIDATION", 1,
                new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100),
                    ["currency"] = new FieldValue.Text("EUR") }, "payment-1", "1", "Maker"));
            id = request.Id;
            Assert.Equal(RequestStatus.Pending, request.Status);
            var group = await db.Groups.FindAsync("demo", "CEO");
            group!.SetMembers(new[] { "NewCEO" });
            await db.SaveChangesAsync();
        }
        var command = new RequestCommand(Guid.NewGuid(), 1, "sign", "John");
        await using (var db = new Store(options))
        {
            var service = new ApprovalRequestService(new EfApprovalRepository(db));
            var result = await service.Apply(id, command);
            Assert.Equal(RequestStatus.Approved, result.Status);
            Assert.Equal(2, result.Version);
        }
        await using (var db = new Store(options))
        {
            var service = new ApprovalRequestService(new EfApprovalRepository(db));
            var result = await service.Apply(id, command);
            Assert.Equal(2, result.Events.Length);
            Assert.Equal(2, result.Version);
            Assert.Equal(RequestStatus.Approved, result.Status);
            Assert.Contains("John", result.Snapshot.Groups["CEO"]);
        }
    }

    [Fact]
    public async Task ExistingRelationalDatabaseGainsRequestTablesWithoutLosingPolicies()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        await using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            await db.Database.ExecuteSqlRawAsync("""
                DROP TABLE RequestWorkflowNodes;
                DROP TABLE RequestGroupMembers;
                DROP TABLE RequestEvents;
                DROP TABLE RequestContext;
                DROP TABLE RequestGroups;
                DROP TABLE RequestRules;
                DROP TABLE ApprovalRequests;
                DROP TABLE PublishedWorkflowNodes;
                DROP TABLE PublishedWorkflows;
                """);
        }
        await using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            var service = new ApprovalRequestService(new EfApprovalRepository(db));
            var request = await service.Start(new("PAYMENT_VALIDATION", 1,
                new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100),
                    ["currency"] = new FieldValue.Text("EUR") }, "migration-payment", "1", "Maker"));
            Assert.Equal(RequestStatus.Pending, request.Status);
            Assert.Equal(RequestStatus.Approved, (await service.Apply(request.Id,
                new(Guid.NewGuid(), 1, "sign", "John"))).Status);
        }
    }
}
