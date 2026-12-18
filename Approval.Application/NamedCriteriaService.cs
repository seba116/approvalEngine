using System.Text.Json;
using Approval.Application.Security;
using Op = Approval.BooleanComparisonOperator;

namespace Approval.Application;

/// <summary>Tenant-scoped immutable revisions. Each write and its audit event share one transaction.</summary>
public sealed class NamedCriteriaService(IApprovalRepository repository, ApprovalExecutionScope scope, ICriteriaInspector inspector)
{
    public bool Secured => scope.Secured;

    private void Demand(ApprovalPermission permission)
    {
        if (!Secured) throw new UnauthorizedAccessException("Named criteria require a secure tenant.");
        scope.Demand(permission);
    }

    public Task<IReadOnlyList<NamedCriteriaSummary>> ListAsync()
    {
        Demand(ApprovalPermission.ReadPolicy);
        return repository.CriteriaSummariesAsync();
    }

    public async Task<NamedCriteriaDetails> GetAsync(Guid id, int version)
    {
        Demand(ApprovalPermission.ReadPolicy);
        return (await FindAsync(id, version)).Details();
    }

    private async Task<NamedCriteriaRow> FindAsync(Guid id, int version)
    {
        if (id == Guid.Empty || version <= 0)
            throw new ArgumentException("Expected a criteria ID and a positive version.");
        return await repository.Find<NamedCriteriaRow>(id, version)
            ?? throw new KeyNotFoundException("Unknown criteria version.");
    }

    public async Task<IReadOnlyDictionary<string, string[]>> GetPermissionsAsync(string schemaCode, int schemaVersion)
    {
        if (!Secured) return DemoPermissions(await SchemaAsync(schemaCode, schemaVersion));
        Demand(ApprovalPermission.ReadSchema);
        CheckSchemaKey(schemaCode, schemaVersion);
        var row = await repository.Find<CriteriaPermissionsRow>(schemaCode, schemaVersion)
            ?? throw new KeyNotFoundException("No V2 permissions configured for this schema version.");
        return ReadPermissions(row.PermissionsJson);
    }

    // The isolated demo has no catalogue. Inline Decisions use the same fixed
    // V2 operators in Studio and in the saved plan, independently of flat V1.
    internal static Dictionary<string, string[]> DemoPermissions(Schema schema) =>
        schema.Fields.ToDictionary(f => f.Key, f => f.Kind == FieldKind.Boolean
            ? new[] { "EQ", "NE", "IN", "NOT_IN" }
            : ["EQ", "NE", "IN", "NOT_IN", "GT", "GTE", "LT", "LTE", "BETWEEN", "NOT_BETWEEN"]);

    public async Task SetPermissionsAsync(string schemaCode, int schemaVersion,
        IReadOnlyDictionary<string, string[]> permissions)
    {
        Demand(ApprovalPermission.ManageSchema);
        await using var tx = await repository.BeginTransactionAsync();
        var schema = await SchemaAsync(schemaCode, schemaVersion);
        if (await repository.Find<CriteriaPermissionsRow>(schemaCode, schemaVersion) is not null)
            throw new InvalidOperationException("V2 permissions are fixed. Register a new schema version.");

        // Store only the exact allowlist validated for this schema, independently of V1.
        var json = JsonSerializer.Serialize(permissions);
        Bind(schema, json);
        repository.Add(new CriteriaPermissionsRow
        {
            Code = schemaCode, SchemaVersion = schemaVersion, PermissionsJson = json
        });
        await SaveAsync($"Criteria permissions configured: {schemaCode}/{schemaVersion}");
        await tx.CommitAsync();
    }

    public async Task<NamedCriteriaDetails> DraftAsync(Guid? definitionId, string name, string schemaCode,
        int schemaVersion, string document)
    {
        Demand(ApprovalPermission.EditPolicy);
        // The name is returned once per occurrence in a resolution trace.
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256)
            throw new ArgumentException("Expected a nonempty criteria name of at most 256 characters.");
        var fragment = ReadFragment(document);
        await using var tx = await repository.BeginTransactionAsync();
        var schema = await BindAsync(schemaCode, schemaVersion);
        var version = 1;
        if (definitionId.HasValue)
        {
            var history = await repository.CriteriaSummariesAsync(definitionId);
            if (history.Count == 0 || history.Any(v => v.SchemaCode != schemaCode))
                throw new KeyNotFoundException("Unknown criteria definition for this schema.");
            version = checked(history.Max(v => v.Version) + 1);
        }

        var row = new NamedCriteriaRow
        {
            DefinitionId = definitionId ?? Guid.NewGuid(), Version = version, Name = name.Trim(),
            Code = schemaCode, SchemaVersion = schemaVersion, MakerPrincipalId = scope.ActorKey,
            Document = CriteriaDefinitionJson.Serialize(fragment)
        };
        ValidateRevision(row, schema, fragment);
        repository.Add(row);
        await SaveAsync($"Criteria draft created: {row.DefinitionId:D}/{version}");
        await tx.CommitAsync();
        return row.Details();
    }

    public async Task<NamedCriteriaDetails> PublishAsync(Guid id, int version)
    {
        Demand(ApprovalPermission.PublishPolicy);
        await using var tx = await repository.BeginTransactionAsync();
        var row = await FindAsync(id, version);
        scope.DemandPublication(Guid.Parse(row.MakerPrincipalId));
        if (row.CheckerPrincipalId is not null)
            throw new InvalidOperationException("Criteria version is already published.");

        // Recheck stored content and its dependency graph before signing this exact version.
        var resolved = ValidateRevision(row, await BindAsync(row.Code, row.SchemaVersion), ReadFragment(row.Document));
        inspector.Inspect(resolved).RequirePublishable();
        row.CheckerPrincipalId = scope.ActorKey;
        await SaveAsync($"Criteria published: {id:D}/{version}");
        await tx.CommitAsync();
        return row.Details();
    }

    public async Task<ResolvedCriteria> ResolveAsync(string schemaCode, int schemaVersion, string usage, string document)
    {
        scope.Demand(ApprovalPermission.ReadPolicy);
        if (!Secured && usage != "inFlow")
            throw new ArgumentException("Demo supports inline workflow conditions only.");
        var role = usage switch
        {
            "entry" => CriteriaUsage.Entry,
            "inFlow" => CriteriaUsage.InFlow,
            _ => throw new ArgumentException("Unknown criteria usage.")
        };
        var definition = CriteriaDefinitionJson.Deserialize(document);
        await using var tx = await repository.BeginTransactionAsync();
        var schema = await BindAsync(schemaCode, schemaVersion);
        var result = CriteriaResolver.Resolve(definition, schema, role, Published);
        await tx.CommitAsync();
        return result;
    }

    public async Task<CriteriaInspection> AnalyzeAsync(string schemaCode, int schemaVersion, string usage,
        string document, string? compareWith, string? context)
    {
        scope.Demand(ApprovalPermission.ReadSchema);
        scope.Demand(ApprovalPermission.ReadPolicy);
        if (context is not null) scope.Demand(ApprovalPermission.Simulate);
        var resolved = await ResolveAsync(schemaCode, schemaVersion, usage, document);
        var other = compareWith is null ? null : await ResolveAsync(schemaCode, schemaVersion, usage, compareWith);
        CriteriaTrace[] trace = [];
        if (context is not null)
        {
            var options = ApprovalJson.CreateOptions();
            options.AllowDuplicateProperties = false;
            var values = JsonSerializer.Deserialize<Dictionary<string, FieldValue>>(context, options)
                ?? throw new ArgumentException("Expected a test context.");
            CriteriaExplanation explanation;
            try { explanation = resolved.Evaluate(values).Explanation; }
            catch (IndeterminateCriteriaException e) when (e.Explanation is not null)
            {
                // In the editor only, retain the Unknown trace. Execution still throws.
                explanation = e.Explanation;
            }
            trace = CriteriaTrace.From(explanation);
        }
        return new(inspector.Inspect(resolved, other), resolved.References, trace);
    }

    internal static CriteriaDefinition.BooleanCriteria ReadFragment(string document) =>
        CriteriaDefinitionJson.Deserialize(document) is CriteriaDefinition.BooleanCriteria
            { Root: CriteriaRoot.Conditional } fragment ? fragment :
            throw new ArgumentException("A named criterion requires a conditional V2 expression.");

    private static NamedCriteriaVersion VersionOf(NamedCriteriaRow row, CriteriaDefinition.BooleanCriteria fragment) =>
        new(row.DefinitionId, row.Version, row.Code, row.SchemaVersion, row.Name,
            ((CriteriaRoot.Conditional)fragment.Root).Expression);

    private NamedCriteriaVersion? Published(Guid id, int version)
    {
        if (!Secured) throw new ArgumentException("Named criteria require a secure tenant.");
        var row = repository.FindPublishedCriteria(id, version);
        return row is null ? null : VersionOf(row, ReadFragment(row.Document));
    }

    private ResolvedCriteria ValidateRevision(NamedCriteriaRow row, CriteriaSchema schema, CriteriaDefinition.BooleanCriteria fragment)
    {
        // Count the incoming reference too. Entry coverage applies to the consuming tree,
        // so validate the reusable fragment with InFlow semantics.
        var pin = new CriteriaExpression.Reference(row.DefinitionId, row.Version);
        var root = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(pin));
        var expanded = CriteriaResolver.Resolve(root, schema, CriteriaUsage.InFlow,
            (id, version) => id == pin.DefinitionId && version == pin.Version
                ? VersionOf(row, fragment) : Published(id, version));
        // A published fragment must fit the V2 wire budget even when expanded.
        CriteriaDefinitionJson.Serialize(expanded.Definition);
        return expanded;
    }

    private static void CheckSchemaKey(string code, int version)
    {
        if (string.IsNullOrWhiteSpace(code) || version <= 0)
            throw new ArgumentException("A schema code and positive version are required.");
    }

    private async Task<Schema> SchemaAsync(string code, int version)
    {
        CheckSchemaKey(code, version);
        return (await repository.Find<SchemaRow>(code, version))?.ToSchema()
            ?? throw new KeyNotFoundException("Unknown schema version.");
    }

    private async Task<CriteriaSchema> BindAsync(string code, int version)
    {
        var schema = await SchemaAsync(code, version);
        if (!Secured) return Bind(schema, DemoPermissions(schema));
        var permissions = await repository.Find<CriteriaPermissionsRow>(code, version)
            ?? throw new ArgumentException("V2 permissions have not been configured for this schema version.");
        return Bind(schema, permissions.PermissionsJson);
    }

    private static Dictionary<string, string[]> ReadPermissions(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, string[]>>(json) is { Count: > 0 } permissions
            ? permissions : throw new ArgumentException("Explicit field permissions are required.");

    internal static CriteriaSchema Bind(Schema schema, string json) => Bind(schema, ReadPermissions(json));

    private static CriteriaSchema Bind(Schema schema, IReadOnlyDictionary<string, string[]> permissions)
    {
        var fields = schema.Fields.ToDictionary(f => f.Key, StringComparer.Ordinal);
        var allowed = new Dictionary<string, Op[]>(StringComparer.Ordinal);
        foreach (var (key, names) in permissions)
        {
            if (!fields.TryGetValue(key, out var field) || names is not { Length: > 0 } ||
                names.Distinct(StringComparer.Ordinal).Count() != names.Length)
                throw new ArgumentException("Expected a known field with distinct allowed operators.");
            var operators = names.Select(CriteriaDefinitionJson.ReadOperator).ToArray();
            if (field.Kind == FieldKind.Boolean && operators.Any(op => op is not (Op.Eq or Op.Ne or Op.In or Op.NotIn)))
                throw new ArgumentException("Boolean fields do not support ordered comparisons.");
            allowed.Add(key, operators);
        }
        return new CriteriaSchema(schema, allowed);
    }

    private Task SaveAsync(string action)
    {
        repository.Add(new AuditRow { Customer = scope.Customer, Actor = scope.ActorKey, Event = action });
        return repository.SaveChangesAsync();
    }
}
