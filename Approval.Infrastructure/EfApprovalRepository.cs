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
