namespace Approval;

/// <summary>One immutable published expression and the schema version it was authored against.</summary>
public sealed record NamedCriteriaVersion(Guid DefinitionId, int Version, string SchemaCode, int SchemaVersion,
    string Name, CriteriaExpression Expression);

/// <summary>A pinned occurrence at the path of its replacement in the expanded expression.</summary>
public sealed record CriteriaReferenceUse(string Path, Guid DefinitionId, int Version, int SchemaVersion, string Name);

public sealed class CriteriaResolutionException : ArgumentException
{
    internal CriteriaResolutionException(string path, CriteriaExpression.Reference reference, string message)
        : base($"{path}: {message} ({reference.DefinitionId}, version {reference.Version}).")
    {
        Path = path;
        DefinitionId = reference.DefinitionId;
        Version = reference.Version;
    }

    public string Path { get; }
    public Guid DefinitionId { get; }
    public int Version { get; }
}

/// <summary>A fully expanded tree bound to the consuming schema. Evaluation needs no further lookups.</summary>
public sealed class ResolvedCriteria
{
    private readonly CriteriaSchema schema;
    private readonly CriteriaUsage usage;
    private readonly CriteriaTraversalLimits limits;

    internal ResolvedCriteria(CriteriaDefinition.BooleanCriteria definition, CriteriaSchema schema,
        CriteriaUsage usage, CriteriaTraversalLimits limits, IEnumerable<CriteriaReferenceUse> references)
    {
        Definition = definition;
        this.schema = schema;
        this.usage = usage;
        this.limits = limits;
        References = Array.AsReadOnly(references.ToArray());
    }

    public CriteriaDefinition.BooleanCriteria Definition { get; }
    /// <summary>Preorder, including repeated uses. Consecutive aliases can share an expanded path.</summary>
    public IReadOnlyList<CriteriaReferenceUse> References { get; }

    public CriteriaEvaluation Evaluate(IReadOnlyDictionary<string, FieldValue> values) =>
        CriteriaEvaluator.Evaluate(Definition, schema, usage, values, limits);

    public CriteriaEvaluation Evaluate(ApprovalContext context) =>
        CriteriaEvaluator.Evaluate(Definition, schema, usage, context, limits);
}

public static class CriteriaResolver
{
    /// <summary>
    /// The caller scopes lookup to published versions visible to this consumer. Each exact pin
    /// is read once per call, but every occurrence counts towards the shared expansion limits.
    /// </summary>
    public static ResolvedCriteria Resolve(CriteriaDefinition definition, CriteriaSchema schema, CriteriaUsage usage,
        Func<Guid, int, NamedCriteriaVersion?> lookup, CriteriaTraversalLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        limits ??= new CriteriaTraversalLimits();
        var validation = CriteriaStructureValidator.ValidateV2(definition, schema, usage, limits);
        if (validation.Status == CriteriaValidationStatus.Invalid)
            throw new CriteriaValidationException(validation);
        var tree = (CriteriaDefinition.BooleanCriteria)definition;
        if (validation.Status == CriteriaValidationStatus.Valid)
            return new(tree, schema, usage, limits, []);

        var budget = new CriteriaTraversalBudget(limits);
        var versions = new Dictionary<(Guid, int), NamedCriteriaVersion>();
        var active = new HashSet<(Guid, int)>();
        var uses = new List<CriteriaReferenceUse>();
        var root = (CriteriaRoot.Conditional)tree.Root;
        var expression = Expand(root.Expression, CriteriaPath.Expression, 1);
        var expanded = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression));

        // A named fragment may supply only part of Entry coverage, or occur under NOT.
        // Validate the entire composition against the exact consumer after substitution.
        validation = CriteriaStructureValidator.ValidateV2(expanded, schema, usage, limits);
        if (validation.Status != CriteriaValidationStatus.Valid)
            throw new CriteriaValidationException(validation);
        return new(expanded, schema, usage, limits, uses);

        CriteriaExpression Expand(CriteriaExpression node, string path, int depth)
        {
            if (budget.Visit(node, path, depth) is { } exceeded)
                throw new CriteriaValidationException(new(CriteriaValidationStatus.Invalid, [exceeded]));
            return node switch
            {
                CriteriaExpression.And group => new CriteriaExpression.And(Children(group.Children, path, depth)),
                CriteriaExpression.Or group => new CriteriaExpression.Or(Children(group.Children, path, depth)),
                CriteriaExpression.Not negation => new CriteriaExpression.Not(
                    Expand(negation.Child, CriteriaPath.Child(path), depth + 1)),
                CriteriaExpression.Reference reference => Substitute(reference, path, depth),
                CriteriaExpression.Comparison => node,
                _ => throw new InvalidOperationException("Unknown criteria expression.")
            };
        }

        IEnumerable<CriteriaExpression> Children(IReadOnlyList<CriteriaExpression> children, string path, int depth)
        {
            for (int i = 0; i < children.Count; i++)
                yield return Expand(children[i], CriteriaPath.Child(path, i), depth + 1);
        }

        CriteriaExpression Substitute(CriteriaExpression.Reference reference, string path, int depth)
        {
            var pin = (reference.DefinitionId, reference.Version);
            if (!active.Add(pin))
                throw new CriteriaResolutionException(path, reference, "Named criteria reference cycle");
            if (!versions.TryGetValue(pin, out var named))
            {
                named = lookup(pin.DefinitionId, pin.Version)
                    ?? throw new CriteriaResolutionException(path, reference, "Published criteria version not found");
                if (named.DefinitionId != pin.DefinitionId || named.Version != pin.Version)
                    throw new CriteriaResolutionException(path, reference, "Lookup returned a different criteria version");
                if (named.SchemaCode != schema.Code)
                    throw new CriteriaResolutionException(path, reference, "Criteria schema code does not match the consumer");
                if (named.SchemaVersion < 1 || string.IsNullOrWhiteSpace(named.Name) || named.Expression is null)
                    throw new CriteriaResolutionException(path, reference, "Malformed named criteria version");
                versions.Add(pin, named);
            }
            uses.Add(new(path, pin.DefinitionId, pin.Version, named.SchemaVersion, named.Name));
            var replacement = Expand(named.Expression, path, depth + 1);
            active.Remove(pin);
            return replacement;
        }
    }
}
