using Approval.Application;
using Approval.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace Approval.Infrastructure;

/// <summary>
/// Scoped access to the tenant-keyed configuration model. Construct from a
/// validated principal, explicit tenant selection and trusted membership source.
/// Each operation rechecks membership and opens its own unit of work. Not yet
/// registered in the API; no generic Find/List/Add or publication escape hatch.
/// </summary>
public sealed class TenantConfigurationRepository(
    DbContextOptions<TenantBusinessStore> options,
    TrustedPrincipal? principal,
    Guid requestedTenant,
    ITenantMembershipSource memberships,
    bool legacyDemo = false) : ITenantConfigurationRepository
{
    private static readonly Guid LegacyTenantId = Guid.Parse(TenantVersionMigration.LegacyTenantId);

    private async Task<TenantContext> Demand(ApprovalPermission permission, CancellationToken ct)
    {
        var scope = await TenantContext.ResolveAsync(principal, requestedTenant, memberships, ct);
        if (!ApprovalAuthorization.Allows(scope, requestedTenant, permission))
            throw new UnauthorizedAccessException("Configuration access denied.");
        return scope!;
    }

    private static string TenantKey(TenantContext scope) => scope.TenantId.ToString("D");
    private string CustomerKey(TenantContext scope) =>
        legacyDemo && scope.TenantId == LegacyTenantId ? "demo" : TenantKey(scope);
    private static string ActorKey(TenantContext scope) => scope.Principal.Id.ToString("D");

    private async Task<T> InScope<T>(ApprovalPermission permission,
        Func<TenantBusinessStore, TenantContext, CancellationToken, Task<T>> operation,
        bool write, CancellationToken ct)
    {
        // Permission and active membership precede any resource lookup, including
        // validation errors. The caller cannot inject tracked entities or a transaction.
        var scope = await Demand(permission, ct);
        await using var db = new TenantBusinessStore(options);
        await db.Database.OpenConnectionAsync(ct);
        await using (var check = db.Database.GetDbConnection().CreateCommand())
        {
            check.CommandText = db.Database.IsNpgsql() ? PostgresDatabase.CheckForeignKeys : "PRAGMA foreign_keys";
            if (Convert.ToInt64(await check.ExecuteScalarAsync(ct)) != 1)
                throw new InvalidOperationException("Tenant store requires foreign key enforcement.");
        }

        // A single transaction protects coherent split queries and version
        // allocation. All accepted mutations and audit rows commit together.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenant = TenantKey(scope);
        var actor = ActorKey(scope);
        if (!await db.Set<TenantStorageRow>().AsNoTracking().AnyAsync(t => t.Id == tenant, ct) ||
            !await db.Set<PrincipalStorageRow>().AsNoTracking().AnyAsync(p => p.Id == actor &&
                p.Issuer == scope.Principal.Issuer && p.Subject == scope.Principal.Subject &&
                p.Kind == (int)scope.Principal.Kind, ct))
            throw new UnauthorizedAccessException("Configuration access denied.");
        var result = await operation(db, scope, ct);
        if (write) await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static IQueryable<SchemaRow> Schemas(TenantBusinessStore db, string tenant) =>
        db.Schemas.AsNoTracking().Where(s => EF.Property<string>(s, "TenantId") == tenant);
    private static IQueryable<RuleRow> Policies(TenantBusinessStore db, string tenant) =>
        db.Rules.AsNoTracking().Where(r => EF.Property<string>(r, "TenantId") == tenant);
    private static IQueryable<PublishedWorkflowRow> Workflows(TenantBusinessStore db, string tenant) =>
        db.Set<PublishedWorkflowRow>().AsNoTracking().Where(w => EF.Property<string>(w, "TenantId") == tenant);

    // TenantId is a required shadow property of the target model. Set it before
    // tracking so EF propagates this key into every owned row, never from input.
    private static void AddTenantRow<TEntity>(TenantBusinessStore db, TenantContext scope, TEntity row)
        where TEntity : class
    {
        db.Entry(row).Property<string>("TenantId").CurrentValue = TenantKey(scope);
        db.Add(row);
    }

    private void Audit(TenantBusinessStore db, TenantContext scope, string action, Guid? id = null, int? version = null)
    {
        var row = new AuditRow
        {
            Customer = CustomerKey(scope), Event = action, Actor = ActorKey(scope),
            RuleId = id, RuleVersion = version
        };
        AddTenantRow(db, scope, row);
        db.Entry(row).Property<string?>("ActorPrincipalId").CurrentValue = ActorKey(scope);
    }

    public Task<IReadOnlyList<Schema>> ListSchemasAsync(CancellationToken cancellationToken = default) =>
        InScope<IReadOnlyList<Schema>>(ApprovalPermission.ReadSchema, async (db, scope, ct) =>
        {
            var rows = await Schemas(db, TenantKey(scope)).OrderBy(s => s.Code).ThenBy(s => s.Version).ToListAsync(ct);
            return rows.Select(s => s.ToSchema()).ToArray();
        }, false, cancellationToken);

    public Task<Schema?> FindSchemaAsync(string code, int version, CancellationToken cancellationToken = default) =>
        InScope<Schema?>(ApprovalPermission.ReadSchema, async (db, scope, ct) =>
            (await Schemas(db, TenantKey(scope)).SingleOrDefaultAsync(s => s.Code == code && s.Version == version, ct))?.ToSchema(),
            false, cancellationToken);

    public Task RegisterSchemaAsync(Schema schema, CancellationToken cancellationToken = default) =>
        InScope(ApprovalPermission.ManageSchema, async (db, scope, ct) =>
        {
            ArgumentNullException.ThrowIfNull(schema);
            SchemaValidator.Validate(schema);
            if (await Schemas(db, TenantKey(scope)).AnyAsync(s => s.Code == schema.Code && s.Version == schema.Version, ct))
                throw new InvalidOperationException("Schema version already exists.");
            AddTenantRow(db, scope, SchemaRow.FromSchema(schema));
            Audit(db, scope, $"Schema registered: {schema.Code}/{schema.Version}");
            return true;
        }, true, cancellationToken);

    public Task<IReadOnlyList<TenantPolicyVersion>> ListPoliciesAsync(CancellationToken cancellationToken = default) =>
        InScope<IReadOnlyList<TenantPolicyVersion>>(ApprovalPermission.ReadPolicy, async (db, scope, ct) =>
        {
            var tenant = TenantKey(scope);
            return await ReadPolicies(Policies(db, tenant), Workflows(db, tenant), ct);
        }, false, cancellationToken);

    public Task<TenantPolicyVersion?> FindPolicyAsync(Guid id, int version, CancellationToken cancellationToken = default) =>
        InScope<TenantPolicyVersion?>(ApprovalPermission.ReadPolicy, async (db, scope, ct) =>
        {
            var tenant = TenantKey(scope);
            var results = await ReadPolicies(Policies(db, tenant).Where(r => r.Id == id && r.Version == version),
                Workflows(db, tenant).Where(w => w.RuleId == id && w.RuleVersion == version), ct);
            return results.SingleOrDefault();
        }, false, cancellationToken);

    private static Guid? ParsePrincipal(string? id) => id is null ? null :
        Guid.TryParseExact(id, "D", out var principalId) && principalId != Guid.Empty
            ? principalId : throw new InvalidOperationException("Invalid stored principal identity.");

    private static TenantPolicyVersion Snapshot(RuleRow row, RequestWorkflowNodeRow[]? workflow,
        Guid? makerId, Guid? checkerId) => new(row.Id, row.Version, row.Status, row.Code, row.SchemaVersion,
            row.ToPolicy(), workflow, row.Maker, row.Checker, makerId, checkerId);

    private static async Task<TenantPolicyVersion[]> ReadPolicies(IQueryable<RuleRow> policies,
        IQueryable<PublishedWorkflowRow> workflows, CancellationToken ct)
    {
        var rows = await policies.OrderBy(r => r.Id).ThenBy(r => r.Version).Select(r => new
        {
            Row = r,
            Maker = EF.Property<string?>(r, "MakerPrincipalId"),
            Checker = EF.Property<string?>(r, "CheckerPrincipalId")
        }).ToListAsync(ct);
        var definitions = (await workflows.ToListAsync(ct)).ToDictionary(w => (w.RuleId, w.RuleVersion));
        return rows.Select(r => Snapshot(r.Row,
            definitions.TryGetValue((r.Row.Id, r.Row.Version), out var w) ? w.Nodes.ToArray() : null,
            ParsePrincipal(r.Maker), ParsePrincipal(r.Checker))).ToArray();
    }

    private static async Task<Dictionary<string, string[]>> Groups(TenantBusinessStore db, string customer,
        CancellationToken ct) => (await db.Groups.AsNoTracking().Where(g => g.Customer == customer).ToListAsync(ct))
            .ToDictionary(g => g.Id, g => g.GetMembers());

    public Task<TenantPolicyVersion> CreateDraftAsync(TenantDraftCommand command, CancellationToken cancellationToken = default) =>
        InScope(ApprovalPermission.EditPolicy, async (db, scope, ct) =>
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(command.Definition);
            var tenant = TenantKey(scope);
            var schema = await Schemas(db, tenant).SingleOrDefaultAsync(s =>
                s.Code == command.SchemaCode && s.Version == command.SchemaVersion, ct);
            if (schema is null) throw new ArgumentException("Unknown schema.");

            // This uses exactly the existing draft admission validators, with
            // only the selected tenant's groups as the eligible signer universe.
            var groups = await Groups(db, CustomerKey(scope), ct);
            var workflow = command.Workflow?.Select(CopyNode).ToArray();
            PolicyValidator.Validate(command.Definition, schema.ToSchema(), groups, workflow is not null);
            if (workflow is not null) ApprovalRequestService.ValidateWorkflow(workflow, null, groups);

            var id = command.PolicyId ?? Guid.NewGuid();
            var previous = await Policies(db, tenant).Where(r => r.Id == id)
                .Select(r => new { r.Code, r.Version }).ToListAsync(ct);
            if (command.PolicyId.HasValue && (previous.Count == 0 || previous.Any(r => r.Code != command.SchemaCode)))
                throw new ArgumentException("Unknown rule.");
            var row = new RuleRow
            {
                Id = id, Version = checked(previous.Select(r => r.Version).DefaultIfEmpty().Max() + 1),
                Customer = CustomerKey(scope), Code = schema.Code, SchemaVersion = schema.Version,
                Status = "Draft", Maker = ActorKey(scope)
            };
            row.SetPolicy(command.Definition);
            AddTenantRow(db, scope, row);
            db.Entry(row).Property<string?>("MakerPrincipalId").CurrentValue = ActorKey(scope);
            if (workflow is not null)
                AddTenantRow(db, scope, new PublishedWorkflowRow
                    { RuleId = row.Id, RuleVersion = row.Version, Nodes = workflow.ToList() });
            Audit(db, scope, "Draft created", row.Id, row.Version);
            return Snapshot(row, workflow, scope.Principal.Id, null);
        }, true, cancellationToken);

    private static RequestWorkflowNodeRow CopyNode(RequestWorkflowNodeRow node) => new()
    {
        Id = node.Id, ParentId = node.ParentId, Position = node.Position, Type = node.Type,
        ExpressionPath = node.ExpressionPath,
        Requirements = node.Requirements.Select(r => new WorkflowRequirementRow
        {
            Position = r.Position, ParentPosition = r.ParentPosition, Type = r.Type, Target = r.Target,
            Count = r.Count, HasChildren = r.HasChildren
        }).ToList()
    };

    public Task<IReadOnlyList<TenantGroupSnapshot>> ListGroupsAsync(CancellationToken cancellationToken = default) =>
        InScope<IReadOnlyList<TenantGroupSnapshot>>(ApprovalPermission.ReadGroup, async (db, scope, ct) =>
            (await Groups(db, CustomerKey(scope), ct)).OrderBy(g => g.Key)
                .Select(g => new TenantGroupSnapshot(g.Key, g.Value)).ToArray(), false, cancellationToken);

    public Task<TenantGroupSnapshot?> FindGroupAsync(string id, CancellationToken cancellationToken = default) =>
        InScope<TenantGroupSnapshot?>(ApprovalPermission.ReadGroup, async (db, scope, ct) =>
        {
            var customer = CustomerKey(scope);
            var row = await db.Groups.AsNoTracking().SingleOrDefaultAsync(g => g.Customer == customer && g.Id == id, ct);
            return row is null ? null : new TenantGroupSnapshot(row.Id, row.GetMembers());
        }, false, cancellationToken);

    public Task SaveGroupAsync(string id, IEnumerable<string> members, CancellationToken cancellationToken = default) =>
        InScope(ApprovalPermission.ManageGroup, async (db, scope, ct) =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            ArgumentNullException.ThrowIfNull(members);
            var customer = CustomerKey(scope);
            var row = await db.Groups.SingleOrDefaultAsync(g => g.Customer == customer && g.Id == id, ct);
            if (row is null)
            {
                row = new GroupRow { Customer = customer, Id = id };
                db.Groups.Add(row);
            }
            row.SetMembers(members);
            Audit(db, scope, $"Group saved: {id}");
            return true;
        }, true, cancellationToken);

    public Task<IReadOnlyList<TenantAuditEntry>> ListAuditAsync(CancellationToken cancellationToken = default) =>
        InScope<IReadOnlyList<TenantAuditEntry>>(ApprovalPermission.ReadAudit, async (db, scope, ct) =>
        {
            var tenant = TenantKey(scope);
            var rows = await db.Audit.AsNoTracking().Where(r => EF.Property<string>(r, "TenantId") == tenant)
                .OrderBy(r => r.Id).Select(r => new
                {
                    Row = r, Principal = EF.Property<string?>(r, "ActorPrincipalId")
                }).ToListAsync(ct);
            return rows.Select(r => new TenantAuditEntry(r.Row.Id, r.Row.Event, r.Row.Actor,
                ParsePrincipal(r.Principal), r.Row.At, r.Row.RuleId, r.Row.RuleVersion)).ToArray();
        }, false, cancellationToken);
}
