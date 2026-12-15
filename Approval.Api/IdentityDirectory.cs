using Approval.Application.Security;
using Approval.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Security.Claims;

namespace Approval.Api;

internal sealed record SessionTenant(string Id, string Name, string[] Permissions);

internal sealed class IdentityDirectory(string connectionString)
{
    private SqliteConnection Open() => new(new SqliteConnectionStringBuilder(connectionString)
        { ForeignKeys = true }.ToString());

    public async Task<TrustedPrincipal?> Resolve(ClaimsPrincipal user, CancellationToken ct)
    {
        if (user.Identity?.IsAuthenticated != true) return null;
        var issuers = user.FindAll("approval:issuer").Select(c => c.Value).Distinct().ToArray();
        var subjects = user.FindAll("approval:subject").Select(c => c.Value).Distinct().ToArray();
        if (issuers.Length != 1 || subjects.Length != 1) return null;
        await using var db = Open();
        await db.OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT Id,Kind FROM SecurityPrincipals WHERE Issuer=$issuer AND Subject=$subject";
        cmd.Parameters.AddWithValue("$issuer", issuers[0]);
        cmd.Parameters.AddWithValue("$subject", subjects[0]);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct) || !Guid.TryParseExact(reader.GetString(0), "D", out var id) ||
            id == Guid.Empty || !Enum.IsDefined((PrincipalKind)reader.GetInt32(1))) return null;
        return new TrustedPrincipal(id, issuers[0], subjects[0], (PrincipalKind)reader.GetInt32(1));
    }

    public async Task<SessionTenant[]> Tenants(TrustedPrincipal principal, CancellationToken ct)
    {
        await using var db = Open();
        await db.OpenAsync(ct);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT t.Id,t.Name,g.Permission FROM SecurityMemberships m
            JOIN SecurityTenants t ON t.Id=m.TenantId
            LEFT JOIN SecurityGrants g ON g.TenantId=m.TenantId AND g.PrincipalId=m.PrincipalId
            WHERE m.PrincipalId=$principal AND m.Active=1
            ORDER BY t.Name,t.Id
            """;
        cmd.Parameters.AddWithValue("$principal", principal.Id.ToString("D"));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var tenants = new Dictionary<string, (string Name, List<string> Grants)>();
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetString(0);
            if (!Guid.TryParseExact(id, "D", out var guid) || guid == Guid.Empty || id != guid.ToString("D"))
                throw new InvalidOperationException("Invalid stored tenant ID.");
            if (!tenants.TryGetValue(id, out var item))
                tenants.Add(id, item = (reader.GetString(1), []));
            if (!reader.IsDBNull(2))
            {
                var value = reader.GetInt64(2);
                if (value is < int.MinValue or > int.MaxValue || !Enum.IsDefined((ApprovalPermission)(int)value))
                    throw new InvalidOperationException("Invalid stored permission.");
                item.Grants.Add(((ApprovalPermission)(int)value).ToString());
            }
        }
        return tenants.Select(t => new SessionTenant(t.Key, t.Value.Name, t.Value.Grants.ToArray())).ToArray();
    }
}

internal sealed class ExecutionScopeAccessor
{
    internal ApprovalExecutionScope? Current { get; set; }
}

internal static class ApprovalAuthentication
{
    // Use only claims from the validated token. Prevent custom issuer/subject
    // claim names supplied by a provider from overriding the trusted values.
    internal static bool SetIdentity(ClaimsPrincipal? principal, string issuer)
    {
        var subject = principal?.FindAll("sub").Select(c => c.Value).Distinct().ToArray();
        if (principal?.Identity is not ClaimsIdentity identity || string.IsNullOrWhiteSpace(issuer) ||
            subject is not { Length: 1 } || string.IsNullOrWhiteSpace(subject[0])) return false;
        foreach (var claimsIdentity in principal.Identities)
            foreach (var claim in claimsIdentity.FindAll("approval:issuer").Concat(claimsIdentity.FindAll("approval:subject")).ToArray())
                claimsIdentity.RemoveClaim(claim);
        identity.AddClaim(new Claim("approval:issuer", issuer));
        identity.AddClaim(new Claim("approval:subject", subject[0]));
        return true;
    }
}
