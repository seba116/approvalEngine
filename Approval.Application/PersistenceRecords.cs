namespace Approval.Application;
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

