namespace Approval;

public enum DecisionStrategy { FirstMatch, ExclusiveMatch }
public enum NoMatchAction { Workflow = 1, Skip, Error }

/// <summary>The branch ID is the ID of its subworkflow root. Conditions are bound before execution.</summary>
public sealed record DecisionBranch(ResolvedCriteria Condition, WorkflowNode Workflow);
public sealed record WorkflowFallback(NoMatchAction Kind, WorkflowNode? Workflow = null);

public sealed class WorkflowDecision
{
    public WorkflowDecision(DecisionStrategy mode, IEnumerable<DecisionBranch> branches, WorkflowFallback onNoMatch)
    {
        ArgumentNullException.ThrowIfNull(branches);
        ArgumentNullException.ThrowIfNull(onNoMatch);
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (onNoMatch.Kind is not (NoMatchAction.Workflow or NoMatchAction.Skip or NoMatchAction.Error)
            || (onNoMatch.Kind == NoMatchAction.Workflow) != (onNoMatch.Workflow is not null))
            throw new ArgumentException("An explicit On No Match action with the corresponding payload is required.", nameof(onNoMatch));

        var ordered = branches.Take(13).ToArray();
        if (ordered.Length is 0 or > 12 || ordered.Any(b => b?.Workflow is null || b.Condition?.Usage != CriteriaUsage.InFlow))
            throw new ArgumentException("A Decision requires 1 to 12 branches with resolved In-Flow criteria.", nameof(branches));
        Mode = mode;
        Branches = Array.AsReadOnly(ordered);
        OnNoMatch = onNoMatch;
    }

    public DecisionStrategy Mode { get; }
    public IReadOnlyList<DecisionBranch> Branches { get; }
    public WorkflowFallback OnNoMatch { get; }

    internal IEnumerable<WorkflowNode> Subworkflows()
    {
        foreach (var branch in Branches) yield return branch.Workflow;
        if (OnNoMatch.Workflow is { } fallback) yield return fallback;
    }

    internal DecisionTrace Route(string id, ApprovalContext context)
    {
        var evaluations = new List<BranchEvaluation>();
        string? match = null;
        bool unknown = false, ambiguous = false;
        foreach (var branch in Branches)
        {
            CriteriaExplanation? explanation = null;
            // A later condition cannot affect a First Match once the prefix has a winner or an error.
            if (Mode == DecisionStrategy.ExclusiveMatch || (match is null && !unknown))
            {
                try { explanation = branch.Condition.Evaluate(context).Explanation; }
                catch (IndeterminateCriteriaException error) when (error.Explanation is not null)
                {
                    explanation = error.Explanation;
                }
                if (explanation.Result == CriteriaTruth.Unknown) unknown = true;
                if (explanation.Result == CriteriaTruth.True)
                {
                    if (match is not null) ambiguous = true;
                    match = branch.Workflow.Id;
                }
            }
            evaluations.Add(new(branch.Workflow.Id, explanation, branch.Condition.References));
        }

        DecisionTrace Result(DecisionOutcome outcome, string? selected = null) =>
            new(id, Mode, outcome, selected, evaluations.AsReadOnly());

        if (ambiguous) return Result(DecisionOutcome.Ambiguous);
        if (unknown) return Result(DecisionOutcome.Unknown);
        if (match is not null) return Result(DecisionOutcome.Branch, match);
        return OnNoMatch.Kind switch
        {
            NoMatchAction.Workflow => Result(DecisionOutcome.FallbackWorkflow, OnNoMatch.Workflow!.Id),
            NoMatchAction.Skip => Result(DecisionOutcome.Skip),
            NoMatchAction.Error => Result(DecisionOutcome.NoMatchError),
            _ => throw new InvalidOperationException("Missing On No Match action.")
        };
    }
}

public enum DecisionOutcome { Branch, FallbackWorkflow, Skip, NoMatchError, Ambiguous, Unknown }

/// <summary>A null explanation means the condition was beyond a decisive First Match prefix.</summary>
public sealed record BranchEvaluation(string Id, CriteriaExplanation? Explanation, IReadOnlyList<CriteriaReferenceUse> References);

public sealed record DecisionTrace(string Id, DecisionStrategy Mode, DecisionOutcome Outcome, string? SelectedId,
    IReadOnlyList<BranchEvaluation> Branches);
