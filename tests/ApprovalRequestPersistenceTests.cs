using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class ApprovalRequestPersistenceTests
{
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
}
