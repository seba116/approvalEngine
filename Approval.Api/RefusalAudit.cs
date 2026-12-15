using Microsoft.Data.Sqlite;

namespace Approval.Api;

// Independent refusal evidence: no business mutation or foreign resource data
// is written. Invalid tenant selections may be recorded only if a GUID.
internal sealed class RefusalAudit(string connectionString)
{
    private SqliteConnection Connection() => new(new SqliteConnectionStringBuilder(connectionString)
        { ForeignKeys = true }.ToString());

    public async Task Initialize()
    {
        await using var db = Connection();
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
        await using var db = Connection();
        await db.OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO SecurityRefusals(At,PrincipalId,RequestedTenantId,Operation,Status,CorrelationId)
            VALUES($at,$principal,$tenant,$operation,$status,$correlation)
            """;
        cmd.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$principal", (object?)principal?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tenant", (object?)tenant?.ToString("D") ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$operation", operation);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$correlation", correlation);
        await cmd.ExecuteNonQueryAsync();
    }
}
