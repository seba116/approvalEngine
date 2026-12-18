namespace Approval.Application.Security;

// Construct only from validated authentication and server-side membership data.
// These contracts do not authenticate tokens or enforce repository isolation.
public enum PrincipalKind { Human = 1, Service = 2 }
public enum ApprovalPermission
{
    ReadSchema = 1, ManageSchema, ReadGroup, ManageGroup, ReadPolicy, EditPolicy,
    PublishPolicy, RetirePolicy, StartRequest, ReadRequest, SignRequest, RejectRequest,
    CancelRequest, ExpireRequest, Simulate, ReadTests, ManageTests, RunTests, ReadAudit
}

public sealed class TrustedPrincipal
{
    public Guid Id { get; }
    public string Issuer { get; }
    public string Subject { get; }
    public PrincipalKind Kind { get; }

    public TrustedPrincipal(Guid id, string issuer, string subject, PrincipalKind kind)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(issuer) ||
            string.IsNullOrWhiteSpace(subject) || !Enum.IsDefined(kind))
            throw new ArgumentException("Valid principal identity required.");
        Id = id;
        Issuer = issuer;
        Subject = subject;
        Kind = kind;
    }
}

public sealed class TenantMembership
{
    private readonly HashSet<ApprovalPermission> permissions;
    public Guid PrincipalId { get; }
    public Guid TenantId { get; }
    public bool Active { get; }

    public TenantMembership(Guid principalId, Guid tenantId, bool active,
        IEnumerable<ApprovalPermission> permissions)
    {
        if (principalId == Guid.Empty || tenantId == Guid.Empty)
            throw new ArgumentException("Valid principal and tenant required.");
        ArgumentNullException.ThrowIfNull(permissions);
        this.permissions = new HashSet<ApprovalPermission>(permissions);
        if (this.permissions.Any(p => !Enum.IsDefined(p)))
            throw new ArgumentException("Unknown permission.");
        PrincipalId = principalId;
        TenantId = tenantId;
        Active = active;
    }

    internal bool Allows(ApprovalPermission permission) =>
        Active && Enum.IsDefined(permission) && permissions.Contains(permission);
}

// Membership must be freshly resolved at each command boundary, not cached in a session.
public interface ITenantMembershipSource
{
    Task<TenantMembership?> FindAsync(Guid principalId, Guid tenantId,
        CancellationToken cancellationToken = default);
}

public sealed class TenantContext
{
    public TrustedPrincipal Principal { get; }
    public Guid TenantId => Membership.TenantId;
    internal TenantMembership Membership { get; }

    private TenantContext(TrustedPrincipal principal, TenantMembership membership)
    {
        Principal = principal;
        Membership = membership;
    }

    public static async Task<TenantContext?> ResolveAsync(TrustedPrincipal? principal,
        Guid requestedTenant, ITenantMembershipSource source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (principal is null || requestedTenant == Guid.Empty) return null;
        var membership = await source.FindAsync(principal.Id, requestedTenant, cancellationToken);
        if (membership is null || !membership.Active ||
            membership.PrincipalId != principal.Id || membership.TenantId != requestedTenant)
            return null;
        return new TenantContext(principal, membership);
    }
}

public static class ApprovalAuthorization
{
    // Resource tenant must come from trusted persistence, never from a request body.
    // A true result grants only application permission, not business eligibility.
    public static bool Allows(TenantContext? context, Guid resourceTenant,
        ApprovalPermission permission) =>
        context is not null && resourceTenant != Guid.Empty &&
        context.TenantId == resourceTenant && context.Membership.Allows(permission);

    public static bool AllowsPublication(TenantContext? context, Guid resourceTenant,
        Guid makerPrincipalId) =>
        makerPrincipalId != Guid.Empty &&
        Allows(context, resourceTenant, ApprovalPermission.PublishPolicy) &&
        context!.Principal.Id != makerPrincipalId;
}
