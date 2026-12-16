using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Approval.Infrastructure;

/// <summary>Explicit, transactional extension of an existing tenant-keyed SQLite database.</summary>
public static class NamedCriteriaMigration
{
    internal static readonly string[] Tables = ["CriteriaPermissions", "NamedCriteriaVersions"];

    public static async Task ApplyAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var options = new SqliteConnectionStringBuilder(connectionString)
        {
            Mode = SqliteOpenMode.ReadWrite, ForeignKeys = true, Pooling = false
        };
        await using var target = new SqliteConnection(options.ToString());
        await target.OpenAsync(cancellationToken);

        var expected = await ExpectedDefinitions(cancellationToken);
        await using var transaction = target.BeginTransaction();
        await using var command = target.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT (SELECT group_concat(name, ',') FROM
                      (SELECT name FROM pragma_table_info('Schemas') WHERE pk > 0 ORDER BY pk))
                       = 'TenantId,Code,Version'
               AND EXISTS (SELECT 1 FROM pragma_table_info('SecurityTenants') WHERE name='Id' AND pk=1)
               AND EXISTS (SELECT 1 FROM pragma_table_info('SecurityPrincipals') WHERE name='Id' AND pk=1)
               AND EXISTS (SELECT 1 FROM pragma_table_info('Rules') WHERE name='MakerPrincipalId')
               AND EXISTS (SELECT 1 FROM pragma_table_info('ApprovalRequests') WHERE name='TrustedIdentity');
            """;
        if (await command.ExecuteScalarAsync(cancellationToken) is not 1L)
            throw new InvalidOperationException("Named criteria require a tenant-keyed approval database.");

        var actual = await Definitions(target, transaction, cancellationToken);
        if (actual.Count == 0)
        {
            foreach (var statement in expected)
            {
                command.CommandText = statement;
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        else if (!actual.SequenceEqual(expected))
            throw new InvalidOperationException("Incomplete or incompatible named criteria schema.");

        command.CommandText = "PRAGMA foreign_key_check";
        await using (var violations = await command.ExecuteReaderAsync(cancellationToken))
            if (await violations.ReadAsync(cancellationToken))
                throw new InvalidOperationException("Foreign key violation in the tenant database.");
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Check both tables, constraints and indexes without modifying the host database.</summary>
    public static async Task VerifyAsync(SqliteConnection connection, CancellationToken cancellationToken = default)
    {
        var actual = await Definitions(connection, null, cancellationToken);
        if (actual.Count == 0)
            throw new InvalidOperationException("Run --migrate-named-criteria on the secure tenant database before startup.");
        if (!actual.SequenceEqual(await ExpectedDefinitions(cancellationToken)))
            throw new InvalidOperationException("Incomplete or incompatible named criteria schema.");
    }

    private static async Task<List<string>> ExpectedDefinitions(CancellationToken cancellationToken)
    {
        // SQLite isolates complete statements (including constraints and indexes)
        // from the EF schema. Only DDL from this fresh reference model is executed.
        await using var reference = new SqliteConnection("Data Source=:memory:");
        await reference.OpenAsync(cancellationToken);
        await using var model = new TenantBusinessStore(new DbContextOptionsBuilder<TenantBusinessStore>()
            .UseSqlite(reference).Options);
        await model.Database.EnsureCreatedAsync(cancellationToken);
        var expected = await Definitions(reference, null, cancellationToken);
        if (expected.Count(sql => sql.StartsWith("CREATE TABLE ", StringComparison.Ordinal)) != Tables.Length)
            throw new InvalidOperationException("The secure model is missing the named criteria tables.");
        return expected;
    }

    private static async Task<List<string>> Definitions(SqliteConnection connection, SqliteTransaction? transaction,
        CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            SELECT sql FROM sqlite_schema
            WHERE tbl_name IN ($permissions, $versions) AND sql IS NOT NULL
            ORDER BY type DESC, name;
            """;
        cmd.Parameters.AddWithValue("$permissions", Tables[0]);
        cmd.Parameters.AddWithValue("$versions", Tables[1]);
        var statements = new List<string>();
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) statements.Add(rows.GetString(0).ReplaceLineEndings("\n"));
        return statements;
    }
}
