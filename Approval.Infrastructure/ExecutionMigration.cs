using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Approval.Infrastructure;

/// <summary>Add execution persistence without rewriting any pre-existing request or policy.</summary>
public static class ExecutionMigration
{
    internal static readonly string[] Triggers =
    [
        """CREATE TRIGGER FreezeExecution BEFORE UPDATE OF ExecutionJson ON Rules WHEN OLD.ExecutionJson IS NOT NEW.ExecutionJson BEGIN SELECT RAISE(ABORT, 'Immutable policy execution'); END""",
        """CREATE TRIGGER FreezeManifest BEFORE UPDATE OF ManifestJson ON ApprovalRequests WHEN OLD.ManifestJson IS NOT NEW.ManifestJson BEGIN SELECT RAISE(ABORT, 'Immutable request manifest'); END""",
        """CREATE TRIGGER FreezeOutcome BEFORE UPDATE ON RequestOutcomes BEGIN SELECT RAISE(ABORT, 'Immutable outcome'); END""",
        """CREATE TRIGGER KeepOutcome BEFORE DELETE ON RequestOutcomes BEGIN SELECT RAISE(ABORT, 'Immutable outcome'); END"""
    ];

    public static async Task ApplyAsync(string connectionString, CancellationToken ct = default)
    {
        var connection = new SqliteConnectionStringBuilder(connectionString)
            { Mode = SqliteOpenMode.ReadWrite, Pooling = false, ForeignKeys = true };
        await using var db = new TenantBusinessStore(new DbContextOptionsBuilder<TenantBusinessStore>()
            .UseSqlite(connection.ToString()).Options);
        await db.Database.OpenConnectionAsync(ct);
        await NamedCriteriaMigration.VerifyAsync((SqliteConnection)db.Database.GetDbConnection(), ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await CheckAsync(db, true, ct);
        await transaction.CommitAsync(ct);
    }

    internal static async Task CheckAsync(DbContext db, bool install, CancellationToken ct = default, bool addedRequests = false)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction?)db.Database.CurrentTransaction?.GetDbTransaction();

        async Task<string[]> Query(string sql)
        {
            command.CommandText = sql;
            await using var rows = await command.ExecuteReaderAsync(ct);
            var results = new List<string>();
            while (await rows.ReadAsync(ct)) results.Add(rows.GetString(0).ReplaceLineEndings("\n"));
            return results.ToArray();
        }
        async Task Execute(string sql)
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(ct);
        }

        if (db is TenantBusinessStore && (await Query("""
            SELECT 'ok' WHERE EXISTS (SELECT 1 FROM pragma_table_info('ApprovalRequests') WHERE name='TrustedIdentity')
              AND EXISTS (SELECT 1 FROM pragma_table_info('Rules') WHERE name='MakerPrincipalId')
              AND (SELECT group_concat(name, ',') FROM
                   (SELECT name FROM pragma_table_info('ApprovalRequests') WHERE pk > 0 ORDER BY pk))='TenantId,Id'
            """)).Length != 1)
            throw new InvalidOperationException("Execution storage requires a tenant-keyed database.");

        var columns = await Query("""
            SELECT name FROM pragma_table_info('Rules') WHERE name='ExecutionJson' AND type='TEXT' AND "notnull"=0
            UNION ALL
            SELECT name FROM pragma_table_info('ApprovalRequests') WHERE name='ManifestJson' AND type='TEXT' AND "notnull"=0
            """);
        var expected = db.Database.GenerateCreateScript().Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().ReplaceLineEndings("\n"))
            .Where(s => s.StartsWith("CREATE TABLE \"RequestOutcomes\"", StringComparison.Ordinal) ||
                s.Contains(" ON \"RequestOutcomes\"", StringComparison.Ordinal)).ToArray();
        const string schema = """
            SELECT sql FROM sqlite_schema WHERE tbl_name='RequestOutcomes' AND type IN ('table','index') AND sql IS NOT NULL
            """;
        var existing = await Query(schema);
        if (install && existing.Length == 0 && (columns.Length == 0 ||
            (addedRequests && columns is ["ManifestJson"])))
        {
            await Execute("ALTER TABLE Rules ADD COLUMN ExecutionJson TEXT NULL");
            if (columns.Length == 0) await Execute("ALTER TABLE ApprovalRequests ADD COLUMN ManifestJson TEXT NULL");
            foreach (var statement in expected) await Execute(statement);
        }
        else if (columns.Length != 2 || existing.Length != expected.Length ||
            !existing.ToHashSet().SetEquals(expected))
            throw new InvalidOperationException("Missing or incompatible execution storage. Run --migrate-execution before startup.");

        var triggers = await Query("""
            SELECT sql FROM sqlite_schema WHERE type='trigger'
            AND name IN ('FreezeExecution','FreezeManifest','FreezeOutcome','KeepOutcome')
            """);
        foreach (var trigger in Triggers)
        {
            if (triggers.Contains(trigger)) continue;
            if (!install) throw new InvalidOperationException("Missing or incompatible execution evidence protection.");
            await Execute(trigger);
        }
        if (install && (await Query("PRAGMA foreign_key_check")).Length != 0)
            throw new InvalidOperationException("Execution migration found foreign key violations.");
    }

    public static Task VerifyAsync(TenantBusinessStore db, CancellationToken ct = default) => CheckAsync(db, false, ct);
}
