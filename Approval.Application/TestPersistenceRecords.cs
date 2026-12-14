using System.Text.Json;

namespace Approval.Application;

public class TestCaseRow
{
    public Guid Id { get; set; }
    public string Customer { get; set; } = "";
    public string Suite { get; set; } = "";
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public int SchemaVersion { get; set; }
    public bool ExpectedApproved { get; set; }
    public string? WorkflowActionsJson { get; set; }
    public List<TestContextValueRow> ContextValues { get; set; } = [];
    public List<TestSignerRow> Signers { get; set; } = [];

    public void SetInput(BusinessCase test)
    {
        Code = test.Input.Code;
        SchemaVersion = test.Input.SchemaVersion;
        ExpectedApproved = test.ExpectedApproved;
        WorkflowActionsJson = test.WorkflowActions is null ? null : JsonSerializer.Serialize(test.WorkflowActions, ApprovalJson.CreateOptions());
        ContextValues = [];
        foreach (var (key, value) in test.Input.Context)
            AddValue(key, value, null);
        Signers = test.Input.Signers.Select((name, position) => new TestSignerRow { Position = position, Name = name }).ToList();
    }

    void AddValue(string? key, JsonElement value, int? parent)
    {
        var index = ContextValues.Count;
        ContextValues.Add(new TestContextValueRow
        {
            Position = index,
            ParentPosition = parent,
            Key = key,
            Kind = value.ValueKind,
            NumberText = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null,
            TextValue = value.ValueKind == JsonValueKind.String ? value.GetString() : null
        });

        if (value.ValueKind == JsonValueKind.Object)
            foreach (var item in value.EnumerateObject())
                AddValue(item.Name, item.Value, index);
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
                AddValue(null, item, index);
    }

    public BusinessCase ToBusinessCase()
    {
        var children = ContextValues.OrderBy(value => value.Position).ToLookup(value => value.ParentPosition);
        void Write(Utf8JsonWriter writer, TestContextValueRow row)
        {
            switch (row.Kind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (var child in children[row.Position])
                    {
                        writer.WritePropertyName(child.Key!);
                        Write(writer, child);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (var child in children[row.Position])
                        Write(writer, child);
                    writer.WriteEndArray();
                    break;
                case JsonValueKind.Number:
                    writer.WriteRawValue(row.NumberText!);
                    break;
                case JsonValueKind.String:
                    writer.WriteStringValue(row.TextValue);
                    break;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    writer.WriteBooleanValue(row.Kind == JsonValueKind.True);
                    break;
                case JsonValueKind.Null:
                    writer.WriteNullValue();
                    break;
                default:
                    throw new InvalidOperationException("Unknown stored context value kind.");
            }
        }

        // Recreate the existing HTTP payload, including any extra context values supplied by the caller.
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var row in children[null])
            {
                writer.WritePropertyName(row.Key!);
                Write(writer, row);
            }
            writer.WriteEndObject();
        }
        var context = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(buffer.ToArray())!;
        return new(Name, Suite, new(Code, SchemaVersion, context, Signers.OrderBy(signer => signer.Position).Select(signer => signer.Name).ToArray()), ExpectedApproved, WorkflowActionsJson is null ? null : JsonSerializer.Deserialize<WorkflowTestAction[]>(WorkflowActionsJson, ApprovalJson.CreateOptions()));
    }
}

public class TestContextValueRow
{
    public Guid CaseId { get; set; }
    public int Position { get; set; }
    public int? ParentPosition { get; set; }
    public string? Key { get; set; }
    public JsonValueKind Kind { get; set; }
    public string? NumberText { get; set; }
    public string? TextValue { get; set; }
}

public class TestSignerRow
{
    public int Position { get; set; }
    public string Name { get; set; } = "";
}

public class TestExecutionRow
{
    public Guid Id { get; set; }
    public string Customer { get; set; } = "";
    public Guid CaseId { get; set; }
    public TestCaseRow Case { get; set; } = null!;
    public bool Passed { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Guid? DraftId { get; set; }
    public int? DraftVersion { get; set; }
    public string? Error { get; set; }
    public string? WorkflowResultJson { get; set; }
    public void SetWorkflowResult(WorkflowTestResult result) => WorkflowResultJson = JsonSerializer.Serialize(result, ApprovalJson.CreateOptions());
    public List<ExecutionDecisionRow> Decisions { get; set; } = [];

    public void SetDecisions(SimulationResult published, SimulationResult actual) =>
        Decisions = [ExecutionDecisionRow.FromResult(published, false), ExecutionDecisionRow.FromResult(actual, true)];

    public object ToDetails()
    {
        var test = Case.ToBusinessCase();
        if (WorkflowResultJson is not null)
            return new { Test = test, Workflow = JsonSerializer.Deserialize<JsonElement>(WorkflowResultJson), DraftId, DraftVersion };
        if (Error != null)
            return new { Test = test, Error };

        return new
        {
            Test = test,
            Published = Decisions.Single(decision => !decision.IsActual).ToResult(),
            Actual = Decisions.Single(decision => decision.IsActual).ToResult(),
            DraftId,
            DraftVersion
        };
    }
}

public class ExecutionDecisionRow
{
    public bool IsActual { get; set; }
    public bool Approved { get; set; }
    public List<ExecutionRuleRow> Rules { get; set; } = [];
    public List<ExecutionGroupRow> Groups { get; set; } = [];

    public static ExecutionDecisionRow FromResult(SimulationResult result, bool actual)
    {
        var selected = result.Selected.ToDictionary(rule => (rule.Id, rule.Version));
        return new ExecutionDecisionRow
        {
            IsActual = actual,
            Approved = result.Approved,
            Rules = result.Configuration.Select((rule, position) =>
            {
                selected.TryGetValue((rule.Id, rule.Version), out var evaluation);
                return new ExecutionRuleRow
                {
                    Position = position,
                    RuleId = rule.Id,
                    RuleVersion = rule.Version,
                    Status = rule.Status,
                    SelectedName = evaluation?.Name,
                    SelectedPriority = evaluation?.Priority,
                    Satisfied = evaluation?.Used is not null,
                    Used = evaluation?.Used?.Select((name, index) => new ExecutionSignerRow { Name = name, Position = index }).ToList() ?? []
                };
            }).ToList(),
            Groups = result.Groups.Select((group, position) => new ExecutionGroupRow
            {
                Position = position,
                Id = group.Key,
                Members = group.Value.Select((name, index) => new ExecutionGroupMemberRow { Name = name, Position = index }).ToList()
            }).ToList()
        };
    }

    public SimulationResult ToResult()
    {
        var rules = Rules.OrderBy(rule => rule.Position).ToArray();
        return new SimulationResult(Approved,
            rules.Where(rule => rule.SelectedPriority.HasValue).Select(rule => new RuleEvaluation(rule.RuleId, rule.RuleVersion,
                rule.SelectedName!, rule.SelectedPriority!.Value,
                rule.Satisfied ? rule.Used.OrderBy(signer => signer.Position).Select(signer => signer.Name).ToHashSet() : null)).ToArray(),
            rules.Select(rule => new RuleVersion(rule.RuleId, rule.RuleVersion, rule.Status)).ToArray(),
            Groups.OrderBy(group => group.Position).ToDictionary(group => group.Id,
                group => group.Members.OrderBy(member => member.Position).Select(member => member.Name).ToArray()));
    }
}

public class ExecutionRuleRow
{
    public int Position { get; set; }
    public Guid RuleId { get; set; }
    public int RuleVersion { get; set; }
    public string Status { get; set; } = "";
    public string? SelectedName { get; set; }
    public int? SelectedPriority { get; set; }
    public bool Satisfied { get; set; }
    public List<ExecutionSignerRow> Used { get; set; } = [];
}

public class ExecutionSignerRow
{
    public int Position { get; set; }
    public string Name { get; set; } = "";
}

public class ExecutionGroupRow
{
    public int Position { get; set; }
    public string Id { get; set; } = "";
    public List<ExecutionGroupMemberRow> Members { get; set; } = [];
}

public class ExecutionGroupMemberRow
{
    public int Position { get; set; }
    public string Name { get; set; } = "";
}
