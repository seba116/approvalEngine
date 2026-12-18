namespace Approval;

/// <summary>V2 intermediate truth value. An absent optional operand yields Unknown.</summary>
public enum CriteriaTruth
{
    Unknown = 0,
    False = 1,
    True = 2
}

/// <summary>The complete condition still depends on missing information.</summary>
public sealed class IndeterminateCriteriaException : InvalidOperationException
{
    public IndeterminateCriteriaException() : this(null) { }

    internal IndeterminateCriteriaException(CriteriaExplanation? explanation)
        : base("The final criteria result is Unknown and cannot determine a match.") =>
        Explanation = explanation;

    /// <summary>Present when the error comes from evaluating a complete tree.</summary>
    public CriteriaExplanation? Explanation { get; }
}

/// <summary>Strong Kleene operations for V2 Entry and InFlow conditions.</summary>
public static class CriteriaLogic
{
    public static CriteriaTruth Not(CriteriaTruth value) => value switch
    {
        CriteriaTruth.True => CriteriaTruth.False,
        CriteriaTruth.False => CriteriaTruth.True,
        CriteriaTruth.Unknown => CriteriaTruth.Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };

    public static CriteriaTruth And(CriteriaTruth left, CriteriaTruth right)
    {
        CheckOperands(left, right);
        if (left == CriteriaTruth.False || right == CriteriaTruth.False)
            return CriteriaTruth.False;
        return left == CriteriaTruth.True && right == CriteriaTruth.True
            ? CriteriaTruth.True : CriteriaTruth.Unknown;
    }

    public static CriteriaTruth Or(CriteriaTruth left, CriteriaTruth right)
    {
        CheckOperands(left, right);
        if (left == CriteriaTruth.True || right == CriteriaTruth.True)
            return CriteriaTruth.True;
        return left == CriteriaTruth.False && right == CriteriaTruth.False
            ? CriteriaTruth.False : CriteriaTruth.Unknown;
    }

    // Validate both inputs before applying dominance. An invalid value is never
    // an absent optional field and cannot be hidden by a decisive sibling.
    private static void CheckOperands(CriteriaTruth left, CriteriaTruth right)
    {
        if (!Enum.IsDefined(left)) throw new ArgumentOutOfRangeException(nameof(left));
        if (!Enum.IsDefined(right)) throw new ArgumentOutOfRangeException(nameof(right));
    }

    /// <summary>Convert only at the root, after combining all intermediate results.</summary>
    public static bool RequireMatchResult(CriteriaTruth result) => RequireMatchResult(result, null);

    internal static bool RequireMatchResult(CriteriaTruth result, CriteriaExplanation? explanation) => result switch
    {
        CriteriaTruth.True => true,
        CriteriaTruth.False => false,
        CriteriaTruth.Unknown => throw new IndeterminateCriteriaException(explanation),
        _ => throw new ArgumentOutOfRangeException(nameof(result))
    };
}
