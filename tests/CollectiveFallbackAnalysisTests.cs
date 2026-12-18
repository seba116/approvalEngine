using Approval;
using Approval.Analysis;
using Approval.Analysis.Z3;
using Xunit;
using static Approval.CriteriaTruth;
using Op = Approval.BooleanComparisonOperator;

public sealed class CollectiveFallbackAnalysisTests
{
    private static readonly Schema Flags = new("FLAGS", 1, new[] { "a", "b", "c" }.Select(k =>
        new Field(k, k, FieldKind.Boolean, [], [], RequiredInContext: false)).ToArray());
    private static readonly CriteriaSchema Schema = new(Flags,
        Flags.Fields.ToDictionary(f => f.Key, _ => new[] { Op.Eq }));
    private static readonly WorkflowFallback Skip = new(NoMatchAction.Skip);
    private static readonly WorkflowFallback Fail = new(NoMatchAction.Error);

    private static ResolvedCriteria Flag(string key)
    {
        var test = new CriteriaExpression.Comparison(key, Op.Eq, [new FieldValue.Boolean(true)]);
        var tree = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(test));
        return CriteriaResolver.Resolve(tree, Schema, CriteriaUsage.InFlow, (_, _) => null);
    }

    private static WorkflowNode Step(string id) =>
        new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, id));

    private static WorkflowNode Decide(string id, DecisionStrategy strategy, WorkflowFallback fallback,
        params (string Key, WorkflowNode Target)[] branches) => new(id, WorkflowNodeType.Decision)
        {
            Decision = new(strategy, branches.Select(b => new DecisionBranch(Flag(b.Key), b.Target)), fallback)
        };

    private static WorkflowNode Composite(string id, WorkflowFallback? fallback, params WorkflowNode[] children) =>
        new(id, WorkflowNodeType.Parallel, Children: children) { OnAllChildrenSkipped = fallback };

    private static CriteriaCondition FactFor(string key, CriteriaTruth truth) =>
        new(Flag(key).Definition, CriteriaUsage.InFlow, truth);

    private static ContextualCriteriaAnalyzer Analyzer() => new(new CriteriaAnalysisService(new Z3ConstraintSolver()));

    [Theory]
    [InlineData(RoutingFallback.Missing, FindingSeverity.BlockPublication, "MissingCollectiveFallback")]
    [InlineData(RoutingFallback.Workflow, FindingSeverity.Information, null)]
    [InlineData(RoutingFallback.Skip, FindingSeverity.Warning, null)]
    [InlineData(RoutingFallback.Error, FindingSeverity.Warning, "AllChildrenSkipped")]
    public void ProvenCollectiveGapReplaysUnderTheSameContext(RoutingFallback kind, FindingSeverity severity,
        string? error)
    {
        WorkflowFallback? action = kind switch
        {
            RoutingFallback.Workflow => new(NoMatchAction.Workflow, Step("backup")),
            RoutingFallback.Error => Fail,
            RoutingFallback.Skip => Skip,
            _ => null
        };
        var root = Composite("parent", action,
            Decide("first", DecisionStrategy.FirstMatch, Skip, ("a", Step("A"))),
            Decide("second", DecisionStrategy.ExclusiveMatch, Skip, ("b", Step("B"))));
        var report = Analyzer().AnalyzeCollectiveGap(root);
        var gap = Assert.Single(report.Findings);
        Assert.Equal(FindingType.CollectiveGap, gap.Type);
        Assert.Equal(FindingCertainty.Proven, gap.Certainty);
        Assert.Equal(severity, gap.Severity);
        Assert.Equal(kind == RoutingFallback.Missing, report.BlocksPublication);
        var input = ContextProcessor.PrepareInitial(Flags, gap.Evidence!.Witness!);
        var run = Workflow.Evaluate(root, [], new Dictionary<string, string[]>(), input);
        Assert.Equal(error, run.ErrorCode);
        Assert.Equal(2, run.Decisions.Count);
        Assert.All(run.Decisions, d => Assert.Equal(DecisionOutcome.Skip, d.Outcome));
        Assert.Equal(kind == RoutingFallback.Workflow ? "backup" : null, run.ActiveSteps.SingleOrDefault()?.Id);
    }

    [Theory]
    [InlineData(DecisionStrategy.FirstMatch, True, Unknown, False, true)]
    [InlineData(DecisionStrategy.ExclusiveMatch, True, Unknown, False, false)]
    [InlineData(DecisionStrategy.ExclusiveMatch, True, True, False, false)]
    [InlineData(DecisionStrategy.ExclusiveMatch, True, False, False, true)]
    [InlineData(DecisionStrategy.FirstMatch, Unknown, False, False, false)]
    [InlineData(DecisionStrategy.FirstMatch, True, False, True, false)]
    public void NestedSelectionRequiresARealSkipAndRespectsPrecedence(DecisionStrategy mode,
        CriteriaTruth a, CriteriaTruth b, CriteriaTruth c, bool gap)
    {
        var optional = Decide("optional", DecisionStrategy.FirstMatch, Skip, ("c", Step("C")));
        var child = Decide("child", mode, Fail, ("a", optional), ("b", Step("B")));
        var parent = Composite("parent", null, child);
        var report = Analyzer().AnalyzeCollectiveGap(parent, [FactFor("a", a), FactFor("b", b), FactFor("c", c)]);
        Assert.Equal(gap ? FindingCertainty.Proven : FindingCertainty.NoIssueDetected,
            Assert.Single(report.Findings).Certainty);
        Assert.Equal(gap, report.BlocksPublication);
    }

    [Fact]
    public void AWorkflowFallbackMustItselfSkipBeforeTheOuterGapIsProven()
    {
        var backup = Decide("backup", DecisionStrategy.FirstMatch, Skip, ("b", Step("B")));
        var inner = Composite("inner", new(NoMatchAction.Workflow, backup),
            Decide("child", DecisionStrategy.FirstMatch, Skip, ("a", Step("A"))));
        var root = Composite("root", null, inner);
        var analyzer = Analyzer();
        var report = analyzer.AnalyzeCollectiveGap(root);
        var witness = Assert.Single(report.Findings).Evidence!.Witness!;
        var run = Workflow.Evaluate(root, [], new Dictionary<string, string[]>(), ContextProcessor.PrepareInitial(Flags, witness));
        Assert.Equal("MissingCollectiveFallback", run.ErrorCode);
        Assert.True(report.BlocksPublication);
        Assert.Equal(new[] { "child", "inner", "backup" }, run.Fallbacks.Select(f => f.NodeId));
        Assert.Equal(FindingCertainty.NoIssueDetected, Assert.Single(analyzer.AnalyzeCollectiveGap(root,
            [FactFor("b", True)]).Findings).Certainty);
    }

    [Fact]
    public void AFixedApprovalCannotSkipAndAnInterruptedCheckCannotProveCoverage()
    {
        var analyzer = Analyzer();
        var fixedRoot = Composite("fixed", null, Step("required"));
        Assert.Equal(FindingCertainty.NoIssueDetected, Assert.Single(analyzer.AnalyzeCollectiveGap(fixedRoot).Findings).Certainty);
        var optional = Decide("optional", DecisionStrategy.ExclusiveMatch, Skip, ("a", Step("A")));
        var report = analyzer.AnalyzeCollectiveGap(Composite("root", null, optional),
            cancellationToken: new CancellationToken(canceled: true));
        Assert.Equal(FindingCertainty.Potential, Assert.Single(report.Findings).Certainty);
        Assert.Equal(SolverReason.Cancelled, report.IncompleteReason);
        Assert.False(report.BlocksPublication);
    }
}
