using Approval.Application;
using Approval.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace Approval.Infrastructure;

// Transitional read boundary over the existing globally keyed business model.
// Only the explicitly migrated legacy tenant is supported until keys are rebuilt.
public sealed class TenantVersionReader(Store db, TenantContext context)
{
    private void Demand(ApprovalPermission permission)
    {
        if (context.TenantId.ToString("D") != TenantVersionMigration.LegacyTenantId ||
            !ApprovalAuthorization.Allows(context, context.TenantId, permission))
            throw new UnauthorizedAccessException("Version access denied.");
    }

    public async Task<SchemaRow?> FindSchemaAsync(string code, int version,
        CancellationToken cancellationToken = default)
    {
        Demand(ApprovalPermission.ReadSchema);
        return await db.Schemas.FromSqlInterpolated($"""
            SELECT s.* FROM Schemas s
            INNER JOIN TenantSchemaVersions t ON t.Code=s.Code AND t.Version=s.Version
            WHERE t.TenantId={context.TenantId.ToString("D")} AND s.Code={code} AND s.Version={version}
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<RuleRow?> FindPolicyAsync(Guid id, int version,
        CancellationToken cancellationToken = default)
    {
        Demand(ApprovalPermission.ReadPolicy);
        return await db.Rules.FromSqlInterpolated($"""
            SELECT r.* FROM Rules r
            INNER JOIN TenantPolicyVersions t ON t.Id=r.Id AND t.Version=r.Version
            WHERE t.TenantId={context.TenantId.ToString("D")} AND r.Id={id} AND r.Version={version}
                AND r.Customer='demo' AND t.Code=r.Code AND t.SchemaVersion=r.SchemaVersion
            """).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
    }
}
