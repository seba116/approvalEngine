using Approval;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public sealed class ExecutionMigrationTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.sqlite");
    private string Connection => $"Data Source={path};Foreign Keys=True;Pooling=False";
    private TenantBusinessStore Open() =>
        new(new DbContextOptionsBuilder<TenantBusinessStore>().UseSqlite(Connection).Options);
    public void Dispose() => File.Delete(path);

    private async Task CreatePreviousStore()
    {
        await using var db = Open();
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("""
            DROP TABLE RequestOutcomes;
            ALTER TABLE Rules DROP COLUMN ExecutionJson;
            ALTER TABLE ApprovalRequests DROP COLUMN ManifestJson;
            INSERT INTO SecurityTenants(Id,Name) VALUES ('tenant','Preserved');
            INSERT INTO Schemas(TenantId,Code,Version) VALUES ('tenant','PAYMENT',1);
            INSERT INTO ApprovalRequests(TenantId,Id,Customer,ResourceId,ResourceVersion,Version,Status,Code,SchemaVersion)
              VALUES ('tenant','C47F3701-AFED-4A46-B23A-410190877AAA','tenant','R','1',1,0,'PAYMENT',1);
            """);
    }

    [Fact]
    public async Task SecureUpgradeIsExplicitRepeatableAndLeavesOldRequestsUnbound()
    {
        await CreatePreviousStore();
        await using var db = Open();
        await db.Database.OpenConnectionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecutionMigration.VerifyAsync(db));
        await ExecutionMigration.ApplyAsync(Connection);
        await ExecutionMigration.VerifyAsync(db);
        var version = (await db.Database.SqlQueryRaw<long>("PRAGMA schema_version").ToListAsync()).Single();
        await ExecutionMigration.ApplyAsync(Connection);
        Assert.Equal(version, (await db.Database.SqlQueryRaw<long>("PRAGMA schema_version").ToListAsync()).Single());
        var request = await db.Set<Approval.Application.ApprovalRequestRow>().SingleAsync();
        Assert.Null(request.ManifestJson);
        Assert.Equal("R", request.ResourceId);
        Assert.Empty(await db.Set<Approval.Application.RequestOutcomeRow>().ToListAsync());
    }

    [Theory]
    [InlineData("ALTER TABLE Rules ADD COLUMN ExecutionJson TEXT NULL")]
    [InlineData("CREATE TABLE RequestOutcomes(Id TEXT PRIMARY KEY)")]
    public async Task PartialSchemaFailsClosed(string change)
    {
        await CreatePreviousStore();
        await using var db = Open();
        await db.Database.ExecuteSqlRawAsync(change);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecutionMigration.ApplyAsync(Connection));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>(
            "SELECT count(*) AS Value FROM pragma_table_info('ApprovalRequests') WHERE name='ManifestJson'").SingleAsync());
    }

    [Fact]
    public async Task InvalidTriggerRollsBackEverySchemaChange()
    {
        await CreatePreviousStore();
        await using var db = Open();
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FreezeExecution BEFORE UPDATE ON Rules BEGIN SELECT 1; END");
        await Assert.ThrowsAsync<SqliteException>(() => ExecutionMigration.ApplyAsync(Connection));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("""
            SELECT (SELECT count(*) FROM pragma_table_info('Rules') WHERE name='ExecutionJson') +
                   (SELECT count(*) FROM pragma_table_info('ApprovalRequests') WHERE name='ManifestJson') +
                   (SELECT count(*) FROM sqlite_schema WHERE name='RequestOutcomes') AS Value
            """).SingleAsync());
    }

    [Fact]
    public async Task StartupRejectsLostProtectionOrWrongOutcomeIndex()
    {
        await CreatePreviousStore();
        await ExecutionMigration.ApplyAsync(Connection);
        await using var db = Open();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER KeepOutcome");
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecutionMigration.VerifyAsync(db));
        await ExecutionMigration.ApplyAsync(Connection);
        await ExecutionMigration.VerifyAsync(db);
        await db.Database.ExecuteSqlRawAsync("DROP INDEX IX_RequestOutcomes_TenantId_RequestId_ResultVersion");
        await Assert.ThrowsAsync<InvalidOperationException>(() => ExecutionMigration.ApplyAsync(Connection));
    }
}
