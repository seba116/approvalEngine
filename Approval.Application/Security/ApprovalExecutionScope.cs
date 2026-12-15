namespace Approval.Application.Security;

/// <summary>Trusted per-operation execution boundary. Legacy demo is only for the explicit isolated demo/test host.</summary>
public sealed class ApprovalExecutionScope
{
    private readonly TenantContext? tenant;
    private readonly bool legacyDemo;
    private ApprovalExecutionScope(TenantContext? tenant, bool legacyDemo)
    {
        this.tenant = tenant;
        this.legacyDemo = legacyDemo;
    }

    public static ApprovalExecutionScope Demo { get; } = new(null, true);
    public static ApprovalExecutionScope ForTenant(TenantContext context, bool legacyDemo = false) =>
        new(context ?? throw new ArgumentNullException(nameof(context)), legacyDemo);

    public ApprovalPermission? CurrentOperation { get; private set; }
    public bool Secured => tenant is not null;
    public Guid TenantId => tenant?.TenantId ?? throw new InvalidOperationException("No production tenant.");
    public Guid PrincipalId => tenant?.Principal.Id ?? throw new InvalidOperationException("No authenticated principal.");
    public string ActorKey => PrincipalId.ToString("D");
    public string Customer => !Secured || (legacyDemo && TenantId == Guid.Parse("7e81b2a1-4fa2-4c54-9a31-5bb29a32d301"))
        ? "demo" : TenantId.ToString("D");

    public void Demand(ApprovalPermission permission)
    {
        if (!Secured) return;
        if (!ApprovalAuthorization.Allows(tenant, TenantId, permission))
            throw new UnauthorizedAccessException("Operation not permitted.");
        CurrentOperation = permission;
    }

    public string AssertActor(string actor)
    {
        if (!Secured) return actor;
        if (!string.Equals(actor, ActorKey, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Actor does not match authenticated principal.");
        return ActorKey;
    }

    public void DemandPublication(Guid? makerId)
    {
        if (Secured && (!makerId.HasValue || !ApprovalAuthorization.AllowsPublication(tenant, TenantId, makerId.Value)))
            throw new UnauthorizedAccessException("Separate authenticated maker and checker required.");
    }

    public void DemandCommand(string action) => Demand(action switch
    {
        "sign" => ApprovalPermission.SignRequest,
        "reject" => ApprovalPermission.RejectRequest,
        "cancel" => ApprovalPermission.CancelRequest,
        "expire" => ApprovalPermission.ExpireRequest,
        _ => throw new ArgumentException("Unknown command")
    });
}
