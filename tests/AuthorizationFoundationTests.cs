using Approval.Application.Security;
using Xunit;

namespace Approval.Tests;

public sealed class AuthorizationFoundationTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid OtherTenant = Guid.NewGuid();
    private static readonly TrustedPrincipal Principal =
        new(Guid.NewGuid(), "https://issuer.example", "subject", PrincipalKind.Human);

    private sealed class Source(TenantMembership? membership) : ITenantMembershipSource
    {
        public TenantMembership? Membership { get; set; } = membership;
        public Task<TenantMembership?> FindAsync(Guid principalId, Guid tenantId,
            CancellationToken cancellationToken = default) => Task.FromResult(Membership);
    }

    private static TenantMembership Membership(params ApprovalPermission[] permissions) =>
        new(Principal.Id, Tenant, true, permissions);

    [Fact]
    public async Task AnonymousAndEmptyTenantAreDenied()
    {
        var source = new Source(Membership(ApprovalPermission.ReadRequest));
        Assert.Null(await TenantContext.ResolveAsync(null, Tenant, source));
        Assert.Null(await TenantContext.ResolveAsync(Principal, Guid.Empty, source));
        Assert.False(ApprovalAuthorization.Allows(null, Tenant, ApprovalPermission.ReadRequest));
    }

    [Fact]
    public async Task MissingInactiveAndMismatchedMembershipAreDenied()
    {
        var source = new Source(null);
        Assert.Null(await TenantContext.ResolveAsync(Principal, Tenant, source));
        source.Membership = new(Principal.Id, Tenant, false, []);
        Assert.Null(await TenantContext.ResolveAsync(Principal, Tenant, source));
        source.Membership = new(Guid.NewGuid(), Tenant, true, []);
        Assert.Null(await TenantContext.ResolveAsync(Principal, Tenant, source));
        source.Membership = new(Principal.Id, OtherTenant, true, []);
        Assert.Null(await TenantContext.ResolveAsync(Principal, Tenant, source));
    }

    [Fact]
    public async Task PermissionIsExplicitAndTenantScoped()
    {
        var context = await TenantContext.ResolveAsync(Principal, Tenant,
            new Source(Membership(ApprovalPermission.ReadRequest)));
        Assert.NotNull(context);
        Assert.True(ApprovalAuthorization.Allows(context, Tenant, ApprovalPermission.ReadRequest));
        Assert.False(ApprovalAuthorization.Allows(context, OtherTenant, ApprovalPermission.ReadRequest));
        Assert.False(ApprovalAuthorization.Allows(context, Tenant, ApprovalPermission.SignRequest));
        Assert.False(ApprovalAuthorization.Allows(context, Tenant, (ApprovalPermission)999));
        Assert.False(ApprovalAuthorization.Allows(context, Guid.Empty, ApprovalPermission.ReadRequest));
    }

    [Fact]
    public async Task PublicationRequiresPermissionAndDifferentStablePrincipal()
    {
        var context = await TenantContext.ResolveAsync(Principal, Tenant,
            new Source(Membership(ApprovalPermission.PublishPolicy)));
        Assert.False(ApprovalAuthorization.AllowsPublication(context, Tenant, Principal.Id));
        Assert.False(ApprovalAuthorization.AllowsPublication(context, Tenant, Guid.Empty));
        Assert.False(ApprovalAuthorization.AllowsPublication(context, OtherTenant, Guid.NewGuid()));
        Assert.True(ApprovalAuthorization.AllowsPublication(context, Tenant, Guid.NewGuid()));
        var reader = await TenantContext.ResolveAsync(Principal, Tenant,
            new Source(Membership(ApprovalPermission.ReadPolicy)));
        Assert.False(ApprovalAuthorization.AllowsPublication(reader, Tenant, Guid.NewGuid()));
    }

    [Fact]
    public async Task FreshResolutionObservesRevocation()
    {
        var source = new Source(Membership(ApprovalPermission.SignRequest));
        var before = await TenantContext.ResolveAsync(Principal, Tenant, source);
        Assert.True(ApprovalAuthorization.Allows(before, Tenant, ApprovalPermission.SignRequest));
        source.Membership = Membership();
        var after = await TenantContext.ResolveAsync(Principal, Tenant, source);
        Assert.False(ApprovalAuthorization.Allows(after, Tenant, ApprovalPermission.SignRequest));
        source.Membership = null;
        Assert.Null(await TenantContext.ResolveAsync(Principal, Tenant, source));
    }

    [Fact]
    public async Task MembershipCopiesPermissionInput()
    {
        var grants = new List<ApprovalPermission> { ApprovalPermission.ReadRequest };
        var membership = new TenantMembership(Principal.Id, Tenant, true, grants);
        grants.Add(ApprovalPermission.SignRequest);
        var context = await TenantContext.ResolveAsync(Principal, Tenant, new Source(membership));
        Assert.False(ApprovalAuthorization.Allows(context, Tenant, ApprovalPermission.SignRequest));
    }

    [Fact]
    public void InvalidIdentityAndUnknownGrantAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new TrustedPrincipal(Guid.Empty, "issuer", "subject", PrincipalKind.Human));
        Assert.Throws<ArgumentException>(() => new TrustedPrincipal(Guid.NewGuid(), " ", "subject", PrincipalKind.Human));
        Assert.Throws<ArgumentException>(() => new TrustedPrincipal(Guid.NewGuid(), "issuer", "", PrincipalKind.Human));
        Assert.Throws<ArgumentException>(() => new TrustedPrincipal(Guid.NewGuid(), "issuer", "subject", (PrincipalKind)0));
        Assert.Throws<ArgumentException>(() => Membership((ApprovalPermission)999));
    }
}
