using Approval.Api.Generated;
using Approval.Facade;
using Microsoft.AspNetCore.Mvc;
using Wire = Approval.Contracts;

namespace Approval.Api;

[ApiController]
public sealed class ApprovalController(ApprovalFacade facade) : ApprovalControllerBase
{
    ActionResult Respond(Approval.Application.ApprovalResult result) =>
        result.Success ? (result.Value is null ? Ok() : Ok(result.Value)) : BadRequest(result.Error);
    public override async Task<ActionResult<ICollection<Wire.ApprovalSchema>>> ListSchemas() => Respond(await facade.ListSchemas());
    public override async Task<IActionResult> RegisterSchema(Wire.ApprovalSchema body) => Respond(await facade.RegisterSchema(body));
    public override async Task<ActionResult<IDictionary<string, ICollection<string>>>> ListGroups() => Respond(await facade.ListGroups());
    public override async Task<IActionResult> SaveGroup(string id, IEnumerable<string> body) => Respond(await facade.SaveGroup(id, body));
    public override async Task<ActionResult<ICollection<Wire.RuleRow>>> ListRules() => Respond(await facade.ListRules());
    public override async Task<ActionResult<Wire.RuleRow>> SaveDraft(Wire.DraftRequest body) => Respond(await facade.SaveDraft(body));
    public override async Task<IActionResult> PublishDraft(Guid id, int version, Wire.PublishRequest body) => Respond(await facade.PublishDraft(id, version, body));
    public override async Task<ActionResult<Wire.SimulationResult>> SimulateApproval(Wire.SimulationRequest body) => Respond(await facade.SimulateApproval(body));
    public override async Task<ActionResult<ICollection<Wire.TestCaseRow>>> ListTestCases() => Respond(await facade.ListTestCases());
    public override async Task<ActionResult<Wire.TestCaseRow>> SaveTestCase(Wire.BusinessCase body) => Respond(await facade.SaveTestCase(body));
    public override async Task<ActionResult<ICollection<Wire.TestExecutionRow>>> ListTestExecutions() => Respond(await facade.ListTestExecutions());
    public override async Task<ActionResult<ICollection<Wire.TestExecutionRow>>> RunTests(Wire.TestRunRequest body) => Respond(await facade.RunTests(body));
}
