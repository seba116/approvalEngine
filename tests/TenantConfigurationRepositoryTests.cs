using Approval.Application;
using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Approval.Tests;

public sealed class TenantConfigurationRepositoryTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        public string ConnectionString => new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();
        public DbContextOptions<TenantBusinessStore> Options =>
            new DbContextOptionsBuilder<TenantBusinessStore>().UseSqlite(ConnectionString).Options;
        public Guid A { get; } = Guid.NewGuid();
        public Guid B { get; } = Guid.NewGuid();
        public TrustedPrincipal Alice { get; } = new(Guid.NewGuid(), "issuer", "alice", PrincipalKind.Human);
        public TrustedPrincipal Bob { get; } = new(Guid.NewGuid(), "issuer", "bob", PrincipalKind.Human);

        public async Task Initialize()
        {
            await using (var db = new TenantBusinessStore(Options)) await db.Database.EnsureCreatedAsync();
            await new SqliteTenantMembershipSource(ConnectionString).InitializeAsync();
            foreach (var (tenant, principal) in new[] { (A, Alice), (B, Bob) })
            {
                await Write("""
                    INSERT INTO SecurityTenants(Id,Name) VALUES ($tenant,$tenant);
                    INSERT INTO SecurityPrincipals(Id,Issuer,Subject,Kind) VALUES ($principal,$issuer,$subject,1);
                    INSERT INTO SecurityMemberships(TenantId,PrincipalId,Active) VALUES ($tenant,$principal,1);
                    """, ("$tenant", tenant.ToString("D")), ("$principal", principal.Id.ToString("D")),
                    ("$issuer", principal.Issuer), ("$subject", principal.Subject));
                foreach (var permission in new[] { ApprovalPermission.ReadSchema, ApprovalPermission.ManageSchema,
                    ApprovalPermission.ReadPolicy, ApprovalPermission.EditPolicy, ApprovalPermission.ReadGroup,
                    ApprovalPermission.ManageGroup, ApprovalPermission.ReadAudit })
                    await Write("INSERT INTO SecurityGrants(TenantId,PrincipalId,Permission) VALUES ($tenant,$principal,$permission)",
                        ("$tenant", tenant.ToString("D")), ("$principal", principal.Id.ToString("D")), ("$permission", (int)permission));
            }
        }

        public TenantConfigurationRepository Repo(TrustedPrincipal? principal, Guid tenant) =>
            new(Options, principal, tenant, new SqliteTenantMembershipSource(ConnectionString));

        public async Task Write(string sql, params (string Name, object Value)[] parameters)
        {
            await using var db = new SqliteConnection(ConnectionString);
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
            await cmd.ExecuteNonQueryAsync();
        }

        public ValueTask DisposeAsync()
        {
            File.Delete(path);
            return ValueTask.CompletedTask;
        }
    }

    private static Schema Invoice(string label, string code = "invoice") =>
        new(code, 1, [new Field("amount", label, FieldKind.Number, [CriterionOperator.Between], [])]);

    private static Policy Combination(string name, string signer) =>
        new(name, 1, [new Criterion("amount", CriterionOperator.Between,
            [new FieldValue.Number(10), new FieldValue.Number(20)])], new Node(SignatureNodeType.User, signer));

    [Fact]
    public async Task ReadsWritesValidationAndVersionAllocationAreTenantScoped()
    {
        await using var f = new Fixture();
        await f.Initialize();
        var a = f.Repo(f.Alice, f.A);
        var b = f.Repo(f.Bob, f.B);
        await a.RegisterSchemaAsync(Invoice("A amount"));
        await b.RegisterSchemaAsync(Invoice("B amount"));
        await b.RegisterSchemaAsync(Invoice("private B", "only-b"));
        await a.SaveGroupAsync("reviewers", ["Alice"]);
        await b.SaveGroupAsync("reviewers", ["Bob"]);
        Assert.Equal("A amount", (await a.FindSchemaAsync("invoice", 1))!.Fields.Single().Label);
        Assert.Equal("B amount", (await b.FindSchemaAsync("invoice", 1))!.Fields.Single().Label);
        Assert.Single(await a.ListSchemasAsync());
        Assert.Null(await a.FindSchemaAsync("only-b", 1));
        Assert.Equal(new[] { "Alice" }, (await a.FindGroupAsync("reviewers"))!.Members);
        Assert.Equal(new[] { "Bob" }, (await b.FindGroupAsync("reviewers"))!.Members);
        Assert.Single(await a.ListGroupsAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => a.RegisterSchemaAsync(Invoice("overwrite")));
        var draft = await a.CreateDraftAsync(new(null, "invoice", 1, Combination("A v1", "Alice")));
        Assert.Equal(1, draft.Version);
        Assert.Equal("Draft", draft.Status);
        Assert.Equal(f.Alice.Id, draft.MakerPrincipalId);
        Assert.Null(draft.CheckerPrincipalId);
        Assert.Null(await b.FindPolicyAsync(draft.Id, 1));
        await Assert.ThrowsAsync<ArgumentException>(() => b.CreateDraftAsync(new(draft.Id, "invoice", 1, Combination("foreign ID", "Bob"))));
        await Assert.ThrowsAsync<ArgumentException>(() => b.CreateDraftAsync(new(null, "invoice", 1, Combination("foreign signer", "Alice"))));
        await Assert.ThrowsAsync<ArgumentException>(() => a.CreateDraftAsync(new(null, "only-b", 1, Combination("foreign schema", "Alice"))));

        // Fixture-only: independent tenants can already possess the same
        // logical ID (e.g. migrated/imported data). Their next version must
        // be calculated from local rows only, not the global maximum.
        await f.Write("""
            INSERT INTO Rules(TenantId,Id,Version,Customer,Code,SchemaVersion,Status,Name,Priority,Maker)
                VALUES ($tenant,$id,4,$tenant,'invoice',1,'Draft','B v4',1,'historical B');
            INSERT INTO SignatureNodes(TenantId,RuleId,RuleVersion,Position,ParentPosition,SiblingPosition,Type,Target,Count,HasChildren)
                VALUES ($tenant,$id,4,0,NULL,0,0,'Bob',1,0);
            """, ("$tenant", f.B.ToString("D")), ("$id", draft.Id));
        Assert.Null((await b.FindPolicyAsync(draft.Id, 4))!.MakerPrincipalId);
        Assert.Equal("historical B", (await b.FindPolicyAsync(draft.Id, 4))!.Maker);
        var a2 = await a.CreateDraftAsync(new(draft.Id, "invoice", 1, Combination("A v2", "Alice")));
        var b5 = await b.CreateDraftAsync(new(draft.Id, "invoice", 1, Combination("B v5", "Bob")));
        Assert.Equal(2, a2.Version);
        Assert.Equal(5, b5.Version);
        Assert.Equal(new[] { 1, 2 }, (await a.ListPoliciesAsync()).Select(r => r.Version));
        Assert.Equal(new[] { 4, 5 }, (await b.ListPoliciesAsync()).Select(r => r.Version));
        Assert.Equal("Alice", (await a.FindPolicyAsync(draft.Id, 2))!.Definition.Expression!.Target);
        Assert.Equal(f.Bob.Id, (await b.FindPolicyAsync(draft.Id, 5))!.MakerPrincipalId);
        Assert.Null(await a.FindPolicyAsync(draft.Id, 4));

        var auditA = await a.ListAuditAsync();
        Assert.Equal(4, auditA.Count); // schema, group, two drafts; denials do not mutate
        Assert.All(auditA, entry => Assert.Equal(f.Alice.Id, entry.ActorPrincipalId));
        Assert.DoesNotContain(await b.ListAuditAsync(), entry => entry.ActorPrincipalId == f.Alice.Id);
        Assert.All(await b.ListAuditAsync(), entry => Assert.Equal(f.Bob.Id, entry.ActorPrincipalId));
    }

    [Fact]
    public async Task AutonomousWorkflowIsAdmittedAndReadOnlyWithSameTenantGroups()
    {
        await using var f = new Fixture();
        await f.Initialize();
        var a = f.Repo(f.Alice, f.A);
        var b = f.Repo(f.Bob, f.B);
        await a.RegisterSchemaAsync(Invoice("A"));
        await b.RegisterSchemaAsync(Invoice("B"));
        await a.SaveGroupAsync("reviewers", ["Alice"]);
        await b.SaveGroupAsync("reviewers", ["Bob"]);
        var workflow = new RequestWorkflowNodeRow
        {
            Id = "approval", Type = WorkflowNodeType.Approval,
            Requirements = WorkflowRequirementRow.Flatten(new Node(SignatureNodeType.User, "Alice"))
        };
        var command = new TenantDraftCommand(null, "invoice", 1, new Policy("Autonomous", 1, [], null), [workflow]);
        await Assert.ThrowsAsync<ArgumentException>(() => b.CreateDraftAsync(command));
        var saved = await a.CreateDraftAsync(command);
        workflow.Requirements[0].Target = "Bob";
        var reloaded = await a.FindPolicyAsync(saved.Id, saved.Version);
        Assert.NotNull(reloaded);
        Assert.Null(reloaded!.Definition.Expression);
        Assert.Equal("Alice", Assert.Single(Assert.Single(reloaded.Workflow!).Requirements).Target);
        Assert.Null(await b.FindPolicyAsync(saved.Id, saved.Version));
        Assert.Empty(await b.ListPoliciesAsync());
    }

    [Fact]
    public async Task FreshMembershipPermissionAndExactPrincipalMappingAreRequired()
    {
        await using var f = new Fixture();
        await f.Initialize();
        var repo = f.Repo(f.Alice, f.A);
        await repo.RegisterSchemaAsync(Invoice("A"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Repo(null, f.A).ListSchemasAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Repo(f.Alice, f.B).ListSchemasAsync());
        var mismatched = new TrustedPrincipal(f.Alice.Id, f.Alice.Issuer, "different subject", PrincipalKind.Human);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => f.Repo(mismatched, f.A).ListSchemasAsync());

        await f.Write("DELETE FROM SecurityGrants WHERE TenantId=$tenant AND PrincipalId=$principal AND Permission=$permission",
            ("$tenant", f.A.ToString("D")), ("$principal", f.Alice.Id.ToString("D")),
            ("$permission", (int)ApprovalPermission.ManageSchema));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.RegisterSchemaAsync(Invoice("Denied", "denied")));
        Assert.Single(await repo.ListSchemasAsync());
        await f.Write("UPDATE SecurityMemberships SET Active=0 WHERE TenantId=$tenant AND PrincipalId=$principal",
            ("$tenant", f.A.ToString("D")), ("$principal", f.Alice.Id.ToString("D")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.ListSchemasAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.ListAuditAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repo.SaveGroupAsync("x", ["Alice"]));
        Assert.Empty(await f.Repo(f.Bob, f.B).ListSchemasAsync());
    }

    [Fact]
    public async Task AuditFailureRollsBackAcceptedConfigurationRatherThanLosingEvidence()
    {
        await using var f = new Fixture();
        await f.Initialize();
        var repo = f.Repo(f.Alice, f.A);
        await f.Write("CREATE TRIGGER RejectAudit BEFORE INSERT ON Audit BEGIN SELECT RAISE(ABORT,'audit unavailable'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => repo.RegisterSchemaAsync(Invoice("A")));
        Assert.Empty(await repo.ListSchemasAsync());
        Assert.Empty(await repo.ListAuditAsync());
        await f.Write("DROP TRIGGER RejectAudit");
        await repo.RegisterSchemaAsync(Invoice("A"));
        Assert.Single(await repo.ListSchemasAsync());
        Assert.Equal(f.Alice.Id, Assert.Single(await repo.ListAuditAsync()).ActorPrincipalId);
    }
}
