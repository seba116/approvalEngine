using Approval.Analysis;
using Approval.Analysis.Z3;
using Approval.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Approval.Authoring;

public static class CriteriaAuthoring
{
    public static IServiceCollection AddCriteriaAuthoring(this IServiceCollection services, IConfiguration configuration) =>
        services.AddCriteriaAnalysis(configuration).AddSingleton<ICriteriaInspector, Inspector>();

    private sealed class Inspector(ContextualCriteriaAnalyzer analyzer) : ICriteriaInspector
    {
        public CriteriaReport Inspect(ResolvedCriteria criteria, ResolvedCriteria? compareWith)
        {
            var schema = criteria.Schema;
            var expression = analyzer.AnalyzeExpression(schema, "Expression", criteria.Definition, criteria.Usage);
            if (compareWith is null) return Report(expression);
            var pair = criteria.Usage == CriteriaUsage.Entry
                ? analyzer.AnalyzeEntry(schema, [new("Expression", 0, criteria.Definition),
                    new("Comparison", 0, compareWith.Definition)])
                : analyzer.AnalyzeDecision(schema, new AnalysisDecision("First Match", DecisionMode.FirstMatch,
                    [new("Expression", criteria.Definition), new("Comparison", compareWith.Definition)], RoutingFallback.Skip));
            return Report(expression, pair);
        }

        public void CheckWorkflow(WorkflowNode root, ResolvedCriteria? entry)
        {
            // Only include facts known to hold on the path into the Decision.
            Visit(root, entry is null ? [] : [new(entry.Definition, CriteriaUsage.Entry, CriteriaTruth.True)]);

            void Visit(WorkflowNode node, CriteriaCondition[] scope)
            {
                if (node.Decision is not { } decision)
                {
                    foreach (var child in node.Subworkflows()) Visit(child, scope);
                    return;
                }
                var report = analyzer.AnalyzeDecision(node, scope);
                if (report.BlocksPublication)
                {
                    var blockers = report.Findings.Where(f => f.Severity == FindingSeverity.BlockPublication)
                        .Select(f => f.Type + " " + f.Subject);
                    throw new ArgumentException($"Cannot publish Decision {node.Id}. " + string.Join(", ", blockers));
                }
                var missed = decision.Branches.Select(b =>
                    new CriteriaCondition(b.Condition.Definition, CriteriaUsage.InFlow, CriteriaTruth.False)).ToArray();
                for (int i = 0; i < missed.Length; i++)
                {
                    var others = decision.Mode == DecisionStrategy.FirstMatch
                        ? missed.Take(i) : missed.Where((_, j) => j != i);
                    Visit(decision.Branches[i].Workflow, [..scope, ..others, missed[i] with { Expected = CriteriaTruth.True }]);
                }
                if (decision.OnNoMatch.Workflow is { } fallback) Visit(fallback, [..scope, ..missed]);
            }
        }

        private static CriteriaReport Report(params SemanticAnalysisReport[] reports) => new(
            reports.Any(r => r.BlocksPublication),
            reports.Select(r => r.IncompleteReason).FirstOrDefault(r => r != SolverReason.None).ToString(),
            reports.SelectMany(r => r.Findings).Select(f => new CriteriaFinding(
                f.Type.ToString(), f.Certainty.ToString(), f.Severity.ToString(), f.Subject, f.Related,
                f.Evidence?.Status.ToString(), f.Evidence?.Reason.ToString(), f.Evidence?.Witness)).ToArray());
    }
}
