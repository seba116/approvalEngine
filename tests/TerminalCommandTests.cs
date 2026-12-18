using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class TerminalCommandTests
{
    [Theory]
    [InlineData("sign", "reject", false)]
    [InlineData("reject", "sign", false)]
    [InlineData("sign", "sign", false)]
    [InlineData("reject", "reject", false)]
    [InlineData("reject", "reject", true)]
    public async Task CompetingCommandsOnIndependentConnectionsCommitOnlyOneTerminalEvent(
        string firstAction, string secondAction, bool retry)
    {
        var path = Path.Combine(Path.GetTempPath(), $"approval-{Guid.NewGuid():N}.sqlite");
        var options = new DbContextOptionsBuilder<Store>()
            .UseSqlite($"Data Source={path};Foreign Keys=True;Pooling=False").Options;
        static ApprovalRequestService Service(Store db) => new(new EfApprovalRepository(db));
        try
        {
            await using var starter = new Store(options);
            await DemoData.Initialize(starter, ApprovalJson.CreateOptions());
            var original = Service(starter);
            var view = await original.Start(new("PAYMENT_VALIDATION", 1,
                new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(100),
                    ["currency"] = new FieldValue.Text("EUR") }, "concurrent", "1", "Maker"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                original.Apply(view.Id, new(Guid.NewGuid(), view.Version, "reject", "Outsider")));
            var first = new RequestCommand(Guid.NewGuid(), view.Version, firstAction, "John");
            var second = retry ? first : new RequestCommand(Guid.NewGuid(), view.Version, secondAction, "Sarah");

            // Both services already track version one before either enters its transaction.
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int loaded = 0;
            async Task<RequestView?> Submit(RequestCommand command)
            {
                await using var db = new Store(options);
                var service = Service(db);
                Assert.Equal(view.Version, (await service.Get(view.Id)).Version);
                if (Interlocked.Increment(ref loaded) == 2) ready.SetResult();
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
                try { return await service.Apply(view.Id, command); }
                catch (InvalidOperationException ex) when (ex.Message == "Stale request version") { return null; }
            }
            var results = await Task.WhenAll(Task.Run(() => Submit(first)), Task.Run(() => Submit(second)));
            Assert.Equal(retry ? 2 : 1, results.Count(r => r is not null));

            await using var reopened = new Store(options);
            var final = await Service(reopened).Get(view.Id);
            Assert.Equal(2, final.Version);
            Assert.Equal(2, final.Events.Length);
            var terminal = final.Events[1];
            var winner = terminal.CommandId == first.CommandId ? first : second;
            Assert.Equal(winner.CommandId, terminal.CommandId);
            Assert.Equal(winner.Actor, terminal.Actor);
            Assert.Equal(winner.Action, terminal.Action);
            Assert.Equal(winner.Action == "sign" ? RequestStatus.Approved : RequestStatus.Rejected, final.Status);
            Assert.All(results.OfType<RequestView>(), result => Assert.Equal(final.Events, result.Events));

            var replay = await original.Apply(view.Id, winner);
            Assert.Equal(final.Events, replay.Events);
            Assert.Equal(final.Status, replay.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() => original.Apply(view.Id,
                new(Guid.NewGuid(), final.Version, winner.Action == "sign" ? "reject" : "sign", "Sarah")));
            Assert.Equal(final.Events, (await original.Get(view.Id)).Events);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
