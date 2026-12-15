using Approval.Application;
using Approval.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace Approval.Infrastructure;

// First business aggregate with an existing tenant-qualified primary key.
// Canonical tenant key; legacy demo mapping is restricted to a reserved tenant ID.
public sealed class TenantGroupRepository(Store db, TenantContext context,
    bool legacyDemo = false)
{
    private static readonly Guid LegacyTenantId = new("7e81b2a1-4fa2-4c54-9a31-5bb29a32d301");
    private string mappedCustomer => legacyDemo && context.TenantId == LegacyTenantId ? "demo" : context.TenantId.ToString("D");

    private void Demand(ApprovalPermission permission)
    {
        if (string.IsNullOrWhiteSpace(mappedCustomer) ||
            !ApprovalAuthorization.Allows(context, context.TenantId, permission))
            throw new UnauthorizedAccessException("Group access denied.");
    }

    public async Task<IReadOnlyList<GroupRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        Demand(ApprovalPermission.ReadGroup);
        return await db.Groups.AsNoTracking().Where(g => g.Customer == mappedCustomer)
            .ToListAsync(cancellationToken);
    }

    public async Task<GroupRow?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        Demand(ApprovalPermission.ReadGroup);
        return await db.Groups.AsNoTracking().SingleOrDefaultAsync(
            g => g.Customer == mappedCustomer && g.Id == id, cancellationToken);
    }

    // Use a dedicated clean unit of work: never flush unrelated tracked mutations.
    public async Task SaveAsync(string id, IEnumerable<string> members,
        CancellationToken cancellationToken = default)
    {
        Demand(ApprovalPermission.ManageGroup);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(members);
        if (db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Group writes require a clean unit of work.");
        try
        {
            var row = await db.Groups.SingleOrDefaultAsync(
                g => g.Customer == mappedCustomer && g.Id == id, cancellationToken);
            if (row is null)
            {
                row = new GroupRow { Customer = mappedCustomer, Id = id };
                db.Groups.Add(row);
            }
            row.SetMembers(members);
            await db.SaveChangesAsync(cancellationToken);
        }
        finally { db.ChangeTracker.Clear(); }
    }
}
