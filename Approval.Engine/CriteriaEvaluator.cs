namespace Approval;

/// <summary>Retains structural diagnostics, including unresolved pinned reference paths.</summary>
public sealed class CriteriaValidationException : ArgumentException
{
    internal CriteriaValidationException(CriteriaStructureValidationResult validation)
        : base(validation.Diagnostics[0].Path + ": " + validation.Diagnostics[0].Message) =>
        Validation = validation;

    public CriteriaStructureValidationResult Validation { get; }
}

/// <summary>
/// One occurrence in the immutable input tree. A comparison retains its field, operator and
/// expected values in Expression. Actual is absent for a missing optional value or a non-leaf.
/// Only an unconditional Entry has a null Expression.
/// </summary>
public sealed record CriteriaNodeResult(string Path, CriteriaTruth Result, CriteriaExpression? Expression, FieldValue? Actual);

public sealed class CriteriaExplanation
{
    internal CriteriaExplanation(CriteriaSchema schema, CriteriaUsage usage, List<CriteriaNodeResult> nodes)
    {
        SchemaCode = schema.Code;
        SchemaVersion = schema.Version;
        Usage = usage;
        Nodes = Array.AsReadOnly(nodes.ToArray());
    }

    public string SchemaCode { get; }
    public int SchemaVersion { get; }
    public CriteriaUsage Usage { get; }
    /// <summary>Left-to-right postorder, with the result of the complete condition last.</summary>
    public IReadOnlyList<CriteriaNodeResult> Nodes { get; }
    public CriteriaTruth Result => Nodes[^1].Result;
}

public sealed class CriteriaEvaluation
{
    internal CriteriaEvaluation(CriteriaExplanation explanation)
    {
        Matched = CriteriaLogic.RequireMatchResult(explanation.Result, explanation);
        Explanation = explanation;
    }

    public bool Matched { get; }
    public CriteriaExplanation Explanation { get; }
}

/// <summary>Shared V2 evaluator. Only a determinate root can return a match decision.</summary>
public static class CriteriaEvaluator
{
    /// <summary>
    /// Revalidate the fields retained in a prepared context. Pass raw values directly
    /// to the dictionary overload to detect keys or nulls discarded by legacy preparation.
    /// </summary>
    public static CriteriaEvaluation Evaluate(CriteriaDefinition definition, CriteriaSchema schema,
        CriteriaUsage usage, ApprovalContext context, CriteriaTraversalLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Code != schema.Code || context.SchemaVersion != schema.Version)
            throw new ArgumentException("Context does not match the consuming schema code and version.", nameof(context));
        return Evaluate(definition, schema, usage, context.Values, limits);
    }

    /// <summary>Bind raw values to this schema. Only omission denotes optional absence.</summary>
    public static CriteriaEvaluation Evaluate(CriteriaDefinition definition, CriteriaSchema schema,
        CriteriaUsage usage, IReadOnlyDictionary<string, FieldValue> values, CriteriaTraversalLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var validation = CriteriaStructureValidator.ValidateV2(definition, schema, usage, limits);
        if (validation.Status != CriteriaValidationStatus.Valid)
            throw new CriteriaValidationException(validation);

        var context = ValidateContext(schema.Snapshot, values);
        var nodes = new List<CriteriaNodeResult>();
        var root = ((CriteriaDefinition.BooleanCriteria)definition).Root;
        if (root is CriteriaRoot.Unconditional)
            nodes.Add(new("$", CriteriaTruth.True, null, null));
        else
            Visit(((CriteriaRoot.Conditional)root).Expression, CriteriaPath.Expression);

        return new CriteriaEvaluation(new CriteriaExplanation(schema, usage, nodes));

        // The validator has bounded every occurrence in this immutable tree. Visit even
        // dominated siblings so the explanation accounts for the complete expression.
        CriteriaTruth Visit(CriteriaExpression expression, string path)
        {
            var actual = expression is CriteriaExpression.Comparison leaf
                ? context.GetValueOrDefault(leaf.FieldKey)
                : null;
            var result = expression switch
            {
                CriteriaExpression.And andGroup => Group(andGroup.Children, path, isAnd: true),
                CriteriaExpression.Or orGroup => Group(orGroup.Children, path, isAnd: false),
                CriteriaExpression.Not negation => CriteriaLogic.Not(Visit(negation.Child, CriteriaPath.Child(path))),
                CriteriaExpression.Comparison comparison => CriteriaComparison.EvaluateValidated(comparison, actual),
                _ => throw new InvalidOperationException("Unexpected expression after V2 validation.")
            };
            nodes.Add(new(path, result, expression, actual));
            return result;
        }

        CriteriaTruth Group(IReadOnlyList<CriteriaExpression> children, string path, bool isAnd)
        {
            var result = Visit(children[0], CriteriaPath.Child(path, 0));
            for (int i = 1; i < children.Count; i++)
            {
                var child = Visit(children[i], CriteriaPath.Child(path, i));
                result = isAnd ? CriteriaLogic.And(result, child) : CriteriaLogic.Or(result, child);
            }
            return result;
        }
    }

    private static Dictionary<string, FieldValue> ValidateContext(Schema schema, IReadOnlyDictionary<string, FieldValue> values)
    {
        // Snapshot once using ordinal keys regardless of the caller's comparer.
        var context = new Dictionary<string, FieldValue>(values, StringComparer.Ordinal);
        foreach (var field in schema.Fields)
        {
            if (context.TryGetValue(field.Key, out var actual) && actual is null)
                throw new ArgumentException("Null context value for " + field.Key, nameof(values));
            CriteriaComparison.ValidateActual(field, actual);
        }

        var unknown = context.Keys.Except(schema.Fields.Select(f => f.Key), StringComparer.Ordinal).FirstOrDefault();
        if (unknown is not null)
            throw new ArgumentException("Unknown context field: " + unknown, nameof(values));
        return context;
    }
}
