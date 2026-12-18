using Approval.Application;
using Microsoft.EntityFrameworkCore;

namespace Approval;

// Tenant business/migration target used by the secure host. Production access
// is through the tenant-scoped repository; the isolated demo uses legacy Store.
public sealed class TenantBusinessStore(DbContextOptions<TenantBusinessStore> options) : DbContext(options)
{
    public DbSet<TestCaseRow> TestCases => Set<TestCaseRow>();
    public DbSet<TestExecutionRow> TestExecutions => Set<TestExecutionRow>();
    public DbSet<SchemaRow> Schemas => Set<SchemaRow>();
    public DbSet<RuleRow> Rules => Set<RuleRow>();
    public DbSet<GroupRow> Groups => Set<GroupRow>();
    public DbSet<AuditRow> Audit => Set<AuditRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        Store.ConfigureModel(b, tenantKeys: true, Database.IsNpgsql());

        var permissions = b.Entity<CriteriaPermissionsRow>();
        permissions.ToTable("CriteriaPermissions");
        permissions.Property<string>("TenantId").IsRequired().ValueGeneratedNever();
        permissions.HasKey("TenantId", "Code", "SchemaVersion");
        permissions.HasOne<SchemaRow>().WithMany().HasForeignKey("TenantId", "Code", "SchemaVersion")
            .OnDelete(DeleteBehavior.Restrict);

        var versions = b.Entity<NamedCriteriaRow>();
        versions.ToTable("NamedCriteriaVersions", table =>
        {
            table.HasCheckConstraint("CK_Criteria_Version", Database.IsNpgsql() ? "\"Version\" > 0" : "Version > 0");
            table.HasCheckConstraint("CK_Criteria_Checker", Database.IsNpgsql()
                ? "\"CheckerPrincipalId\" IS NULL OR \"MakerPrincipalId\" <> \"CheckerPrincipalId\""
                : "CheckerPrincipalId IS NULL OR MakerPrincipalId <> CheckerPrincipalId");
        });
        versions.Property<string>("TenantId").IsRequired().ValueGeneratedNever();
        versions.HasKey("TenantId", "DefinitionId", "Version");
        versions.HasOne<CriteriaPermissionsRow>().WithMany().HasForeignKey("TenantId", "Code", "SchemaVersion")
            .OnDelete(DeleteBehavior.Restrict);
        versions.HasOne<PrincipalStorageRow>().WithMany().HasForeignKey(x => x.MakerPrincipalId)
            .OnDelete(DeleteBehavior.Restrict);
        versions.HasOne<PrincipalStorageRow>().WithMany().HasForeignKey(x => x.CheckerPrincipalId)
            .OnDelete(DeleteBehavior.Restrict);
        versions.Property(x => x.CheckerPrincipalId).IsConcurrencyToken();
    }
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
