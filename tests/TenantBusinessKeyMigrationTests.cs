using Approval.Application;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Approval.Tests;

public sealed class TenantBusinessKeyMigrationTests
{
    private static Store Legacy(string cs) =>
        new(new DbContextOptionsBuilder<Store>().UseSqlite(cs).Options);
    private static TenantBusinessStore Target(string cs) =>
        new(new DbContextOptionsBuilder<TenantBusinessStore>().UseSqlite(cs).Options);
    private static string Connection(string path) => new SqliteConnectionStringBuilder
        { DataSource = path, Pooling = false, ForeignKeys = true }.ToString();

    [Fact]
    public async Task TargetModelQualifiesAllVersionReferencesAndOwnedKeys()
    {
        await using var db = Target("Data Source=:memory:");
        var model = db.Model;
        Assert.Equal(new[] { "TenantId", "Code", "Version" },
            model.FindEntityType(typeof(SchemaRow))!.FindPrimaryKey()!.Properties.Select(x => x.Name));
        Assert.Equal(new[] { "TenantId", "Id", "Version" },
            model.FindEntityType(typeof(RuleRow))!.FindPrimaryKey()!.Properties.Select(x => x.Name));
        var scoped = model.GetEntityTypes().SelectMany(e => e.GetForeignKeys())
            .Where(fk => fk.PrincipalKey.Properties[0].Name == "TenantId").ToArray();
        Assert.NotEmpty(scoped);
        foreach (var fk in scoped)
        {
            Assert.Equal("TenantId", fk.Properties[0].Name);
            if (fk.IsOwnership)
                Assert.Equal("TenantId", fk.DeclaringEntityType.FindPrimaryKey()!.Properties[0].Name);
        }
        // Every direct policy/schema dependent must point at the actual tenant-
        // qualified primary key, not an accidentally inferred global alternate key.
        foreach (var fk in model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).Where(fk =>
            fk.PrincipalEntityType.ClrType == typeof(RuleRow) || fk.PrincipalEntityType.ClrType == typeof(SchemaRow)))
        {
            Assert.Equal(fk.PrincipalEntityType.FindPrimaryKey(), fk.PrincipalKey);
            Assert.Equal("TenantId", fk.Properties[0].Name);
        }
        Assert.Single(model.FindEntityType(typeof(RuleRow))!.GetKeys());
        Assert.Single(model.FindEntityType(typeof(SchemaRow))!.GetKeys());
    }

    [Fact]
    public async Task CopiesHistoricalGraphAndAllowsEquivalentKeysOnlyWithinTheirTenant()
    {
        var oldPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var newPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var oldCs = Connection(oldPath);
        var newCs = Connection(newPath);
        var id = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var caseId = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var legacy = TenantVersionMigration.LegacyTenantId;
        var other = Guid.NewGuid().ToString("D");
        try
        {
            await using (var db = Legacy(oldCs))
            {
                await db.Database.EnsureCreatedAsync();
                db.Schemas.AddRange(new SchemaRow { Code = "invoice", Version = 1,
                    Fields = [new SchemaFieldRow { Position = 0, Key = "amount", Label = "Historical amount",
                        Operators = [new FieldOperatorRow { Position = 0, Operator = CriterionOperator.Between }] }] },
                    new SchemaRow { Code = "invoice", Version = 2 });
                var old = new RuleRow { Id = id, Version = 1, Code = "invoice", SchemaVersion = 1,
                    Customer = "demo", Status = "Retired", Maker = "old maker", Checker = "old checker" };
                old.SetPolicy(new Policy("Historical policy", 1,
                    [new Criterion("amount", CriterionOperator.Between, [new FieldValue.Number(10), new FieldValue.Number(20)])],
                    new Node(SignatureNodeType.User, "Alice")));
                db.Rules.AddRange(old, new RuleRow { Id = id, Version = 2, Code = "invoice", SchemaVersion = 2,
                    Customer = "demo", Status = "Published", Maker = "new maker" });
                db.Set<PublishedWorkflowRow>().Add(new PublishedWorkflowRow { RuleId = id, RuleVersion = 1,
                    Nodes = [new RequestWorkflowNodeRow { Id = "approval", Type = WorkflowNodeType.Approval,
                        Requirements = WorkflowRequirementRow.Flatten(new Node(SignatureNodeType.User, "Alice")) }] });
                db.Set<ApprovalRequestRow>().Add(new ApprovalRequestRow
                {
                    Id = requestId, Code = "invoice", SchemaVersion = 1, Version = 2, ResourceId = "invoice-1",
                    ResourceVersion = "1", Customer = "demo", Status = RequestStatus.Approved,
                    Context = [RequestContextRow.From("amount", new FieldValue.Number(10))],
                    Rules = [new RequestRuleRow { RuleId = id, RuleVersion = 1 }],
                    Groups = [new RequestGroupRow { Name = "reviewers", Members = [new RequestMemberRow { Name = "Alice" }] }],
                    Events = [new RequestEventRow { Position = 0, CommandId = commandId, Action = "sign", Actor = "Alice" }]
                });
                var testCase = new TestCaseRow { Id = caseId, Customer = "demo", Code = "invoice",
                    SchemaVersion = 1, Name = "historical case", Suite = "regression", ExpectedApproved = true };
                db.TestCases.Add(testCase);
                db.TestExecutions.Add(new TestExecutionRow { Id = Guid.NewGuid(), Customer = "demo",
                    Case = testCase, CaseId = caseId, Passed = true,
                    Decisions = [new ExecutionDecisionRow { IsActual = true, Approved = true,
                        Rules = [new ExecutionRuleRow { Position = 0, RuleId = id, RuleVersion = 1, Status = "Retired" }] }] });
                db.Audit.Add(new AuditRow { Customer = "demo", RuleId = id, RuleVersion = 1, Event = "Published", Actor = "old checker" });
                await db.SaveChangesAsync();
            }

            await TenantVersionMigration.InitializeAsync(oldCs);
            await TenantBusinessKeyMigration.CreateAsync(oldCs, newCs);

            await using (var db = Target(newCs))
            {
                var history = await db.Rules.AsNoTracking().SingleAsync(r => r.Version == 1);
                Assert.Equal("old maker", history.Maker);
                Assert.Equal("old checker", history.Checker);
                var provenance = await db.Rules.Where(r => r.Version == 1).Select(r => new
                {
                    Maker = EF.Property<string?>(r, "MakerPrincipalId"),
                    Checker = EF.Property<string?>(r, "CheckerPrincipalId")
                }).SingleAsync();
                Assert.Null(provenance.Maker);
                Assert.Null(provenance.Checker);
                Assert.Equal("Alice", history.ToPolicy().Expression!.Target);
                Assert.Equal("Historical amount", (await db.Schemas.SingleAsync(s => s.Version == 1)).Fields.Single().Label);
                var request = await db.Set<ApprovalRequestRow>().AsNoTracking().SingleAsync();
                Assert.Equal(requestId, request.Id);
                Assert.Equal(RequestStatus.Approved, request.Status);
                Assert.Equal(commandId, request.Events.Single().CommandId);
                Assert.Equal("Alice", request.Groups.Single().Members.Single().Name);
                Assert.Equal(1, request.Rules.Single().RuleVersion);
                Assert.Equal("old checker", (await db.Audit.SingleAsync()).Actor);
                Assert.Null(await db.Audit.Select(r => EF.Property<string?>(r, "ActorPrincipalId")).SingleAsync());
                Assert.Equal(1, (await db.TestExecutions.SingleAsync()).Decisions.Single().Rules.Single().RuleVersion);
                Assert.Equal("Alice", (await db.Set<PublishedWorkflowRow>().SingleAsync()).Nodes.Single().Requirements.Single().Target);
            }

            await using (var db = new SqliteConnection(newCs))
            {
                await db.OpenAsync();
                await Write(db, """
                    INSERT INTO SecurityTenants(Id,Name) VALUES ($other,'Other tenant');
                    INSERT INTO Schemas(TenantId,Code,Version) VALUES ($other,'invoice',1);
                    """, ("$other", other));
                // No schema v2 in the second tenant yet: it must not be possible
                // to point a rule at the first tenant's schema v2.
                const string copyRule = """
                    INSERT INTO Rules(TenantId,Id,Version,Customer,Code,SchemaVersion,Status,Name,Priority,Maker,Checker)
                    SELECT $other,Id,Version,$other,Code,SchemaVersion,Status,Name,Priority,Maker,Checker
                    FROM Rules WHERE TenantId=$legacy AND Version=2;
                    """;
                await Assert.ThrowsAsync<SqliteException>(() => Write(db, copyRule, ("$other", other), ("$legacy", legacy)));
                await Write(db, "INSERT INTO Schemas(TenantId,Code,Version) VALUES ($other,'invoice',2)", ("$other", other));
                await Write(db, copyRule, ("$other", other), ("$legacy", legacy));

                // Same policy ID/version and published status coexist, but the
                // per-tenant one-published-version invariant remains intact.
                await Assert.ThrowsAsync<SqliteException>(() => Write(db, """
                    INSERT INTO Rules(TenantId,Id,Version,Customer,Code,SchemaVersion,Status,Name,Priority,Maker)
                    SELECT TenantId,Id,3,Customer,Code,SchemaVersion,'Published',Name,Priority,Maker
                    FROM Rules WHERE TenantId=$other AND Version=2
                    """, ("$other", other)));
                // A request belonging to the other tenant cannot use a retired
                // policy version that exists exclusively in the migrated tenant.
                await Write(db, """
                    INSERT INTO ApprovalRequests(TenantId,Id,Customer,ResourceId,ResourceVersion,Version,Status,Code,SchemaVersion,SelectionJson)
                    SELECT $other,Id,$other,ResourceId,ResourceVersion,Version,Status,Code,SchemaVersion,SelectionJson
                    FROM ApprovalRequests WHERE TenantId=$legacy
                    """, ("$other", other), ("$legacy", legacy));
                await Assert.ThrowsAsync<SqliteException>(() => Write(db, """
                    INSERT INTO RequestRules(TenantId,RequestId,RuleId,RuleVersion)
                    SELECT $other,RequestId,RuleId,RuleVersion FROM RequestRules WHERE TenantId=$legacy
                    """, ("$other", other), ("$legacy", legacy)));
                await using var check = db.CreateCommand();
                check.CommandText = "PRAGMA foreign_key_check;";
                await using var violations = await check.ExecuteReaderAsync();
                Assert.False(await violations.ReadAsync());
            }

            await using (var db = Target(newCs))
            {
                Assert.Equal(2, await db.Rules.CountAsync(r => r.Id == id && r.Version == 2));
                Assert.Equal("old maker", (await db.Rules.SingleAsync(r =>
                    EF.Property<string>(r, "TenantId") == legacy && r.Version == 1)).Maker);
            }
            // Source remains readable with the original keys/ownership catalogue.
            await using (var db = Legacy(oldCs))
            {
                Assert.Equal(2, await db.Rules.CountAsync());
                Assert.Equal(1, await db.Set<ApprovalRequestRow>().CountAsync());
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => TenantBusinessKeyMigration.CreateAsync(oldCs, newCs));
        }
        finally { File.Delete(oldPath); File.Delete(newPath); }
    }

    [Fact]
    public async Task AmbiguousLegacyOwnershipDoesNotLeavePartialDestination()
    {
        var oldPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        var newPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".db");
        try
        {
            var oldCs = Connection(oldPath);
            var newCs = Connection(newPath);
            await using (var db = Legacy(oldCs))
            {
                await db.Database.EnsureCreatedAsync();
                db.Schemas.Add(new SchemaRow { Code = "invoice", Version = 1 });
                db.Rules.Add(new RuleRow { Id = Guid.NewGuid(), Version = 1, Code = "invoice", SchemaVersion = 1,
                    Customer = "unmapped", Maker = "historical" });
                await db.SaveChangesAsync();
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => TenantBusinessKeyMigration.CreateAsync(oldCs, newCs));
            await using (var db = Legacy(oldCs))
                Assert.Equal("historical", (await db.Rules.SingleAsync()).Maker);
            await using var target = new SqliteConnection(newCs);
            await target.OpenAsync();
            await using var command = target.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table'";
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync())!);
        }
        finally { File.Delete(oldPath); File.Delete(newPath); }
    }

    private static async Task Write(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }
}
