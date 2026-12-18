using System.Text.Json;

namespace Approval.Application;

public record DraftRequest(Guid? Id, string Code, int SchemaVersion, Policy Policy, string Actor,
    RequestWorkflowNodeRow[]? Workflow = null, string? ExecutionDocument = null);
public record PublishRequest(string Name);
public record SimulationRequest(string Code, int SchemaVersion, Dictionary<string, JsonElement> Context, string[] Signers, Guid? DraftId = null, int? DraftVersion = null);
public record RuleVersion(Guid Id, int Version, string Status);
public record SimulationResult(bool Approved, IReadOnlyList<RuleEvaluation> Selected, RuleVersion[] Configuration, Dictionary<string, string[]> Groups, PolicySelectionExplanation[]? Selection = null);
public record BusinessCase(string Name, string Suite, SimulationRequest Input, bool ExpectedApproved, WorkflowTestAction[]? WorkflowActions = null);
public record WorkflowTestAction(string Actor, string Action, string? StepId, string ExpectedStatus, bool ExpectedAccepted);
public record TestRunRequest(Guid? CaseId, string? Suite, Guid? DraftId, int? DraftVersion);
