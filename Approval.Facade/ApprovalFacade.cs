using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed class ApprovalFacade(App.ApprovalService service) : Wire.IApprovalController
{
    readonly JsonSerializerOptions json = ContractJson.CreateOptions();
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

    public Task<ActionResult<ICollection<Wire.ApprovalSchema>>> ListSchemas() => Adapt<ICollection<Wire.ApprovalSchema>>(service.ListSchemas);
    public Task<IActionResult> RegisterSchema(Wire.ApprovalSchema body) => Adapt(() => service.RegisterSchema(ToApplication<Schema>(body)));
    public Task<ActionResult<IDictionary<string, ICollection<string>>>> ListGroups() => Adapt<IDictionary<string, ICollection<string>>>(service.ListGroups);
    public Task<IActionResult> SaveGroup(string id, IEnumerable<string> body) => Adapt(() => service.SaveGroup(id, body));
    public Task<ActionResult<ICollection<Wire.RuleRow>>> ListRules() => Adapt<ICollection<Wire.RuleRow>>(service.ListRules);
    public Task<ActionResult<Wire.RuleRow>> SaveDraft(Wire.DraftRequest body) => Adapt<Wire.RuleRow>(() => service.SaveDraft(ToApplication<App.DraftRequest>(body)));
    public Task<IActionResult> PublishDraft(Guid id, int version, Wire.PublishRequest body) => Adapt(() => service.PublishDraft(id, version, ToApplication<App.PublishRequest>(body)));
    public Task<ActionResult<Wire.SimulationResult>> SimulateApproval(Wire.SimulationRequest body) => Adapt<Wire.SimulationResult>(() => service.SimulateApproval(ToApplication<App.SimulationRequest>(body)));
    public Task<ActionResult<ICollection<Wire.TestCaseRow>>> ListTestCases() => Adapt<ICollection<Wire.TestCaseRow>>(service.ListTestCases);
    public Task<ActionResult<Wire.TestCaseRow>> SaveTestCase(Wire.BusinessCase body) => Adapt<Wire.TestCaseRow>(() => service.SaveTestCase(ToApplication<App.BusinessCase>(body)));
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> ListTestExecutions() => Adapt<ICollection<Wire.TestExecutionRow>>(service.ListTestExecutions);
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> RunTests(Wire.TestRunRequest body) => Adapt<ICollection<Wire.TestExecutionRow>>(() => service.RunTests(ToApplication<App.TestRunRequest>(body)));
}
