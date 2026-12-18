using static Approval.Infrastructure.SecurityCatalogue;

namespace Approval.Api;

// Independent refusal evidence: no business mutation or foreign resource data
// is written. Invalid tenant selections may be recorded only if a GUID.
internal sealed class RefusalAudit(string connectionString, bool postgres = false)
{
    public async Task Initialize()
    {
        // PostgreSQL creates SecurityRefusals in its catalogue migration.
        if (postgres) return;
        await using var db = CreateConnection(connectionString, postgres);
        await db.OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS SecurityRefusals(
                Id INTEGER PRIMARY KEY AUTOINCREMENT, At TEXT NOT NULL, PrincipalId TEXT NULL,
                RequestedTenantId TEXT NULL, Operation TEXT NOT NULL, Status INTEGER NOT NULL,
                CorrelationId TEXT NOT NULL);
            """;
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task Record(Guid? principal, Guid? tenant, string operation, int status, string correlation)
    {
        await using var db = CreateConnection(connectionString, postgres);
        await db.OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "SecurityRefusals" ("At","PrincipalId","RequestedTenantId","Operation","Status","CorrelationId")
            VALUES (@at,@principal,@tenant,@operation,@status,@correlation)
            """;
        AddParameter(cmd, "@at", DateTimeOffset.UtcNow.ToString("O"));
        AddParameter(cmd, "@principal", principal?.ToString("D"));
        AddParameter(cmd, "@tenant", tenant?.ToString("D"));
        AddParameter(cmd, "@operation", operation);
        AddParameter(cmd, "@status", status);
        AddParameter(cmd, "@correlation", correlation);
        await cmd.ExecuteNonQueryAsync();
    }
}
