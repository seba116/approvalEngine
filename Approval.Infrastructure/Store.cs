using Approval.Application;
using Microsoft.EntityFrameworkCore;

namespace Approval;
public class Store(DbContextOptions<Store> options) : DbContext(options)
{
    public DbSet<TestCaseRow> TestCases => Set<TestCaseRow>();
    public DbSet<TestExecutionRow> TestExecutions => Set<TestExecutionRow>();
    public DbSet<SchemaRow> Schemas => Set<SchemaRow>();
    public DbSet<RuleRow> Rules => Set<RuleRow>();
    public DbSet<GroupRow> Groups => Set<GroupRow>();
    public DbSet<AuditRow> Audit => Set<AuditRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<SchemaRow>().HasKey(x => new { x.Code, x.Version });
        b.Entity<RuleRow>().HasKey(x => new { x.Id, x.Version });
        b.Entity<GroupRow>().HasKey(x => new { x.Customer, x.Id });
        b.Entity<RuleRow>().HasIndex(x => new { x.Customer, x.Code, x.Status });
        b.Entity<RuleRow>().HasIndex(x => x.Id).IsUnique().HasFilter("Status = 'Published'");
    }
}
