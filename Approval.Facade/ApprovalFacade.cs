using System.Text.Json;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed class ApprovalFacade(App.ApprovalService service)
{
    readonly JsonSerializerOptions json = ApprovalJson.CreateOptions();
    T Map<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, json), json)!;
    async Task<App.ApprovalResult> Adapt<T>(Func<Task<App.ApprovalResult>> operation)
    {
        try
        {
            var result = await operation();
            return result.Success && result.Value is not null ? result with { Value = Map<T>(result.Value) } : result;
        }
        catch (JsonException e) { return new(false, null, e.Message); }
    }
    public Task<App.ApprovalResult> ListSchemas() => Adapt<Wire.ApprovalSchema[]>(service.ListSchemas);
    public Task<App.ApprovalResult> RegisterSchema(Wire.ApprovalSchema body) => Adapt<object>(() => service.RegisterSchema(Map<Schema>(body)));
    public Task<App.ApprovalResult> ListGroups() => Adapt<Dictionary<string, string[]>>(service.ListGroups);
    public Task<App.ApprovalResult> SaveGroup(string id, IEnumerable<string> body) => Adapt<object>(() => service.SaveGroup(id, body));
    public Task<App.ApprovalResult> ListRules() => Adapt<Wire.RuleRow[]>(service.ListRules);
    public Task<App.ApprovalResult> SaveDraft(Wire.DraftRequest body) => Adapt<Wire.RuleRow>(() => service.SaveDraft(Map<App.DraftRequest>(body)));
    public Task<App.ApprovalResult> PublishDraft(Guid id, int version, Wire.PublishRequest body) => Adapt<object>(() => service.PublishDraft(id, version, Map<App.PublishRequest>(body)));
    public Task<App.ApprovalResult> SimulateApproval(Wire.SimulationRequest body) => Adapt<Wire.SimulationResult>(() => service.SimulateApproval(Map<App.SimulationRequest>(body)));
    public Task<App.ApprovalResult> ListTestCases() => Adapt<Wire.TestCaseRow[]>(service.ListTestCases);
    public Task<App.ApprovalResult> SaveTestCase(Wire.BusinessCase body) => Adapt<Wire.TestCaseRow>(() => service.SaveTestCase(Map<App.BusinessCase>(body)));
    public Task<App.ApprovalResult> ListTestExecutions() => Adapt<Wire.TestExecutionRow[]>(service.ListTestExecutions);
    public Task<App.ApprovalResult> RunTests(Wire.TestRunRequest body) => Adapt<Wire.TestExecutionRow[]>(() => service.RunTests(Map<App.TestRunRequest>(body)));
}
