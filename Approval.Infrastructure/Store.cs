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

    protected override void OnModelCreating(ModelBuilder b) => ConfigureModel(b, tenantKeys: false, Database.IsNpgsql());

    // Keep the existing and target mappings in one place. Only the explicitly
    // selected tenant migration context uses the new keys; the current API is unchanged.
    internal static void ConfigureModel(ModelBuilder b, bool tenantKeys, bool postgres)
    {
        string Column(string name) => postgres ? $"\"{name}\"" : name;
        string parentCheck = $"{Column("ParentPosition")} IS NULL OR {Column("ParentPosition")} < {Column("Position")}";
        string[] K(params string[] properties) => tenantKeys ? ["TenantId", .. properties] : properties;

        void Tenant<TEntity>(EntityTypeBuilder<TEntity> entity) where TEntity : class
        {
            if (!tenantKeys) return;
            entity.Property<string>("TenantId").IsRequired().ValueGeneratedNever();
            entity.HasOne<TenantStorageRow>().WithMany().HasForeignKey("TenantId").OnDelete(DeleteBehavior.Restrict);
        }

        if (tenantKeys)
        {
            var tenants = b.Entity<TenantStorageRow>();
            tenants.ToTable("SecurityTenants");
            tenants.HasKey(x => x.Id);
            var principals = b.Entity<PrincipalStorageRow>();
            principals.ToTable("SecurityPrincipals", table =>
                table.HasCheckConstraint("CK_SecurityPrincipal_Kind", $"{Column("Kind")} IN (1,2)"));
            principals.HasKey(x => x.Id);
            principals.HasIndex(x => new { x.Issuer, x.Subject }).IsUnique();
        }
        // Establish principal keys before any dependent relationships so EF
        // does not infer a second, incorrectly typed shadow principal key.
        var schemas = b.Entity<SchemaRow>();
        Tenant(schemas);
        schemas.HasKey(K("Code", "Version"));
        var rules = b.Entity<RuleRow>();
        Tenant(rules);
        rules.HasKey(K("Id", "Version"));
        var requests = b.Entity<ApprovalRequestRow>();
        Tenant(requests);
        requests.HasKey(K("Id"));
        var cases = b.Entity<TestCaseRow>();
        Tenant(cases);
        cases.HasKey(K("Id"));
        var executions = b.Entity<TestExecutionRow>();
        Tenant(executions);
        executions.HasKey(K("Id"));

        var workflows = b.Entity<PublishedWorkflowRow>();
        workflows.ToTable("PublishedWorkflows");
        Tenant(workflows);
        workflows.HasKey(K("RuleId", "RuleVersion"));
        workflows.HasOne<RuleRow>().WithMany().HasForeignKey(K("RuleId", "RuleVersion")).OnDelete(DeleteBehavior.Restrict);
        workflows.OwnsMany(x => x.Nodes, nodes =>
            {
            Rows(nodes, "PublishedWorkflowNodes", "Id", K("RuleId", "RuleVersion"));
            nodes.OwnsMany(x => x.Requirements, requirements => Rows(requirements, "PublishedWorkflowRequirements", "Position", K("RuleId", "RuleVersion", "NodeId")));
        });

        requests.ToTable("ApprovalRequests");
        requests.Property(x => x.Version).IsConcurrencyToken();
        var outcomes = b.Entity<RequestOutcomeRow>();
        outcomes.ToTable("RequestOutcomes");
        Tenant(outcomes);
        outcomes.HasKey(K("RequestId", "CommandId"));
        outcomes.HasOne<ApprovalRequestRow>().WithMany().HasForeignKey(K("RequestId")).OnDelete(DeleteBehavior.Restrict);
        outcomes.HasIndex(K("RequestId", "ResultVersion")).IsUnique().HasFilter(postgres ? "\"Accepted\"" : "Accepted = 1");
        if (tenantKeys) requests.Property<bool>("TrustedIdentity").HasDefaultValue(false);
        requests.HasIndex(K("Customer", "ResourceId", "ResourceVersion"));

        requests.HasOne<SchemaRow>().WithMany().HasForeignKey(K("Code", "SchemaVersion")).OnDelete(DeleteBehavior.Restrict);
        requests.OwnsMany(x => x.Context, rows => Rows(rows, "RequestContext", "Key", K("RequestId")));
        requests.OwnsMany(x => x.Rules, rows =>
        {
            rows.ToTable("RequestRules");
            rows.WithOwner().HasForeignKey(K("RequestId"));
            rows.HasKey(K("RequestId", nameof(RequestRuleRow.RuleId), nameof(RequestRuleRow.RuleVersion)));
            rows.HasOne<RuleRow>().WithMany().HasForeignKey(K("RuleId", "RuleVersion")).OnDelete(DeleteBehavior.Restrict);
            rows.OwnsMany(x => x.WorkflowNodes, nodes =>
                {
                Rows(nodes, "RequestWorkflowNodes", "Id", K("RequestId", "RuleId", "RuleVersion"));
                nodes.OwnsMany(x => x.Requirements, requirements => Rows(requirements, "RequestWorkflowRequirements", "Position", K("RequestId", "RuleId", "RuleVersion", "NodeId")));
            });
        });
        requests.OwnsMany(x => x.Groups, rows =>
        {
            Rows(rows, "RequestGroups", "Name", K("RequestId"));
            rows.OwnsMany(x => x.Members, members => Rows(members, "RequestGroupMembers", "Name", K("RequestId", "GroupName")));
        });
        requests.OwnsMany(x => x.Events, rows =>
        {
            Rows(rows, "RequestEvents", "Position", K("RequestId"));
            // PostgreSQL timestamps truncate the final 100 ns digit. The journal
            // compares the exact original UTC instant during historical replay.
            if (postgres) rows.Property(x => x.At).HasConversion(x => x.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
            rows.HasIndex(K("RequestId", nameof(RequestEventRow.CommandId))).IsUnique();
        });

        schemas.Property(x => x.Version).ValueGeneratedNever();
        schemas.OwnsMany(x => x.Fields, fields =>
        {
            Rows(fields, "SchemaFields", "Position", K("SchemaCode", "SchemaVersion"));
            fields.HasIndex(K("SchemaCode", "SchemaVersion", nameof(SchemaFieldRow.Key))).IsUnique();
            fields.OwnsMany(x => x.Operators, values => Rows(values, "FieldOperators", "Position", K("SchemaCode", "SchemaVersion", "FieldPosition")));
            fields.OwnsMany(x => x.Options, values => Rows(values, "FieldOptions", "Position", K("SchemaCode", "SchemaVersion", "FieldPosition")));
        });

        rules.Property(x => x.Version).ValueGeneratedNever();
        // Historical display names are not authenticated principal identities.
        // Only new, trusted operations populate these nullable target columns.
        if (tenantKeys)
        {
            rules.Property<string>("MakerPrincipalId").IsRequired(false);
            rules.Property<string>("CheckerPrincipalId").IsRequired(false);
            rules.HasOne<PrincipalStorageRow>().WithMany().HasForeignKey("MakerPrincipalId").OnDelete(DeleteBehavior.Restrict);
            rules.HasOne<PrincipalStorageRow>().WithMany().HasForeignKey("CheckerPrincipalId").OnDelete(DeleteBehavior.Restrict);
        }
        rules.HasIndex(K("Customer", "Code", "Status"));
        rules.HasIndex(K("Id")).IsUnique().HasFilter($"{Column("Status")} = 'Published'");
        rules.HasOne<SchemaRow>().WithMany().HasForeignKey(K("Code", "SchemaVersion")).OnDelete(DeleteBehavior.Restrict);
        rules.OwnsMany(x => x.Criteria, criteria =>
        {
            Rows(criteria, "RuleCriteria", "Position", K("RuleId", "RuleVersion"));
            criteria.OwnsMany(x => x.Values, values => Rows(values, "CriterionValues", "Position", K("RuleId", "RuleVersion", "CriterionPosition")));
        });
        rules.HasMany(x => x.SignatureNodes).WithOne().HasForeignKey(K("RuleId", "RuleVersion"));
        rules.Navigation(x => x.SignatureNodes).AutoInclude();
        var nodes = b.Entity<SignatureNodeRow>();
        nodes.ToTable("SignatureNodes", table => table.HasCheckConstraint("CK_SignatureNode_ParentPosition",
            parentCheck));
        nodes.HasKey(K("RuleId", "RuleVersion", "Position"));
        nodes.Property(x => x.Position).ValueGeneratedNever();
        nodes.HasOne<SignatureNodeRow>().WithMany().HasForeignKey(K("RuleId", "RuleVersion", "ParentPosition")).OnDelete(DeleteBehavior.NoAction);
        nodes.HasIndex(K("RuleId", "RuleVersion")).IsUnique().HasFilter($"{Column("ParentPosition")} IS NULL");
        nodes.HasIndex(K("RuleId", "RuleVersion", "ParentPosition", "SiblingPosition")).IsUnique();
        var audit = b.Entity<AuditRow>();
        Tenant(audit);
        if (tenantKeys)
        {
            audit.Property<string>("ActorPrincipalId").IsRequired(false);
            audit.HasOne<PrincipalStorageRow>().WithMany().HasForeignKey("ActorPrincipalId").OnDelete(DeleteBehavior.Restrict);
        }
        audit.HasOne<RuleRow>().WithMany().HasForeignKey(K("RuleId", "RuleVersion"))
            .OnDelete(DeleteBehavior.Restrict);

        var groups = b.Entity<GroupRow>();
        groups.HasKey(x => new { x.Customer, x.Id });
        groups.OwnsMany(x => x.Members, members =>
        {
            Rows(members, "GroupMembers", "Name", "Customer", "GroupId");
            members.HasIndex(x => x.Name);
        });

        cases.HasOne<SchemaRow>().WithMany().HasForeignKey(K("Code", "SchemaVersion")).OnDelete(DeleteBehavior.Restrict);
        cases.HasIndex(K("Customer", "Suite"));
        cases.HasMany(x => x.ContextValues).WithOne().HasForeignKey(K("CaseId"));
        cases.Navigation(x => x.ContextValues).AutoInclude();
        var context = b.Entity<TestContextValueRow>();
        context.ToTable("TestContextValues", table => table.HasCheckConstraint("CK_TestContextValue_ParentPosition",
            parentCheck));
        context.HasKey(K("CaseId", "Position"));
        context.Property(x => x.Position).ValueGeneratedNever();
        context.HasOne<TestContextValueRow>().WithMany().HasForeignKey(K("CaseId", "ParentPosition")).OnDelete(DeleteBehavior.NoAction);
        cases.OwnsMany(x => x.Signers, signers => Rows(signers, "TestSigners", "Position", K("CaseId")));

        executions.HasOne(x => x.Case).WithMany().HasForeignKey(K("CaseId")).OnDelete(DeleteBehavior.Restrict);
        executions.HasOne<RuleRow>().WithMany().HasForeignKey(K("DraftId", "DraftVersion")).OnDelete(DeleteBehavior.Restrict);
        executions.Navigation(x => x.Case).AutoInclude();
        executions.OwnsMany(x => x.Decisions, decisions =>
        {
            Rows(decisions, "ExecutionDecisions", "IsActual", K("ExecutionId"));
            decisions.OwnsMany(x => x.Rules, results =>
            {
                Rows(results, "ExecutionRules", "Position", K("ExecutionId", "IsActual"));
                results.HasOne<RuleRow>().WithMany().HasForeignKey(K("RuleId", "RuleVersion")).OnDelete(DeleteBehavior.Restrict);
                results.OwnsMany(x => x.Used, signers => Rows(signers, "ExecutionSigners", "Position", K("ExecutionId", "IsActual", "RulePosition")));
            });
            decisions.OwnsMany(x => x.Groups, snapshots =>
            {
                Rows(snapshots, "ExecutionGroups", "Position", K("ExecutionId", "IsActual"));
                snapshots.OwnsMany(x => x.Members, members => Rows(members, "ExecutionGroupMembers", "Position", K("ExecutionId", "IsActual", "GroupPosition")));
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
