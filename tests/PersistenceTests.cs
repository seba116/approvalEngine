using Approval.Application;
using Approval;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

public class PersistenceTests
{
    [Fact]
    public async Task LegacyDatabaseMigratesRulesCasesAndHistoricalMemberships()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await CreateLegacyTables(connection);
        var caseId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var executionId = Guid.NewGuid();
        const string input = """
            {"name":"Case 1","suite":"Payments","input":{"code":"TEST","schemaVersion":1,"context":{"amount":10.00,"extra":{"nested":[true,null]}},"signers":["John"]},"expectedApproved":true}
            """;
        var decision = $$"""
            {"approved":true,"selected":[{"id":"{{ruleId}}","version":1,"name":"Band","priority":10,"used":["John"]}],
             "configuration":[{"id":"{{ruleId}}","version":1,"status":"Published"}],"groups":{"CEO":["John","Sarah"]} }
            """;
        var details = $$"""{"test":{{input}},"published":{{decision}},"actual":{{decision}},"draftId":null,"draftVersion":null}""";
        await Write(connection, """
            INSERT INTO Schemas VALUES ('TEST', 1, '{"code":"TEST","version":1,"fields":[{"key":"amount","label":"Amount","kind":"number","operators":["BETWEEN"],"options":[]}]}');
            INSERT INTO Rules VALUES ($rule,1,'demo','TEST',1,'Published',
                '{"name":"Band","priority":10,"criteria":[{"key":"amount","op":"BETWEEN","values":[10.00,20]}],
                  "expression":{"type":"AND","children":[{"type":"N_OF","target":"CEO"},{"type":"USER","target":"Sarah"}]}}','maker','checker');
            INSERT INTO Groups VALUES ('demo','CEO','["Alice"]');
            INSERT INTO Audit VALUES (3,'demo','Published','checker','2026-01-01 10:00:00+00:00');
            INSERT INTO TestCases VALUES ($case,'demo','Payments','Case 1',$input);
            INSERT INTO TestExecutions VALUES ($execution,'demo',$case,1,$details,'2026-01-01 10:01:00+00:00');
            """, ("$rule", ruleId), ("$case", caseId), ("$execution", executionId), ("$input", input), ("$details", details));

        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        using (var db = new Store(options))
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
        using (var db = new Store(options))
        {
            await DemoData.Initialize(db, ApprovalJson.CreateOptions());
            var repo = new EfApprovalRepository(db);
            var rule = (await repo.Find<RuleRow>(ruleId, 1))!.ToPolicy();
            Assert.Equal(10, rule.Priority);
            Assert.Equal("10.00", Assert.IsType<FieldValue.Number>(rule.Criteria[0].Values[0]).SourceText);
            Assert.Equal(new[] { SignatureNodeType.NOf, SignatureNodeType.User }, rule.Expression.Children!.Select(node => node.Type));
            Assert.Equal(new[] { "Alice" }, (await repo.Find<GroupRow>("demo", "CEO"))!.GetMembers());
            var execution = Assert.Single(await repo.List<TestExecutionRow>());
            Assert.True(execution.Passed);
            Assert.Equal("10.00", execution.Case.ToBusinessCase().Input.Context["amount"].GetRawText());
            Assert.Equal("[true,null]", execution.Case.ToBusinessCase().Input.Context["extra"].GetProperty("nested").GetRawText());
            var historical = execution.Decisions.Single(row => row.IsActual).ToResult();
            Assert.Equal(new[] { "John", "Sarah" }, historical.Groups["CEO"]);
            Assert.Equal("John", Assert.Single(Assert.Single(historical.Selected).Used!));
            Assert.Equal(3, (await db.Audit.SingleAsync()).Id);
            Assert.Empty(await db.Database.SqlQueryRaw<string>("""
                SELECT m.name AS Value FROM sqlite_master m, pragma_table_info(m.name) c
                WHERE m.type = 'table' AND c.name IN ('Json', 'MembersJson')
                """).ToListAsync());
        }
    }

    [Fact]
    public async Task FailedMigrationRollsBackLegacyTables()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await CreateLegacyTables(connection);
        await Write(connection, """
            INSERT INTO Rules VALUES ($rule,1,'demo','MISSING',1,'Published',
                '{"name":"Missing schema","priority":0,"criteria":[],"expression":{"type":"USER","target":"John"}}','maker','checker');
            """, ("$rule", Guid.NewGuid()));

        using var db = new Store(new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options);
        await Assert.ThrowsAsync<DbUpdateException>(() => DemoData.Initialize(db, ApprovalJson.CreateOptions()));
        Assert.Single(await db.Database.SqlQueryRaw<string>("SELECT Json AS Value FROM Rules").ToListAsync());
    }

    [Fact]
    public async Task PublishedVersionUniqueAndDraftCanCoexist()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<Store>().UseSqlite(connection).Options;
        var id = Guid.NewGuid();
        using (var db = new Store(options))
        {
            await db.Database.EnsureCreatedAsync();
            db.Schemas.Add(new SchemaRow { Code = "TEST", Version = 1 });
            db.Rules.AddRange(new RuleRow { Id = id, Code = "TEST", SchemaVersion = 1, Version = 1, Status = "Published" }, new RuleRow { Id = id, Code = "TEST", SchemaVersion = 1, Version = 2, Status = "Draft" });
            await db.SaveChangesAsync();
        }

        using (var db = new Store(options))
        {
            Assert.Equal(2, await db.Rules.CountAsync());
            db.Rules.Add(new RuleRow { Id = id, Code = "TEST", SchemaVersion = 1, Version = 3, Status = "Published" });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    static Task CreateLegacyTables(SqliteConnection connection) => Write(connection, """
        CREATE TABLE Schemas (Code TEXT NOT NULL, Version INTEGER NOT NULL, Json TEXT NOT NULL, PRIMARY KEY (Code, Version));
        CREATE TABLE Rules (Id TEXT NOT NULL, Version INTEGER NOT NULL, Customer TEXT NOT NULL, Code TEXT NOT NULL, SchemaVersion INTEGER NOT NULL, Status TEXT NOT NULL, Json TEXT NOT NULL, Maker TEXT NOT NULL, Checker TEXT, PRIMARY KEY (Id, Version));
        CREATE TABLE Groups (Customer TEXT NOT NULL, Id TEXT NOT NULL, MembersJson TEXT NOT NULL, PRIMARY KEY (Customer, Id));
        CREATE TABLE Audit (Id INTEGER PRIMARY KEY, Customer TEXT NOT NULL, Event TEXT NOT NULL, Actor TEXT NOT NULL, At TEXT NOT NULL);
        CREATE TABLE TestCases (Id TEXT PRIMARY KEY, Customer TEXT NOT NULL, Suite TEXT NOT NULL, Name TEXT NOT NULL, Json TEXT NOT NULL);
        CREATE TABLE TestExecutions (Id TEXT PRIMARY KEY, Customer TEXT NOT NULL, CaseId TEXT NOT NULL, Passed INTEGER NOT NULL, Json TEXT NOT NULL, At TEXT NOT NULL);
        """);

    static async Task Write(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }
}
