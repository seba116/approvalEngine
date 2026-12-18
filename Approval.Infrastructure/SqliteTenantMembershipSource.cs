using Approval.Application.Security;

namespace Approval.Infrastructure;

public sealed class SqliteTenantMembershipSource(string connectionString) : ITenantMembershipSource
{
    internal const string CatalogueSql = """
            CREATE TABLE IF NOT EXISTS SecurityTenants (
                Id TEXT NOT NULL PRIMARY KEY, Name TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SecurityPrincipals (
                Id TEXT NOT NULL PRIMARY KEY, Issuer TEXT NOT NULL, Subject TEXT NOT NULL,
                Kind INTEGER NOT NULL CHECK (Kind IN (1,2)), UNIQUE (Issuer, Subject));
            """ + "\n" + SecurityCatalogue.MembershipSql;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = SecurityCatalogue.CreateConnection(connectionString, postgres: false);
        await db.OpenAsync(cancellationToken);
        await using var tx = db.BeginTransaction();
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = CatalogueSql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public Task<TenantMembership?> FindAsync(Guid principalId, Guid tenantId,
        CancellationToken cancellationToken = default) =>
        SecurityCatalogue.FindAsync(connectionString, postgres: false, principalId, tenantId, cancellationToken);
}
