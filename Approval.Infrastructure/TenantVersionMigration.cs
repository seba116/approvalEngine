using Microsoft.Data.Sqlite;

namespace Approval.Infrastructure;

// Transitional ownership catalogue for existing relational schema/policy versions.
// Does not replace the legacy business tables or enable tenant-local duplicate IDs.
public static class TenantVersionMigration
{
    public const string LegacyTenantId = "7e81b2a1-4fa2-4c54-9a31-5bb29a32d301";

    public static async Task InitializeAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await new SqliteTenantMembershipSource(connectionString).InitializeAsync(cancellationToken);
        await using var db = new SqliteConnection(new SqliteConnectionStringBuilder(connectionString)
        { ForeignKeys = true }.ToString());
        await db.OpenAsync(cancellationToken);
        await using var tx = db.BeginTransaction();
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS TenantSchemaVersions (
                TenantId TEXT NOT NULL, Code TEXT NOT NULL, Version INTEGER NOT NULL,
                PRIMARY KEY (TenantId, Code, Version), UNIQUE (Code, Version),
                FOREIGN KEY (TenantId) REFERENCES SecurityTenants(Id),
                FOREIGN KEY (Code, Version) REFERENCES Schemas(Code, Version));
            CREATE TABLE IF NOT EXISTS TenantPolicyVersions (
                TenantId TEXT NOT NULL, Id TEXT NOT NULL, Version INTEGER NOT NULL,
                Code TEXT NOT NULL, SchemaVersion INTEGER NOT NULL,
                PRIMARY KEY (TenantId, Id, Version), UNIQUE (Id, Version),
                FOREIGN KEY (TenantId, Code, SchemaVersion) REFERENCES TenantSchemaVersions(TenantId, Code, Version),
                FOREIGN KEY (Id, Version) REFERENCES Rules(Id, Version));
            """;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        // Existing global schemas cannot safely be assigned to arbitrary customers.
        // Refuse ambiguous legacy ownership instead of silently merging tenants.
        cmd.CommandText = "SELECT COUNT(*) FROM Rules WHERE Customer IS NULL OR Customer <> 'demo'";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken)) != 0)
            throw new InvalidOperationException("Explicit ownership mapping required for non-demo legacy policies.");
        cmd.CommandText = """
            INSERT INTO SecurityTenants(Id, Name) VALUES ($tenant, 'Legacy demo')
                ON CONFLICT(Id) DO NOTHING;
            INSERT INTO TenantSchemaVersions(TenantId, Code, Version)
                SELECT $tenant, Code, Version FROM Schemas
                WHERE NOT EXISTS (SELECT 1 FROM TenantSchemaVersions t WHERE t.Code= schemas.Code AND t.Version=schemas.Version);
            INSERT INTO TenantPolicyVersions(TenantId, Id, Version, Code, SchemaVersion)
                SELECT $tenant, Id, Version, Code, SchemaVersion FROM Rules
                WHERE NOT EXISTS (SELECT 1 FROM TenantPolicyVersions t WHERE t.Id=Rules.Id AND t.Version=Rules.Version);
            """;
        cmd.Parameters.AddWithValue("$tenant", LegacyTenantId);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        cmd.CommandText = """
            SELECT COUNT(*) FROM TenantPolicyVersions t JOIN Rules r ON r.Id=t.Id AND r.Version=t.Version
            WHERE t.TenantId <> $tenant OR t.Code <> r.Code OR t.SchemaVersion <> r.SchemaVersion
            """;
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken)) != 0)
            throw new InvalidOperationException("Conflicting policy ownership or schema mapping.");
        cmd.CommandText = "SELECT COUNT(*) FROM TenantSchemaVersions WHERE TenantId <> $tenant";
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken)) != 0)
            throw new InvalidOperationException("Conflicting legacy schema ownership.");
        await tx.CommitAsync(cancellationToken);
    }
}
