using System.Linq.Expressions;
using Approval.Application;
using Approval.Application.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Approval.Infrastructure;

/// <summary>Internal shared-engine persistence adapter for one authenticated tenant and one request.
/// The application services enforce operation permissions; the adapter enforces physical scope
/// on every query, key, graph, and commit. There is no unscoped production fallback.</summary>
public sealed class TenantApprovalRepository : IApprovalRepository
{
    private readonly TenantBusinessStore db;
    private readonly ApprovalExecutionScope scope;
    private readonly string tenant;
    private bool ready;

    public TenantApprovalRepository(TenantBusinessStore db, ApprovalExecutionScope scope)
    {
        if (!scope.Secured) throw new UnauthorizedAccessException("Authenticated tenant required.");
        this.db = db;
        this.scope = scope;
        tenant = scope.TenantId.ToString("D");
    }

    private static readonly HashSet<Type> Allowed =
        [typeof(SchemaRow), typeof(RuleRow), typeof(PublishedWorkflowRow), typeof(GroupRow),
         typeof(ApprovalRequestRow), typeof(TestCaseRow), typeof(TestExecutionRow), typeof(AuditRow),
         typeof(CriteriaPermissionsRow), typeof(NamedCriteriaRow)];

    private static void RequireType<T>() where T : class
    {
        if (!Allowed.Contains(typeof(T))) throw new UnauthorizedAccessException("Unscoped entity access denied.");
    }

    private async Task Ensure()
    {
        if (ready) return;
        await db.Database.OpenConnectionAsync();
        await using var check = db.Database.GetDbConnection().CreateCommand();
        check.CommandText = "PRAGMA foreign_keys";
        if (Convert.ToInt64(await check.ExecuteScalarAsync()) != 1)
            throw new InvalidOperationException("Tenant store requires foreign key enforcement.");
        if (!await db.Set<TenantStorageRow>().AsNoTracking().AnyAsync(t => t.Id == tenant) ||
            !await db.Set<PrincipalStorageRow>().AsNoTracking().AnyAsync(p => p.Id == scope.ActorKey))
            throw new UnauthorizedAccessException("Unknown tenant or principal.");
        ready = true;
    }

    private IQueryable<T> Scoped<T>() where T : class
    {
        RequireType<T>();
        return typeof(T) == typeof(GroupRow)
            ? db.Set<T>().Where(x => EF.Property<string>(x, "Customer") == scope.Customer)
            : db.Set<T>().Where(x => EF.Property<string>(x, "TenantId") == tenant);
    }

    public async Task<List<T>> List<T>(Expression<Func<T, bool>>? predicate = null) where T : class
    {
        await Ensure();
        var query = Scoped<T>();
        return await (predicate is null ? query : query.Where(predicate)).ToListAsync();
    }

    public async Task<T?> Find<T>(params object[] keys) where T : class
    {
        RequireType<T>();
        await Ensure();
        // Look up by full authoritative physical key, not by an unscoped
        // logical key. Audit has a global surrogate and is list-only here.
        if (typeof(T) == typeof(AuditRow)) throw new UnauthorizedAccessException("Audit key lookup not supported.");
        var fullKey = typeof(T) == typeof(GroupRow) ?
            keys.Length == 2 && keys[0] is string customer && customer == scope.Customer ? keys : null
            : new object[] { tenant }.Concat(keys).ToArray();
        if (fullKey is null) return null;
        return await db.Set<T>().FindAsync(fullKey);
    }

    public async Task<ApprovalRequestRow?> FindRequestForUpdate(Guid id)
    {
        await Ensure();
        return await RequestReader.ForUpdate(db, Scoped<ApprovalRequestRow>(), tenant, id);
    }

    public async Task<IReadOnlyList<NamedCriteriaSummary>> CriteriaSummariesAsync(Guid? definitionId = null)
    {
        await Ensure();
        var rows = Scoped<NamedCriteriaRow>().AsNoTracking();
        if (definitionId.HasValue)
            rows = rows.Where(x => x.DefinitionId == definitionId.Value);
        return await rows.OrderBy(x => x.Name).ThenBy(x => x.DefinitionId).ThenBy(x => x.Version)
            .Select(x => new NamedCriteriaSummary(x.DefinitionId, x.Version, x.Name, x.Code, x.SchemaVersion,
                x.CheckerPrincipalId == null ? "Draft" : "Published", Guid.Parse(x.MakerPrincipalId),
                x.CheckerPrincipalId == null ? null : (Guid?)Guid.Parse(x.CheckerPrincipalId))).ToListAsync();
    }

    // The resolver performs bounded, cached primary-key lookups inside one SQLite transaction.
    public NamedCriteriaRow? FindPublishedCriteria(Guid definitionId, int version)
    {
        if (!ready || db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("A scoped criteria transaction is required.");
        return Scoped<NamedCriteriaRow>().AsNoTracking().SingleOrDefault(x =>
            x.DefinitionId == definitionId && x.Version == version && x.CheckerPrincipalId != null);
    }

    private static string? Customer(object row) => row switch
    {
        RuleRow x => x.Customer, GroupRow x => x.Customer,
        ApprovalRequestRow x => x.Customer, TestCaseRow x => x.Customer,
        TestExecutionRow x => x.Customer, AuditRow x => x.Customer,
        _ => null
    };

    public void Add<T>(T row) where T : class
    {
        RequireType<T>();
        if (Customer(row) is { } customer && customer != scope.Customer)
            throw new UnauthorizedAccessException("Cross-tenant write denied.");
        if (row is RuleRow rule && (rule.Maker != scope.ActorKey || rule.Status != "Draft" || rule.Checker is not null))
            throw new UnauthorizedAccessException("New policy requires authenticated draft maker.");
        if (row is AuditRow audit && audit.Actor != scope.ActorKey)
            throw new UnauthorizedAccessException("Invalid audit actor.");
        if (row is not GroupRow) db.Entry(row).Property<string>("TenantId").CurrentValue = tenant;
        db.Add(row);
        if (row is RuleRow) db.Entry(row).Property<string?>("MakerPrincipalId").CurrentValue = scope.ActorKey;
        if (row is AuditRow) db.Entry(row).Property<string?>("ActorPrincipalId").CurrentValue = scope.ActorKey;
        if (row is ApprovalRequestRow) db.Entry(row).Property<bool>("TrustedIdentity").CurrentValue = true;
    }

    public void AddRange<T>(IEnumerable<T> rows) where T : class
    {
        foreach (var row in rows) Add(row);
    }

    private static Guid? Parse(object? value) => value is string id && Guid.TryParseExact(id, "D", out var result)
        && result != Guid.Empty ? result : null;

    public Guid? GetMakerPrincipalId(RuleRow row) =>
        db.Entry(row).Property<string?>("MakerPrincipalId").CurrentValue is { } value ? Parse(value) : null;

    public Guid? GetAuditPrincipalId(AuditRow row) =>
        Parse(db.Entry(row).Property<string?>("ActorPrincipalId").CurrentValue);

    public bool HasAuthenticatedPublication(RuleRow row)
    {
        var maker = GetMakerPrincipalId(row);
        var checker = Parse(db.Entry(row).Property<string?>("CheckerPrincipalId").CurrentValue);
        return maker.HasValue && checker.HasValue && maker != checker;
    }

    public bool HasTrustedRequestIdentity(ApprovalRequestRow row) =>
        db.Entry(row).Property<bool>("TrustedIdentity").CurrentValue;

    public void SetCheckerPrincipalId(RuleRow row, Guid principalId)
    {
        scope.DemandPublication(GetMakerPrincipalId(row));
        if (principalId != scope.PrincipalId || row.Checker != scope.ActorKey)
            throw new UnauthorizedAccessException("Invalid publication checker.");
        db.Entry(row).Property<string?>("CheckerPrincipalId").CurrentValue = scope.ActorKey;
    }

    public async Task SaveChangesAsync()
    {
        await Ensure();
        db.ChangeTracker.DetectChanges();
        var changed = db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToArray();
        foreach (var entry in changed)
        {
            if (entry.Entity is CriteriaPermissionsRow)
            {
                scope.Demand(ApprovalPermission.ManageSchema);
                if (entry.State != EntityState.Added)
                    throw new InvalidOperationException("Criteria permissions are immutable.");
            }
            if (entry.Entity is NamedCriteriaRow criteria)
            {
                if (entry.State == EntityState.Added)
                {
                    scope.Demand(ApprovalPermission.EditPolicy);
                    if (criteria.MakerPrincipalId != scope.ActorKey || criteria.CheckerPrincipalId is not null)
                        throw new UnauthorizedAccessException("Invalid criteria maker.");
                }
                else
                {
                    scope.Demand(ApprovalPermission.PublishPolicy);
                    scope.DemandPublication(Parse(criteria.MakerPrincipalId));
                    if (entry.State != EntityState.Modified || criteria.CheckerPrincipalId != scope.ActorKey ||
                        entry.Property(nameof(criteria.CheckerPrincipalId)).OriginalValue is not null ||
                        entry.Properties.Any(p => p.IsModified && p.Metadata.Name != nameof(criteria.CheckerPrincipalId)))
                        throw new InvalidOperationException("Only a draft can be published, without edits.");
                }
            }
            // Validate every owned row, signature/context child and root,
            // including deleted/replaced rows. Customer is only a legacy
            // business label except for the physically scoped group aggregate.
            var tenantProperty = entry.Metadata.FindProperty("TenantId");
            if (tenantProperty is not null)
            {
                if (!Equals(entry.Property("TenantId").CurrentValue, tenant))
                    throw new UnauthorizedAccessException("Cross-tenant graph denied.");
            }
            else if (entry.Metadata.FindProperty("Customer") is null ||
                !Equals(entry.Property("Customer").CurrentValue, scope.Customer))
                throw new UnauthorizedAccessException("Unscoped graph denied.");
            if (Customer(entry.Entity) is { } customer && customer != scope.Customer)
                throw new UnauthorizedAccessException("Cross-tenant customer denied.");
        }
        // Explicit publish/retire events are retained. Other accepted mutations
        // receive a trusted audit row in the same SaveChanges/outer transaction.
        if (changed.Any(e => e.Entity is not AuditRow) && !changed.Any(e => e.Entity is AuditRow && e.State == EntityState.Added))
            Add(new AuditRow { Customer = scope.Customer, Actor = scope.ActorKey,
                Event = $"Accepted: {scope.CurrentOperation?.ToString() ?? "Business mutation"}" });

        await db.SaveChangesAsync();
    }

    public async Task<IApprovalTransaction> BeginTransactionAsync()
    {
        await Ensure();
        return new Transaction(await db.Database.BeginTransactionAsync());
    }

    private sealed class Transaction(IDbContextTransaction tx) : IApprovalTransaction
    {
        public Task CommitAsync() => tx.CommitAsync();
        public ValueTask DisposeAsync() => tx.DisposeAsync();
    }
}
