using System.Linq.Expressions;
namespace Approval.Application;

public interface IApprovalTransaction : IAsyncDisposable
{
    Task CommitAsync();
}

public interface IApprovalRepository
{
    Task<List<T>> List<T>(Expression<Func<T, bool>>? predicate = null) where T : class;
    Task<T?> Find<T>(params object[] keys) where T : class;
    Task<ApprovalRequestRow?> FindRequestForUpdate(Guid id) => Find<ApprovalRequestRow>(id);
    void Add<T>(T row) where T : class;
    void AddRange<T>(IEnumerable<T> rows) where T : class;
    Task SaveChangesAsync();
    Task<IApprovalTransaction> BeginTransactionAsync();
    // Secure catalogue only. Project metadata separately so listing versions never loads expression trees.
    Task<IReadOnlyList<NamedCriteriaSummary>> CriteriaSummariesAsync(Guid? definitionId = null) =>
        throw new InvalidOperationException("Authenticated storage required.");
    NamedCriteriaRow? FindPublishedCriteria(Guid definitionId, int version) =>
        throw new InvalidOperationException("Authenticated storage required.");

    // Legacy storage has no authenticated maker provenance. Never infer it from actor text.
    Guid? GetMakerPrincipalId(RuleRow row) => null;
    Guid? GetAuditPrincipalId(AuditRow row) => null;
    bool HasAuthenticatedPublication(RuleRow row) => false;
    bool HasTrustedRequestIdentity(ApprovalRequestRow row) => false;
    void SetCheckerPrincipalId(RuleRow row, Guid principalId) => throw new InvalidOperationException("Authenticated storage required.");
}
