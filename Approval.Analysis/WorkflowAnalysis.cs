namespace Approval.Analysis;

public sealed partial class ContextualCriteriaAnalyzer
{
    /// <summary>Analyze an already bound tree. Preview and publication must use the
    /// same branch order, access checks, ancestor predicates and fallback scopes.</summary>
    public SemanticAnalysisReport AnalyzeWorkflow(WorkflowNode root, ResolvedCriteria? entry, Criterion[] flat)
    {
        Workflow.Validate(root);
        var schema = FindSchema(root);
        if (schema is null) return new([], SolverReason.None);
        CriteriaCondition[] initial = [];
        if (entry is not null)
            initial = [new(entry.Definition, CriteriaUsage.Entry, CriteriaTruth.True)];
        else if (flat.Length != 0)
        {
            // Only the True region of a validated legacy AND can enter the workflow.
            // Legacy execution itself still goes through Engine.Match.
            schema = schema.ForLegacyAnalysis(flat);
            var leaves = flat.Select(c => new CriteriaExpression.Comparison(c.Key,
                Enum.Parse<BooleanComparisonOperator>(c.Op.ToString()), c.Values));
            var predicate = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(new CriteriaExpression.And(leaves)));
            initial = [new(predicate, CriteriaUsage.Entry, CriteriaTruth.True)];
        }

        using var budget = new CancellationTokenSource(analysis.Timeout);
        var findings = new List<AnalysisFinding>();
        var reason = SolverReason.None;
        Visit(root, initial);
        if (budget.IsCancellationRequested) reason = SolverReason.Timeout;
        return new(findings.AsReadOnly(), reason);

        void Include(SemanticAnalysisReport result)
        {
            if (reason == SolverReason.None) reason = result.IncompleteReason;
            findings.AddRange(result.Findings.Where(f => f.Certainty != FindingCertainty.NoIssueDetected));
        }

        void Visit(WorkflowNode node, CriteriaCondition[] scope)
        {
            if (node.Type == WorkflowNodeType.Approval || budget.IsCancellationRequested) return;
            if (node.Decision is { } decision)
            {
                var definition = Describe(node);
                Include(AnalyzeDecision(schema, definition, scope, budget.Token));
                var conditions = definition.Branches.Select(Branch).ToArray();
                for (int i = 0; i < conditions.Length; i++)
                    Visit(decision.Branches[i].Workflow, [..scope, ..Selected(conditions, definition.Mode, i)]);
                if (decision.OnNoMatch.Workflow is { } fallback)
                    Visit(fallback, [..scope, ..conditions.Select(IsFalse)]);
                return;
            }

            var children = node.Children!;
            var compiler = new WorkflowSkipConditions();
            var skips = children.Select(compiler.Describe).ToArray();
            if (skips.All(c => c is CollectiveChild.SkipsWhen))
            {
                Include(AnalyzeCollectiveGap(schema, node.Id, skips, Fallback(node.OnAllChildrenSkipped), scope, budget.Token));
                if (node.OnAllChildrenSkipped?.Workflow is { } fallback)
                    Visit(fallback, [..scope, ..skips.Cast<CollectiveChild.SkipsWhen>().SelectMany(c => c.Conditions)]);
            }
            if (node.Type == WorkflowNodeType.Parallel)
            {
                var parallel = children.Where(c => c.Decision is not null).Select(Describe).ToArray();
                if (parallel.Length > 1)
                    Include(AnalyzeParallel(schema, parallel, scope, budget.Token));
            }
            foreach (var child in children) Visit(child, scope);
        }

        static CriteriaSchema? FindSchema(WorkflowNode node) =>
            node.Decision?.Branches[0].Condition.Schema ??
            node.Subworkflows().Select(FindSchema).FirstOrDefault(s => s is not null);

        static AnalysisDecision Describe(WorkflowNode node)
        {
            var decision = node.Decision!;
            var mode = decision.Mode == DecisionStrategy.FirstMatch ? DecisionMode.FirstMatch : DecisionMode.ExclusiveMatch;
            return new(node.Id, mode, decision.Branches.Select(b => new AnalysisBranch(b.Workflow.Id,
                b.Condition.Definition, RequirementKey(b.Workflow.Requirement))).ToArray(), Fallback(decision.OnNoMatch));
        }

        static string? RequirementKey(Node? n) => n is null ? null :
            $"{n.Type}:{n.Target?.Length}:{n.Target}:{n.N}[{string.Join(",", (n.Children ?? []).Select(RequirementKey))}]";
    }
}
