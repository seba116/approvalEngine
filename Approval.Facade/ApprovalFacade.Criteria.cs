using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

public sealed partial class ApprovalFacade
{
    public Task<ActionResult<ICollection<Wire.NamedCriteriaSummary>>> ListNamedCriteriaAsync() =>
        CatalogueResult<ICollection<Wire.NamedCriteriaSummary>>(async () =>
            (await criteria.ListAsync()).Select(Summary<Wire.NamedCriteriaSummary>).ToArray());

    public Task<ActionResult<Wire.NamedCriteriaDetails>> GetNamedCriteriaAsync(Guid id, int version) =>
        CatalogueResult(async () => Details(await criteria.GetAsync(id, version)));

    public Task<ActionResult<Wire.NamedCriteriaDetails>> SaveCriteriaDraftAsync(Wire.CriteriaDraftRequest body) =>
        CatalogueResult(async () =>
        {
            CheckEnvelope(body.AdditionalProperties);
            return Details(await criteria.DraftAsync(body.DefinitionId, body.Name, body.SchemaCode,
                body.SchemaVersion, Document(body.Document)));
        });

    public Task<ActionResult<Wire.NamedCriteriaDetails>> PublishCriteriaAsync(Guid id, int version) =>
        CatalogueResult(async () => Details(await criteria.PublishAsync(id, version)));

    public Task<ActionResult<Wire.CriteriaPermissionsRequest>> GetCriteriaPermissionsAsync(string schemaCode, int schemaVersion) =>
        InlineResult(async () => new Wire.CriteriaPermissionsRequest
        {
            SchemaCode = schemaCode, SchemaVersion = schemaVersion,
            Permissions = (await criteria.GetPermissionsAsync(schemaCode, schemaVersion))
                .ToDictionary(p => p.Key, p => p.Value.ToList(), StringComparer.Ordinal)
        });

    public async Task<IActionResult> SetCriteriaPermissionsAsync(Wire.CriteriaPermissionsRequest body) =>
        await RunCatalogue(async () =>
        {
            CheckEnvelope(body.AdditionalProperties);
            var permissions = body.Permissions.ToDictionary(p => p.Key,
                p => p.Value?.ToArray() ?? throw new ArgumentException("Expected an operator list for each field."),
                StringComparer.Ordinal);
            await criteria.SetPermissionsAsync(body.SchemaCode, body.SchemaVersion, permissions);
            return new NoContentResult();
        });

    public Task<ActionResult<Wire.CriteriaInspection>> AnalyzeCriteriaAsync(Wire.AnalyzeCriteriaRequest body) =>
        InlineResult(async () =>
        {
            CheckEnvelope(body.AdditionalProperties);
            var result = await criteria.AnalyzeAsync(body.SchemaCode, body.SchemaVersion, body.Usage,
                Document(body.Document), body.CompareWith is null ? null : Document(body.CompareWith),
                body.Context is null ? null : Document(body.Context));
            return new Wire.CriteriaInspection
            {
                BlocksPublication = result.Report.BlocksPublication,
                IncompleteReason = result.Report.IncompleteReason,
                Findings = result.Report.Findings.Select(Finding).ToList(),
                Trace = result.Trace.Select(ContractMapper.Trace).ToList(),
                References = result.References.Select(ContractMapper.Reference).ToList()
            };
        });

    private static Wire.CriteriaFinding Finding(App.CriteriaFinding f) => new()
    {
        Kind = f.Kind, Severity = f.Severity, Certainty = f.Certainty, Subject = f.Subject,
        Related = f.Related, Status = f.Status, Reason = f.Reason,
        Witness = f.Witness is null ? null : JsonSerializer.SerializeToElement(f.Witness, ApprovalJson.CreateOptions())
    };

    public Task<ActionResult<Wire.WorkflowInspection>> InspectWorkflowAsync(Wire.InspectWorkflowRequest body) =>
        InlineResult(async () =>
        {
            CheckEnvelope(body.AdditionalProperties);
            var result = await service.InspectWorkflow(body.SchemaCode, body.SchemaVersion,
                body.ExecutionDocument, JsonSerializer.Serialize(body.FlatCriteria ?? []),
                body.Context is null ? null : Document(body.Context));
            var nodes = new List<Wire.WorkflowPreviewNode>();
            if (result.Execution is { } run)
            {
                var conditions = run.Decisions.SelectMany(d => d.Branches).ToDictionary(b => b.Id);
                var routes = run.Decisions.ToDictionary(d => d.Id);
                var fallbacks = run.Fallbacks.ToDictionary(f => f.NodeId);
                foreach (var state in run.States)
                {
                    var route = routes.GetValueOrDefault(state.Id);
                    var fallback = fallbacks.GetValueOrDefault(state.Id);
                    nodes.Add(new()
                    {
                        Id = state.Id, Phase = state.Phase.ToString(), Selection = state.Selection.ToString(),
                        Condition = conditions.TryGetValue(state.Id, out var branch)
                            ? branch.Explanation?.Result.ToString() ?? "NotEvaluated" : null,
                        Decision = route?.Outcome.ToString(), SelectedId = route?.SelectedId,
                        FallbackTrigger = fallback?.Trigger.ToString(), FallbackAction = fallback?.Action.ToString(),
                        FallbackWorkflowId = fallback?.WorkflowId, ErrorCode = state.ErrorCode
                    });
                }
            }
            return new Wire.WorkflowInspection
            {
                BlocksPublication = result.Report.BlocksPublication, IncompleteReason = result.Report.IncompleteReason,
                EffectiveMinimum = result.EffectiveMinimum, Outcome = result.Outcome,
                Feasibility = result.Feasibility?.ToString(), Findings = result.Report.Findings.Select(Finding).ToList(),
                Nodes = nodes
            };
        });

    public Task<ActionResult<Wire.ResolvedCriteria>> ResolveCriteriaAsync(Wire.ResolveCriteriaRequest body) =>
        InlineResult(async () =>
        {
            CheckEnvelope(body.AdditionalProperties);
            var resolved = await criteria.ResolveAsync(body.SchemaCode, body.SchemaVersion, body.Usage, Document(body.Document));
            return new Wire.ResolvedCriteria
            {
                Document = JsonElement.Parse(CriteriaDefinitionJson.Serialize(resolved.Definition)),
                References = resolved.References.Select(ContractMapper.Reference).ToList()
            };
        });

    private async Task<ActionResult<T>> CatalogueResult<T>(Func<Task<T>> operation) =>
        await RunCatalogue(async () => new OkObjectResult(await operation()));

    private static async Task<ActionResult<T>> InlineResult<T>(Func<Task<T>> operation) =>
        await RunCriteria(async () => new OkObjectResult(await operation()));

    private async Task<ActionResult> RunCatalogue(Func<Task<ActionResult>> operation)
    {
        // Catalogue operations always require an authenticated tenant.
        if (!criteria.Secured) return new StatusCodeResult(403);
        return await RunCriteria(operation);
    }

    private static async Task<ActionResult> RunCriteria(Func<Task<ActionResult>> operation)
    {
        // Secure access failures propagate to the refusal audit.
        try { return await operation(); }
        catch (KeyNotFoundException e) { return new NotFoundObjectResult(e.Message); }
        catch (InvalidOperationException e) { return new ConflictObjectResult(e.Message); }
        catch (ArgumentException e) { return new BadRequestObjectResult(e.Message); }
        catch (JsonException e) { return new BadRequestObjectResult(e.Message); }
        catch (OverflowException e) { return new BadRequestObjectResult(e.Message); }
    }

    private static void CheckEnvelope(IDictionary<string, object> additionalProperties)
    {
        if (additionalProperties.Count != 0)
            throw new ArgumentException("Unexpected criteria request property.");
    }

    // Keep duplicate keys and the exact spelling of numeric options for the strict V2 codec.
    private static string Document(object document) =>
        document is JsonElement { ValueKind: JsonValueKind.Object } element
            ? element.GetRawText()
            : throw new ArgumentException("Expected a criteria document object.");

    private static T Summary<T>(App.NamedCriteriaSummary summary) where T : Wire.NamedCriteriaSummary, new() =>
        new()
        {
            DefinitionId = summary.DefinitionId, Version = summary.Version, Name = summary.Name,
            SchemaCode = summary.SchemaCode, SchemaVersion = summary.SchemaVersion, Status = summary.Status,
            MakerPrincipalId = summary.MakerPrincipalId, CheckerPrincipalId = summary.CheckerPrincipalId
        };

    private static Wire.NamedCriteriaDetails Details(App.NamedCriteriaDetails details)
    {
        var result = Summary<Wire.NamedCriteriaDetails>(details.Summary);
        result.Document = JsonElement.Parse(details.Document);
        return result;
    }
}
