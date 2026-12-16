namespace Approval.Application;

public sealed record NamedCriteriaSummary(Guid DefinitionId, int Version, string Name, string SchemaCode,
    int SchemaVersion, string Status, Guid MakerPrincipalId, Guid? CheckerPrincipalId);

public sealed record NamedCriteriaDetails(NamedCriteriaSummary Summary, string Document);

/// <summary>One opt-in, immutable V2 operator allowlist per tenant schema version.</summary>
public sealed class CriteriaPermissionsRow
{
    public required string Code { get; init; }
    public required int SchemaVersion { get; init; }
    public required string PermissionsJson { get; init; }
}

/// <summary>Each draft is a new revision. Publication only adds the authenticated checker.</summary>
public sealed class NamedCriteriaRow
{
    public required Guid DefinitionId { get; init; }
    public required int Version { get; init; }
    public required string Code { get; init; }
    public required int SchemaVersion { get; init; }
    public required string Name { get; init; }
    public required string Document { get; init; }
    public required string MakerPrincipalId { get; init; }
    public string? CheckerPrincipalId { get; set; }

    public NamedCriteriaDetails Details() => new(new(DefinitionId, Version, Name, Code, SchemaVersion,
        CheckerPrincipalId is null ? "Draft" : "Published", Guid.Parse(MakerPrincipalId),
        CheckerPrincipalId is null ? null : Guid.Parse(CheckerPrincipalId)), Document);
}
