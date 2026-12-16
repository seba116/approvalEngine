using Approval.Application;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Approval.Infrastructure;

static class ApprovalDatabase
{
    internal static async Task Initialize(Store db, JsonSerializerOptions json)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            var tables = (await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'table'").ToListAsync()).ToHashSet();
            if (!tables.Contains("Schemas"))
            {
                await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());
            }
            else
            {
                var columns = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Schemas')").ToListAsync();
                if (columns.Contains("Json"))
                    await MigrateLegacyRows(db, json, tables);
            }

            // Add only the new request tables and indexes to existing relational databases.
            // Use the EF model's generated DDL to keep composite keys and mappings aligned.
            var requestTables = new HashSet<string> { "ApprovalRequests", "RequestContext",
                "RequestRules", "RequestGroups", "RequestGroupMembers", "RequestEvents", "RequestWorkflowNodes", "PublishedWorkflows", "PublishedWorkflowNodes", "PublishedWorkflowRequirements", "RequestWorkflowRequirements" };
            var requestColumns = await db.Database.SqlQueryRaw<string>(
                "SELECT name AS Value FROM pragma_table_info('ApprovalRequests')").ToListAsync();
            if (requestColumns.Contains("SnapshotJson"))
            {
                // Earlier draft schema was never released. Do not silently discard its data.
                var count = await db.Database.SqlQueryRaw<int>(
                    "SELECT COUNT(*) AS Value FROM ApprovalRequests").SingleAsync();
                if (count != 0) throw new InvalidOperationException("Draft JSON requests require explicit migration");
                await db.Database.ExecuteSqlRawAsync("DROP TABLE ApprovalRequests");
            }
            var existing = (await db.Database.SqlQueryRaw<string>(
                "SELECT name AS Value FROM sqlite_master WHERE type = 'table'").ToListAsync()).ToHashSet();
            foreach (var statement in db.Database.GenerateCreateScript().Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var sql = statement.Trim();
                if (requestTables.Any(t => sql.StartsWith($"CREATE TABLE \"{t}\"", StringComparison.Ordinal) && !existing.Contains(t)))
                    await db.Database.ExecuteSqlRawAsync(sql);
                else if ((sql.StartsWith("CREATE INDEX ") || sql.StartsWith("CREATE UNIQUE INDEX ")) &&
                    requestTables.Any(t => sql.Contains($" ON \"{t}\"(") || sql.Contains($" ON \"{t}\" (")))
                    await db.Database.ExecuteSqlRawAsync(sql.Replace("CREATE INDEX ", "CREATE INDEX IF NOT EXISTS ")
                        .Replace("CREATE UNIQUE INDEX ", "CREATE UNIQUE INDEX IF NOT EXISTS "));
            }
            var finalRequestColumns = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('ApprovalRequests')").ToListAsync();
            if (!finalRequestColumns.Contains("SelectionJson"))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE ApprovalRequests ADD COLUMN SelectionJson TEXT NULL");
            foreach (var (table, column) in new[] { ("TestCases", "WorkflowActionsJson"), ("TestExecutions", "WorkflowResultJson") })
            {
                var fields = await db.Database.SqlQueryRaw<string>($"SELECT name AS Value FROM pragma_table_info('{table}')").ToListAsync();
                if (!fields.Contains(column))
                    await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {table} ADD COLUMN {column} TEXT NULL");
            }
            await ExecutionMigration.CheckAsync(db, true, addedRequests: !tables.Contains("ApprovalRequests"));
            await tx.CommitAsync();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    static async Task MigrateLegacyRows(Store db, JsonSerializerOptions json, HashSet<string> tables)
    {
        T Read<T>(string payload) => JsonSerializer.Deserialize<T>(payload, json)
            ?? throw new JsonException($"Missing legacy payload for {typeof(T).Name}.");

        var schemas = (await db.Database.SqlQueryRaw<LegacySchema>("SELECT Code, Version, Json FROM Schemas").ToListAsync())
            .Select(row => SchemaRow.FromSchema(Read<Schema>(row.Json))).ToArray();
        var rules = (await db.Database.SqlQueryRaw<LegacyRule>("SELECT Id, Version, Customer, Code, SchemaVersion, Status, Json, Maker, Checker FROM Rules").ToListAsync())
            .Select(old =>
            {
                var row = new RuleRow { Id = old.Id, Version = old.Version, Customer = old.Customer, Code = old.Code,
                    SchemaVersion = old.SchemaVersion, Status = old.Status, Maker = old.Maker, Checker = old.Checker };
                row.SetPolicy(Read<Policy>(old.Json));
                return row;
            }).ToArray();
        var groups = (await db.Database.SqlQueryRaw<LegacyGroup>("SELECT Customer, Id, MembersJson FROM Groups").ToListAsync())
            .Select(old =>
            {
                var row = new GroupRow { Customer = old.Customer, Id = old.Id };
                row.SetMembers(Read<string[]>(old.MembersJson));
                return row;
            }).ToArray();
        var ruleKeys = rules.Select(rule => (rule.Id, rule.Version)).ToHashSet();
        var audit = (await db.Database.SqlQueryRaw<LegacyAudit>("SELECT Id, Customer, Event, Actor, At FROM Audit").ToListAsync())
            .Select(old =>
            {
                var row = new AuditRow { Id = old.Id, Customer = old.Customer, Event = old.Event, Actor = old.Actor, At = old.At };
                const string prefix = "Published ";
                if (old.Event.StartsWith(prefix, StringComparison.Ordinal) &&
                    old.Event[prefix.Length..].Split('/') is [var id, var version] &&
                    Guid.TryParse(id, out var ruleId) && int.TryParse(version, out var ruleVersion) &&
                    ruleKeys.Contains((ruleId, ruleVersion)))
                {
                    row.Event = "Published";
                    row.RuleId = ruleId;
                    row.RuleVersion = ruleVersion;
                }
                return row;
            }).ToArray();

        var cases = new Dictionary<Guid, TestCaseRow>();
        if (tables.Contains("TestCases"))
        {
            foreach (var old in await db.Database.SqlQueryRaw<LegacyCase>("SELECT Id, Customer, Suite, Name, Json FROM TestCases").ToListAsync())
            {
                var row = new TestCaseRow { Id = old.Id, Customer = old.Customer, Suite = old.Suite, Name = old.Name };
                row.SetInput(Read<BusinessCase>(old.Json));
                cases.Add(row.Id, row);
            }
        }

        var executions = new List<TestExecutionRow>();
        if (tables.Contains("TestExecutions"))
        {
            foreach (var old in await db.Database.SqlQueryRaw<LegacyExecution>("SELECT Id, Customer, CaseId, Passed, Json, At FROM TestExecutions").ToListAsync())
            {
                var details = Read<LegacyDetails>(old.Json);
                var row = new TestExecutionRow { Id = old.Id, Customer = old.Customer, CaseId = old.CaseId, Case = cases[old.CaseId],
                    Passed = old.Passed, At = old.At, Error = details.Error, DraftId = details.DraftId, DraftVersion = details.DraftVersion };
                if (row.Error == null)
                    row.SetDecisions(details.Published!.ToResult(), details.Actual!.ToResult());
                executions.Add(row);
            }
        }

        // All reads, schema changes, and writes share a transaction. SQLite restores the old
        // tables if a payload cannot be converted or any relational constraint fails.
        await db.Database.ExecuteSqlRawAsync("""
            DROP TABLE IF EXISTS TestExecutions;
            DROP TABLE IF EXISTS TestCases;
            DROP TABLE Audit;
            DROP TABLE Groups;
            DROP TABLE Rules;
            DROP TABLE Schemas;
            """);
        await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());

        db.Schemas.AddRange(schemas);
        db.Rules.AddRange(rules);
        db.Groups.AddRange(groups);
        db.Audit.AddRange(audit);
        db.TestCases.AddRange(cases.Values);
        db.TestExecutions.AddRange(executions);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    sealed record LegacySchema(string Code, int Version, string Json);
    sealed record LegacyRule(Guid Id, int Version, string Customer, string Code, int SchemaVersion, string Status, string Json, string Maker, string? Checker);
    sealed record LegacyGroup(string Customer, string Id, string MembersJson);
    sealed record LegacyAudit(long Id, string Customer, string Event, string Actor, DateTimeOffset At);
    sealed record LegacyCase(Guid Id, string Customer, string Suite, string Name, string Json);
    sealed record LegacyExecution(Guid Id, string Customer, Guid CaseId, bool Passed, string Json, DateTimeOffset At);
    sealed record LegacyDetails(LegacyDecision? Published, LegacyDecision? Actual, Guid? DraftId, int? DraftVersion, string? Error);

    sealed record LegacyDecision(bool Approved, LegacySelection[] Selected, RuleVersion[] Configuration, Dictionary<string, string[]> Groups)
    {
        internal SimulationResult ToResult() => new(Approved,
            Selected.Select(rule => new RuleEvaluation(rule.Id, rule.Version, rule.Name, rule.Priority, rule.Used?.ToHashSet())).ToArray(),
            Configuration, Groups);
    }

    sealed record LegacySelection(Guid Id, int Version, string Name, int Priority, string[]? Used);
}
