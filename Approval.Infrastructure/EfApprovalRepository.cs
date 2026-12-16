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
        RequestReader.ForUpdate(db, db.Set<ApprovalRequestRow>(), id);
    public void Add<T>(T row) where T : class => db.Set<T>().Add(row);
    public void AddRange<T>(IEnumerable<T> rows) where T : class => db.Set<T>().AddRange(rows);
    public async Task SaveChangesAsync() => await db.SaveChangesAsync();
    public async Task<IApprovalTransaction> BeginTransactionAsync() => new Transaction(await db.Database.BeginTransactionAsync());
    sealed class Transaction(IDbContextTransaction transaction) : IApprovalTransaction
    {
        public Task CommitAsync() => transaction.CommitAsync();
        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}

internal static class RequestReader
{
    // FindAsync alone can return the snapshot tracked before a competing transaction.
    // The configuration is frozen. Only the root and append-only event stream can advance.
    internal static async Task<ApprovalRequestRow?> ForUpdate(DbContext db,
        IQueryable<ApprovalRequestRow> scoped, params object[] keys)
    {
        var requests = db.Set<ApprovalRequestRow>();
        var tracked = requests.Local.FindEntryUntyped(keys);
        if (tracked is null) return await requests.FindAsync(keys);
        int version = tracked.Entity.Version;
        await tracked.ReloadAsync();
        if (tracked.State == EntityState.Detached) return null;
        // EF tracks owned event rows only when the query also returns their owner.
        if (version != tracked.Entity.Version)
            await scoped.Where(row => row.Id == tracked.Entity.Id).LoadAsync();
        return tracked.Entity;
    }
}
