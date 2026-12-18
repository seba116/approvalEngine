namespace Approval.Application;

// Explicit commands, not a generic unscoped repository. No caller-supplied
// tenant, maker, checker, actor, status or version number for policy drafts.
public sealed record TenantDraftCommand(Guid? PolicyId, string SchemaCode, int SchemaVersion,
    Policy Definition, RequestWorkflowNodeRow[]? Workflow = null);

public sealed record TenantPolicyVersion(Guid Id, int Version, string Status, string SchemaCode,
    int SchemaVersion, Policy Definition, RequestWorkflowNodeRow[]? Workflow,
    string Maker, string? Checker, Guid? MakerPrincipalId, Guid? CheckerPrincipalId);

public sealed record TenantGroupSnapshot(string Id, string[] Members);
public sealed record TenantAuditEntry(long Id, string Event, string Actor, Guid? ActorPrincipalId,
    DateTimeOffset At, Guid? RuleId, int? RuleVersion);

/// <summary>Configuration boundary; every operation uses a freshly authorized server-side tenant.</summary>
public interface ITenantConfigurationRepository
{
    Task<IReadOnlyList<Schema>> ListSchemasAsync(CancellationToken cancellationToken = default);
    Task<Schema?> FindSchemaAsync(string code, int version, CancellationToken cancellationToken = default);
    Task RegisterSchemaAsync(Schema schema, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TenantPolicyVersion>> ListPoliciesAsync(CancellationToken cancellationToken = default);
    Task<TenantPolicyVersion?> FindPolicyAsync(Guid id, int version, CancellationToken cancellationToken = default);
    Task<TenantPolicyVersion> CreateDraftAsync(TenantDraftCommand command, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TenantGroupSnapshot>> ListGroupsAsync(CancellationToken cancellationToken = default);
    Task<TenantGroupSnapshot?> FindGroupAsync(string id, CancellationToken cancellationToken = default);
    Task SaveGroupAsync(string id, IEnumerable<string> members, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TenantAuditEntry>> ListAuditAsync(CancellationToken cancellationToken = default);
}
