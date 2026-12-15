using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Approval.Tests;

public sealed class TenantGroupRepositoryTests
{
    private sealed class Source(TenantMembership membership) : ITenantMembershipSource
    {
        public Task<TenantMembership?> FindAsync(Guid principalId, Guid tenantId,
            CancellationToken cancellationToken = default) => Task.FromResult<TenantMembership?>(membership);
    }

    private static async Task<TenantContext> Context(Guid tenant, params ApprovalPermission[] grants)
    {
        var principal = new TrustedPrincipal(Guid.NewGuid(), "issuer", "subject", PrincipalKind.Human);
        return (await TenantContext.ResolveAsync(principal, tenant,
            new Source(new TenantMembership(principal.Id, tenant, true, grants))))!;
    }

    [Fact]
    public async Task SameGroupIdIsIsolatedAndLegacyGroupIsPreserved()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        await using var db = new Store(options);
        await db.Database.EnsureCreatedAsync();
        var legacy = new GroupRow { Customer = "demo", Id = "reviewers" };
        legacy.SetMembers(["historical"]);
        db.Groups.Add(legacy);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var a = new TenantGroupRepository(db, await Context(Guid.NewGuid(), ApprovalPermission.ReadGroup, ApprovalPermission.ManageGroup));
        var b = new TenantGroupRepository(db, await Context(Guid.NewGuid(), ApprovalPermission.ReadGroup, ApprovalPermission.ManageGroup));
        await a.SaveAsync("reviewers", ["alice"]);
        Assert.Null(await b.FindAsync("reviewers"));
        await b.SaveAsync("reviewers", ["bob"]);
        Assert.Equal(new[] {"alice"}, (await a.FindAsync("reviewers"))!.GetMembers());
        Assert.Equal(new[] {"bob"}, (await b.FindAsync("reviewers"))!.GetMembers());
        Assert.Single(await a.ListAsync());
        Assert.Single(await b.ListAsync());
        var old = new TenantGroupRepository(db, await Context(new Guid("7e81b2a1-4fa2-4c54-9a31-5bb29a32d301"), ApprovalPermission.ReadGroup), true);
        Assert.Equal(new[] {"historical"}, (await old.FindAsync("reviewers"))!.GetMembers());
    }

    [Fact]
    public async Task DeniedOperationsAndDirtyUnitOfWorkCannotWrite()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new Store(new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var reader = new TenantGroupRepository(db, await Context(Guid.NewGuid(), ApprovalPermission.ReadGroup));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => reader.SaveAsync("x", ["a"]));
        var writer = new TenantGroupRepository(db, await Context(Guid.NewGuid(), ApprovalPermission.ManageGroup));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => writer.ListAsync());
        db.Groups.Add(new GroupRow { Customer = "other", Id = "x" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.SaveAsync("x", ["a"]));
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Groups.ToListAsync());
    }
}
