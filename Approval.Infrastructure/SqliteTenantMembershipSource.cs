using Approval.Application.Security;
using Microsoft.Data.Sqlite;

namespace Approval.Infrastructure;

// Additive security catalogue. Business tables are not yet tenant-isolated.
// Connections must be supplied by trusted server configuration, never a caller.
public sealed class SqliteTenantMembershipSource(string connectionString) : ITenantMembershipSource
{
    private SqliteConnection Connection() => new(new SqliteConnectionStringBuilder(connectionString)
    { ForeignKeys = true }.ToString());

    internal const string CatalogueSql = """
            CREATE TABLE IF NOT EXISTS SecurityTenants (
                Id TEXT NOT NULL PRIMARY KEY, Name TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SecurityPrincipals (
                Id TEXT NOT NULL PRIMARY KEY, Issuer TEXT NOT NULL, Subject TEXT NOT NULL,
                Kind INTEGER NOT NULL CHECK (Kind IN (1,2)), UNIQUE (Issuer, Subject));
            CREATE TABLE IF NOT EXISTS SecurityMemberships (
                TenantId TEXT NOT NULL, PrincipalId TEXT NOT NULL,
                Active INTEGER NOT NULL CHECK (Active IN (0,1)),
                PRIMARY KEY (TenantId, PrincipalId),
                FOREIGN KEY (TenantId) REFERENCES SecurityTenants(Id),
                FOREIGN KEY (PrincipalId) REFERENCES SecurityPrincipals(Id));
            CREATE TABLE IF NOT EXISTS SecurityGrants (
                TenantId TEXT NOT NULL, PrincipalId TEXT NOT NULL, Permission INTEGER NOT NULL,
                PRIMARY KEY (TenantId, PrincipalId, Permission),
                FOREIGN KEY (TenantId, PrincipalId) REFERENCES SecurityMemberships(TenantId, PrincipalId));
            """;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = Connection();
        await db.OpenAsync(cancellationToken);
        await using var tx = db.BeginTransaction();
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = CatalogueSql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task<TenantMembership?> FindAsync(Guid principalId, Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        if (principalId == Guid.Empty || tenantId == Guid.Empty) return null;
        await using var db = Connection();
        await db.OpenAsync(cancellationToken);
        await using var cmd = db.CreateCommand();
        // One statement gives a consistent membership/grant snapshot.
        cmd.CommandText = """
            SELECT m.Active, g.Permission
            FROM SecurityMemberships m
            LEFT JOIN SecurityGrants g ON g.TenantId = m.TenantId AND g.PrincipalId = m.PrincipalId
            WHERE m.TenantId = $tenant AND m.PrincipalId = $principal
            """;
        cmd.Parameters.AddWithValue("$tenant", tenantId.ToString("D"));
        cmd.Parameters.AddWithValue("$principal", principalId.ToString("D"));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var active = reader.GetInt64(0) == 1;
        var permissions = new List<ApprovalPermission>();
        do
        {
            if (!reader.IsDBNull(1))
            {
                var value = reader.GetInt64(1);
                if (value < int.MinValue || value > int.MaxValue ||
                    !Enum.IsDefined((ApprovalPermission)(int)value))
                    throw new InvalidOperationException("Unknown stored permission.");
                permissions.Add((ApprovalPermission)(int)value);
            }
        } while (await reader.ReadAsync(cancellationToken));
        return new TenantMembership(principalId, tenantId, active, permissions);
    }
}
