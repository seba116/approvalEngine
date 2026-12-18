namespace Approval;

/// <summary>Bind the policy version's minimum to the engine permission frozen at start.
/// An absent binding retains the historical local closure of Alternatives.</summary>
public sealed record CompletionRules
{
    public CompletionRules(int minimumDistinctSignatures = 1, bool allowApprovalWithoutSignatures = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumDistinctSignatures);
        MinimumDistinctSignatures = minimumDistinctSignatures;
        AllowApprovalWithoutSignatures = allowApprovalWithoutSignatures;
    }

    public int MinimumDistinctSignatures { get; }
    public bool AllowApprovalWithoutSignatures { get; }
    public int EffectiveMinimum => Math.Max(MinimumDistinctSignatures, AllowApprovalWithoutSignatures ? 0 : 1);
}

public sealed record AlternativeWinner(string AlternativeId, string BranchId);

/// <summary>Only the allocation which justified approval, excluding other paths and unused events.</summary>
public sealed record CompletionEvidence(CompletionRules Rules, IReadOnlyList<string> Signers,
    IReadOnlyList<AlternativeWinner> Winners, string? AutomaticReason);

public static class Completion
{
    private static readonly CompletionRules Defaults = new();

    // Consume a single valid, disjoint allocation at a time. Never count the whole event stream.
    internal static CompletionEvidence? Validate(HashSet<string> allocation, CompletionRules? rules,
        AlternativeWinner[] winners, bool skippedRoot = false)
    {
        rules ??= Defaults;
        if (allocation.Count < rules.EffectiveMinimum || (allocation.Count == 0) != skippedRoot)
            return null;
        return new(rules, Array.AsReadOnly(allocation.Order(StringComparer.Ordinal).ToArray()),
            Array.AsReadOnly(winners), skippedRoot ? "RootSkipped" : null);
    }

    public static CompletionEvidence? Evaluate(Node expression, HashSet<string> signers,
        IReadOnlyDictionary<string, string[]> groups, CompletionRules? rules = null)
    {
        foreach (var allocation in Engine.Resolve(expression, signers, groups))
            if (Validate(allocation, rules, []) is { } evidence) return evidence;
        return null;
    }
}
