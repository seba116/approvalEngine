using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class ExclusivePolicyModeTests
{
    static Policy PolicyFor(bool combination) => new("Exclusive mode", 100,
        [new Criterion("amount", CriterionOperator.Between, [new FieldValue.Number(0), new FieldValue.Number(100000)])],
        combination ? new Node(SignatureNodeType.User, "Alice") : null);

    static RequestWorkflowNodeRow[] Definition(bool valid = true) => [
        new() { Id = "root", Type = WorkflowNodeType.Sequence },
        new() { Id = "first", ParentId = "root", Position = 0, Type = WorkflowNodeType.Approval,
            Requirements = valid ? WorkflowRequirementRow.Flatten(new Node(SignatureNodeType.User, "Alice")) : [] },
        new() { Id = "last", ParentId = "root", Position = 1, Type = WorkflowNodeType.Approval,
            Requirements = WorkflowRequirementRow.Flatten(new Node(SignatureNodeType.User, "Bob")) }
    ];

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public async Task InvalidModeCannotSave(bool combination, bool workflow, bool validSteps)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        await using var db = new Store(options);
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var service = new ApprovalService(new EfApprovalRepository(db));
        var before = await db.Rules.CountAsync();
        var result = await service.SaveDraft(new DraftRequest(null, "PAYMENT_VALIDATION", 1,
            PolicyFor(combination), "Maker", workflow ? Definition(validSteps) : null));
        Assert.False(result.Success);
        Assert.Equal(before, await db.Rules.CountAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExclusiveModeSurvivesPublicationReloadAndExecution(bool combination)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        Guid id;
        int version;
        await using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            var configuration = new ApprovalService(new EfApprovalRepository(db));
            var draft = await configuration.SaveDraft(new DraftRequest(null, "PAYMENT_VALIDATION", 1,
                PolicyFor(combination), "Maker", combination ? null : Definition()));
            Assert.True(draft.Success, draft.Error);
            var row = Assert.IsType<RuleRow>(draft.Value);
            id = row.Id;
            version = row.Version;
            var published = await configuration.PublishDraft(id, version, new PublishRequest("Checker"));
            Assert.True(published.Success, published.Error);
        }
        Guid requestId;
        await using (var db = new Store(options))
        {
            var repository = new EfApprovalRepository(db);
            var configuration = new ApprovalService(repository);
            var rows = Assert.IsAssignableFrom<IEnumerable<RuleRow>>((await configuration.ListRules()).Value);
            var row = Assert.Single(rows.Where(x => x.Id == id && x.Version == version));
            Assert.Equal(combination, row.ToPolicy().Expression is not null);
            Assert.Equal(!combination, row.Workflow is not null);
            var service = new ApprovalRequestService(repository);
            var request = await service.Start(new("PAYMENT_VALIDATION", 1,
                new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100),
                    ["currency"] = new FieldValue.Text("EUR") }, "exclusive-mode", "1", "Maker"));
            requestId = request.Id;
            Assert.Equal(id, Assert.Single(request.Snapshot.Rules).Id);
            if (combination)
            {
                Assert.Empty(request.Workflows!);
                Assert.Equal(RequestStatus.Approved, (await service.Apply(requestId,
                    new(Guid.NewGuid(), 1, "sign", "Alice"))).Status);
            }
            else
            {
                Assert.Null(Assert.Single(request.Snapshot.Rules).Policy.Expression);
                var workflow = Assert.Single(request.Workflows!);
                var first = workflow.Children![0].Id;
                var last = workflow.Children[1].Id;
                await Assert.ThrowsAsync<ArgumentException>(() => service.Apply(requestId,
                    new(Guid.NewGuid(), 1, "sign", "Bob", last)));
                var unchanged = await service.Get(requestId);
                Assert.Equal(1, unchanged.Version);
                Assert.Single(unchanged.Events);
                Assert.Equal(RequestStatus.InProgress, (await service.Apply(requestId,
                    new(Guid.NewGuid(), 1, "sign", "Alice", first))).Status);
            }
        }
        await using (var db = new Store(options))
        {
            var service = new ApprovalRequestService(new EfApprovalRepository(db));
            var request = await service.Get(requestId);
            if (!combination)
            {
                Assert.Null(Assert.Single(request.Snapshot.Rules).Policy.Expression);
                var last = Assert.Single(request.Workflows!).Children![1].Id;
                request = await service.Apply(requestId, new(Guid.NewGuid(), 2, "sign", "Bob", last));
            }
            Assert.Equal(RequestStatus.Approved, request.Status);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DraftReplayUsesSameTransitionsWithoutPersistingRequests(bool combination)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        await using var db = new Store(options);
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var repository = new EfApprovalRepository(db);
        var configuration = new ApprovalService(repository);
        var service = new ApprovalRequestService(repository);
        var draft = await configuration.SaveDraft(new DraftRequest(null, "PAYMENT_VALIDATION", 1,
            PolicyFor(combination), "Maker", combination ? null : Definition()));
        Assert.True(draft.Success, draft.Error);
        var row = Assert.IsType<RuleRow>(draft.Value);
        var input = new StartApprovalRequest("PAYMENT_VALIDATION", 1,
            new() { ["amount"] = new FieldValue.Number(100), ["currency"] = new FieldValue.Text("EUR") },
            "draft-replay", "1", "Maker");
        var preview = await service.Simulate(input, row.Id, row.Version, []);
        Assert.Equal(row.Id, Assert.Single(preview.Snapshot.Rules).Id);
        Assert.Equal(RequestStatus.Pending, preview.Status);
        var steps = combination ? null : Assert.Single(preview.Workflows!).Children;
        var first = new RequestCommand(Guid.NewGuid(), 1, "sign", "Alice", steps?[0].Id);
        var commands = combination ? new[] { first } :
            new[] { first, new RequestCommand(Guid.NewGuid(), 2, "sign", "Bob", steps![1].Id) };
        if (!combination)
            await Assert.ThrowsAsync<ArgumentException>(() => service.Simulate(input, row.Id, row.Version,
                [new(Guid.NewGuid(), 1, "sign", "Bob", steps![1].Id)]));
        var simulated = await service.Simulate(input, row.Id, row.Version, commands);
        Assert.Equal(RequestStatus.Approved, simulated.Status);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.Get(simulated.Id));
        Assert.Equal("Draft", row.Status);
        Assert.True((await configuration.PublishDraft(row.Id, row.Version, new PublishRequest("Checker"))).Success);
        var actual = await service.Start(input);
        foreach (var command in commands) actual = await service.Apply(actual.Id, command);
        Assert.Equal(simulated.Status, actual.Status);
        Assert.Equal(simulated.Version, actual.Version);
        Assert.Equal(simulated.Events.Select(e => (e.Action, e.Actor, e.StepId)),
            actual.Events.Select(e => (e.Action, e.Actor, e.StepId)));
    }
}
