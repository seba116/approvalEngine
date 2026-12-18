using Approval.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using System.Linq.Expressions;

namespace Approval.Infrastructure;

public sealed class EfApprovalRepository(Store db) : IApprovalRepository
{
    public Task<List<T>> List<T>(Expression<Func<T, bool>>? predicate = null) where T : class =>
        predicate is null ? db.Set<T>().ToListAsync() : db.Set<T>().Where(predicate).ToListAsync();
    public async Task<T?> Find<T>(params object[] keys) where T : class => await db.Set<T>().FindAsync(keys);
    public Task<ApprovalRequestRow?> FindRequestForUpdate(Guid id) =>
        RequestReader.ForUpdate(db, id);
    public void Add<T>(T row) where T : class => db.Set<T>().Add(row);
    public void AddRange<T>(IEnumerable<T> rows) where T : class => db.Set<T>().AddRange(rows);
    public async Task SaveChangesAsync() => await db.SaveChangesAsync();
    public async Task<IApprovalTransaction> BeginTransactionAsync() =>
        new ApprovalTransaction(db, await db.Database.BeginTransactionAsync());
}

internal sealed class ApprovalTransaction(DbContext db, IDbContextTransaction transaction) : IApprovalTransaction
{
    private bool committed;
    public async Task CommitAsync()
    {
        await transaction.CommitAsync();
        committed = true;
    }

    public async ValueTask DisposeAsync()
    {
        // A failed SaveChanges or commit can leave a rolled-back event in EF's identity map.
        try { await transaction.DisposeAsync(); }
        finally { if (!committed) db.ChangeTracker.Clear(); }
    }
}

internal static class RequestReader
{
    // Each request operation owns a transaction. Reload its complete graph, including
    // owned inputs and events, even when a competing write did not advance Version.
    internal static async Task<ApprovalRequestRow?> ForUpdate(DbContext db, params object[] keys)
    {
        var requests = db.Set<ApprovalRequestRow>();
        if (requests.Local.FindEntryUntyped(keys) is not null)
        {
            if (db.ChangeTracker.HasChanges())
                throw new InvalidOperationException("Request operations require a clean unit of work.");
            db.ChangeTracker.Clear();
        }
        // Lock the aggregate before EF reads its graph in multiple statements.
        // Another command can append a refusal even without advancing Version.
        if (db.Database.IsNpgsql())
        {
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("Request locking requires a transaction.");
            if (keys is [string tenant, Guid requestId])
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""SELECT 1 FROM "ApprovalRequests" WHERE "TenantId" = {tenant} AND "Id" = {requestId} FOR UPDATE""");
            else if (keys is [Guid id])
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""SELECT 1 FROM "ApprovalRequests" WHERE "Id" = {id} FOR UPDATE""");
            else throw new InvalidOperationException("Invalid approval request key.");
        }
        return await requests.FindAsync(keys);
    }
}
