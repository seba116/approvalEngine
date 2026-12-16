using Approval;
using Approval.Analysis;
using Approval.Analysis.Z3;
using Xunit;
using static Approval.CriteriaTruth;
using static Approval.CriteriaUsage;
using static Approval.Analysis.FindingCertainty;
using static Approval.Analysis.FindingSeverity;
using static Approval.Analysis.FindingType;
using Op = Approval.BooleanComparisonOperator;

public sealed class SemanticAnalysisTests
{
    private static readonly CriteriaSchema Schema = new(new Schema("PAYMENT", 1, [
        new("amount", "Amount", FieldKind.Number, [], []),
        new("risk", "Risk", FieldKind.Boolean, [], [], RequiredInContext: false)
    ]), new Dictionary<string, Op[]> { ["amount"] = Enum.GetValues<Op>(), ["risk"] = [Op.Eq, Op.Ne] });

    private static readonly CriteriaDefinition Risk = Tree(new CriteriaExpression.Comparison("risk", Op.Eq, [new FieldValue.Boolean(true)]));
    private static readonly CriteriaDefinition Positive = Amount(Op.Gt, 0);
    private static readonly CriteriaDefinition Unconditional = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional());

    private static ContextualCriteriaAnalyzer Analyzer() => new(new CriteriaAnalysisService(new Z3ConstraintSolver()));

    private static CriteriaDefinition Tree(CriteriaExpression expression) =>
        new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(expression));

    private static CriteriaDefinition Amount(Op op, decimal amount) =>
        Tree(new CriteriaExpression.Comparison("amount", op, [new FieldValue.Number(amount)]));

    private static CriteriaExpression Expr(CriteriaDefinition definition) =>
        ((CriteriaRoot.Conditional)((CriteriaDefinition.BooleanCriteria)definition).Root).Expression;

    private static AnalysisFinding Find(SemanticAnalysisReport report, FindingType type, string subject) =>
        Assert.Single(report.Findings, f => f.Type == type && f.Subject == subject);

    private static AnalysisDecision Decide(string id, DecisionMode mode, RoutingFallback fallback,
        params AnalysisBranch[] branches) => new(id, mode, branches, fallback);

    [Fact]
    public void ContradictionTautologyAndRedundancyRespectEntryAndPathScope()
    {
        var analyzer = Analyzer();
        CriteriaCondition[] scope = [new(Amount(Op.Gte, 50), Entry, True), new(Amount(Op.Lte, 70), InFlow, True)];
        var impossible = analyzer.AnalyzeExpression(Schema, "bounded", Amount(Op.Gt, 80), InFlow, scope);
        Assert.True(impossible.BlocksPublication);
        Assert.Equal(BlockPublication, Find(impossible, Contradiction, "bounded").Severity);

        var always = analyzer.AnalyzeExpression(Schema, "threshold", Amount(Op.Gte, 40), InFlow, scope);
        Assert.Equal(Proven, Find(always, Tautology, "threshold").Certainty);
        Assert.False(always.BlocksPublication);

        var condition = Tree(new CriteriaExpression.And([Expr(Amount(Op.Gt, 55)), Expr(Amount(Op.Gt, 45))]));
        var report = analyzer.AnalyzeExpression(Schema, "both", condition, InFlow, scope);
        Assert.Equal(NoIssueDetected, Find(report, Tautology, "both").Certainty);
        Assert.Equal("$/expression/children/1", Assert.Single(report.Findings, f =>
            f.Type == Redundancy && f.Certainty == Proven).Related);
        Assert.Equal(SolverReason.None, report.IncompleteReason);
    }

    [Fact]
    public void EmptyScopeIsReportedWithoutCallingAnExpressionTautological()
    {
        var report = Analyzer().AnalyzeExpression(Schema, "scope", Positive, InFlow,
            [new(Positive, Entry, True), new(Positive, InFlow, False)]);
        Assert.Equal(Proven, Find(report, UnreachableScope, "scope").Certainty);
        Assert.DoesNotContain(report.Findings, f => f.Type is Tautology or Contradiction);
    }

    [Fact]
    public void EquivalenceComparesUnknownAsASeparateOutcome()
    {
        var analyzer = Analyzer();
        var excludedMiddle = Tree(new CriteriaExpression.Or([Expr(Risk), new CriteriaExpression.Not(Expr(Risk))]));
        var always = Amount(Op.Gte, decimal.MinValue);
        var finding = Find(analyzer.Compare(Schema, "optional", excludedMiddle, always, InFlow), Equivalence, "optional");
        Assert.Equal(NoIssueDetected, finding.Certainty);
        Assert.DoesNotContain("risk", finding.Evidence!.Witness!.Keys);
        Assert.Equal(Proven, Find(analyzer.Compare(Schema, "fixed", excludedMiddle, always, InFlow,
            [new(Risk, InFlow, Unknown) { ExcludeExpected = true }]), Equivalence, "fixed").Certainty);
        Assert.Equal(NoIssueDetected, Find(analyzer.AnalyzeExpression(Schema, "optional", excludedMiddle, InFlow),
            Tautology, "optional").Certainty);
    }

    [Theory]
    [InlineData(DecisionMode.FirstMatch, Warning)]
    [InlineData(DecisionMode.ExclusiveMatch, BlockPublication)]
    public void LocalOverlapIsAWarningOrBlockerDependingOnDecisionMode(DecisionMode mode, FindingSeverity severity)
    {
        var a = Amount(Op.Gt, 100m);
        var b = Amount(Op.Lt, 200m);
        var decision = Decide("D", mode, RoutingFallback.Workflow, new("a", a), new("b", b));
        var report = Analyzer().AnalyzeDecision(Schema, decision);
        var overlap = Find(report, Overlap, "a");
        Assert.Equal(Proven, overlap.Certainty);
        Assert.Equal(severity, overlap.Severity);
        Assert.True(CriteriaEvaluator.Evaluate(a, Schema, InFlow, overlap.Evidence!.Witness!).Matched);
        Assert.True(CriteriaEvaluator.Evaluate(b, Schema, InFlow, overlap.Evidence.Witness!).Matched);
        Assert.Equal(NoIssueDetected, Find(report, UnreachableBranch, "b").Certainty);
    }

    [Fact]
    public void FirstMatchUsesFalsePredecessorsForReachabilityAndOverlap()
    {
        var top = Amount(Op.Gt, 10m);
        var report = Analyzer().AnalyzeDecision(Schema, Decide("D", DecisionMode.FirstMatch, RoutingFallback.Skip,
            new("top", top), new("middle", Amount(Op.Gt, 20m)), new("last", Amount(Op.Gt, 30m))));
        Assert.Equal(BlockPublication, Find(report, UnreachableBranch, "middle").Severity);
        Assert.Equal(NoIssueDetected, Find(report, Overlap, "middle").Certainty);

        var scoped = Analyzer().AnalyzeDecision(Schema, Decide("nested", DecisionMode.FirstMatch, RoutingFallback.Skip,
            new AnalysisBranch("next", Amount(Op.Gt, 20m))), [new(top, InFlow, False)]);
        Assert.Equal(Proven, Find(scoped, UnreachableBranch, "next").Certainty);
    }

    [Fact]
    public void IdenticalDecisionConditionsBlockEvenForFirstMatch()
    {
        var doubleNot = Tree(new CriteriaExpression.Not(new CriteriaExpression.Not(Expr(Risk))));
        var report = Analyzer().AnalyzeDecision(Schema, Decide("D", DecisionMode.FirstMatch, RoutingFallback.Skip,
            new("original", Risk), new("copy", doubleNot)));
        Assert.Equal(BlockPublication, Find(report, IdenticalConditions, "original").Severity);
        Assert.Equal(BlockPublication, Find(report, UnreachableBranch, "copy").Severity);
    }

    [Fact]
    public void EarlierUnknownBlocksFirstMatchWithoutCreatingAGap()
    {
        var report = Analyzer().AnalyzeDecision(Schema, Decide("D", DecisionMode.FirstMatch, RoutingFallback.Error,
            new("risk", Risk), new("later", Positive)), [new(Risk, InFlow, Unknown), new(Positive, Entry, True)]);
        Assert.Equal(Proven, Find(report, UnresolvedRouting, "risk").Certainty);
        Assert.Equal(Proven, Find(report, UnreachableBranch, "later").Certainty);
        Assert.Equal(NoIssueDetected, Find(report, CoverageGap, "D").Certainty);

        var laterUnknown = Analyzer().AnalyzeDecision(Schema, Decide("D", DecisionMode.FirstMatch, RoutingFallback.Error,
            new("first", Positive), new("risk", Risk)), [new(Positive, Entry, True)]);
        Assert.Equal(NoIssueDetected, Find(laterUnknown, UnresolvedRouting, "risk").Certainty);
    }

    [Fact]
    public void EntryPriorityPreservesTiesAndNeedsDeterminatePolicyResults()
    {
        var analyzer = Analyzer();
        var report = analyzer.AnalyzeEntry(Schema, [
            new("above", 20, Positive), new("tie", 20, Positive), new("below", 10, Positive)]);
        Assert.Equal(Proven, Find(report, Overlap, "above").Certainty);
        Assert.Equal(Information, Find(report, Overlap, "above").Severity);
        Assert.Equal(NoIssueDetected, Find(report, UnreachablePolicy, "tie").Certainty);
        Assert.Equal(Proven, Find(report, UnreachablePolicy, "below").Certainty);

        var unknown = analyzer.AnalyzeEntry(Schema, [new("top", 20, Positive), new("risk", 10, Risk)],
            [new(Risk, InFlow, Unknown)]);
        Assert.Equal(Proven, Find(unknown, UnreachablePolicy, "top").Certainty);
        Assert.Equal(Proven, Find(unknown, UnresolvedRouting, "risk").Certainty);
    }

    [Fact]
    public void ParallelOverlapIsAllowedAndWarnsAboutMatchingRequirementKeys()
    {
        var a = Decide("D1", DecisionMode.ExclusiveMatch, RoutingFallback.Skip,
            new AnalysisBranch("manager", Amount(Op.Gt, 50_000), "manager"));
        var b = Decide("D2", DecisionMode.ExclusiveMatch, RoutingFallback.Skip,
            new AnalysisBranch("director", Amount(Op.Gt, 100_000), "director"));
        var report = Analyzer().AnalyzeParallel(Schema, [a, b]);
        Assert.Equal(Information, Find(report, Overlap, "D1/manager").Severity);
        Assert.Equal(Proven, Find(report, Overlap, "D1/manager").Certainty);
        Assert.False(report.BlocksPublication);
        Assert.DoesNotContain(report.Findings, f => f.Type == RepeatedRequirement);

        var repeated = b with { Branches = [b.Branches[0] with { RequirementKey = "manager" }] };
        Assert.Equal(Warning, Find(Analyzer().AnalyzeParallel(Schema, [a, repeated]), RepeatedRequirement,
            "D1/manager").Severity);

        var ordered = b with
        {
            Mode = DecisionMode.FirstMatch,
            Branches = [new("earlier", Amount(Op.Gt, 90_000)), b.Branches[0]]
        };
        var results = Analyzer().AnalyzeParallel(Schema, [a, ordered]);
        Assert.Equal(NoIssueDetected, Assert.Single(results.Findings, f => f.Related == "D2/director").Certainty);
    }

    [Theory]
    [InlineData(RoutingFallback.Missing, BlockPublication)]
    [InlineData(RoutingFallback.Workflow, Information)]
    [InlineData(RoutingFallback.Skip, Warning)]
    [InlineData(RoutingFallback.Error, Warning)]
    public void CollectiveGapRequiresEveryChildToExplicitlySkip(RoutingFallback fallback, FindingSeverity severity)
    {
        var manager = Decide("M", DecisionMode.FirstMatch, RoutingFallback.Skip, new AnalysisBranch("a", Amount(Op.Gt, 50_000)));
        var director = Decide("D", DecisionMode.FirstMatch, RoutingFallback.Skip, new AnalysisBranch("b", Amount(Op.Gt, 100_000)));
        CollectiveChild[] children = [CollectiveChild.FromDecision(manager), CollectiveChild.FromDecision(director)];
        var gap = Find(Analyzer().AnalyzeCollectiveGap(Schema, "P", children, fallback), CollectiveGap, "P");
        Assert.Equal(Proven, gap.Certainty);
        Assert.Equal(severity, gap.Severity);
        Assert.True(Assert.IsType<FieldValue.Number>(gap.Evidence!.Witness!["amount"]).Value <= 50_000m);

        var covered = Analyzer().AnalyzeCollectiveGap(Schema, "P", children, fallback,
            [new(Amount(Op.Gt, 50_000), Entry, True)]);
        Assert.Equal(NoIssueDetected, Find(covered, CollectiveGap, "P").Certainty);
        var nonSkipping = CollectiveChild.FromDecision(director with { OnNoMatch = RoutingFallback.Error });
        Assert.Equal(NoIssueDetected, Find(Analyzer().AnalyzeCollectiveGap(Schema, "P", [children[0], nonSkipping], fallback),
            CollectiveGap, "P").Certainty);
    }

    [Fact]
    public void UnknownRoutingAndUnmodeledChildrenDoNotProveCollectiveGap()
    {
        var risk = Decide("D", DecisionMode.FirstMatch, RoutingFallback.Skip, new AnalysisBranch("risk", Risk));
        var child = CollectiveChild.FromDecision(risk);
        var report = Analyzer().AnalyzeCollectiveGap(Schema, "P", [child], RoutingFallback.Missing,
            [new(Risk, InFlow, Unknown)]);
        Assert.Equal(NoIssueDetected, Find(report, CollectiveGap, "P").Certainty);
        var potential = Find(Analyzer().AnalyzeCollectiveGap(Schema, "P", [child, new CollectiveChild.Unknown()],
            RoutingFallback.Missing), CollectiveGap, "P");
        Assert.Equal(Potential, potential.Certainty);
        Assert.Equal(SolverReason.Unsupported, potential.Evidence!.Reason);
    }

    [Fact]
    public void DecisionRequiresAnExplicitFallbackEvenWhenCovered()
    {
        var decision = Decide("D", DecisionMode.FirstMatch, RoutingFallback.Missing,
            new AnalysisBranch("a", Amount(Op.Gte, decimal.MinValue)));
        var report = Analyzer().AnalyzeDecision(Schema, decision);
        Assert.Equal(NoIssueDetected, Find(report, CoverageGap, "D").Certainty);
        Assert.Equal(BlockPublication, Find(report, MissingDecisionFallback, "D").Severity);
    }

    [Theory]
    [InlineData(SolverReason.Timeout)]
    [InlineData(SolverReason.Unsupported)]
    [InlineData(SolverReason.AdapterFailure)]
    public void IncompleteProofsOnlyWarnAndExposeTheirReason(SolverReason reason)
    {
        var analyzer = new ContextualCriteriaAnalyzer(new CriteriaAnalysisService(new InconclusiveSolver(reason)));
        var decision = Decide("D", DecisionMode.ExclusiveMatch, RoutingFallback.Error,
            new("a", Positive), new("b", Risk));
        var report = analyzer.AnalyzeDecision(Schema, decision);
        Assert.False(report.BlocksPublication);
        Assert.All(report.Findings, f =>
        {
            Assert.Equal(Potential, f.Certainty);
            Assert.Equal(Warning, f.Severity);
            Assert.Equal(reason, f.Evidence!.Reason);
            Assert.Null(f.Evidence.Witness);
        });
    }

    [Fact]
    public void CancellationMarksTheReportIncomplete()
    {
        var decision = Decide("D", DecisionMode.FirstMatch, RoutingFallback.Error, new AnalysisBranch("a", Positive));
        var report = Analyzer().AnalyzeDecision(Schema, decision, cancellationToken: new CancellationToken(true));
        Assert.Equal(SolverReason.Cancelled, report.IncompleteReason);
        Assert.False(report.BlocksPublication);
        Assert.All(report.Findings, f => Assert.Equal(Potential, f.Certainty));
    }

    private sealed class InconclusiveSolver(SolverReason reason) : IConstraintSolver
    {
        public SolverResult Solve(ConstraintProblem problem, TimeSpan timeout, CancellationToken cancellationToken) =>
            reason == SolverReason.AdapterFailure ? SolverResult.Error(reason) : SolverResult.Inconclusive(reason);
    }
}
