using System.Text.Json;
using Approval.Application;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Approval.Api;

// Prototype endpoints: the host must authenticate actors and authorize resource access
// before exposing these operations in production.
[ApiController]
[Route("api/approval-requests")]
public sealed class ApprovalRequestsController(ApprovalRequestService service) : ControllerBase
{
    [HttpPost("workflows/{ruleId:guid}/{version:int}")]
    public Task<IActionResult> Configure(Guid ruleId, int version, RequestWorkflowNodeRow[] nodes) =>
        Execute(async () => { await service.ConfigureWorkflow(ruleId, version, nodes); return NoContent(); });

    [HttpPost]
    public Task<IActionResult> Start([FromBody] JsonElement body) => Execute(async () =>
    {
        var input = body.Deserialize<StartApprovalRequest>(ApprovalJson.CreateOptions())
            ?? throw new ArgumentException("Request required");
        var result = await service.Start(input);
        return CreatedAtAction(nameof(Get), new { id = result.Id }, result);
    });

    [HttpGet("{id:guid}")]
    public Task<IActionResult> Get(Guid id) => Execute(async () => Ok(await service.Get(id)));

    [HttpPost("{id:guid}/commands")]
    public Task<IActionResult> Apply(Guid id, RequestCommand command) =>
        Execute(async () => Ok(await service.Apply(id, command)));

    private async Task<IActionResult> Execute(Func<Task<IActionResult>> action)
    {
        try { return await action(); }
        catch (KeyNotFoundException e) { return NotFound(new { error = e.Message }); }
        catch (DbUpdateConcurrencyException) { return Conflict(new { error = "Concurrent update; reload request" }); }
        catch (InvalidOperationException e) { return Conflict(new { error = e.Message }); }
        catch (ArgumentException e) { return BadRequest(new { error = e.Message }); }
        catch (JsonException e) { return BadRequest(new { error = e.Message }); }
    }
}
