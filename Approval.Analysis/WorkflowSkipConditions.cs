namespace Approval.Analysis;

/// <summary>Build a predicate that is True exactly when the child explicitly skips.
/// A null predicate means the workflow cannot skip, regardless of context.</summary>
internal sealed class WorkflowSkipConditions
{
    internal CriteriaSchema? Schema { get; private set; }

    internal CollectiveChild Describe(WorkflowNode node)
    {
        if (Skips(node) is not { } expression) return new CollectiveChild.NeverSkips();
        var definition = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression));
        return new CollectiveChild.SkipsWhen([new(definition, CriteriaUsage.InFlow, CriteriaTruth.True)]);
    }

    private CriteriaExpression? Skips(WorkflowNode node)
    {
        if (node.Type == WorkflowNodeType.Approval) return null;
        if (node.Decision is { } decision) return DecisionSkips(decision);
        if (node.OnAllChildrenSkipped is not { } fallback) return null;
        var conditions = new List<CriteriaExpression>();
        foreach (var child in node.Children!)
        {
            if (Skips(child) is not { } condition) return null;
            conditions.Add(condition);
        }
        return FallbackSkips(fallback, All(conditions));
    }

    private CriteriaExpression? DecisionSkips(WorkflowDecision decision)
    {
        Schema ??= decision.Branches[0].Condition.Schema;
        var tests = decision.Branches.Select(b =>
            ((CriteriaRoot.Conditional)b.Condition.Definition.Root).Expression).ToArray();
        // NOT must be True. An optional field yielding Unknown cannot establish a gap.
        var misses = tests.Select(test => new CriteriaExpression.Not(test)).ToArray();
        var alternatives = new List<CriteriaExpression>();
        for (int i = 0; i < tests.Length; i++)
        {
            if (Skips(decision.Branches[i].Workflow) is not { } skip) continue;
            var selected = new List<CriteriaExpression> { tests[i], skip };
            for (int j = 0; j < tests.Length; j++)
                if (j < i || (j != i && decision.Mode == DecisionStrategy.ExclusiveMatch)) selected.Add(misses[j]);
            alternatives.Add(All(selected));
        }
        if (FallbackSkips(decision.OnNoMatch, All(misses)) is { } noMatch) alternatives.Add(noMatch);
        return alternatives.Count switch
        {
            0 => null,
            1 => alternatives[0],
            _ => new CriteriaExpression.Or(alternatives)
        };
    }

    private CriteriaExpression? FallbackSkips(WorkflowFallback action, CriteriaExpression trigger) =>
        action.Kind switch
        {
            NoMatchAction.Skip => trigger,
            NoMatchAction.Workflow when Skips(action.Workflow!) is { } skip => new CriteriaExpression.And([trigger, skip]),
            _ => null
        };

    private static CriteriaExpression All(IReadOnlyList<CriteriaExpression> conditions) =>
        conditions.Count == 1 ? conditions[0] : new CriteriaExpression.And(conditions);
}
