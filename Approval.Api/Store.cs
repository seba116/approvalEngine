using Microsoft.EntityFrameworkCore;

namespace Approval;
public class SchemaRow
{
    public string Code { get; set; } = "";
    public int Version { get; set; }
    public string Json { get; set; } = "";
}

public class RuleRow
{
    public Guid Id { get; set; }
    public int Version { get; set; }
    public string Customer { get; set; } = "";
    public string Code { get; set; } = "";
    public int SchemaVersion { get; set; }
    public string Status { get; set; } = "Draft";
    public string Json { get; set; } = "";
    public string Maker { get; set; } = "";
    public string? Checker { get; set; }
}

public class GroupRow
{
    public string Customer { get; set; } = "";
    public string Id { get; set; } = "";
    public string MembersJson { get; set; } = "[]";
}

public class AuditRow
{
    public long Id { get; set; }
    public string Customer { get; set; } = "";
    public string Event { get; set; } = "";
    public string Actor { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

public class TestCaseRow
{
    public Guid Id { get; set; }
    public string Customer { get; set; } = "";
    public string Suite { get; set; } = "";
    public string Name { get; set; } = "";
    public string Json { get; set; } = "";
}

public class TestExecutionRow
{
    public Guid Id { get; set; }
    public string Customer { get; set; } = "";
    public Guid CaseId { get; set; }
    public bool Passed { get; set; }
    public string Json { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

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
