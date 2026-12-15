using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Approval.Tests;

/// <summary>
/// M1.03 characterization of the actual relational model before any destructive
/// tenant-qualified key rebuild. These tests are regression guards, not claims
/// of production multi-tenant isolation.
/// </summary>
public sealed class TenantCompositeKeyReadinessTests
{
    private static Store Open(string connectionString) =>
        new(new DbContextOptionsBuilder<Store>().UseSqlite(connectionString).Options);

    [Fact]
    public async Task LegacySchemaAndPolicyRelationshipsMustSurviveTenantKeyRebuild()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            ForeignKeys = true
        }.ToString();
        try
        {
            var ruleId = Guid.NewGuid();
            await using (var db = Open(cs))
            {
                await db.Database.EnsureCreatedAsync();
                db.Schemas.Add(new SchemaRow { Code = "invoice", Version = 1 });
                db.Rules.Add(new RuleRow
                {
                    Id = ruleId, Version = 1, Customer = "demo", Code = "invoice",
                    SchemaVersion = 1, Status = "Published", Maker = "original maker"
                });
                await db.SaveChangesAsync();
            }

            await TenantVersionMigration.InitializeAsync(cs);
            await TenantVersionMigration.InitializeAsync(cs);

            await using var verify = Open(cs);
            Assert.Equal(1, await verify.Schemas.CountAsync());
            var historical = await verify.Rules.AsNoTracking().SingleAsync();
            Assert.Equal(ruleId, historical.Id);
            Assert.Equal("original maker", historical.Maker);
            Assert.Equal("invoice", historical.Code);
            Assert.Equal(1, historical.SchemaVersion);
            var connection = verify.Database.GetDbConnection();
            await connection.OpenAsync();
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA foreign_key_check;";
                await using var violations = await command.ExecuteReaderAsync();
                Assert.False(await violations.ReadAsync(), "Legacy migration must preserve relational integrity.");
            }
            finally { await connection.CloseAsync(); }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task CurrentStoreSchemaAndPolicyKeysRemainGlobalUntilExplicitRebuild()
    {
        // This is a deliberately bounded characterization: the present EF model
        // does not yet support the same schema code/version or rule ID/version
        // under different tenant IDs. Do not remove this check until the actual
        // composite-key migration and tenant-isolation cases replace it.
        await using var db = Open("Data Source=:memory:");
        var schemaKey = db.Model.FindEntityType(typeof(SchemaRow))!.FindPrimaryKey()!;
        Assert.Equal(new[] { nameof(SchemaRow.Code), nameof(SchemaRow.Version) },
            schemaKey.Properties.Select(p => p.Name));
        var policyKey = db.Model.FindEntityType(typeof(RuleRow))!.FindPrimaryKey()!;
        Assert.Equal(new[] { nameof(RuleRow.Id), nameof(RuleRow.Version) },
            policyKey.Properties.Select(p => p.Name));
    }
}
