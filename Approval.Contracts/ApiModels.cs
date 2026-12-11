using System.Text.Json;
namespace Approval.Contracts;

// Transport-only models matching the existing OpenAPI wire contract.
// Nested polymorphic JSON is converted at the facade boundary, never in the domain.
public record ApprovalSchema(string Code, int Version, JsonElement[] Fields);
public record DraftRequest(Guid? Id, string Code, int SchemaVersion, JsonElement Policy, string Actor);
public record PublishRequest(string Name);
public record SimulationRequest(string Code, int SchemaVersion, Dictionary<string, JsonElement> Context, string[] Signers);
public record SimulationResult(bool Approved, JsonElement[] Selected, RuleVersion[] Configuration, Dictionary<string, string[]> Groups);
public record RuleVersion(Guid Id, int Version, string Status);
public record BusinessCase(string Name, string Suite, SimulationRequest Input, bool ExpectedApproved);
public record TestRunRequest(Guid? CaseId, string? Suite, Guid? DraftId, int? DraftVersion);
public record RuleRow(Guid Id, int Version, string Customer, string Code, int SchemaVersion, string Status, string Json, string Maker, string? Checker);
public record TestCaseRow(Guid Id, string Customer, string Suite, string Name, string Json);
public record TestExecutionRow(Guid Id, string Customer, Guid CaseId, bool Passed, string Json, DateTimeOffset At);
