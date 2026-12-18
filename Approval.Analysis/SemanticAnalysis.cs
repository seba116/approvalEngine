namespace Approval.Analysis;

public enum FindingCertainty { Proven, Potential, NoIssueDetected }
public enum FindingSeverity { Information, Warning, BlockPublication }
public enum FindingType
{
    Contradiction, Tautology, Equivalence, Redundancy, UnreachableScope,
    UnreachableBranch, UnreachablePolicy, IdenticalConditions, Overlap, RepeatedRequirement,
    CoverageGap, UnresolvedRouting, CollectiveGap, MissingDecisionFallback
}

public sealed record AnalysisFinding(FindingType Type, FindingCertainty Certainty,
    FindingSeverity Severity, string Subject, string? Related, SolverResult? Evidence);

public sealed record SemanticAnalysisReport(IReadOnlyList<AnalysisFinding> Findings, SolverReason IncompleteReason)
{
    public bool BlocksPublication => Findings.Any(f => f.Severity == FindingSeverity.BlockPublication);
}

public enum DecisionMode { FirstMatch, ExclusiveMatch }
public enum RoutingFallback { Missing, Workflow, Skip, Error }

public sealed record AnalysisBranch(string Id, CriteriaDefinition Condition, string? RequirementKey = null);
public sealed record AnalysisDecision(string Id, DecisionMode Mode, IReadOnlyList<AnalysisBranch> Branches,
    RoutingFallback OnNoMatch);

public sealed record AnalysisPolicy(string Id, int Priority, CriteriaDefinition Entry);

/// <summary>Known skip behavior of a normal child within the shared analysis context.</summary>
public abstract record CollectiveChild
{
    private CollectiveChild() { }

    public sealed record NeverSkips : CollectiveChild;
    public sealed record Unknown : CollectiveChild;

    /// <summary>All supplied conditions together characterize an explicit Skip for this child.</summary>
    public sealed record SkipsWhen(IReadOnlyList<CriteriaCondition> Conditions) : CollectiveChild;

    /// <summary>Describe a Decision whose matched branch workflows cannot skip.</summary>
    public static CollectiveChild FromDecision(AnalysisDecision decision)
    {
        if (decision.Branches.Count == 0) return new Unknown();
        return decision.OnNoMatch switch
        {
            RoutingFallback.Skip => new SkipsWhen(decision.Branches.Select(b =>
                new CriteriaCondition(b.Condition, CriteriaUsage.InFlow, CriteriaTruth.False)).ToArray()),
            RoutingFallback.Error => new NeverSkips(),
            _ => new Unknown()
        };
    }
}
