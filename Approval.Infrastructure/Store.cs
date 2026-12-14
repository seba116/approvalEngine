using Approval.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Approval;
public class Store(DbContextOptions<Store> options) : DbContext(options)
{
    public DbSet<TestCaseRow> TestCases => Set<TestCaseRow>();
    public DbSet<TestExecutionRow> TestExecutions => Set<TestExecutionRow>();
    public DbSet<SchemaRow> Schemas => Set<SchemaRow>();
    public DbSet<RuleRow> Rules => Set<RuleRow>();
    public DbSet<GroupRow> Groups => Set<GroupRow>();
    public DbSet<AuditRow> Audit => Set<AuditRow>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.UseSqlite(sqlite => sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery));

    protected override void OnModelCreating(ModelBuilder b)
    {
        var workflows = b.Entity<PublishedWorkflowRow>();
        workflows.ToTable("PublishedWorkflows");
        workflows.HasKey(x => new { x.RuleId, x.RuleVersion });
        workflows.HasOne<RuleRow>().WithMany().HasForeignKey(x => new { Id = x.RuleId, Version = x.RuleVersion }).OnDelete(DeleteBehavior.Restrict);
        workflows.OwnsMany(x => x.Nodes, nodes =>
            {
            Rows(nodes, "PublishedWorkflowNodes", "Id", "RuleId", "RuleVersion");
            nodes.OwnsMany(x => x.Requirements, requirements => Rows(requirements, "PublishedWorkflowRequirements", "Position", "RuleId", "RuleVersion", "NodeId"));
        });

        var requests = b.Entity<ApprovalRequestRow>();
        requests.ToTable("ApprovalRequests");
        requests.HasKey(x => x.Id);
        requests.Property(x => x.Version).IsConcurrencyToken();
        requests.HasIndex(x => new { x.Customer, x.ResourceId, x.ResourceVersion });

        requests.HasOne<SchemaRow>().WithMany().HasForeignKey(x => new { x.Code, Version = x.SchemaVersion }).OnDelete(DeleteBehavior.Restrict);
        requests.OwnsMany(x => x.Context, rows => Rows(rows, "RequestContext", "Key", "RequestId"));
        requests.OwnsMany(x => x.Rules, rows =>
        {
            rows.ToTable("RequestRules");
            rows.WithOwner().HasForeignKey("RequestId");
            rows.HasKey("RequestId", nameof(RequestRuleRow.RuleId), nameof(RequestRuleRow.RuleVersion));
            rows.HasOne<RuleRow>().WithMany().HasForeignKey(x => new { Id = x.RuleId, Version = x.RuleVersion }).OnDelete(DeleteBehavior.Restrict);
            rows.OwnsMany(x => x.WorkflowNodes, nodes =>
                {
                Rows(nodes, "RequestWorkflowNodes", "Id", "RequestId", "RuleId", "RuleVersion");
                nodes.OwnsMany(x => x.Requirements, requirements => Rows(requirements, "RequestWorkflowRequirements", "Position", "RequestId", "RuleId", "RuleVersion", "NodeId"));
            });
        });
        requests.OwnsMany(x => x.Groups, rows =>
        {
            Rows(rows, "RequestGroups", "Name", "RequestId");
            rows.OwnsMany(x => x.Members, members => Rows(members, "RequestGroupMembers", "Name", "RequestId", "GroupName"));
        });
        requests.OwnsMany(x => x.Events, rows =>
        {
            Rows(rows, "RequestEvents", "Position", "RequestId");
            rows.HasIndex("RequestId", nameof(RequestEventRow.CommandId)).IsUnique();
        });

        var schemas = b.Entity<SchemaRow>();
        schemas.HasKey(x => new { x.Code, x.Version });
        schemas.Property(x => x.Version).ValueGeneratedNever();
        schemas.OwnsMany(x => x.Fields, fields =>
        {
            Rows(fields, "SchemaFields", "Position", "SchemaCode", "SchemaVersion");
            fields.HasIndex("SchemaCode", "SchemaVersion", nameof(SchemaFieldRow.Key)).IsUnique();
            fields.OwnsMany(x => x.Operators, values => Rows(values, "FieldOperators", "Position", "SchemaCode", "SchemaVersion", "FieldPosition"));
            fields.OwnsMany(x => x.Options, values => Rows(values, "FieldOptions", "Position", "SchemaCode", "SchemaVersion", "FieldPosition"));
        });

        var rules = b.Entity<RuleRow>();
        rules.HasKey(x => new { x.Id, x.Version });
        rules.Property(x => x.Version).ValueGeneratedNever();
        rules.HasIndex(x => new { x.Customer, x.Code, x.Status });
        rules.HasIndex(x => x.Id).IsUnique().HasFilter("Status = 'Published'");
        rules.HasOne<SchemaRow>().WithMany().HasForeignKey(x => new { x.Code, x.SchemaVersion }).OnDelete(DeleteBehavior.Restrict);
        rules.OwnsMany(x => x.Criteria, criteria =>
        {
            Rows(criteria, "RuleCriteria", "Position", "RuleId", "RuleVersion");
            criteria.OwnsMany(x => x.Values, values => Rows(values, "CriterionValues", "Position", "RuleId", "RuleVersion", "CriterionPosition"));
        });
        rules.HasMany(x => x.SignatureNodes).WithOne().HasForeignKey(x => new { x.RuleId, x.RuleVersion });
        rules.Navigation(x => x.SignatureNodes).AutoInclude();
        var nodes = b.Entity<SignatureNodeRow>();
        nodes.ToTable("SignatureNodes", table => table.HasCheckConstraint("CK_SignatureNode_ParentPosition",
            "ParentPosition IS NULL OR ParentPosition < Position"));
        nodes.HasKey(x => new { x.RuleId, x.RuleVersion, x.Position });
        nodes.Property(x => x.Position).ValueGeneratedNever();
        nodes.HasOne<SignatureNodeRow>().WithMany().HasForeignKey(x => new { x.RuleId, x.RuleVersion, x.ParentPosition }).OnDelete(DeleteBehavior.NoAction);
        nodes.HasIndex(x => new { x.RuleId, x.RuleVersion }).IsUnique().HasFilter("ParentPosition IS NULL");
        nodes.HasIndex(x => new { x.RuleId, x.RuleVersion, x.ParentPosition, x.SiblingPosition }).IsUnique();
        b.Entity<AuditRow>().HasOne<RuleRow>().WithMany().HasForeignKey(x => new { x.RuleId, x.RuleVersion })
            .OnDelete(DeleteBehavior.Restrict);

        var groups = b.Entity<GroupRow>();
        groups.HasKey(x => new { x.Customer, x.Id });
        groups.OwnsMany(x => x.Members, members =>
        {
            Rows(members, "GroupMembers", "Name", "Customer", "GroupId");
            members.HasIndex(x => x.Name);
        });

        var cases = b.Entity<TestCaseRow>();
        cases.HasOne<SchemaRow>().WithMany().HasForeignKey(x => new { x.Code, x.SchemaVersion }).OnDelete(DeleteBehavior.Restrict);
        cases.HasIndex(x => new { x.Customer, x.Suite });
        cases.HasMany(x => x.ContextValues).WithOne().HasForeignKey(x => x.CaseId);
        cases.Navigation(x => x.ContextValues).AutoInclude();
        var context = b.Entity<TestContextValueRow>();
        context.ToTable("TestContextValues", table => table.HasCheckConstraint("CK_TestContextValue_ParentPosition",
            "ParentPosition IS NULL OR ParentPosition < Position"));
        context.HasKey(x => new { x.CaseId, x.Position });
        context.Property(x => x.Position).ValueGeneratedNever();
        context.HasOne<TestContextValueRow>().WithMany().HasForeignKey(x => new { x.CaseId, x.ParentPosition }).OnDelete(DeleteBehavior.NoAction);
        cases.OwnsMany(x => x.Signers, signers => Rows(signers, "TestSigners", "Position", "CaseId"));

        var executions = b.Entity<TestExecutionRow>();
        executions.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        executions.HasOne<RuleRow>().WithMany().HasForeignKey(x => new { x.DraftId, x.DraftVersion }).OnDelete(DeleteBehavior.Restrict);
        executions.Navigation(x => x.Case).AutoInclude();
        executions.OwnsMany(x => x.Decisions, decisions =>
        {
            Rows(decisions, "ExecutionDecisions", "IsActual", "ExecutionId");
            decisions.OwnsMany(x => x.Rules, results =>
            {
                Rows(results, "ExecutionRules", "Position", "ExecutionId", "IsActual");
                results.HasOne<RuleRow>().WithMany().HasForeignKey(x => new { x.RuleId, x.RuleVersion }).OnDelete(DeleteBehavior.Restrict);
                results.OwnsMany(x => x.Used, signers => Rows(signers, "ExecutionSigners", "Position", "ExecutionId", "IsActual", "RulePosition"));
            });
            decisions.OwnsMany(x => x.Groups, snapshots =>
            {
                Rows(snapshots, "ExecutionGroups", "Position", "ExecutionId", "IsActual");
                snapshots.OwnsMany(x => x.Members, members => Rows(members, "ExecutionGroupMembers", "Position", "ExecutionId", "IsActual", "GroupPosition"));
            });
        });
    }

    static void Rows<TOwner, TRow>(OwnedNavigationBuilder<TOwner, TRow> rows, string table, string key, params string[] ownerKey)
        where TOwner : class where TRow : class
    {
        rows.ToTable(table);
        rows.WithOwner().HasForeignKey(ownerKey);
        rows.HasKey([.. ownerKey, key]);
        rows.Property(key).ValueGeneratedNever();
    }
}
