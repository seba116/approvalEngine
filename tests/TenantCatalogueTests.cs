using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Approval.Tests;

public sealed class TenantCatalogueTests
{
    [Fact]
    public async Task AdditiveMigrationPreservesLegacyRowsAndIsIdempotent()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        try
        {
            await using var db = new SqliteConnection(cs);
            await db.OpenAsync();
            await Execute(db, "CREATE TABLE Legacy (Id INTEGER PRIMARY KEY, Actor TEXT); INSERT INTO Legacy VALUES (7, 'old actor');");
            var source = new SqliteTenantMembershipSource(cs);
            await source.InitializeAsync();
            await source.InitializeAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT Actor FROM Legacy WHERE Id=7";
            Assert.Equal("old actor", await cmd.ExecuteScalarAsync());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task MembershipGrantsAreTenantQualifiedAndForeignKeysRejectOrphans()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var p = Guid.NewGuid();
        try
        {
            var source = new SqliteTenantMembershipSource(cs);
            await source.InitializeAsync();
            await using var db = new SqliteConnection(cs);
            await db.OpenAsync();
            await Execute(db, $"INSERT INTO SecurityTenants VALUES ('{a}','A'), ('{b}','B'); INSERT INTO SecurityPrincipals VALUES ('{p}','issuer','subject',1); INSERT INTO SecurityMemberships VALUES ('{a}','{p}',1); INSERT INTO SecurityGrants VALUES ('{a}','{p}',{(int)ApprovalPermission.SignRequest});");
            Assert.Null(await source.FindAsync(p,b));
            await Assert.ThrowsAsync<SqliteException>(() => Execute(db, $"INSERT INTO SecurityGrants VALUES ('{b}','{p}',1)"));
            await Execute(db, $"INSERT INTO SecurityMemberships VALUES ('{b}','{p}',1); INSERT INTO SecurityGrants VALUES ('{b}','{p}',{(int)ApprovalPermission.ReadRequest});");
            var principal = new TrustedPrincipal(p,"issuer","subject",PrincipalKind.Human);
            var ca = await TenantContext.ResolveAsync(principal,a,source);
            var cb = await TenantContext.ResolveAsync(principal,b,source);
            Assert.True(ApprovalAuthorization.Allows(ca,a,ApprovalPermission.SignRequest));
            Assert.False(ApprovalAuthorization.Allows(cb,b,ApprovalPermission.SignRequest));
            Assert.False(ApprovalAuthorization.Allows(ca,b,ApprovalPermission.ReadRequest));
            Assert.True(ApprovalAuthorization.Allows(cb,b,ApprovalPermission.ReadRequest));
            await Execute(db, $"UPDATE SecurityMemberships SET Active=0 WHERE TenantId='{a}' AND PrincipalId='{p}'");
            Assert.Null(await TenantContext.ResolveAsync(principal,a,source));
            Assert.NotNull(await TenantContext.ResolveAsync(principal,b,source));
        }
        finally { File.Delete(path); }
    }

    private static async Task Execute(SqliteConnection db, string sql)
    {
        await using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
