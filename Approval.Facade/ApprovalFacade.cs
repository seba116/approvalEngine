using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed class ApprovalFacade(App.ApprovalService service) : Wire.IApprovalController
{
    readonly JsonSerializerOptions json = Wire.ContractJson.CreateOptions();
    readonly JsonSerializerOptions domainJson = ApprovalJson.CreateOptions();
    T ToApplication<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, json), domainJson)!;
    T ToContract<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, domainJson), json)!;

    async Task<ActionResult<T>> Adapt<T>(Func<Task<App.ApprovalResult>> operation)
    {
        try
        {
            var result = await operation();
            if (!result.Success) return new BadRequestObjectResult(result.Error);
            return new OkObjectResult(ToContract<T>(result.Value!));
        }
        catch (JsonException e) { return new BadRequestObjectResult(e.Message); }
    }

    async Task<IActionResult> Adapt(Func<Task<App.ApprovalResult>> operation)
    {
        try
        {
            var result = await operation();
            return result.Success ? new OkResult() : new BadRequestObjectResult(result.Error);
        }
        catch (JsonException e) { return new BadRequestObjectResult(e.Message); }
    }

    public Task<ActionResult<ICollection<Wire.ApprovalSchema>>> ListSchemasAsync() => Adapt<ICollection<Wire.ApprovalSchema>>(service.ListSchemas);
    public Task<IActionResult> RegisterSchemaAsync(Wire.ApprovalSchema body) => Adapt(() => service.RegisterSchema(ToApplication<Schema>(body)));
    public Task<ActionResult<IDictionary<string, ICollection<string>>>> ListGroupsAsync() => Adapt<IDictionary<string, ICollection<string>>>(service.ListGroups);
    public Task<IActionResult> SaveGroupAsync(string id, IEnumerable<string> body) => Adapt(() => service.SaveGroup(id, body));
    public Task<ActionResult<ICollection<Wire.RuleRow>>> ListRulesAsync() => Adapt<ICollection<Wire.RuleRow>>(service.ListRules);
    public Task<ActionResult<Wire.RuleRow>> SaveDraftAsync(Wire.DraftRequest body) => Adapt<Wire.RuleRow>(() => service.SaveDraft(ToApplication<App.DraftRequest>(body)));
    public Task<IActionResult> PublishDraftAsync(Guid id, int version, Wire.PublishRequest body) => Adapt(() => service.PublishDraft(id, version, ToApplication<App.PublishRequest>(body)));
    public Task<ActionResult<Wire.SimulationResult>> SimulateApprovalAsync(Wire.SimulationRequest body) => Adapt<Wire.SimulationResult>(() => service.SimulateApproval(ToApplication<App.SimulationRequest>(body)));
    public Task<ActionResult<ICollection<Wire.TestCaseRow>>> ListTestCasesAsync() => Adapt<ICollection<Wire.TestCaseRow>>(service.ListTestCases);
    public Task<ActionResult<Wire.TestCaseRow>> SaveTestCaseAsync(Wire.BusinessCase body) => Adapt<Wire.TestCaseRow>(() => service.SaveTestCase(ToApplication<App.BusinessCase>(body)));
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> ListTestExecutionsAsync() => Adapt<ICollection<Wire.TestExecutionRow>>(service.ListTestExecutions);
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> RunTestsAsync(Wire.TestRunRequest body) => Adapt<ICollection<Wire.TestExecutionRow>>(() => service.RunTests(ToApplication<App.TestRunRequest>(body)));
}
