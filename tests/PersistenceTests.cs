using Approval.Application;
using Approval;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class PersistenceTests
{
    [Fact]
    public async Task PublishedVersionUniqueAndDraftCanCoexist()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        var id = Guid.NewGuid();
        using (var db = new Store(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Rules.AddRange(new RuleRow { Id = id, Version = 1, Status = "Published" }, new RuleRow { Id = id, Version = 2, Status = "Draft" });
            await db.SaveChangesAsync();
        }

        using (var db = new Store(options))
        {
            Assert.Equal(2, await db.Rules.CountAsync());
            db.Rules.Add(new RuleRow { Id = id, Version = 3, Status = "Published" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }
}
