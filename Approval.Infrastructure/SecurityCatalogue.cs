using Approval.Application.Security;
using Microsoft.Data.Sqlite;
using Npgsql;
using System.Data.Common;

namespace Approval.Infrastructure;

// Only trusted server settings may select the provider and connection.
public static class SecurityCatalogue
{
    public static DbConnection CreateConnection(string connectionString, bool postgres) =>
        postgres ? new NpgsqlConnection(connectionString) :
            new SqliteConnection(new SqliteConnectionStringBuilder(connectionString) { ForeignKeys = true }.ToString());

    public static void AddParameter(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    public static ApprovalPermission ReadPermission(DbDataReader reader, int ordinal)
    {
        // SQLite integers may be wider than the enum's underlying type.
        var value = reader.GetInt64(ordinal);
        if (value is < int.MinValue or > int.MaxValue || !Enum.IsDefined((ApprovalPermission)(int)value))
            throw new InvalidOperationException("Unknown stored permission.");
        return (ApprovalPermission)(int)value;
    }

    internal const string MembershipSql = """
        CREATE TABLE IF NOT EXISTS "SecurityMemberships" (
            "TenantId" TEXT NOT NULL, "PrincipalId" TEXT NOT NULL,
            "Active" INTEGER NOT NULL CHECK ("Active" IN (0,1)),
            PRIMARY KEY ("TenantId", "PrincipalId"),
            FOREIGN KEY ("TenantId") REFERENCES "SecurityTenants"("Id"),
            FOREIGN KEY ("PrincipalId") REFERENCES "SecurityPrincipals"("Id"));
        CREATE TABLE IF NOT EXISTS "SecurityGrants" (
            "TenantId" TEXT NOT NULL, "PrincipalId" TEXT NOT NULL, "Permission" INTEGER NOT NULL,
            PRIMARY KEY ("TenantId", "PrincipalId", "Permission"),
            FOREIGN KEY ("TenantId", "PrincipalId") REFERENCES "SecurityMemberships"("TenantId", "PrincipalId"));
        """;

    internal static async Task<TenantMembership?> FindAsync(string connectionString, bool postgres,
        Guid principalId, Guid tenantId, CancellationToken cancellationToken)
    {
        if (principalId == Guid.Empty || tenantId == Guid.Empty) return null;
        await using var db = CreateConnection(connectionString, postgres);
        await db.OpenAsync(cancellationToken);
        await using var cmd = db.CreateCommand();
        // One statement gives a consistent membership/grant snapshot.
        cmd.CommandText = """
            SELECT m."Active", g."Permission"
            FROM "SecurityMemberships" m
            LEFT JOIN "SecurityGrants" g ON g."TenantId" = m."TenantId" AND g."PrincipalId" = m."PrincipalId"
            WHERE m."TenantId" = @tenant AND m."PrincipalId" = @principal
            """;
        AddParameter(cmd, "@tenant", tenantId.ToString("D"));
        AddParameter(cmd, "@principal", principalId.ToString("D"));
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var active = reader.GetInt64(0) == 1;
        var permissions = new List<ApprovalPermission>();
        do
        {
            if (!reader.IsDBNull(1)) permissions.Add(ReadPermission(reader, 1));
        } while (await reader.ReadAsync(cancellationToken));
        return new TenantMembership(principalId, tenantId, active, permissions);
    }
}
