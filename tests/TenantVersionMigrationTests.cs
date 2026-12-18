using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Approval.Tests;

public sealed class TenantVersionMigrationTests
{
    [Theory]
    [InlineData("demo")]
    [InlineData("other")]
    public async Task LegacyOwnershipMigrationPreservesVersionsOrRefusesAmbiguity(string customer)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        try
        {
            await using var db = new SqliteConnection(cs);
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE Schemas(Code TEXT, Version INTEGER, PRIMARY KEY(Code,Version));
                CREATE TABLE Rules(Id TEXT, Version INTEGER, Customer TEXT, Code TEXT, SchemaVersion INTEGER, Maker TEXT, PRIMARY KEY(Id,Version));
                INSERT INTO Schemas VALUES ('invoice',1),('invoice',2);
                INSERT INTO Rules VALUES ('policy',1,$customer,'invoice',1,'historical maker'),('policy',2,$customer,'invoice',2,'new maker');
                """;
            cmd.Parameters.AddWithValue("$customer", customer);
            await cmd.ExecuteNonQueryAsync();
            if (customer == "demo")
            {
                await TenantVersionMigration.InitializeAsync(cs);
                await TenantVersionMigration.InitializeAsync(cs);
                cmd.CommandText = "SELECT COUNT(*) FROM TenantPolicyVersions";
                Assert.Equal(2L, await cmd.ExecuteScalarAsync());
                cmd.CommandText = "SELECT COUNT(*) FROM TenantSchemaVersions";
                Assert.Equal(2L, await cmd.ExecuteScalarAsync());
                cmd.CommandText = "INSERT INTO SecurityTenants VALUES ('other','Other'); INSERT INTO TenantPolicyVersions VALUES ('other','policy',1,'invoice',1)";
                await Assert.ThrowsAsync<SqliteException>(async () => { await cmd.ExecuteNonQueryAsync(); });
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => TenantVersionMigration.InitializeAsync(cs));
                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='TenantPolicyVersions'";
                Assert.Equal(0L, await cmd.ExecuteScalarAsync());
            }
            cmd.CommandText = "SELECT Maker FROM Rules WHERE Version=1";
            Assert.Equal("historical maker", await cmd.ExecuteScalarAsync());
            cmd.CommandText = "SELECT COUNT(*) FROM Rules";
            Assert.Equal(2L, await cmd.ExecuteScalarAsync());
        }
        finally { File.Delete(path); }
    }
}
