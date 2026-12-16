namespace Approval;

/// <summary>
/// Safety bounds for new criteria documents. A consumer may configure smaller
/// limits, but never silently truncate a tree or increase the approved bounds.
/// Existing legacy policy execution/storage does not use this object.
/// </summary>
public sealed class CriteriaTraversalLimits
{
    public const int DefaultDepth = 16;
    public const int DefaultNodes = 1024;
    public const int DefaultValues = 4096;

    public CriteriaTraversalLimits(int maxDepth = DefaultDepth, int maxNodes = DefaultNodes, int maxValues = DefaultValues)
    {
        MaxDepth = Bound(maxDepth, DefaultDepth, nameof(maxDepth));
        MaxNodes = Bound(maxNodes, DefaultNodes, nameof(maxNodes));
        MaxValues = Bound(maxValues, DefaultValues, nameof(maxValues));
    }

    public int MaxDepth { get; }
    public int MaxNodes { get; }
    public int MaxValues { get; }

    private static int Bound(int value, int maximum, string name) =>
        value is > 0 && value <= maximum ? value : throw new ArgumentOutOfRangeException(name);
}

/// <summary>Charge each occurrence, including both the reference and the expression it introduces.</summary>
internal sealed class CriteriaTraversalBudget(CriteriaTraversalLimits limits)
{
    private int nodes;
    private int operands;

    public CriteriaDiagnostic? Visit(CriteriaExpression expression, string path, int depth)
    {
        if (depth > limits.MaxDepth)
            return new(CriteriaDiagnosticCode.DepthLimitExceeded, path, null, "Criteria depth limit exceeded.");
        if (++nodes > limits.MaxNodes)
            return new(CriteriaDiagnosticCode.NodeLimitExceeded, path, null, "Criteria node limit exceeded.");
        if (expression is CriteriaExpression.Comparison comparison)
        {
            if (comparison.Values.Count > limits.MaxValues - operands)
                return new(CriteriaDiagnosticCode.OperandLimitExceeded, path, comparison.FieldKey, "Criteria operand limit exceeded.");
            operands += comparison.Values.Count;
        }
        return null;
    }
}
