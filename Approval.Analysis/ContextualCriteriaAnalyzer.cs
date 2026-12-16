using System.Diagnostics;
using System.Globalization;
using static Approval.CriteriaTruth;

namespace Approval.Analysis;

/// <summary>Evaluate semantic publication findings over a shared schema and known path conditions.</summary>
public sealed partial class ContextualCriteriaAnalyzer(CriteriaAnalysisService analysis)
{
    public SemanticAnalysisReport AnalyzeExpression(CriteriaSchema schema, string id, CriteriaDefinition definition,
        CriteriaUsage usage, IReadOnlyList<CriteriaCondition>? scope = null, CancellationToken cancellationToken = default)
    {
        var run = Start(schema, scope, cancellationToken);
        var condition = new CriteriaCondition(definition, usage, True);
        var match = run.Check([condition]);
        var failure = condition with { ExcludeExpected = true };
        if (match.Status == SolverStatus.Unsatisfiable)
        {
            var otherOutcome = run.Check([failure]);
            if (otherOutcome.Status == SolverStatus.Unsatisfiable)
                run.Add(FindingType.UnreachableScope, id, null, otherOutcome, false, FindingSeverity.Warning);
            else
                run.Add(FindingType.Contradiction, id, null, match, false, FindingSeverity.BlockPublication);
        }
        else
        {
            run.Add(FindingType.Contradiction, id, null, match, false, FindingSeverity.BlockPublication);
        }
        if (match.Status != SolverStatus.Satisfiable) return run.Report();

        run.Add(FindingType.Tautology, id, null, run.Check([failure]), false, FindingSeverity.Warning);
        if (definition is CriteriaDefinition.BooleanCriteria { Root: CriteriaRoot.Conditional root })
        {
            foreach (var (path, expression) in Reductions(root.Expression, "$/expression"))
            {
                if (run.Stopped != SolverReason.None) break;
                var reduced = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression));
                // Removing a child must preserve mandatory Entry coverage.
                if (usage == CriteriaUsage.Entry && CriteriaStructureValidator.ValidateV2(reduced, schema, usage).Status
                    != CriteriaValidationStatus.Valid) continue;
                var difference = run.Difference(condition, condition with { Definition = reduced }, []);
                run.Add(FindingType.Redundancy, id, path, difference, false, FindingSeverity.Warning);
            }
        }
        return run.Report();
    }

    public SemanticAnalysisReport Compare(CriteriaSchema schema, string id, CriteriaDefinition left,
        CriteriaDefinition right, CriteriaUsage usage, IReadOnlyList<CriteriaCondition>? scope = null,
        CancellationToken cancellationToken = default)
    {
        var run = Start(schema, scope, cancellationToken);
        var difference = run.Difference(new(left, usage, True), new(right, usage, True), []);
        run.Add(FindingType.Equivalence, id, null, difference, false, FindingSeverity.Information);
        return run.Report();
    }

    /// <summary>Analyze the exact ordered conditions and resolved pins used by one executable Decision.</summary>
    public SemanticAnalysisReport AnalyzeDecision(WorkflowNode node, IReadOnlyList<CriteriaCondition>? scope = null,
        CancellationToken cancellationToken = default)
    {
        Workflow.Validate(node);
        var decision = node.Decision ?? throw new ArgumentException("Expected a Decision node.", nameof(node));
        var branches = decision.Branches.Select(b => new AnalysisBranch(b.Workflow.Id, b.Condition.Definition)).ToArray();
        var mode = decision.Mode switch
        {
            DecisionStrategy.FirstMatch => DecisionMode.FirstMatch,
            DecisionStrategy.ExclusiveMatch => DecisionMode.ExclusiveMatch,
            _ => throw new ArgumentOutOfRangeException(nameof(node))
        };
        return AnalyzeDecision(decision.Branches[0].Condition.Schema,
            new AnalysisDecision(node.Id, mode, branches, Fallback(decision.OnNoMatch)), scope, cancellationToken);
    }

    public SemanticAnalysisReport AnalyzeDecision(CriteriaSchema schema, AnalysisDecision decision,
        IReadOnlyList<CriteriaCondition>? scope = null, CancellationToken cancellationToken = default)
    {
        var run = Start(schema, scope, cancellationToken);
        if (!ValidDecision(decision, run)) return run.Report();

        var branches = decision.Branches.ToArray();
        var conditions = branches.Select(Branch).ToArray();
        for (int i = 0; i < branches.Length && run.Stopped == SolverReason.None; i++)
        {
            string id = branches[i].Id;
            var selected = Selected(conditions, decision.Mode, i);
            run.Add(FindingType.UnreachableBranch, id, decision.Id, run.Check(selected), false,
                FindingSeverity.BlockPublication);

            var evaluated = decision.Mode == DecisionMode.FirstMatch ? conditions.Take(i).Select(IsFalse) : [];
            run.Add(FindingType.UnresolvedRouting, id, decision.Id, run.Check(evaluated.Append(IsUnknown(conditions[i]))),
                true, FindingSeverity.Warning);

            for (int j = i + 1; j < branches.Length && run.Stopped == SolverReason.None; j++)
            {
                var overlap = run.Check(evaluated.Concat([conditions[i], conditions[j]]));
                run.Add(FindingType.Overlap, id, branches[j].Id, overlap, true,
                    decision.Mode == DecisionMode.FirstMatch ? FindingSeverity.Warning : FindingSeverity.BlockPublication);
                if (overlap.Status == SolverStatus.Satisfiable)
                    run.Add(FindingType.IdenticalConditions, id, branches[j].Id,
                        run.Difference(conditions[i], conditions[j], evaluated), false, FindingSeverity.BlockPublication);
            }
        }
        run.Add(FindingType.CoverageGap, decision.Id, null, run.Check(conditions.Select(IsFalse)), true,
            GapSeverity(decision.OnNoMatch));
        if (decision.OnNoMatch == RoutingFallback.Missing)
            run.MissingFallback(decision.Id);
        return run.Report();
    }

    public SemanticAnalysisReport AnalyzeEntry(CriteriaSchema schema, IReadOnlyList<AnalysisPolicy> policies,
        IReadOnlyList<CriteriaCondition>? scope = null, CancellationToken cancellationToken = default)
    {
        var run = Start(schema, scope, cancellationToken);
        if (!run.CheckCount(policies.Count, "Entry")) return run.Report();
        var entries = policies.ToArray();
        if (!ValidIds(entries.Select(p => p?.Id)) || entries.Any(p => p.Entry is null))
        {
            run.Invalid("Entry");
            return run.Report();
        }

        var conditions = entries.Select(p => new CriteriaCondition(p.Entry, CriteriaUsage.Entry, True)).ToArray();
        for (int i = 0; i < entries.Length && run.Stopped == SolverReason.None; i++)
        {
            int index = i;
            var entry = entries[index];
            var selection = conditions.Select((condition, j) => j == index ? condition :
                entries[j].Priority > entry.Priority ? IsFalse(condition) : IsDeterminate(condition)).ToArray();
            run.Add(FindingType.UnreachablePolicy, entry.Id, null, run.Check(selection), false, FindingSeverity.Warning);
            run.Add(FindingType.UnresolvedRouting, entry.Id, null, run.Check([IsUnknown(conditions[index])]),
                true, FindingSeverity.Warning);
            for (int j = index + 1; j < entries.Length && run.Stopped == SolverReason.None; j++)
            {
                if (entry.Priority != entries[j].Priority) continue;
                var tied = (CriteriaCondition[])selection.Clone();
                tied[j] = conditions[j];
                run.Add(FindingType.Overlap, entry.Id, entries[j].Id, run.Check(tied), true, FindingSeverity.Information);
            }
        }
        run.Add(FindingType.CoverageGap, "Entry", null, run.Check(conditions.Select(IsFalse)), true, FindingSeverity.Warning);
        return run.Report();
    }

    public SemanticAnalysisReport AnalyzeParallel(CriteriaSchema schema, IReadOnlyList<AnalysisDecision> decisions,
        IReadOnlyList<CriteriaCondition>? scope = null, CancellationToken cancellationToken = default)
    {
        var run = Start(schema, scope, cancellationToken);
        if (!run.CheckCount(decisions.Count, "Parallel")) return run.Report();
        if (!ValidIds(decisions.Select(d => d?.Id)))
        {
            run.Invalid("Parallel");
            return run.Report();
        }
        if (decisions.Any(d => !ValidDecision(d, run))) return run.Report();

        var nodes = decisions.Select(d => (
            Decision: d, Branches: d.Branches.ToArray(), Conditions: d.Branches.Select(Branch).ToArray())).ToArray();
        for (int i = 0; i < nodes.Length && run.Stopped == SolverReason.None; i++)
        for (int j = i + 1; j < nodes.Length && run.Stopped == SolverReason.None; j++)
        {
            var left = nodes[i];
            var right = nodes[j];
            for (int a = 0; a < left.Branches.Length && run.Stopped == SolverReason.None; a++)
            for (int b = 0; b < right.Branches.Length && run.Stopped == SolverReason.None; b++)
            {
                var first = left.Branches[a];
                var second = right.Branches[b];
                var query = Selected(left.Conditions, left.Decision.Mode, a)
                    .Concat(Selected(right.Conditions, right.Decision.Mode, b));
                var overlap = run.Check(query);
                string subject = PathSegment(left.Decision.Id) + "/" + PathSegment(first.Id);
                string related = PathSegment(right.Decision.Id) + "/" + PathSegment(second.Id);
                run.Add(FindingType.Overlap, subject, related, overlap, true, FindingSeverity.Information);
                if (first.RequirementKey is not null && first.RequirementKey == second.RequirementKey)
                    run.Add(FindingType.RepeatedRequirement, subject, related, overlap, true, FindingSeverity.Warning);
            }
        }
        return run.Report();
    }

    /// <summary>Check all normal children of one reachable composite under a common context.</summary>
    public SemanticAnalysisReport AnalyzeCollectiveGap(WorkflowNode composite,
        IReadOnlyList<CriteriaCondition>? scope = null, CancellationToken cancellationToken = default)
    {
        Workflow.Validate(composite);
        if (composite.Type is not (WorkflowNodeType.Sequence or WorkflowNodeType.Parallel or WorkflowNodeType.Alternative))
            throw new ArgumentException("Expected a composite workflow node.", nameof(composite));

        var compiler = new WorkflowSkipConditions();
        var children = composite.Children!.Select(compiler.Describe).ToArray();
        // A structurally non-skipping child can rule out a gap without a schema query.
        if (compiler.Schema is null)
            return new([new(FindingType.CollectiveGap, FindingCertainty.NoIssueDetected, FindingSeverity.Information,
                composite.Id, null, SolverResult.Unsatisfiable())], SolverReason.None);
        return AnalyzeCollectiveGap(compiler.Schema, composite.Id, children,
            Fallback(composite.OnAllChildrenSkipped), scope, cancellationToken);
    }

    private static RoutingFallback Fallback(WorkflowFallback? action) => action?.Kind switch
    {
        null => RoutingFallback.Missing,
        NoMatchAction.Workflow => RoutingFallback.Workflow,
        NoMatchAction.Skip => RoutingFallback.Skip,
        NoMatchAction.Error => RoutingFallback.Error,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    public SemanticAnalysisReport AnalyzeCollectiveGap(CriteriaSchema schema, string id,
        IReadOnlyList<CollectiveChild> children, RoutingFallback onAllChildrenSkipped,
        IReadOnlyList<CriteriaCondition>? scope = null, CancellationToken cancellationToken = default)
    {
        var run = Start(schema, scope, cancellationToken);
        if (!run.CheckCount(children.Count, id)) return run.Report();
        if (!Enum.IsDefined(onAllChildrenSkipped)
            || children.Any(c => c is null or CollectiveChild.SkipsWhen { Conditions: null or { Count: 0 } }))
        {
            run.Invalid(id);
            return run.Report();
        }

        SolverResult gap;
        if (children.Any(c => c is CollectiveChild.NeverSkips))
            gap = SolverResult.Unsatisfiable();
        else if (children.All(c => c is CollectiveChild.Unknown))
            gap = SolverResult.Inconclusive(SolverReason.Unsupported);
        else
        {
            var query = children.OfType<CollectiveChild.SkipsWhen>().SelectMany(c => c.Conditions);
            gap = run.Check(query);
            if (gap.Status == SolverStatus.Satisfiable && children.Any(c => c is CollectiveChild.Unknown))
                gap = SolverResult.Inconclusive(SolverReason.Unsupported);
        }
        run.Add(FindingType.CollectiveGap, id, null, gap, true, GapSeverity(onAllChildrenSkipped));
        return run.Report();
    }

    private AnalysisRun Start(CriteriaSchema schema, IReadOnlyList<CriteriaCondition>? scope, CancellationToken cancellationToken) =>
        new(analysis, schema, scope?.Take(65).ToArray() ?? [], cancellationToken);

    private static bool ValidIds(IEnumerable<string?> ids)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return ids.All(id => !string.IsNullOrWhiteSpace(id) && seen.Add(id));
    }

    private static bool ValidDecision(AnalysisDecision decision, AnalysisRun run)
    {
        if (!run.CheckCount(decision.Branches.Count, decision.Id)) return false;
        if (string.IsNullOrWhiteSpace(decision.Id) || !Enum.IsDefined(decision.Mode) || !Enum.IsDefined(decision.OnNoMatch)
            || !ValidIds(decision.Branches.Select(b => b?.Id)) || decision.Branches.Any(b => b.Condition is null))
        {
            run.Invalid(decision.Id);
            return false;
        }
        return true;
    }

    private static IEnumerable<CriteriaCondition> Selected(CriteriaCondition[] branches, DecisionMode mode, int index)
    {
        yield return branches[index];
        int limit = mode == DecisionMode.FirstMatch ? index : branches.Length;
        for (int i = 0; i < limit; i++)
            if (i != index) yield return IsFalse(branches[i]);
    }

    private static CriteriaCondition Branch(AnalysisBranch branch) => new(branch.Condition, CriteriaUsage.InFlow, True);
    private static string PathSegment(string id) =>
        id.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    private static CriteriaCondition IsFalse(CriteriaCondition condition) => condition with { Expected = False };
    private static CriteriaCondition IsUnknown(CriteriaCondition condition) => condition with { Expected = Unknown };
    private static CriteriaCondition IsDeterminate(CriteriaCondition condition) =>
        condition with { Expected = Unknown, ExcludeExpected = true };

    private static FindingSeverity GapSeverity(RoutingFallback fallback) => fallback switch
    {
        RoutingFallback.Missing => FindingSeverity.BlockPublication,
        RoutingFallback.Workflow => FindingSeverity.Information,
        _ => FindingSeverity.Warning
    };

    private static IEnumerable<(string Path, CriteriaExpression Expression)> Reductions(CriteriaExpression node, string path)
    {
        if (node is CriteriaExpression.Not not)
        {
            foreach (var (removed, replacement) in Reductions(not.Child, path + "/child"))
                yield return (removed, new CriteriaExpression.Not(replacement));
            yield break;
        }

        var children = node switch
        {
            CriteriaExpression.And and => and.Children,
            CriteriaExpression.Or or => or.Children,
            _ => null
        };
        if (children is null) yield break;

        CriteriaExpression Group(IEnumerable<CriteriaExpression> variants) => node is CriteriaExpression.And
            ? new CriteriaExpression.And(variants) : new CriteriaExpression.Or(variants);

        for (int i = 0; i < children.Count; i++)
        {
            int index = i;
            string childPath = path + "/children/" + i.ToString(CultureInfo.InvariantCulture);
            if (children.Count > 1)
                yield return (childPath, Group(children.Where((_, j) => j != index)));
            foreach (var (removed, replacement) in Reductions(children[i], childPath))
                yield return (removed, Group(children.Select((child, j) => j == index ? replacement : child)));
        }
    }

    private sealed class AnalysisRun(CriteriaAnalysisService analysis, CriteriaSchema schema,
        CriteriaCondition[] scope, CancellationToken cancellationToken)
    {
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<AnalysisFinding> findings = [];
        private int checks;
        private SolverReason inputLimit;

        public SolverReason Stopped => cancellationToken.IsCancellationRequested ? SolverReason.Cancelled
            : clock.Elapsed >= analysis.Timeout ? SolverReason.Timeout
            : checks >= 512 ? SolverReason.ResourceLimit : inputLimit;

        public SemanticAnalysisReport Report() => new(findings.AsReadOnly(), Stopped);

        public bool CheckCount(int count, string subject)
        {
            if (count is > 0 and <= 64) return true;
            if (count == 0) Invalid(subject);
            else
            {
                inputLimit = SolverReason.ResourceLimit;
                Add(FindingType.UnresolvedRouting, subject, null, SolverResult.Inconclusive(inputLimit), true, FindingSeverity.Warning);
            }
            return false;
        }

        public void Invalid(string subject) =>
            Add(FindingType.UnresolvedRouting, subject, null, SolverResult.Error(SolverReason.InvalidInput), true, FindingSeverity.Warning);

        public void MissingFallback(string subject) => findings.Add(new(FindingType.MissingDecisionFallback,
            FindingCertainty.Proven, FindingSeverity.BlockPublication, subject, null, null));

        public SolverResult Check(IEnumerable<CriteriaCondition> conditions)
        {
            if (Stopped is { } stop && stop != SolverReason.None) return SolverResult.Inconclusive(stop);
            checks++;
            return analysis.Check(schema, scope.Concat(conditions).Take(65).ToArray(), analysis.Timeout - clock.Elapsed,
                cancellationToken);
        }

        public SolverResult Difference(CriteriaCondition left, CriteriaCondition right, IEnumerable<CriteriaCondition> additionalScope)
        {
            SolverResult? uncertain = null;
            foreach (var outcome in Enum.GetValues<CriteriaTruth>())
            {
                var result = Check(additionalScope.Concat([left with { Expected = outcome },
                    right with { Expected = outcome, ExcludeExpected = true }]));
                if (result.Status == SolverStatus.Satisfiable) return result;
                if (result.Status is SolverStatus.Error or SolverStatus.Inconclusive) uncertain ??= result;
            }
            return uncertain ?? SolverResult.Unsatisfiable();
        }

        public void Add(FindingType type, string subject, string? related, SolverResult evidence,
            bool proveWithWitness, FindingSeverity severity)
        {
            var certainty = evidence.Status switch
            {
                SolverStatus.Satisfiable => proveWithWitness ? FindingCertainty.Proven : FindingCertainty.NoIssueDetected,
                SolverStatus.Unsatisfiable => proveWithWitness ? FindingCertainty.NoIssueDetected : FindingCertainty.Proven,
                _ => FindingCertainty.Potential
            };
            var effectiveSeverity = certainty switch
            {
                FindingCertainty.Proven => severity,
                FindingCertainty.Potential => FindingSeverity.Warning,
                _ => FindingSeverity.Information
            };
            findings.Add(new(type, certainty, effectiveSeverity, subject, related, evidence));
        }
    }
}
