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

        public CriteriaReport InspectWorkflow(WorkflowNode root, ResolvedCriteria? entry, Criterion[] flat)
        {
            var routing = analyzer.AnalyzeWorkflow(root, entry, flat);
            return entry is null ? Report(routing) :
                Report(analyzer.AnalyzeExpression(entry.Schema, "Entry", entry.Definition, entry.Usage), routing);
        }

        private static CriteriaReport Report(params SemanticAnalysisReport[] reports) => new(
            reports.Any(r => r.BlocksPublication),
            reports.Select(r => r.IncompleteReason).FirstOrDefault(r => r != SolverReason.None).ToString(),
            reports.SelectMany(r => r.Findings).Select(f => new CriteriaFinding(
                f.Type.ToString(), f.Certainty.ToString(), f.Severity.ToString(), f.Subject, f.Related,
                f.Evidence?.Status.ToString(), f.Evidence?.Reason.ToString(), f.Evidence?.Witness)).ToArray());
    }
}
