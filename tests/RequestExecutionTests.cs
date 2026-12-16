using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class RequestExecutionTests
{
    private static StartApprovalRequest Payment() => new("PAYMENT_VALIDATION", 1, new()
    {
        ["amount"] = FieldValue.Number.Parse("100.00"),
        ["currency"] = new FieldValue.Text("EUR")
    }, "payment-1", "1", "Maker");

    private static async Task<Guid> PublishSequence(IApprovalRepository repository)
    {
        var config = new ApprovalService(repository);
        var policy = new Policy("Ordered payment", 50, [new Criterion("amount", CriterionOperator.Between,
            [new FieldValue.Number(0), new FieldValue.Number(1000)])], null);
        var draft = await config.SaveDraft(new(null, "PAYMENT_VALIDATION", 1, policy, "Maker", [
            new() { Id = "flow", Type = WorkflowNodeType.Sequence },
            new() { Id = "first", ParentId = "flow", Position = 0, Type = WorkflowNodeType.Approval,
                Requirements = WorkflowRequirementRow.Flatten(new(SignatureNodeType.User, "Alice")) },
            new() { Id = "last", ParentId = "flow", Position = 1, Type = WorkflowNodeType.Approval,
                Requirements = WorkflowRequirementRow.Flatten(new(SignatureNodeType.User, "Bob")) }
        ]));
        Assert.True(draft.Success, draft.Error);
        var rule = Assert.IsType<RuleRow>(draft.Value);
        Assert.True((await config.PublishDraft(rule.Id, rule.Version, new("Checker"))).Success);
        return rule.Id;
    }

    [Fact]
    public void StrictInitialContextChecksExactSpellingAndOptionalAbsence()
    {
        var schema = new Schema("TEST", 2, [
            new("rate", "Rate", FieldKind.Number, [], ["1.00"]),
            new("risk", "Risk", FieldKind.Boolean, [], [], RequiredInContext: false)
        ]);
        var values = new Dictionary<string, FieldValue>(StringComparer.OrdinalIgnoreCase)
            { ["rate"] = FieldValue.Number.Parse("1.00") };
        var frozen = ContextProcessor.PrepareInitial(schema, values);
        values["rate"] = new FieldValue.Number(1);
        Assert.Equal("1.00", frozen.Values["rate"].OptionText);
        Assert.False(frozen.Values.ContainsKey("risk"));
        Assert.Throws<ArgumentException>(() => ContextProcessor.PrepareInitial(schema, values));
        values.Clear();
        values["RATE"] = FieldValue.Number.Parse("1.00");
        Assert.Throws<ArgumentException>(() => ContextProcessor.PrepareInitial(schema, values));
        values.Clear();
        values["rate"] = FieldValue.Number.Parse("1.00");
        values["risk"] = null!;
        Assert.Throws<ArgumentException>(() => ContextProcessor.PrepareInitial(schema, values));
    }

    [Fact]
    public async Task InvalidInputFailsBeforeTheRequestOrStartEventIsCreated()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new Store(new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options);
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var requests = new ApprovalRequestService(new EfApprovalRepository(db));
        var input = Payment();
        input.Context["routingOutcome"] = new FieldValue.Boolean(true);
        await Assert.ThrowsAsync<ArgumentException>(() => requests.Start(input));
        input.Context.Remove("routingOutcome");
        input.Context.Remove("amount");
        await Assert.ThrowsAsync<ArgumentException>(() => requests.Start(input));
        input.Context["amount"] = new FieldValue.Text("100");
        await Assert.ThrowsAsync<ArgumentException>(() => requests.Simulate(input, null, null, []));
        input = Payment();
        input.Context["currency"] = new FieldValue.Text("USD");
        var error = await Assert.ThrowsAsync<ArgumentException>(() => requests.Start(input));
        Assert.Contains("currency", error.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => requests.Start(input with { SchemaVersion = 2 }));
        Assert.Empty(await db.Set<ApprovalRequestRow>().ToListAsync());
    }

    [Fact]
    public async Task LegacyHistoryWithoutStartEvidenceDoesNotAttributeFieldsToTheSigner()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        Guid id;
        await using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            var requests = new ApprovalRequestService(new EfApprovalRepository(db));
            id = (await requests.Start(Payment())).Id;
            await requests.Apply(id, new(Guid.NewGuid(), 1, "sign", "John"));
            await db.Database.ExecuteSqlRawAsync("DELETE FROM RequestEvents WHERE Position = 0");
        }
        await using var reopened = new Store(options);
        var restored = await new ApprovalRequestService(new EfApprovalRepository(reopened)).Get(id);
        Assert.Equal("John", Assert.Single(restored.Events).Actor);
        Assert.Equal(2, restored.Snapshot.ContextProvenance.Count);
        Assert.All(restored.Snapshot.ContextProvenance, origin =>
        {
            Assert.Equal(ContextSource.Legacy, origin.Source);
            Assert.Null(origin.Actor);
            Assert.Null(origin.At);
            Assert.Null(origin.CommandId);
        });
    }

    [Fact]
    public async Task InitialValuesProvenanceAndPinnedSelectionSurviveReloadAndRetry()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        RequestView start;
        RequestCommand first;
        await using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            var repository = new EfApprovalRepository(db);
            var id = await PublishSequence(repository);
            var service = new ApprovalRequestService(repository);
            var input = Payment();
            start = await service.Start(input);
            input.Context.Clear();
            Assert.Equal(1, start.Snapshot.ContextRevision);
            Assert.Equal("100.00", start.Snapshot.Context["amount"].OptionText);
            var values = Assert.IsAssignableFrom<IDictionary<string, FieldValue>>(start.Snapshot.Context);
            Assert.Throws<NotSupportedException>(() => values["amount"] = new FieldValue.Number(999999));
            Assert.Equal(new[] { "amount", "currency" }, start.Snapshot.ContextProvenance.Select(o => o.Key));
            var origin = Assert.Single(start.Events);
            Assert.All(start.Snapshot.ContextProvenance, o =>
            {
                Assert.Equal(ContextSource.DemoRequest, o.Source);
                Assert.Equal("Maker", o.Actor);
                Assert.Equal(origin.At, o.At);
                Assert.Equal(origin.CommandId, o.CommandId);
            });
            Assert.Equal(id, Assert.Single(start.Snapshot.Rules).Id);
            first = new(Guid.NewGuid(), 1, "sign", "Alice", start.WorkflowStates[1].Id);
            var partial = await service.Apply(start.Id, first);
            Assert.Equal(RequestStatus.InProgress, partial.Status);
            Assert.Equal(WorkflowPhase.Active, start.WorkflowStates[1].Phase);
            Assert.Equal(WorkflowPhase.StructurallyComplete, partial.WorkflowStates[1].Phase);
            Assert.Equal(WorkflowPhase.Active, partial.WorkflowStates[2].Phase);

            // A later publication must not change the policies selected at start.
            var replacement = new Policy("Revised", 100, [new Criterion("amount", CriterionOperator.Between,
                [new FieldValue.Number(0), new FieldValue.Number(1000)])], new(SignatureNodeType.User, "John"));
            var config = new ApprovalService(repository);
            var draft = await config.SaveDraft(new(id, input.Code, input.SchemaVersion, replacement, "Maker"));
            Assert.True(draft.Success, draft.Error);
            Assert.True((await config.PublishDraft(id, 2, new("Checker"))).Success);
        }

        await using var reopened = new Store(options);
        var requests = new ApprovalRequestService(new EfApprovalRepository(reopened));
        var retry = await requests.Apply(start.Id, first);
        Assert.Equal(2, retry.Version);
        Assert.Equal(2, retry.Events.Length);
        Assert.Equal(start.Snapshot.ContextProvenance, retry.Snapshot.ContextProvenance);
        Assert.Equal("100.00", retry.Snapshot.Context["amount"].OptionText);
        Assert.Equal(1, Assert.Single(retry.Snapshot.Rules).Version);
        Assert.Equal(2, Assert.Single((await requests.Start(Payment())).Snapshot.Rules).Version);

        await Assert.ThrowsAsync<InvalidOperationException>(() => requests.Apply(start.Id, first with { Actor = "Bob" }));
        await Assert.ThrowsAsync<ArgumentException>(() => requests.Apply(start.Id, new(Guid.NewGuid(), 2, "updateContext", "Maker")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => requests.Apply(start.Id, new(Guid.NewGuid(), 1, "cancel", "Maker")));
        var final = await requests.Apply(start.Id, new(Guid.NewGuid(), 2, "sign", "Bob", retry.WorkflowStates[2].Id));
        Assert.Equal(RequestStatus.Approved, final.Status);
        Assert.Equal(3, final.Version);
        Assert.All(final.Events, e => Assert.Equal(1, e.ContextRevision));
        Assert.Equal(start.Snapshot.ContextProvenance, final.Snapshot.ContextProvenance);
        Assert.All(final.WorkflowStates, n => Assert.Equal(WorkflowPhase.StructurallyComplete, n.Phase));
    }

    [Theory]
    [InlineData("reject", RequestStatus.Rejected)]
    [InlineData("cancel", RequestStatus.Cancelled)]
    [InlineData("expire", RequestStatus.Expired)]
    public async Task TerminalCommandsCloseActiveStepsInExecutionSimulationAndRegression(string action, RequestStatus status)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new Store(new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options);
        await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        var repository = new EfApprovalRepository(db);
        await PublishSequence(repository);
        var service = new ApprovalRequestService(repository);
        var request = await service.Start(Payment());
        var command = new RequestCommand(Guid.NewGuid(), 1, action, "Alice");
        var simulated = await service.Simulate(Payment(), null, null, [command]);
        var scenario = await service.RunScenario(Payment(), null, null, [
            new("Alice", action, null, status.ToString(), true),
            new("Alice", "sign", "first", status.ToString(), false)
        ]);
        Assert.All(scenario.Checks, item => Assert.True(item.Passed));
        Assert.All(scenario.View.Snapshot.ContextProvenance, p => Assert.Equal(ContextSource.Regression, p.Source));
        Assert.All(simulated.Snapshot.ContextProvenance, p => Assert.Equal(ContextSource.Simulation, p.Source));
        var actual = await service.Apply(request.Id, command);
        Assert.Equal(status, actual.Status);
        Assert.Equal(actual.WorkflowStates, scenario.View.WorkflowStates);
        Assert.Equal(actual.WorkflowStates, simulated.WorkflowStates);
        Assert.Equal(new[] { WorkflowPhase.Closed, WorkflowPhase.Closed, WorkflowPhase.Inactive },
            actual.WorkflowStates.Select(s => s.Phase));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.Apply(request.Id, new(Guid.NewGuid(), 2, "sign", "Alice", request.WorkflowStates[1].Id)));
        Assert.Equal(2, (await service.Get(request.Id)).Version);
        Assert.Single(await db.Set<ApprovalRequestRow>().ToListAsync());
    }
}
