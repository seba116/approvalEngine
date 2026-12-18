using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Approval.Infrastructure;

/// <summary>
/// Offline, out-of-place migration of a complete relational legacy Store into
/// the tenant-keyed model. The source is opened read-only; the destination must
/// be empty. No startup or HTTP path calls this method yet.
/// </summary>
public static class TenantBusinessKeyMigration
{
    private static readonly string[] SecurityTables =
        ["SecurityTenants", "SecurityPrincipals", "SecurityMemberships", "SecurityGrants"];
    private static readonly string[] OwnershipTables = ["TenantSchemaVersions", "TenantPolicyVersions"];

    public static async Task CreateAsync(string sourceConnectionString, string destinationConnectionString,
        CancellationToken cancellationToken = default)
    {
        var sourceOptions = new SqliteConnectionStringBuilder(sourceConnectionString)
        { Mode = SqliteOpenMode.ReadOnly, ForeignKeys = true, Pooling = false };
        var destinationOptions = new SqliteConnectionStringBuilder(destinationConnectionString)
        { Mode = SqliteOpenMode.ReadWriteCreate, ForeignKeys = true, Pooling = false };
        if (sourceOptions.DataSource == destinationOptions.DataSource)
            throw new InvalidOperationException("Migration requires a separate empty destination.");

        await using var model = new TenantBusinessStore(new DbContextOptionsBuilder<TenantBusinessStore>()
            .UseSqlite(destinationOptions.ToString()).Options);
        var ddl = model.Database.GenerateCreateScript();
        await using var legacyModel = new Store(new DbContextOptionsBuilder<Store>()
            .UseSqlite(sourceOptions.ToString()).Options);
        var knownIndexes = legacyModel.Model.GetEntityTypes().SelectMany(e => e.GetIndexes())
            .Select(i => i.GetDatabaseName()).ToHashSet(StringComparer.Ordinal);
        await using var source = new SqliteConnection(sourceOptions.ToString());
        await source.OpenAsync(cancellationToken);
        // Keep one coherent snapshot without taking a write lock on the source.
        await using var read = source.BeginTransaction(deferred: true);
        await using var destination = new SqliteConnection(destinationOptions.ToString());
        await destination.OpenAsync(cancellationToken);
        await using var write = destination.BeginTransaction();

        var oldTables = await Names(read, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'", cancellationToken);
        if ((await Names(write, "SELECT name FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'", cancellationToken)).Count != 0)
            throw new InvalidOperationException("Migration destination must be empty.");
        if ((await Names(read, "SELECT sql FROM sqlite_master WHERE type IN ('view','trigger')", cancellationToken))
            .Except(ExecutionMigration.Triggers).Any())
            throw new InvalidOperationException("Custom views and triggers require explicit migration.");

        var sourceIndexes = await Names(read,
            "SELECT name FROM sqlite_master WHERE type='index' AND sql IS NOT NULL", cancellationToken);
        if (sourceIndexes.Any(name => !knownIndexes.Contains(name)))
            throw new InvalidOperationException("Custom indexes require explicit migration.");

        await RequireIntegrity(read, cancellationToken);
        await Execute(write, ddl, cancellationToken);
        foreach (var trigger in ExecutionMigration.Triggers) await Execute(write, trigger, cancellationToken);
        await Execute(write, SqliteTenantMembershipSource.CatalogueSql, cancellationToken);
        // The entire copy is one transaction. Parent/child tables can be copied
        // in any order, but all constraints must hold before commit.
        await Execute(write, "PRAGMA defer_foreign_keys=ON;", cancellationToken);

        var newTables = await Names(write, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'", cancellationToken);
        // Named criteria are tenant-only additions. There is no legacy data to copy into them.
        var business = newTables.Except(SecurityTables).Except(NamedCriteriaMigration.Tables).ToHashSet(StringComparer.Ordinal);
        var actualBusiness = oldTables.Except(SecurityTables).Except(OwnershipTables).ToHashSet(StringComparer.Ordinal);
        if (!actualBusiness.Contains("RequestOutcomes"))
        {
            if ((await Columns(read, "Rules", cancellationToken)).Contains("ExecutionJson") ||
                (await Columns(read, "ApprovalRequests", cancellationToken)).Contains("ManifestJson"))
                throw new InvalidOperationException("Incomplete execution storage.");
            business.Remove("RequestOutcomes");
        }
        if (!business.SetEquals(actualBusiness))
            throw new InvalidOperationException("Source is not a complete supported relational Store; normalize it with the legacy application first.");

        var securityCount = SecurityTables.Count(oldTables.Contains);
        var ownershipCount = OwnershipTables.Count(oldTables.Contains);
        if (securityCount != 0 && securityCount != SecurityTables.Length ||
            ownershipCount != 0 && (ownershipCount != OwnershipTables.Length || securityCount != SecurityTables.Length))
            throw new InvalidOperationException("Incomplete legacy security or ownership catalogue.");

        // Legacy schemas were global. Never infer ownership of non-demo rows.
        foreach (var table in new[] { "Rules", "ApprovalRequests", "TestCases", "TestExecutions", "Audit" })
            await RequireEmpty(read, $"SELECT 1 FROM {Quote(table)} WHERE Customer IS NULL OR Customer <> 'demo' LIMIT 1",
                "Explicit ownership mapping required for non-demo legacy business data.", cancellationToken);

        if (ownershipCount != 0)
        {
            await RequireEmpty(read,
                "SELECT 1 FROM TenantSchemaVersions WHERE TenantId <> $tenant LIMIT 1",
                "Conflicting schema ownership.", cancellationToken, TenantVersionMigration.LegacyTenantId);
            await RequireEmpty(read, """
                SELECT 1 FROM TenantPolicyVersions t LEFT JOIN Rules r ON r.Id=t.Id AND r.Version=t.Version
                WHERE t.TenantId <> $tenant OR r.Id IS NULL OR t.Code <> r.Code OR t.SchemaVersion <> r.SchemaVersion LIMIT 1
                """, "Conflicting policy ownership.", cancellationToken, TenantVersionMigration.LegacyTenantId);
        }

        if (securityCount != 0)
            foreach (var table in SecurityTables)
                await CopyTable(read, write, table, addTenant: false, cancellationToken);

        await using (var tenant = Command(write, """
            INSERT INTO SecurityTenants(Id, Name) VALUES ($tenant, 'Legacy demo')
            ON CONFLICT(Id) DO NOTHING;
            """))
        {
            tenant.Parameters.AddWithValue("$tenant", TenantVersionMigration.LegacyTenantId);
            await tenant.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var table in business.OrderBy(x => x, StringComparer.Ordinal))
        {
            var columns = await Columns(write, table, cancellationToken);
            await CopyTable(read, write, table, columns.Contains("TenantId"), cancellationToken);
        }

        // Preserve the audit AUTOINCREMENT high-water mark, including a
        // source that has deleted its most recent audit row.
        await PreserveAuditSequence(read, write, cancellationToken);

        // TenantSchemaVersions/TenantPolicyVersions were a transitional
        // catalogue, not business data. After validation, ownership is on the
        // actual keys and foreign keys, so do not reproduce the global UNIQUEs.
        await RequireIntegrity(write, cancellationToken);
        await read.CommitAsync(cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    private static string Quote(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    private static SqliteCommand Command(SqliteTransaction transaction, string sql)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static async Task Execute(SqliteTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = Command(tx, sql);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<HashSet<string>> Names(SqliteTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = Command(tx, sql);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<HashSet<string>> Columns(SqliteTransaction tx, string table, CancellationToken ct)
    {
        await using var cmd = Command(tx, "SELECT name FROM pragma_table_info($table)");
        cmd.Parameters.AddWithValue("$table", table);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
        return names;
    }

    private static async Task RequireEmpty(SqliteTransaction tx, string sql, string message,
        CancellationToken ct, string? tenantId = null)
    {
        await using var cmd = Command(tx, sql);
        if (tenantId is not null) cmd.Parameters.AddWithValue("$tenant", tenantId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct)) throw new InvalidOperationException(message);
    }

    private static Task RequireIntegrity(SqliteTransaction tx, CancellationToken ct) =>
        RequireEmpty(tx, "PRAGMA foreign_key_check;", "Migration encountered a foreign key violation.", ct);

    private static async Task PreserveAuditSequence(SqliteTransaction read, SqliteTransaction write, CancellationToken ct)
    {
        var tables = await Names(read, "SELECT name FROM sqlite_master WHERE type='table'", ct);
        if (!tables.Contains("sqlite_sequence")) return;
        await using var select = Command(read, "SELECT seq FROM sqlite_sequence WHERE name='Audit'");
        var sequence = await select.ExecuteScalarAsync(ct);
        if (sequence is null || sequence is DBNull) return;
        await using var update = Command(write, """
            UPDATE sqlite_sequence SET seq=MAX(seq, $seq) WHERE name='Audit';
            INSERT INTO sqlite_sequence(name, seq)
                SELECT 'Audit', $seq WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name='Audit');
            """);
        update.Parameters.AddWithValue("$seq", sequence);
        await update.ExecuteNonQueryAsync(ct);
    }

    private static async Task CopyTable(SqliteTransaction read, SqliteTransaction write, string table,
        bool addTenant, CancellationToken ct)
    {
        var oldColumns = await Columns(read, table, ct);
        var newColumns = await Columns(write, table, ct);
        if (addTenant) newColumns.Remove("TenantId");
        // New provenance fields are nullable on purpose: an old display name
        // is not evidence of an authenticated principal ID. These columns are
        // omitted from the insert, never inferred from historical names.
        if (table == "Rules")
        {
            newColumns.Remove("MakerPrincipalId");
            newColumns.Remove("CheckerPrincipalId");
        }
        if (table == "Audit") newColumns.Remove("ActorPrincipalId");
        if (table == "ApprovalRequests") newColumns.Remove("TrustedIdentity");
        if (table == "Rules" && !oldColumns.Contains("ExecutionJson")) newColumns.Remove("ExecutionJson");
        if (table == "ApprovalRequests" && !oldColumns.Contains("ManifestJson")) newColumns.Remove("ManifestJson");
        if (!oldColumns.SetEquals(newColumns))
            throw new InvalidOperationException($"Unexpected columns in legacy table {table}; explicit migration required.");

        var columns = oldColumns.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var sourceList = string.Join(", ", columns.Select(Quote));
        var targetList = addTenant ? sourceList + ", TenantId" : sourceList;
        var values = string.Join(", ", columns.Select((_, i) => "$v" + i));
        if (addTenant) values += ", $tenant";
        await using var select = Command(read, $"SELECT {sourceList} FROM {Quote(table)}");
        await using var insert = Command(write, $"INSERT INTO {Quote(table)} ({targetList}) VALUES ({values})");
        for (var i = 0; i < columns.Length; i++) insert.Parameters.AddWithValue("$v" + i, DBNull.Value);
        if (addTenant) insert.Parameters.AddWithValue("$tenant", TenantVersionMigration.LegacyTenantId);
        await using var rows = await select.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct))
        {
            for (var i = 0; i < columns.Length; i++) insert.Parameters[i].Value = rows.GetValue(i);
            if (await insert.ExecuteNonQueryAsync(ct) != 1)
                throw new InvalidOperationException($"Could not copy a row of {table}.");
        }
    }
}
