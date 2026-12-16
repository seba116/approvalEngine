using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Approval.Tests;

public sealed class NamedCriteriaMigrationTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
    private string ConnectionString => new SqliteConnectionStringBuilder
        { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();

    public void Dispose() => File.Delete(path);

    private async Task CreateSecureStore()
    {
        await using var db = new TenantBusinessStore(new DbContextOptionsBuilder<TenantBusinessStore>()
            .UseSqlite(ConnectionString).Options);
        await db.Database.EnsureCreatedAsync();
    }

    private async Task<object?> Execute(string sql)
    {
        await using var db = new SqliteConnection(ConnectionString);
        await db.OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private const string RemoveFeature = "DROP TABLE NamedCriteriaVersions; DROP TABLE CriteriaPermissions;";
    private const string FeatureCount = """
        SELECT COUNT(*) FROM sqlite_schema WHERE type='table'
        AND name IN ('CriteriaPermissions','NamedCriteriaVersions');
        """;

    [Fact]
    public async Task UpgradeRetainsTenantDataAndAllGeneratedIndexesAndCanBeRepeated()
    {
        await CreateSecureStore();
        const string definitions = """
            SELECT group_concat(sql) FROM (SELECT sql FROM sqlite_schema
            WHERE tbl_name IN ('CriteriaPermissions', 'NamedCriteriaVersions') AND sql IS NOT NULL ORDER BY name);
            """;
        var expected = await Execute(definitions);
        await Execute(RemoveFeature + """
            INSERT INTO SecurityTenants(Id,Name) VALUES ('tenant','Preserved');
            INSERT INTO Schemas(TenantId,Code,Version) VALUES ('tenant','PAYMENT',1);
            """);
        await NamedCriteriaMigration.ApplyAsync(ConnectionString);
        Assert.Equal(2L, await Execute(FeatureCount));
        Assert.Equal(expected, await Execute(definitions));
        var schemaVersion = await Execute("PRAGMA schema_version");
        await NamedCriteriaMigration.ApplyAsync(ConnectionString);
        Assert.Equal(schemaVersion, await Execute("PRAGMA schema_version"));
        Assert.Equal("PAYMENT", await Execute("SELECT Code FROM Schemas WHERE TenantId='tenant' AND Version=1"));
    }

    [Fact]
    public async Task MigrationRejectsMissingAndLegacyDatabases()
    {
        await Assert.ThrowsAsync<SqliteException>(() => NamedCriteriaMigration.ApplyAsync(ConnectionString));
        Assert.False(File.Exists(path));
        await using (var db = new Store(new DbContextOptionsBuilder<Store>().UseSqlite(ConnectionString).Options))
            await db.Database.EnsureCreatedAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => NamedCriteriaMigration.ApplyAsync(ConnectionString));
        Assert.Equal(0L, await Execute(FeatureCount));
    }

    [Theory]
    [InlineData("DROP TABLE NamedCriteriaVersions")]
    [InlineData("ALTER TABLE NamedCriteriaVersions ADD COLUMN Unexpected TEXT")]
    public async Task PartialOrIncompatibleSchemaIsNotSilentlyRepaired(string change)
    {
        await CreateSecureStore();
        await Execute(change);
        await using var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => NamedCriteriaMigration.VerifyAsync(connection));
        var schemaVersion = await Execute("PRAGMA schema_version");
        await Assert.ThrowsAsync<InvalidOperationException>(() => NamedCriteriaMigration.ApplyAsync(ConnectionString));
        Assert.Equal(schemaVersion, await Execute("PRAGMA schema_version"));
    }

    [Fact]
    public async Task IntegrityFailureRollsBackBothTables()
    {
        await CreateSecureStore();
        await Execute(RemoveFeature + """
            PRAGMA foreign_keys=OFF;
            INSERT INTO Schemas(TenantId,Code,Version) VALUES ('absent','PAYMENT',1);
            """);
        await Assert.ThrowsAsync<InvalidOperationException>(() => NamedCriteriaMigration.ApplyAsync(ConnectionString));
        Assert.Equal(0L, await Execute(FeatureCount));
    }
}
