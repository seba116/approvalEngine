using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed class ApprovalFacade(App.ApprovalService service) : Wire.IApprovalController
{
    async Task<ActionResult<T>> Adapt<T>(Func<Task<App.ApprovalResult>> operation, Func<object,T> map)
    {
        try
        {
            var result = await operation();
            return result.Success ? new OkObjectResult(map(result.Value!)) : new BadRequestObjectResult(result.Error);
        }
        catch (ArgumentException e) { return new BadRequestObjectResult(e.Message); }
        catch (OverflowException e) { return new BadRequestObjectResult(e.Message); }
    }

    async Task<IActionResult> Adapt(Func<Task<App.ApprovalResult>> operation)
    {
        try
        {
            var result = await operation();
            return result.Success ? new OkResult() : new BadRequestObjectResult(result.Error);
        }
        catch (ArgumentException e) { return new BadRequestObjectResult(e.Message); }
        catch (OverflowException e) { return new BadRequestObjectResult(e.Message); }
    }

    public Task<ActionResult<ICollection<Wire.ApprovalSchema>>> ListSchemasAsync() => Adapt<ICollection<Wire.ApprovalSchema>>(service.ListSchemas, x => ((IEnumerable<Schema>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<IActionResult> RegisterSchemaAsync(Wire.ApprovalSchema body) => Adapt(() => service.RegisterSchema(ContractMapper.ToDomain(body)));
    public Task<ActionResult<IDictionary<string, ICollection<string>>>> ListGroupsAsync() => Adapt<IDictionary<string, ICollection<string>>>(service.ListGroups, x => ((Dictionary<string,string[]>)x).ToDictionary(p => p.Key, p => (ICollection<string>)p.Value));
    public Task<IActionResult> SaveGroupAsync(string id, IEnumerable<string> body) => Adapt(() => service.SaveGroup(id, body));
    public Task<ActionResult<ICollection<Wire.RuleRow>>> ListRulesAsync() => Adapt<ICollection<Wire.RuleRow>>(service.ListRules, x => ((IEnumerable<App.RuleRow>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<ActionResult<Wire.RuleRow>> SaveDraftAsync(Wire.DraftRequest body) => Adapt(() => service.SaveDraft(new(body.Id, body.Code, body.SchemaVersion, ContractMapper.ToDomain(body.Policy), body.Actor)), x => ContractMapper.ToWire((App.RuleRow)x));
    public Task<IActionResult> PublishDraftAsync(Guid id, int version, Wire.PublishRequest body) => Adapt(() => service.PublishDraft(id, version, new(body.Name)));
    public Task<ActionResult<Wire.SimulationResult>> SimulateApprovalAsync(Wire.SimulationRequest body) => Adapt(() => service.SimulateApproval(ContractMapper.ToApplication(body)), x => ContractMapper.ToWire((App.SimulationResult)x));
    public Task<ActionResult<ICollection<Wire.TestCaseRow>>> ListTestCasesAsync() => Adapt<ICollection<Wire.TestCaseRow>>(service.ListTestCases, x => ((IEnumerable<App.TestCaseRow>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<ActionResult<Wire.TestCaseRow>> SaveTestCaseAsync(Wire.BusinessCase body) => Adapt(() => service.SaveTestCase(new(body.Name, body.Suite, ContractMapper.ToApplication(body.Input), body.ExpectedApproved)), x => ContractMapper.ToWire((App.TestCaseRow)x));
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> ListTestExecutionsAsync() => Adapt<ICollection<Wire.TestExecutionRow>>(service.ListTestExecutions, x => ((IEnumerable<App.TestExecutionRow>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> RunTestsAsync(Wire.TestRunRequest body) => Adapt<ICollection<Wire.TestExecutionRow>>(() => service.RunTests(new(body.CaseId, body.Suite, body.DraftId, body.DraftVersion)), x => ((IEnumerable<App.TestExecutionRow>)x).Select(ContractMapper.ToWire).ToArray());
}
