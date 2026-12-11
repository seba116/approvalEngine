using Microsoft.AspNetCore.Mvc;
using NSwag;

namespace Approval.Api;

[ApiController]
public sealed class ContractController : ControllerBase
{
    static readonly string ContractPath = Path.Combine(AppContext.BaseDirectory, "contracts", "approval.openapi.yaml");

    [HttpGet("/openapi.yaml")]
    public IActionResult GetYaml() => PhysicalFile(ContractPath, "application/yaml");

    [HttpGet("/openapi.json")]
    public async Task<ContentResult> GetJson()
    {
        var contract = await OpenApiYamlDocument.FromFileAsync(ContractPath);
        return Content(contract.ToJson(), "application/json");
    }
}
