using System.Text.Json;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed record FacadeResult(bool Success, object? Value, string? Error);

public sealed class ApprovalFacade(App.ApprovalService service)
{
    readonly JsonSerializerOptions json = ApprovalJson.CreateOptions();
    T Map<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, json), json)!;
    async Task<FacadeResult> Adapt<T>(Func<Task<App.ApprovalResult>> operation)
    {
        try
        {
            var result = await operation();
            return new(result.Success, result.Success && result.Value is not null ? Map<T>(result.Value) : null, result.Error);
        }
        catch (JsonException e) { return new(false, null, e.Message); }
    }
    public Task<FacadeResult> ListSchemas() => Adapt<Wire.ApprovalSchema[]>(service.ListSchemas);
    public Task<FacadeResult> RegisterSchema(Wire.ApprovalSchema body) => Adapt<object>(() => service.RegisterSchema(Map<Schema>(body)));
    public Task<FacadeResult> ListGroups() => Adapt<Dictionary<string, string[]>>(service.ListGroups);
    public Task<FacadeResult> SaveGroup(string id, IEnumerable<string> body) => Adapt<object>(() => service.SaveGroup(id, body));
    public Task<FacadeResult> ListRules() => Adapt<Wire.RuleRow[]>(service.ListRules);
    public Task<FacadeResult> SaveDraft(Wire.DraftRequest body) => Adapt<Wire.RuleRow>(() => service.SaveDraft(Map<App.DraftRequest>(body)));
    public Task<FacadeResult> PublishDraft(Guid id, int version, Wire.PublishRequest body) => Adapt<object>(() => service.PublishDraft(id, version, Map<App.PublishRequest>(body)));
    public Task<FacadeResult> SimulateApproval(Wire.SimulationRequest body) => Adapt<Wire.SimulationResult>(() => service.SimulateApproval(Map<App.SimulationRequest>(body)));
    public Task<FacadeResult> ListTestCases() => Adapt<Wire.TestCaseRow[]>(service.ListTestCases);
    public Task<FacadeResult> SaveTestCase(Wire.BusinessCase body) => Adapt<Wire.TestCaseRow>(() => service.SaveTestCase(Map<App.BusinessCase>(body)));
    public Task<FacadeResult> ListTestExecutions() => Adapt<Wire.TestExecutionRow[]>(service.ListTestExecutions);
    public Task<FacadeResult> RunTests(Wire.TestRunRequest body) => Adapt<Wire.TestExecutionRow[]>(() => service.RunTests(Map<App.TestRunRequest>(body)));
}
