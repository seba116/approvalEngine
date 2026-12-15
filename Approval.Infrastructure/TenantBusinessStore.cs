using Approval.Application;
using Microsoft.EntityFrameworkCore;

namespace Approval;

// Tenant configuration/migration target. The existing API still uses Store; do not register
// this context in production DI until scoped repositories and startup migration
// are implemented and the complete security acceptance gate is green.
public sealed class TenantBusinessStore(DbContextOptions<TenantBusinessStore> options) : DbContext(options)
{
    public DbSet<TestCaseRow> TestCases => Set<TestCaseRow>();
    public DbSet<TestExecutionRow> TestExecutions => Set<TestExecutionRow>();
    public DbSet<SchemaRow> Schemas => Set<SchemaRow>();
    public DbSet<RuleRow> Rules => Set<RuleRow>();
    public DbSet<GroupRow> Groups => Set<GroupRow>();
    public DbSet<AuditRow> Audit => Set<AuditRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseSqlite(sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));

    protected override void OnModelCreating(ModelBuilder b) => Store.ConfigureModel(b, tenantKeys: true);
}

// Same table/columns as SqliteTenantMembershipSource. Tenant IDs use the
// canonical lower-case string produced by Guid.ToString("D") in that source.
internal sealed class TenantStorageRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

// Same identity columns and issuer/subject uniqueness as the security catalogue.
// New provenance references this stable identity, never historical actor text.
internal sealed class PrincipalStorageRow
{
    public string Id { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public int Kind { get; set; }
}
