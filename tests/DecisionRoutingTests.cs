using Approval;
using Approval.Analysis;
using Approval.Analysis.Z3;
using Xunit;
using static Approval.CriteriaTruth;
using static Approval.DecisionStrategy;
using static Approval.WorkflowPhase;
using Op = Approval.BooleanComparisonOperator;

public sealed class DecisionRoutingTests
{
    private static readonly Schema Payment = new("PAYMENT", 2, [
        new("amount", "Amount", FieldKind.Number, [], []),
        new("a", "A", FieldKind.Boolean, [], [], RequiredInContext: false),
        new("b", "B", FieldKind.Boolean, [], [], RequiredInContext: false),
        new("c", "C", FieldKind.Boolean, [], [], RequiredInContext: false)
    ]);
    private static readonly CriteriaSchema Schema = new(Payment, PermissionMap());
    private static Dictionary<string, Op[]> PermissionMap() => new()
    {
        ["amount"] = [Op.Gt, Op.Lt, Op.Lte, Op.Eq], ["a"] = [Op.Eq], ["b"] = [Op.Eq], ["c"] = [Op.Eq]
    };
    private static readonly Dictionary<string, string[]> Groups = new();
    private static readonly WorkflowFallback Skip = new(NoMatchAction.Skip);
    private static readonly WorkflowFallback ErrorFallback = new(NoMatchAction.Error);
    private static WorkflowNode Step(string id, string actor) =>
        new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, actor));
    private static WorkflowNode Decide(string id, DecisionStrategy mode, WorkflowFallback fallback,
        params DecisionBranch[] branches) => new(id, WorkflowNodeType.Decision)
        { Decision = new(mode, branches, fallback) };
    private static CriteriaDefinition.BooleanCriteria Tree(CriteriaExpression expression) =>
        new(new CriteriaRoot.Conditional(expression));
    private static ResolvedCriteria Resolve(CriteriaExpression expression) =>
        CriteriaResolver.Resolve(Tree(expression), Schema, CriteriaUsage.InFlow, (_, _) => null);
    private static CriteriaExpression.Comparison Above(decimal amount) =>
        new("amount", Op.Gt, [new FieldValue.Number(amount)]);
    private static ResolvedCriteria Flag(string key) =>
        Resolve(new CriteriaExpression.Comparison(key, Op.Eq, [new FieldValue.Boolean(true)]));
    private static ApprovalContext Input(decimal amount = 100, params CriteriaTruth[] flags)
    {
        var values = new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(amount) };
        for (int i = 0; i < flags.Length; i++)
            if (flags[i] != Unknown) values["abc"[i].ToString()] = new FieldValue.Boolean(flags[i] == True);
        return ContextProcessor.PrepareInitial(Payment, values);
    }

    [Theory]
    [InlineData(FirstMatch)]
    [InlineData(ExclusiveMatch)]
    public void EveryThreeBranchTruthTableUsesOnlyTheDecisiveConditions(DecisionStrategy mode)
    {
        var root = Decide("D", mode, new(NoMatchAction.Workflow, Step("fallback", "F")),
            new(Flag("a"), Step("a", "A")), new(Flag("b"), Step("b", "B")), new(Flag("c"), Step("c", "C")));
        foreach (var a in Enum.GetValues<CriteriaTruth>())
        foreach (var b in Enum.GetValues<CriteriaTruth>())
        foreach (var c in Enum.GetValues<CriteriaTruth>())
        {
            CriteriaTruth[] flags = [a, b, c];
            int prefix = mode == ExclusiveMatch ? 3 : Math.Min(3, flags.TakeWhile(x => x == False).Count() + 1);
            var evaluated = flags.Take(prefix).ToArray();
            var expected = evaluated.Count(x => x == True) > 1 ? DecisionOutcome.Ambiguous :
                evaluated.Contains(Unknown) ? DecisionOutcome.Unknown :
                evaluated.Contains(True) ? DecisionOutcome.Branch : DecisionOutcome.FallbackWorkflow;
            string? winner = expected switch
            {
                DecisionOutcome.Branch => "abc"[Array.IndexOf(flags, True)].ToString(),
                DecisionOutcome.FallbackWorkflow => "fallback",
                _ => null
            };

            var input = Input(0, flags);
            var run = Workflow.Evaluate(root, [], Groups, input);
            var trace = Assert.Single(run.Decisions);
            Assert.Equal(expected, trace.Outcome);
            Assert.Equal(winner, trace.SelectedId);
            Assert.Equal(evaluated, trace.Branches.Take(prefix).Select(x => x.Explanation!.Result));
            Assert.All(trace.Branches.Skip(prefix), x => Assert.Null(x.Explanation));
            Assert.False(run.IsComplete);
            Assert.Equal(winner is null ? Error : Active, run.States[0].Phase);
            Assert.Equal(winner is not null, Workflow.CanComplete(root, [], Groups, context: input));
            Assert.Equal(winner, run.ActiveSteps.SingleOrDefault()?.Id);
            Assert.All(run.States.Skip(1), state =>
            {
                Assert.Equal(state.Id == winner ? WorkflowSelection.Selected : WorkflowSelection.NotSelected, state.Selection);
                Assert.Equal(state.Id == winner ? Active : Inactive, state.Phase);
            });
        }
    }

    [Fact]
    public void ConfiguredOrderWinsOverIdsAndLaterUnknownWithExactDecimalThreshold()
    {
        var branches = new DecisionBranch[] {
            new(Resolve(Above(50000m)), Step("z", "Manager")),
            new(Resolve(Above(25000m)), Step("a", "Officer")),
            new(Flag("a"), Step("optional", "Audit"))
        };
        var ordered = Decide("D", FirstMatch, ErrorFallback, branches);
        Array.Reverse(branches);
        Assert.Equal("a", Assert.Single(Workflow.Evaluate(ordered, [], Groups, Input(50000)).ActiveSteps).Id);
        var above = Input(50000.000000000000000000000001m);
        var run = Workflow.Evaluate(ordered, [], Groups, above);
        Assert.Equal("z", Assert.Single(run.ActiveSteps).Id);
        Assert.Null(run.Decisions[0].Branches[1].Explanation);
        Assert.False(Workflow.IsComplete(ordered, [new("a", "Officer")], Groups, context: above));
        Assert.True(Workflow.IsComplete(ordered, [new("z", "Manager")], Groups, context: above));
        var reversed = Decide("D", FirstMatch, ErrorFallback, branches);
        Assert.Equal("UnknownCriteria", Workflow.Evaluate(reversed, [], Groups, above).States[0].ErrorCode);
    }

    [Theory]
    [InlineData(FirstMatch)]
    [InlineData(ExclusiveMatch)]
    public void UnknownCannotTriggerSkipOrSelectALaterBranch(DecisionStrategy mode)
    {
        var root = Decide("D", mode, Skip, new(Flag("a"), Step("risk", "Risk")),
            new(Resolve(Above(0)), Step("manager", "Manager")));
        foreach (var input in new[] { Input(-1), Input(1) })
        {
            var run = Workflow.Evaluate(root, [], Groups, input);
            Assert.Equal("UnknownCriteria", run.States[0].ErrorCode);
            Assert.Equal(Unknown, run.Decisions[0].Branches[0].Explanation!.Result);
            Assert.Empty(run.ActiveSteps);
            Assert.DoesNotContain(run.States, s => s.Phase == Skipped);
        }
    }

    [Fact]
    public void OnlyAllFalseUsesExplicitSkipOrErrorAndNeitherCanApprove()
    {
        var branch = new DecisionBranch(Resolve(Above(100)), Step("high", "Director"));
        foreach (var action in new[] { Skip, ErrorFallback })
        {
            var root = Decide("D", ExclusiveMatch, action, branch);
            var run = Workflow.Evaluate(root, [new("high", "Director")], Groups, Input());
            Assert.Equal(False, Assert.Single(run.Decisions[0].Branches).Explanation!.Result);
            Assert.Null(run.Decisions[0].SelectedId);
            Assert.Equal(action == Skip ? Skipped : Error, run.States[0].Phase);
            Assert.Equal(action == Skip ? null : "NoMatch", run.States[0].ErrorCode);
            Assert.Equal(WorkflowSelection.NotSelected, run.States[1].Selection);
            Assert.Empty(run.ActiveSteps);
            Assert.False(run.IsComplete);
        }
    }

    [Fact]
    public void NamedConditionsUsePinnedVersionsAndSharedKleeneSemantics()
    {
        var id = Guid.NewGuid();
        var reference = new CriteriaExpression.Reference(id, 4);
        int reads = 0;
        var condition = CriteriaResolver.Resolve(Tree(new CriteriaExpression.Or([
            new CriteriaExpression.Comparison("a", Op.Eq, [new FieldValue.Boolean(true)]), reference])),
            Schema, CriteriaUsage.InFlow, (key, version) =>
            {
                reads++;
                Assert.Equal((id, 4), (key, version));
                return new(id, 4, Payment.Code, 1, "Large", Above(50));
            });
        var root = Decide("D", ExclusiveMatch, Skip, new DecisionBranch(condition, Step("check", "Alice")));
        var trace = Assert.Single(Workflow.Evaluate(root, [], Groups, Input()).Decisions);
        Assert.Equal(DecisionOutcome.Branch, trace.Outcome);
        var evidence = Assert.Single(trace.Branches);
        Assert.Equal(new[] { Unknown, True, True }, evidence.Explanation!.Nodes.Select(n => n.Result));
        Assert.Equal(4, Assert.Single(evidence.References).Version);
        Assert.True(Workflow.CanComplete(root, [], Groups, context: Input()));
        Assert.Equal(1, reads);
    }

    [Fact]
    public void InvalidContextAndMismatchedSchemaFailBeforeAnySelection()
    {
        var root = Decide("D", FirstMatch, Skip, new DecisionBranch(Flag("a"), Step("check", "Alice")));
        Assert.Throws<ArgumentException>(() => Workflow.Evaluate(root, [], Groups));
        var valid = Input().Values;
        foreach (var bad in new[] { Payment with { Version = 1 }, Payment with { Code = "OTHER" } })
            Assert.Throws<ArgumentException>(() => Workflow.Evaluate(root, [], Groups, ContextProcessor.PrepareInitial(bad, valid)));

        var other = Payment with { Fields = [new("amount", "Amount", FieldKind.String, [], [], false)] };
        var missing = ContextProcessor.PrepareInitial(other, new Dictionary<string, FieldValue>());
        var wrongType = ContextProcessor.PrepareInitial(other,
            new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Text("100") });
        Assert.Throws<ArgumentException>(() => Workflow.Evaluate(root, [], Groups, missing));
        Assert.Throws<ArgumentException>(() => Workflow.Evaluate(root, [], Groups, wrongType));
    }

    [Fact]
    public void FallbackAndBranchContractsAreMandatoryAndMutuallyExclusive()
    {
        var branch = new DecisionBranch(Flag("a"), Step("a", "Alice"));
        var fallback = Step("fallback", "Bob");
        Assert.Throws<ArgumentNullException>(() => new WorkflowDecision(FirstMatch, [branch], null!));
        foreach (var action in new[] { new WorkflowFallback(default),
            new(NoMatchAction.Workflow), new(NoMatchAction.Skip, fallback),
            new(NoMatchAction.Error, fallback), new((NoMatchAction)100) })
            Assert.Throws<ArgumentException>(() => new WorkflowDecision(FirstMatch, [branch], action));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WorkflowDecision((DecisionStrategy)42, [branch], Skip));
        Assert.Throws<ArgumentException>(() => new WorkflowDecision(FirstMatch, [], Skip));
        Assert.Throws<ArgumentException>(() => new WorkflowDecision(FirstMatch, Enumerable.Repeat(branch, 13), Skip));
        var entry = CriteriaResolver.Resolve(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Unconditional()),
            Schema, CriteriaUsage.Entry, (_, _) => null);
        Assert.Throws<ArgumentException>(() => new WorkflowDecision(FirstMatch, [new(entry, fallback)], Skip));
        var root = Decide("D", FirstMatch, Skip, branch);
        Assert.Throws<ArgumentException>(() => Workflow.Validate(root with { Decision = null }));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(root with { Children = [fallback] }));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(root with { Requirement = fallback.Requirement }));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(fallback with { Decision = root.Decision }));
    }

    [Fact]
    public void ValidateIncludesUnselectedAndFallbackTreesInIdentityDepthAndSchemaChecks()
    {
        var branch = new DecisionBranch(Resolve(Above(0)), Step("check", "Alice"));
        WorkflowNode Root(WorkflowNode fallback) =>
            Decide("D", FirstMatch, new(NoMatchAction.Workflow, fallback), branch);
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Root(Step("check", "Bob"))));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Decide("D", FirstMatch, Skip, branch, branch)));
        var deep = Step("leaf", "Bob");
        for (int i = 0; i < 8; i++) deep = Decide("inner" + i, ExclusiveMatch, Skip,
            new DecisionBranch(Flag("a"), deep));
        Workflow.Validate(deep);
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Root(deep)));
        var other = CriteriaResolver.Resolve(Tree(Above(100)), new(Payment with { Version = 3 }, PermissionMap()),
            CriteriaUsage.InFlow, (_, _) => null);
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Root(Decide("nested", FirstMatch, Skip,
            new DecisionBranch(other, Step("other", "Bob"))))));
    }

    [Fact]
    public void RehydratedSchemaMustPreserveDomainsAndPermissionsEvenAtTheSameVersion()
    {
        var first = new DecisionBranch(Flag("a"), Step("primary", "A"));
        WorkflowNode Bound(CriteriaSchema schema)
        {
            var second = CriteriaResolver.Resolve(Tree(Above(50)), schema, CriteriaUsage.InFlow, (_, _) => null);
            return Decide("D", FirstMatch, Skip, first, new(second, Step("second", "B")));
        }

        var same = Bound(new(Payment, PermissionMap()));
        Assert.Equal("second", Assert.Single(Workflow.ActiveSteps(same, [], Groups, Input(100, False))).Id);
        var changed = PermissionMap();
        changed.Remove("b");
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Bound(new(Payment, changed))));
        var different = Payment with { Fields = Payment.Fields.Select(f =>
            f.Key == "c" ? f with { RequiredInContext = true } : f).ToArray() };
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Bound(new(different, PermissionMap()))));
    }

    [Theory]
    [InlineData(NoMatchAction.Workflow, FindingSeverity.Information, DecisionOutcome.FallbackWorkflow)]
    [InlineData(NoMatchAction.Skip, FindingSeverity.Warning, DecisionOutcome.Skip)]
    [InlineData(NoMatchAction.Error, FindingSeverity.Warning, DecisionOutcome.NoMatchError)]
    public void GapWitnessUsesTheConfiguredAction(NoMatchAction action, FindingSeverity severity, DecisionOutcome expected)
    {
        var fallback = new WorkflowFallback(action, action == NoMatchAction.Workflow ? Step("backup", "B") : null);
        var root = Decide("D", ExclusiveMatch, fallback, new DecisionBranch(Resolve(Above(50)), Step("high", "A")));
        var analyzer = new ContextualCriteriaAnalyzer(new CriteriaAnalysisService(new Z3ConstraintSolver()));
        var gap = Assert.Single(analyzer.AnalyzeDecision(root).Findings, f => f.Type == FindingType.CoverageGap);
        Assert.Equal(FindingCertainty.Proven, gap.Certainty);
        Assert.Equal(severity, gap.Severity);
        var input = ContextProcessor.PrepareInitial(Payment, gap.Evidence!.Witness!);
        Assert.Equal(expected, Assert.Single(Workflow.Evaluate(root, [], Groups, input).Decisions).Outcome);
    }

    [Theory]
    [InlineData(FirstMatch)]
    [InlineData(ExclusiveMatch)]
    public void ProvenOverlapWitnessReplaysAgainstTheExecutableDefinition(DecisionStrategy mode)
    {
        var root = Decide("D", mode, Skip,
            new(Resolve(Above(50)), Step("left", "A")),
            new(Resolve(new CriteriaExpression.Comparison("amount", Op.Lt, [new FieldValue.Number(100)])), Step("right", "B")));
        var analyzer = new ContextualCriteriaAnalyzer(new CriteriaAnalysisService(new Z3ConstraintSolver()));
        var report = analyzer.AnalyzeDecision(root);
        var overlap = Assert.Single(report.Findings, f => f.Type == FindingType.Overlap);
        Assert.Equal(FindingCertainty.Proven, overlap.Certainty);
        Assert.Equal(mode == ExclusiveMatch, report.BlocksPublication);
        var input = ContextProcessor.PrepareInitial(Payment, overlap.Evidence!.Witness!);
        var run = Workflow.Evaluate(root, [], Groups, input);
        Assert.Equal(mode == FirstMatch ? DecisionOutcome.Branch : DecisionOutcome.Ambiguous, run.Decisions[0].Outcome);
        Assert.Equal(mode == FirstMatch ? "left" : null, run.Decisions[0].SelectedId);
    }
}
