using System.Text.Json;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

internal static class ContractMapper
{
    // Generated enum members carry their original OpenAPI wire names.
    static string WireName<T>(T value) where T : struct, Enum
    {
        var member = typeof(T).GetField(value.ToString())!;
        return System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Text.Json.Serialization.JsonStringEnumMemberNameAttribute>(member)?.Name
            ?? System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Runtime.Serialization.EnumMemberAttribute>(member)?.Value
            ?? value.ToString();
    }
    static T ParseWire<T>(string name) where T : struct, Enum =>
        Enum.GetValues<T>().First(v => string.Equals(WireName(v), name, StringComparison.OrdinalIgnoreCase));
    static FieldKind Kind(Wire.FieldKind value) => WireName(value).ToLowerInvariant() switch
    {
        "string" => FieldKind.String, "number" => FieldKind.Number, "boolean" => FieldKind.Boolean,
        _ => throw new ArgumentException("Expected a valid FieldKind name.")
    };
    static CriterionOperator Operator(Wire.CriterionOperator value) =>
        Enum.TryParse<CriterionOperator>(WireName(value), true, out var op) && Enum.IsDefined(op)
            ? op : throw new ArgumentException("Expected a valid CriterionOperator name.");
    static SignatureNodeType NodeType(Wire.SignatureNodeType value) =>
        Enum.TryParse<SignatureNodeType>(WireName(value).Replace("_", ""), true, out var type) && Enum.IsDefined(type)
            ? type : throw new ArgumentException("Expected a valid SignatureNodeType name.");

    static JsonElement Token(object? value) => value is JsonElement token ? token : JsonSerializer.SerializeToElement(value);
    static FieldValue Scalar(object? value)
    {
        var token = Token(value);
        return token.ValueKind switch
        {
            JsonValueKind.Number => FieldValue.Number.Parse(token.GetRawText()),
            JsonValueKind.String => new FieldValue.Text(token.GetString()!),
            JsonValueKind.True => new FieldValue.Boolean(true),
            JsonValueKind.False => new FieldValue.Boolean(false),
            _ => throw new ArgumentException("A field value must be a JSON number, string, or boolean.")
        };
    }

    public static Schema ToDomain(Wire.ApprovalSchema x) => new(x.Code, x.Version, x.Fields.Select(f =>
        new Field(f.Key, f.Label, Kind(f.Kind), f.Operators.Select(Operator).ToArray(), f.Options.ToArray(), f.RequiredInContext ?? true, f.RequiredInRule ?? false)).ToArray());
    public static Policy ToDomain(Wire.Policy x) => new(x.Name, x.Priority, x.Criteria.Select(c =>
        new Criterion(c.Key, Operator(c.Op), c.Values.Select(Scalar).ToArray())).ToArray(), x.Expression is null ? null : ToDomain(x.Expression));
    static Node ToDomain(Wire.SignatureNode x) => new(NodeType(x.Type), x.Target, x.N ?? 1, x.Children?.Select(ToDomain).ToArray());
    public static App.SimulationRequest ToApplication(Wire.SimulationRequest x) => new(x.Code, x.SchemaVersion,
        x.Context.ToDictionary(p => p.Key, p => Token(p.Value)), x.Signers.ToArray(), x.DraftId, x.DraftVersion);

    public static Wire.ApprovalSchema ToWire(Schema x) => new() { Code = x.Code, Version = x.Version,
        Fields = x.Fields.Select(f => new Wire.Field { Key = f.Key, Label = f.Label, Kind = ParseWire<Wire.FieldKind>(f.Kind.ToString()),
            Operators = f.Operators.Select(o => ParseWire<Wire.CriterionOperator>(o.ToString())).ToList(), Options = f.Options.ToList(),
            RequiredInContext = f.RequiredInContext, RequiredInRule = f.RequiredInRule }).ToList() };
    public static Wire.RuleRow ToWire(App.RuleRow x) => new() { Id = x.Id, Version = x.Version, Customer = x.Customer, Code = x.Code,
        ExecutionDocument = x.ExecutionDocument,
        SchemaVersion = x.SchemaVersion, Status = ParseWire<Wire.RuleRowStatus>(x.Status), Json = StoredPayload(x.ToPolicy()), Maker = x.Maker, Checker = x.Checker, Workflow = x.Workflow?.Select(ToWire).ToList() };
    public static Wire.TestCaseRow ToWire(App.TestCaseRow x) => new() { Id = x.Id, Customer = x.Customer, Suite = x.Suite, Name = x.Name, Json = StoredPayload(x.ToBusinessCase()) };
    public static Wire.TestExecutionRow ToWire(App.TestExecutionRow x) => new() { Id = x.Id, Customer = x.Customer, CaseId = x.CaseId,
        Passed = x.Passed, Json = StoredPayload(x.ToDetails()), At = x.At };

    static readonly JsonSerializerOptions payloadOptions = ApprovalJson.CreateOptions();
    static string StoredPayload<T>(T payload) => JsonSerializer.Serialize(payload, payloadOptions);
    static Wire.Groups MapGroups(Dictionary<string,string[]> groups)
    {
        var result = new Wire.Groups();
        foreach (var pair in groups) result.Add(pair.Key, new System.Collections.ObjectModel.Collection<string>(pair.Value.ToList()));
        return result;
    }
    public static Wire.SimulationResult ToWire(App.SimulationResult x) => new() { Approved = x.Approved,
        Selected = x.Selected.Select(r => new Wire.SelectedRule { Id = r.Id, Version = r.Version, Name = r.Name, Priority = r.Priority, Used = r.Used?.ToList() }).ToList(),
        Configuration = x.Configuration.Select(r => new Wire.RuleVersion { Id = r.Id, Version = r.Version, Status = ParseWire<Wire.RuleVersionStatus>(r.Status) }).ToList(),
        Groups = MapGroups(x.Groups), Selection = x.Selection?.Select(p => new Wire.PolicySelectionExplanation { Id = p.Id, Version = p.Version, Name = p.Name, Priority = p.Priority, Reason = ParseWire<Wire.PolicySelectionExplanationReason>(p.Reason), EntryTrace = p.EntryTrace?.Select(Trace).ToList(), Criteria = p.Criteria.Select(c => new Wire.CriterionExplanation { Key = c.Key, Operator = c.Operator.ToString(), Expected = c.Expected.Select(ScalarWire).ToList(), Actual = c.Actual is null ? null : ScalarWire(c.Actual), Matched = c.Matched }).ToList() }).ToList() };
    internal static Wire.CriteriaReference Reference(CriteriaReferenceUse r) => new()
    {
        Path = r.Path, DefinitionId = r.DefinitionId, Version = r.Version,
        SchemaVersion = r.SchemaVersion, Name = r.Name
    };
    public static Wire.CriteriaTrace Trace(CriteriaTrace n) => new() { Path = n.Path, Result = n.Result };

    public static App.StartApprovalRequest ToApplication(Wire.StartApprovalRequest x) => new(
        x.Code, x.SchemaVersion, x.Context.ToDictionary(p => p.Key, p => Scalar(p.Value)),
        x.ResourceId, x.ResourceVersion, x.Actor);
    public static App.RequestCommand ToApplication(Wire.ApprovalRequestCommand x) => new(
        x.CommandId, x.ExpectedVersion, WireName(x.Action), x.Actor, x.StepId);
    public static App.RequestWorkflowNodeRow ToApplication(Wire.WorkflowDefinitionNode x) => new()
    {
        Id = x.Id, ParentId = x.ParentId, Position = x.Position,
        Type = Enum.Parse<WorkflowNodeType>(WireName(x.Type), true), ExpressionPath = x.ExpressionPath, Requirements = x.Requirement is null ? [] : App.WorkflowRequirementRow.Flatten(ToDomain(x.Requirement))
    };
    static Wire.WorkflowDefinitionNode ToWire(App.RequestWorkflowNodeRow x) => new()
    {
        Id = x.Id, ParentId = x.ParentId, Position = x.Position,
        Type = ParseWire<Wire.WorkflowNodeType>(x.Type.ToString()), ExpressionPath = x.ExpressionPath,
        Requirement = x.Requirements.Count == 0 ? null : ToWire(App.WorkflowRequirementRow.Build(x.Requirements))
    };
    static object ScalarWire(FieldValue x) => JsonSerializer.SerializeToElement(x, payloadOptions);
    static Wire.SignatureNode ToWire(Node x) => new()
    {
        Type = ParseWire<Wire.SignatureNodeType>(x.Type switch {
            SignatureNodeType.NOf => "N_OF", SignatureNodeType.AllOf => "ALL_OF", _ => x.Type.ToString() }),
        Target = x.Target, N = x.N, Children = x.Children?.Select(ToWire).ToList()
    };
    static Wire.Policy ToWire(Policy x) => new()
    {
        Name = x.Name, Priority = x.Priority, Expression = x.Expression is null ? null : ToWire(x.Expression),
        Criteria = x.Criteria.Select(c => new Wire.Criterion { Key = c.Key,
            Op = ParseWire<Wire.CriterionOperator>(c.Op.ToString()), Values = c.Values.Select(ScalarWire).ToList() }).ToList()
    };
    static Wire.WorkflowExecutionNode ToWire(WorkflowNode x) => new()
    {
        Id = x.Id, Type = ParseWire<Wire.WorkflowNodeType>(x.Type.ToString()),
        Requirement = x.Requirement is null ? null : ToWire(x.Requirement),
        Children = x.Decision is not null || x.OnAllChildrenSkipped?.Workflow is not null
            ? x.Subworkflows().Select(ToWire).ToList() : x.Children?.Select(ToWire).ToList()
    };
    public static Wire.ApprovalRequestView ToWire(App.RequestView x)
    {
        var runs = x.Executions();
        return ToWire(x, runs.SelectMany(w => w.States).ToArray(), App.RoutingEvidence.From(x, runs));
    }

    static Wire.FallbackEvidence Fallback(App.FallbackEvidence f) => new()
    {
        NodeId = f.NodeId, Trigger = f.Trigger, Action = f.Action, WorkflowId = f.WorkflowId
    };

    static Wire.ApprovalRequestView ToWire(App.RequestView x, IReadOnlyList<WorkflowNodeState> states,
        App.RoutingEvidence routing) => new()
    {
        Replay = x.Replay is not { } replay ? null : new Wire.ReplayTrace
        {
            Mode = replay.Mode, Basis = replay.Basis, Frames = replay.Frames.Select(f => new Wire.ReplayFrame
            {
                CommandId = f.CommandId, Action = f.Action, Actor = f.Actor, StepId = f.StepId, Version = f.Version,
                Status = f.Status, Accepted = f.Accepted, Duplicate = f.Duplicate, Error = f.Error,
                ActiveStepIds = f.ActiveStepIds.ToList(), SkippedIds = f.SkippedIds.ToList(), SelectedIds = f.SelectedIds.ToList(),
                ActivatedFallbacks = f.ActivatedFallbacks.Select(Fallback).ToList()
            }).ToList()
        },
        Routing = new Wire.RoutingEvidence
        {
            Decisions = routing.Decisions.Select(d => new Wire.DecisionEvidence
            {
                Id = d.Id, Mode = d.Mode, Outcome = d.Outcome, SelectedId = d.SelectedId,
                Branches = d.Branches.Select(b => new Wire.BranchEvidence
                {
                    Id = b.Id, Result = b.Result, Trace = b.Trace.Select(Trace).ToList(),
                    References = b.References.Select(Reference).ToList()
                }).ToList()
            }).ToList(),
            Fallbacks = routing.Fallbacks.Select(Fallback).ToList(),
            Approval = routing.Approval is not { } proof ? null : new Wire.ApprovalEvidence
            {
                RuleId = proof.RuleId, Version = proof.Version, EffectiveMinimum = proof.EffectiveMinimum,
                Signers = proof.Signers.ToList(), AutomaticReason = proof.AutomaticReason,
                Winners = proof.Winners.Select(w => new Wire.AlternativeWinner
                    { AlternativeId = w.AlternativeId, BranchId = w.BranchId }).ToList()
            }
        },
        Id = x.Id, ResourceId = x.ResourceId, ResourceVersion = x.ResourceVersion, Version = x.Version,
        Status = ParseWire<Wire.ApprovalRequestStatus>(x.Status.ToString()),
        Snapshot = new Wire.ApprovalRequestSnapshot {
            Code = x.Snapshot.Code, SchemaVersion = x.Snapshot.SchemaVersion,
            Context = x.Snapshot.Context.ToDictionary(p => p.Key, p => ScalarWire(p.Value)),
            ContextRevision = x.Snapshot.ContextRevision,
            ContextProvenance = x.Snapshot.ContextProvenance.Select(origin => new Wire.ContextFieldOrigin
            {
                Key = origin.Key, Source = ParseWire<Wire.ContextFieldOriginSource>(origin.Source.ToString()),
                Actor = origin.Actor, At = origin.At, CommandId = origin.CommandId
            }).ToList(),
            Groups = MapGroups(x.Snapshot.Groups),
            Selection = x.Snapshot.Selection?.Select(p => new Wire.PolicySelectionExplanation { Id = p.Id, Version = p.Version, Name = p.Name, Priority = p.Priority, Reason = ParseWire<Wire.PolicySelectionExplanationReason>(p.Reason), EntryTrace = p.EntryTrace?.Select(Trace).ToList(), Criteria = p.Criteria.Select(c => new Wire.CriterionExplanation { Key = c.Key, Operator = c.Operator.ToString(), Expected = c.Expected.Select(ScalarWire).ToList(), Actual = c.Actual is null ? null : ScalarWire(c.Actual), Matched = c.Matched }).ToList() }).ToList(),
            Rules = x.Snapshot.Rules.Select(r => new Wire.ApprovalRequestPolicy {
                Id = r.Id, Version = r.Version, Code = r.Code, SchemaVersion = r.SchemaVersion, Policy = ToWire(r.Policy),
                MinimumDistinctSignatures = r.MinimumDistinctSignatures
            }).ToList()
        },
        Events = x.Events.Select(e => new Wire.ApprovalRequestEvent {
            CommandId = e.CommandId, Action = e.Action, Actor = e.Actor, At = e.At, StepId = e.StepId,
            ContextRevision = e.ContextRevision
        }).ToList(),
        WorkflowStates = states.Select(state => new Wire.WorkflowNodeState
        {
            Id = state.Id, Phase = ParseWire<Wire.WorkflowNodeStatePhase>(state.Phase.ToString()),
            Selection = ParseWire<Wire.WorkflowNodeStateSelection>(state.Selection.ToString()), ErrorCode = state.ErrorCode
        }).ToList(),
        ActiveStepIds = states.Where(n => n.Type == WorkflowNodeType.Approval && n.Phase == WorkflowPhase.Active)
            .Select(n => n.Id).ToList(),
        Workflows = (x.Workflows ?? []).Select(ToWire).ToList()
    };
}
