using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Approval.Tests;

public sealed class TenantVersionFullModelTests
{
    private sealed class Source(TenantMembership membership) : ITenantMembershipSource
    {
        public Task<TenantMembership?> FindAsync(Guid principalId, Guid tenantId,
            CancellationToken cancellationToken = default) => Task.FromResult<TenantMembership?>(membership);
    }

    private static async Task<TenantContext> Context(Guid tenant, params ApprovalPermission[] grants)
    {
        var p = new TrustedPrincipal(Guid.NewGuid(), "issuer", "subject", PrincipalKind.Human);
        return (await TenantContext.ResolveAsync(p, tenant,
            new Source(new TenantMembership(p.Id, tenant, true, grants))))!;
    }

    [Fact]
    public async Task FullStoreMigrationPreservesVersionsAndDeniesForeignTenantReads()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        try
        {
            await using var db = new Store(new DbContextOptionsBuilder<Store>().UseSqlite(cs).Options);
            await db.Database.EnsureCreatedAsync();
            var id = Guid.NewGuid();
            db.Schemas.AddRange(new SchemaRow { Code = "invoice", Version = 1 },
                new SchemaRow { Code = "invoice", Version = 2 });
            db.Rules.AddRange(new RuleRow { Id = id, Version = 1, Customer = "demo", Code = "invoice",
                SchemaVersion = 1, Maker = "old maker", Status = "Retired" },
                new RuleRow { Id = id, Version = 2, Customer = "demo", Code = "invoice",
                SchemaVersion = 2, Maker = "new maker", Status = "Published" });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await TenantVersionMigration.InitializeAsync(cs);
            await TenantVersionMigration.InitializeAsync(cs);
            var legacy = Guid.Parse(TenantVersionMigration.LegacyTenantId);
            var reader = new TenantVersionReader(db, await Context(legacy, ApprovalPermission.ReadSchema, ApprovalPermission.ReadPolicy));
            Assert.Equal(1, (await reader.FindSchemaAsync("invoice", 1))!.Version);
            Assert.Equal("old maker", (await reader.FindPolicyAsync(id, 1))!.Maker);
            Assert.Equal("new maker", (await reader.FindPolicyAsync(id, 2))!.Maker);
            Assert.Null(await reader.FindPolicyAsync(id, 3));
            var foreign = new TenantVersionReader(db, await Context(Guid.NewGuid(), ApprovalPermission.ReadSchema, ApprovalPermission.ReadPolicy));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => foreign.FindSchemaAsync("invoice", 1));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => foreign.FindPolicyAsync(id, 1));
            var denied = new TenantVersionReader(db, await Context(legacy));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied.FindPolicyAsync(id, 1));
            Assert.Equal(2, await db.Rules.CountAsync());
        }
        finally { File.Delete(path); }
    }
}
