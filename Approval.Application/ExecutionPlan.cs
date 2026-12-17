using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Approval.Application.Security;

namespace Approval.Application;

public sealed record ApprovalEngineSettings(bool AllowApprovalWithoutSignatures = false);

internal static class ExecutionJson
{
    private static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = ApprovalJson.CreateOptions();
        options.PropertyNameCaseInsensitive = false;
        options.AllowDuplicateProperties = false;
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.RespectNullableAnnotations = true;
        options.RespectRequiredConstructorParameters = true;
        options.MaxDepth = 128;
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }

    internal static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    internal static T Read<T>(string text) => JsonSerializer.Deserialize<T>(text, Options)
        ?? throw new JsonException("Missing execution document.");
    internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

// Only the definition is supplied by the maker. The server binds the consuming schema,
// operator permissions and every direct/transitive published reference in the same transaction.
internal sealed record ExecutionDefinition(int Version, int MinimumDistinctSignatures = 1, PlanNode? Root = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] JsonElement Entry = default)
{
    [JsonIgnore] public bool HasEntry => Entry.ValueKind != JsonValueKind.Undefined;
}
// Labels belong to the versioned definition. Keep unlabeled plans byte-compatible
// and use only Id to bind workflow steps, signatures and replay evidence.
internal sealed record PlanNode(string Id, WorkflowNodeType Type, Node? Requirement = null,
    PlanNode[]? Children = null, PlanDecision? Decision = null, PlanFallback? OnAllChildrenSkipped = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Label = null);
internal sealed record PlanDecision(DecisionStrategy Mode, PlanBranch[] Branches, PlanFallback OnNoMatch);
internal sealed record PlanBranch(JsonElement Condition, PlanNode Workflow);
internal sealed record PlanFallback(NoMatchAction Kind, PlanNode? Workflow = null);
internal sealed record CriteriaPin(Guid Id, int Version, string Code, int SchemaVersion, string Name, string Document);

internal sealed record ExecutionPlan(ExecutionDefinition Definition, string SchemaHash,
    string? Permissions, CriteriaPin[] References)
{
    internal static async Task<ExecutionPlan> Bind(string document, Schema schema, IApprovalRepository repository,
        ApprovalExecutionScope scope, IReadOnlyDictionary<string, string[]> groups)
    {
        if (Encoding.UTF8.GetByteCount(document) > 1024 * 1024)
            throw new ArgumentException("Execution document exceeds 1 MiB.");
        var definition = ExecutionJson.Read<ExecutionDefinition>(document);
        if (!scope.Secured && definition.HasEntry)
            throw new ArgumentException("Demo supports inline workflow conditions only.");
        string? permissions = null;
        if (definition.Root is not null || definition.HasEntry)
            permissions = scope.Secured
                ? (await repository.Find<CriteriaPermissionsRow>(schema.Code, schema.Version))?.PermissionsJson
                : JsonSerializer.Serialize(NamedCriteriaService.DemoPermissions(schema));
        var pins = new Dictionary<(Guid, int), CriteriaPin>();
        CriteriaPin Lookup(Guid id, int version)
        {
            if (!scope.Secured) throw new ArgumentException("Named criteria require a secure tenant.");
            if (pins.TryGetValue((id, version), out var pin)) return pin;
            var row = repository.FindPublishedCriteria(id, version)
                ?? throw new ArgumentException("Unknown published criteria version.");
            return pins[(id, version)] = new(id, version, row.Code, row.SchemaVersion, row.Name, row.Document);
        }

        var plan = new ExecutionPlan(definition, ExecutionJson.Hash(ExecutionJson.Write(schema)), permissions, []);
        plan.ResolveEntry(schema, Lookup);
        var root = plan.Build(schema, Lookup);
        if (root is not null)
        {
            bool conditional = false;
            int Capacity(WorkflowNode node)
            {
                if (node.Requirement is { } requirement)
                {
                    PolicyValidator.ValidateExpression(requirement, groups);
                    return CapacityOf(requirement);
                }
                conditional |= node.Decision is not null;
                if (node.Decision is not null) return node.Subworkflows().Max(Capacity);
                var normal = node.Type == WorkflowNodeType.Alternative
                    ? node.Children!.Max(Capacity) : node.Children!.Sum(Capacity);
                // A collective fallback replaces every normal child. It never adds their signatures.
                return node.OnAllChildrenSkipped?.Workflow is { } backup ? Math.Max(normal, Capacity(backup)) : normal;
            }
            int CapacityOf(Node node) => node.Type switch
            {
                SignatureNodeType.User => 1,
                SignatureNodeType.NOf => node.N,
                SignatureNodeType.AllOf => groups[node.Target!].Distinct().Count(),
                SignatureNodeType.Or => node.Children!.Max(CapacityOf),
                _ => node.Children!.Sum(CapacityOf)
            };
            var minimum = definition.MinimumDistinctSignatures;
            if (Capacity(root) < minimum)
                throw new ArgumentException("Workflow cannot reach its signature minimum.");
            // Conditional routes are checked against the actual validated input at start.
            if (!conditional)
            {
                Workflow.Validate(root, groups, new(minimum));
                // Preserve the binding of pre-existing unconditional demo drafts.
                if (!scope.Secured) plan = plan with { Permissions = null };
            }
        }
        return plan with { References = pins.Values.ToArray() };
    }

    private static NamedCriteriaVersion Fragment(CriteriaPin pin) =>
        new(pin.Id, pin.Version, pin.Code, pin.SchemaVersion, pin.Name,
            ((CriteriaRoot.Conditional)NamedCriteriaService.ReadFragment(pin.Document).Root).Expression);

    internal ResolvedCriteria? ResolveEntry(Schema schema, Func<Guid, int, CriteriaPin>? lookup = null)
    {
        if (!Definition.HasEntry) return null;
        CheckSchema(schema);
        var binding = NamedCriteriaService.Bind(schema, Permissions ??
            throw new ArgumentException("Boolean Entry requires configured tenant V2 permissions."));
        var pins = References.ToDictionary(p => (p.Id, p.Version));
        return CriteriaResolver.Resolve(CriteriaDefinitionJson.Deserialize(Definition.Entry.GetRawText()),
            binding, CriteriaUsage.Entry, (id, version) =>
                Fragment(lookup?.Invoke(id, version) ?? pins.GetValueOrDefault((id, version))
                    ?? throw new InvalidOperationException("Missing pinned Entry criteria version.")));
    }

    internal WorkflowNode? Restore(Schema schema)
    {
        var versions = References.ToDictionary(p => (p.Id, p.Version));
        return Build(schema, (id, version) => versions.TryGetValue((id, version), out var pin)
            ? pin : throw new InvalidOperationException("Missing pinned criteria version."));
    }

    internal void CheckPublication(Schema schema, Criterion[] flat, ICriteriaInspector? inspector)
    {
        ICriteriaInspector Inspector() => inspector ?? throw new InvalidOperationException("Criteria analysis is unavailable.");
        var entry = ResolveEntry(schema);
        if (Restore(schema) is { } root && (entry is not null || ContainsDecision(root)))
            Inspector().InspectWorkflow(root, entry, flat).RequirePublishable();
        else if (entry is not null) Inspector().Inspect(entry).RequirePublishable();

        static bool ContainsDecision(WorkflowNode node) =>
            node.Decision is not null || node.Subworkflows().Any(ContainsDecision);
    }

    private void CheckSchema(Schema schema)
    {
        if (Definition.Version != 1 || Definition.MinimumDistinctSignatures < 0 ||
            SchemaHash != ExecutionJson.Hash(ExecutionJson.Write(schema)))
            throw new ArgumentException("Invalid execution version, signature minimum or schema binding.");
    }

    private WorkflowNode? Build(Schema schema, Func<Guid, int, CriteriaPin> lookup)
    {
        CheckSchema(schema);
        if (Definition.Root is null) return null;
        CriteriaSchema? binding = null;
        int count = 0;
        var root = Visit(Definition.Root, 0);
        Workflow.Validate(root);
        return root;

        WorkflowNode Visit(PlanNode node, int depth)
        {
            if (node is null || depth > 8 || ++count > 100)
                throw new ArgumentException("Invalid workflow node or tree limits.");
            if (node.Label is { } label && (string.IsNullOrWhiteSpace(label) || label.Length > 80))
                throw new ArgumentException("A step label must contain text and be at most 80 characters.");
            WorkflowFallback Fallback(PlanFallback action) => new(action.Kind,
                action.Workflow is null ? null : Visit(action.Workflow, depth + 1));
            WorkflowDecision? decision = null;
            if (node.Decision is { } d)
            {
                binding ??= NamedCriteriaService.Bind(schema, Permissions ??
                    throw new ArgumentException("Decisions require configured tenant V2 permissions."));
                if (d.Branches.Length is < 1 or > 12 || d.Branches.Any(b => b is null))
                    throw new ArgumentException("Invalid Decision branches.");
                decision = new(d.Mode, d.Branches.Select(b => new DecisionBranch(
                    CriteriaResolver.Resolve(CriteriaDefinitionJson.Deserialize(b.Condition.GetRawText()),
                        binding, CriteriaUsage.InFlow, (id, version) => Fragment(lookup(id, version))),
                    Visit(b.Workflow, depth + 1))), Fallback(d.OnNoMatch));
            }
            return new(node.Id, node.Type, node.Requirement, node.Children?.Select(c => Visit(c, depth + 1)).ToArray())
            {
                Decision = decision,
                OnAllChildrenSkipped = node.OnAllChildrenSkipped is { } skip ? Fallback(skip) : null
            };
        }
    }
}
