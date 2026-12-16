using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed partial class ApprovalFacade(App.ApprovalService service, App.ApprovalRequestService requests,
    App.NamedCriteriaService criteria) : Wire.IApprovalController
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

    public Task<ActionResult<ICollection<Wire.ApprovalAuditEntry>>> ListAuditAsync() => Adapt<ICollection<Wire.ApprovalAuditEntry>>(
        service.ListAudit, x => ((IEnumerable<App.TenantAuditEntry>)x).Select(a => new Wire.ApprovalAuditEntry
        { Event = a.Event, Actor = a.Actor, ActorPrincipalId = a.ActorPrincipalId, At = a.At, RuleId = a.RuleId, RuleVersion = a.RuleVersion }).ToArray());
    public Task<ActionResult<ICollection<Wire.ApprovalSchema>>> ListSchemasAsync() => Adapt<ICollection<Wire.ApprovalSchema>>(service.ListSchemas, x => ((IEnumerable<Schema>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<IActionResult> UpdateSchemaAsync(Wire.ApprovalSchema body) => Adapt(() => service.UpdateSchema(ContractMapper.ToDomain(body)));
    public Task<IActionResult> RegisterSchemaAsync(Wire.ApprovalSchema body) => Adapt(() => service.RegisterSchema(ContractMapper.ToDomain(body)));
    public Task<ActionResult<IDictionary<string, ICollection<string>>>> ListGroupsAsync() => Adapt<IDictionary<string, ICollection<string>>>(service.ListGroups, x => ((Dictionary<string,string[]>)x).ToDictionary(p => p.Key, p => (ICollection<string>)p.Value));
    public Task<IActionResult> SaveGroupAsync(string id, IEnumerable<string> body) => Adapt(() => service.SaveGroup(id, body));
    public Task<ActionResult<ICollection<Wire.RuleRow>>> ListRulesAsync() => Adapt<ICollection<Wire.RuleRow>>(service.ListRules, x => ((IEnumerable<App.RuleRow>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<ActionResult<Wire.RuleRow>> SaveDraftAsync(Wire.DraftRequest body) => Adapt(() => service.SaveDraft(
        new(body.Id, body.Code, body.SchemaVersion, ContractMapper.ToDomain(body.Policy), body.Actor,
            body.Workflow?.Select(ContractMapper.ToApplication).ToArray(), body.ExecutionDocument)), x => ContractMapper.ToWire((App.RuleRow)x));
    public Task<IActionResult> RetireDraftAsync(Guid id, int version, Wire.PublishRequest body) => Adapt(() => service.RetireDraft(id, version, new(body.Name)));
    public Task<IActionResult> PublishDraftAsync(Guid id, int version, Wire.PublishRequest body) => Adapt(() => service.PublishDraft(id, version, new(body.Name)));
    public Task<ActionResult<Wire.SimulationResult>> SimulateApprovalAsync(Wire.SimulationRequest body) => Adapt(() => service.SimulateApproval(ContractMapper.ToApplication(body)), x => ContractMapper.ToWire((App.SimulationResult)x));
    public Task<ActionResult<ICollection<Wire.TestCaseRow>>> ListTestCasesAsync() => Adapt<ICollection<Wire.TestCaseRow>>(service.ListTestCases, x => ((IEnumerable<App.TestCaseRow>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<ActionResult<Wire.TestCaseRow>> SaveTestCaseAsync(Wire.BusinessCase body) => Adapt(() => service.SaveTestCase(new(body.Name, body.Suite, ContractMapper.ToApplication(body.Input), body.ExpectedApproved, body.WorkflowActions?.Select(a => new App.WorkflowTestAction(a.Actor, a.Action, a.StepId, a.ExpectedStatus, a.ExpectedAccepted)).ToArray())), x => ContractMapper.ToWire((App.TestCaseRow)x));
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> ListTestExecutionsAsync() => Adapt<ICollection<Wire.TestExecutionRow>>(service.ListTestExecutions, x => ((IEnumerable<App.TestExecutionRow>)x).Select(ContractMapper.ToWire).ToArray());
    public Task<ActionResult<ICollection<Wire.TestExecutionRow>>> RunTestsAsync(Wire.TestRunRequest body) => Adapt<ICollection<Wire.TestExecutionRow>>(() => service.RunTests(new(body.CaseId, body.Suite, body.DraftId, body.DraftVersion)), x => ((IEnumerable<App.TestExecutionRow>)x).Select(ContractMapper.ToWire).ToArray());
    async Task<ActionResult<Wire.ApprovalRequestView>> AdaptRequest(Func<Task<App.RequestView>> operation, bool created = false)
    {
        try
        {
            var result = ContractMapper.ToWire(await operation());
            return created ? new CreatedResult($"/api/approval-requests/{result.Id}", result) : new OkObjectResult(result);
        }
        catch (KeyNotFoundException e) { return new NotFoundObjectResult(e.Message); }
        catch (InvalidOperationException e) { return new ConflictObjectResult(e.Message); }
        catch (ArgumentException e) { return new BadRequestObjectResult(e.Message); }
        catch (OverflowException e) { return new BadRequestObjectResult(e.Message); }
    }
    public Task<ActionResult<Wire.ApprovalRequestView>> SimulateApprovalRequestAsync(Wire.ApprovalReplayRequest body) =>
        AdaptRequest(() => requests.Simulate(ContractMapper.ToApplication(body.Input), body.DraftId, body.DraftVersion,
            body.Commands.Select(ContractMapper.ToApplication).ToArray(), body.ExpectedBasis, body.CaptureRefusals == true));
    public Task<ActionResult<Wire.ApprovalRequestView>> ReplayApprovalHistoryAsync(Guid id) =>
        AdaptRequest(() => requests.ReplayHistory(id));
    public Task<ActionResult<Wire.ApprovalRequestView>> StartApprovalRequestAsync(Wire.StartApprovalRequest body) =>
        AdaptRequest(() => requests.Start(ContractMapper.ToApplication(body)), true);
    public Task<ActionResult<Wire.ApprovalRequestView>> GetApprovalRequestAsync(Guid id) =>
        AdaptRequest(() => requests.Get(id));
    public Task<ActionResult<Wire.ApprovalRequestView>> ApplyApprovalCommandAsync(Guid id, Wire.ApprovalRequestCommand body) =>
        AdaptRequest(() => requests.Apply(id, ContractMapper.ToApplication(body)));
    public async Task<IActionResult> ConfigureApprovalWorkflowAsync(Guid ruleId, int version, IEnumerable<Wire.WorkflowDefinitionNode> body)
    {
        try
        {
            await requests.ConfigureWorkflow(ruleId, version, body.Select(ContractMapper.ToApplication).ToArray());
            return new NoContentResult();
        }
        catch (ArgumentException e) { return new BadRequestObjectResult(e.Message); }
        catch (InvalidOperationException e) { return new ConflictObjectResult(e.Message); }
    }
}
