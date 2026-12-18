using Approval;
using Approval.Application;
using Xunit;
using static Approval.WorkflowNodeType;
using Op = Approval.BooleanComparisonOperator;

public sealed class CompletionTests
{
    private static readonly Schema Payment = new("PAYMENT", 1, [new("amount", "Amount", FieldKind.Number, [], [])]);
    private static readonly CriteriaSchema Binding = new(Payment, new Dictionary<string, Op[]> { ["amount"] = [Op.Gt] });
    private static readonly Dictionary<string, string[]> Groups = new()
    {
        ["Directors"] = ["D1", "D2", "D3", "D1"], ["Officers"] = ["CFO", "CEO"], ["Risk"] = ["Alice", "Emma"]
    };
    private static readonly ApprovalContext Input = ContextProcessor.PrepareInitial(Payment,
        new Dictionary<string, FieldValue> { ["amount"] = new FieldValue.Number(50) });
    private static WorkflowNode Step(string id, string actor) =>
        new(id, WorkflowNodeType.Approval, new(SignatureNodeType.User, actor));
    private static WorkflowNode Gate(string id, NoMatchAction action = NoMatchAction.Skip, decimal threshold = 50)
    {
        var test = new CriteriaExpression.Comparison("amount", Op.Gt, [new FieldValue.Number(threshold)]);
        var condition = CriteriaResolver.Resolve(new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(test)),
            Binding, CriteriaUsage.InFlow, (_, _) => null);
        return new(id, Decision)
        {
            Decision = new(DecisionStrategy.FirstMatch, [new(condition, Step(id + "-step", "Alice"))], new(action))
        };
    }

    private static WorkflowNode Choice() => new("choice", Alternative, Children: [
        new("officers", Sequence, Children: [Step("finance", "CFO"), Step("executive", "CEO")]),
        new("board", WorkflowNodeType.Approval, new(SignatureNodeType.NOf, "Directors", 3))]);
    private static readonly WorkflowSignature[] Officers = [new("finance", "CFO"), new("executive", "CEO")];
    private static readonly WorkflowSignature[] Directors = [new("board", "D1"), new("board", "D2"), new("board", "D3")];

    [Fact]
    public void DefaultsRequireOneSignatureAndNegativeMinimaAreInvalid()
    {
        var rules = new CompletionRules();
        Assert.False(rules.AllowApprovalWithoutSignatures);
        Assert.Equal(1, rules.MinimumDistinctSignatures);
        Assert.Equal(1, new CompletionRules(allowApprovalWithoutSignatures: true).EffectiveMinimum);
        Assert.Throws<ArgumentOutOfRangeException>(() => new CompletionRules(-1));
        Assert.False(Workflow.IsComplete(Gate("gate"), [], Groups, context: Input));
    }

    [Theory]
    [InlineData(false, 0, 1)]
    [InlineData(false, 1, 1)]
    [InlineData(false, 2, 2)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 1, 1)]
    [InlineData(true, 2, 2)]
    public void EngineFloorAndPolicyMinimumGovernBothSkippedAndSignedRoots(bool allow, int minimum, int effective)
    {
        var rules = new CompletionRules(minimum, allow);
        Assert.Equal(effective, rules.EffectiveMinimum);
        var skipped = Workflow.Evaluate(Gate("optional"), [], Groups, Input, rules: rules);
        Assert.Equal(effective == 0, skipped.IsComplete);
        Assert.Equal(effective == 0, Workflow.CanComplete(Gate("gate"), [], Groups, context: Input, rules: rules));
        var one = Step("one", "Alice");
        Assert.False(Workflow.IsComplete(one, [], Groups, rules: rules));
        Assert.Equal(effective <= 1, Workflow.IsComplete(one, [new("one", "Alice")], Groups, rules: rules));
        Assert.True(Workflow.IsComplete(Choice(), Officers, Groups, rules: rules));
    }

    [Theory]
    [InlineData(WorkflowNodeType.Sequence)]
    [InlineData(WorkflowNodeType.Parallel)]
    [InlineData(WorkflowNodeType.Alternative)]
    public void OnlyAnExplicitCollectiveSkipAllowsAutomaticApprovalWithEvidence(WorkflowNodeType type)
    {
        var rules = new CompletionRules(0, true);
        var root = new WorkflowNode("root", type, Children: [Gate("gate")]);
        var failure = Workflow.Evaluate(root, [], Groups, Input, rules: rules);
        Assert.Equal("MissingCollectiveFallback", failure.ErrorCode);
        Assert.Null(failure.Completion);
        root = root with { OnAllChildrenSkipped = new(NoMatchAction.Skip) };
        var result = Workflow.Evaluate(root, [], Groups, Input, rules: rules);
        Assert.Equal("RootSkipped", result.Completion!.AutomaticReason);
        Assert.Equal(rules, result.Completion.Rules);
        Assert.Empty(result.Completion.Signers);
        Assert.Empty(result.Completion.Winners);
        Assert.Equal(2, result.Fallbacks.Count);
        Assert.False(Workflow.IsComplete(root, [], Groups, new(SignatureNodeType.User, "Alice"), Input, rules));
        Assert.False(Workflow.IsComplete(root, [new("gate-step", "Alice")], Groups, context: Input, rules: rules));
        var fallback = root with { OnAllChildrenSkipped = new(NoMatchAction.Workflow, Step("manual", "Alice")) };
        Assert.False(Workflow.IsComplete(fallback, [], Groups, context: Input, rules: rules));
    }

    [Fact]
    public void ZeroCannotBypassErrorsUnresolvedInputsOrAnActiveRequirement()
    {
        var rules = new CompletionRules(0, true);
        Assert.False(Workflow.IsComplete(Gate("fail", NoMatchAction.Error), [], Groups, context: Input, rules: rules));
        Assert.Throws<ArgumentException>(() => Workflow.Evaluate(Gate("gate"), [], Groups, rules: rules));
        var invalid = new RequestSnapshot("OTHER", 1, Input.Values, [], new());
        Assert.Throws<ArgumentException>(() => Workflow.Evaluate(Gate("gate"), [], Groups, invalid, rules: rules));
        var pending = new WorkflowNode("choice", Alternative, Children: [Gate("skip"), Step("risk", "Alice")]);
        Assert.False(Workflow.IsComplete(pending, [], Groups, context: Input, rules: rules));
        Assert.False(Workflow.IsComplete(new("missing", WorkflowNodeType.Approval, new(SignatureNodeType.AllOf, "unknown")),
            [], Groups, rules: rules));
    }

    [Fact]
    public void ShortPathStaysProvisionalAndCannotBorrowFromLosingDirectors()
    {
        var root = Choice();
        var rules = new CompletionRules(3);
        foreach (var prefix in new[] { Officers, [.. Officers, Directors[0]], [.. Officers, Directors[0], Directors[1]] })
        {
            var pending = Workflow.Evaluate(root, prefix, Groups, rules: rules);
            Assert.Equal(WorkflowPhase.StructurallyComplete, pending.States[0].Phase);
            Assert.Null(pending.Completion);
            Assert.Equal("board", Assert.Single(pending.ActiveSteps).Id);
            Assert.True(Workflow.CanComplete(root, prefix, Groups, rules: rules));
        }
        var approved = Workflow.Restore(root, [.. Officers, .. Directors], Groups, [], rules: rules);
        Assert.Empty(approved.ActiveSteps);
        Assert.Equal(new[] { "D1", "D2", "D3" }, approved.Completion!.Signers);
        Assert.Null(approved.Completion.AutomaticReason);
        Assert.Equal(new AlternativeWinner("choice", "board"), Assert.Single(approved.Completion.Winners));
    }

    [Theory]
    [InlineData(WorkflowNodeType.Sequence)]
    [InlineData(WorkflowNodeType.Parallel)]
    public void AnIndependentRiskSignerCanCompleteTheShortPathGlobally(WorkflowNodeType type)
    {
        var root = new WorkflowNode("flow", type, Children: [Choice(), Step("risk", "Alice")]);
        var rules = new CompletionRules(3);
        Assert.DoesNotContain(Workflow.Evaluate(root, Officers, Groups).ActiveSteps, s => s.Id == "board");
        Assert.Contains(Workflow.ActiveSteps(root, Officers, Groups, rules: rules), s => s.Id == "board");
        var done = Workflow.Evaluate(root, [Directors[0], .. Officers, new("risk", "Alice")], Groups, rules: rules);
        Assert.Equal(new[] { "Alice", "CEO", "CFO" }, done.Completion!.Signers);
        Assert.Equal(new AlternativeWinner("choice", "officers"), Assert.Single(done.Completion.Winners));
        Assert.Equal(WorkflowPhase.Closed, done.States.Single(s => s.Id == "board").Phase);
        Assert.Empty(done.ActiveSteps);
        var conflict = root with { Children = [Choice(), Step("risk", "CFO")] };
        Assert.False(Workflow.IsComplete(conflict, [.. Officers, new("risk", "CFO")], Groups, rules: rules));
    }

    [Fact]
    public void NestedDecisionAndFallbackWinnersUseDirectBranchIds()
    {
        var gate = Gate("gate", threshold: 10);
        var fallback = new WorkflowNode("collective", Sequence, Children: [Gate("skip")])
            { OnAllChildrenSkipped = new(NoMatchAction.Workflow, Step("backup", "Emma")) };
        var inner = new WorkflowNode("inner", Alternative, Children: [gate, fallback]);
        var root = new WorkflowNode("outer", Alternative, Children: [inner, Step("other", "D1")]);
        foreach (var (step, signer, branch) in new[] { ("gate-step", "Alice", "gate"), ("backup", "Emma", "collective") })
        {
            var result = Workflow.Evaluate(root, [new(step, signer)], Groups, Input, rules: new());
            Assert.Equal(new AlternativeWinner[] { new("outer", "inner"), new("inner", branch) }, result.Completion!.Winners);
            Assert.Equal(signer, Assert.Single(result.Completion.Signers));
        }
    }

    [Fact]
    public void FinalExpressionAndOrderStillConstrainTheWinningAllocation()
    {
        var rules = new CompletionRules(3);
        var root = new WorkflowNode("sequence", Sequence, Children: [Choice(), Step("risk", "Alice")]);
        var final = new Node(SignatureNodeType.User, "D1");
        Assert.False(Workflow.IsComplete(root, [.. Officers, new("risk", "Alice")], Groups, final, rules: rules));
        Assert.False(Workflow.CanComplete(root, [.. Officers, new("risk", "Alice")], Groups, final, rules: rules));
        Assert.True(Workflow.CanComplete(root, Officers, Groups, final, rules: rules));
        Assert.True(Workflow.IsComplete(root, [.. Officers, .. Directors, new("risk", "Alice")], Groups, final, rules: rules));
    }

    [Fact]
    public void ProvenInfeasibilityBlocksPublicationWithoutCreatingApproversOrCountingExtraEvents()
    {
        var rules = new CompletionRules(2);
        var one = new Node(SignatureNodeType.NOf, "Risk", 1);
        var root = new WorkflowNode("risk", WorkflowNodeType.Approval, one);
        WorkflowSignature[] excess = [new("risk", "Alice"), new("risk", "Alice"), new("risk", "Emma")];
        Assert.False(Workflow.IsComplete(root, excess, Groups, rules: rules));
        Assert.Empty(Workflow.ActiveSteps(root, excess, Groups, rules: rules));
        Assert.Equal(WorkflowFeasibility.Infeasible, Workflow.Assess(root, [], Groups, rules: rules));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(root, Groups, rules));
        Assert.Throws<ArgumentException>(() => PolicyValidator.Validate(new("One", 1, [], one), Payment, Groups, rules: rules));
        Workflow.Validate(Choice(), Groups, new(3));
        Assert.Throws<ArgumentException>(() => Workflow.Validate(Choice(), Groups, new(4)));
    }

    [Fact]
    public void BudgetExhaustionIsInconclusiveAndTechnicalErrorsStillPropagate()
    {
        // All eight mandatory steps compete for the same actor. Exploring their
        // possible execution orders exhausts the existing 10,000 prefix budget.
        var flow = new WorkflowNode("flow", WorkflowNodeType.Parallel,
            Children: Enumerable.Range(1, 8).Select(i => Step(i.ToString(), "Alice")).ToArray());
        Assert.Equal(WorkflowFeasibility.Undetermined, Workflow.Assess(flow, [], Groups, rules: new()));
        Assert.Throws<InvalidOperationException>(() => Workflow.CanComplete(flow, [], Groups, rules: new()));
        Assert.Throws<ArgumentException>(() => Workflow.Assess(Gate("gate"), [], Groups, rules: new()));
    }

    [Fact]
    public void UnorderedOrAndTiedRulesUseOneQualifyingAllocationPerPolicy()
    {
        var expression = new Node(SignatureNodeType.Or, Children: [
            new(SignatureNodeType.AllOf, "Officers"), new(SignatureNodeType.AllOf, "Directors")]);
        var policy = new Policy("Payment", 1, [], expression);
        var candidate = new RuleCandidate(Guid.NewGuid(), 3, Payment.Code, 1, policy) { MinimumDistinctSignatures = 3 };
        var tie = candidate with { Id = Guid.NewGuid(), Policy = new("Risk", 1, [], new(SignatureNodeType.AllOf, "Risk")),
            MinimumDistinctSignatures = 2 };
        PolicyValidator.Validate(policy, Payment, Groups, rules: candidate.BindCompletion());
        string[] partial = ["CEO", "CFO", "D1", "D1", "Alice"];
        Assert.False(Engine.Evaluate(Input, [candidate, tie], partial, Groups).Approved);
        var result = Engine.Evaluate(Input, [candidate, tie], [.. partial, "D2", "D3"], Groups);
        Assert.True(result.Approved);
        Assert.True(result.Selected[0].Used!.SetEquals(["D1", "D2", "D3"]));
        Assert.Null(result.Selected[1].Used);
    }

    [Fact]
    public void RuleVersionKeepsItsMinimumAcrossSerializationAndLegacyShapesStayUnchanged()
    {
        var legacy = new RuleCandidate(Guid.NewGuid(), 1, Payment.Code, 1, new("Payment", 1, [], null));
        var extended = legacy with { Version = 2, MinimumDistinctSignatures = 3 };
        var options = ApprovalJson.CreateOptions();
        var json = System.Text.Json.JsonSerializer.Serialize(legacy, options);
        Assert.DoesNotContain("minimumDistinctSignatures", json);
        Assert.Null(legacy.BindCompletion(true));
        var roundTrip = System.Text.Json.JsonSerializer.Deserialize<RuleCandidate>(
            System.Text.Json.JsonSerializer.Serialize(extended, options), options)!;
        Assert.Equal(3, roundTrip.BindCompletion()!.EffectiveMinimum);
    }

    private static RequestView Open(WorkflowNode? root, int? minimum, bool allow = false, Node? expression = null)
    {
        var rule = new RuleCandidate(Guid.NewGuid(), 3, Payment.Code, 1, new("Payment", 1, [], expression))
            { MinimumDistinctSignatures = minimum };
        var snapshot = new RequestSnapshot(Payment.Code, 1, Input.Values, [rule], Groups)
            { AllowApprovalWithoutSignatures = allow };
        return new(Guid.NewGuid(), "payment", "1", 1, RequestStatus.Pending, snapshot, [],
            root is null ? [] : [ApprovalRequestService.Qualify(root, rule.Id, rule.Version)]);
    }

    private static string Prefix(RequestView view) =>
        RequestExecution.Prefix(view.Snapshot.Rules[0].Id, view.Snapshot.Rules[0].Version);

    private static RequestCommand Command(RequestView view, string actor, string? step, string action = "sign") =>
        new(Guid.NewGuid(), view.Version, action, actor, step is null ? null : Prefix(view) + step);

    private static RequestView Apply(RequestView view, RequestCommand command)
    {
        var next = RequestExecution.Decide(view, command, true);
        Assert.False(next.IsReplay);
        Assert.Equal(next.Status == RequestStatus.Approved, next.Approval is not null);
        return view with
        {
            Version = view.Version + 1, Status = next.Status,
            Events = [.. view.Events, new(command.CommandId, command.Action, command.Actor, DateTimeOffset.UnixEpoch, command.StepId)]
        };
    }

    [Theory]
    [InlineData(null, true, false)]
    [InlineData(0, false, false)]
    [InlineData(0, true, true)]
    [InlineData(1, true, false)]
    public void StartRequiresBothPermissionsAndRecordsTheExactPolicyVersion(int? minimum, bool allow, bool approved)
    {
        var view = Open(Gate("opt"), minimum, allow);
        RequestExecution.Transition Start() => RequestExecution.Start(view.Snapshot, view.Workflows!);
        if (!approved)
        {
            Assert.Throws<InvalidOperationException>(Start);
            return;
        }
        var start = Start();
        Assert.Equal(RequestStatus.Approved, start.Status);
        Assert.Equal(view.Snapshot.Rules[0].Id, start.Approval!.RuleId);
        Assert.Equal(3, start.Approval.Version);
        Assert.Equal("RootSkipped", start.Approval.Evidence.AutomaticReason);
        Assert.Equal(Prefix(view) + "opt", Assert.Single(start.ActivatedFallbacks).NodeId);
        Assert.Throws<InvalidOperationException>(() =>
            RequestExecution.Decide(view with { Status = start.Status }, Command(view, "Alice", "opt-step", "reject"), true));
    }

    [Fact]
    public void ASelectedRoutingErrorCannotBeHiddenByAutomaticApprovalOnATie()
    {
        var first = Open(Gate("skip"), 0, true);
        var second = Open(Gate("error", NoMatchAction.Error), 0, true);
        var both = first.Snapshot with { Rules = [.. first.Snapshot.Rules, .. second.Snapshot.Rules] };
        var failure = Assert.Throws<InvalidOperationException>(() =>
            RequestExecution.Start(both, [.. first.Workflows!, .. second.Workflows!]));
        Assert.Contains("NoMatch", failure.Message);
    }

    [Theory]
    [InlineData(WorkflowNodeType.Sequence)]
    [InlineData(WorkflowNodeType.Parallel)]
    public void MandatoryAllocationRefusesTheOnlyFutureManagerForRiskWithoutReservingAnyone(WorkflowNodeType type)
    {
        var root = new WorkflowNode("flow", type, Children: [
            new("risk", WorkflowNodeType.Approval, new(SignatureNodeType.NOf, "Risk")),
            Step("manager", "Alice"), Step("finance", "CFO")]);
        var pending = Open(root, 3);
        Assert.Equal(RequestStatus.Pending, RequestExecution.Start(pending.Snapshot, pending.Workflows!).Status);
        var error = Assert.Throws<InvalidOperationException>(() => Apply(pending, Command(pending, "Alice", "risk")));
        Assert.Contains("no feasible completion", error.Message);
        Assert.Empty(pending.Events);
        var risk = Apply(pending, Command(pending, "Emma", "risk"));
        var manager = Apply(risk, Command(risk, "Alice", "manager"));
        var approved = Apply(manager, Command(manager, "CFO", "finance"));
        Assert.Equal(RequestStatus.Approved, approved.Status);
    }

    [Fact]
    public void QualifiedAlternativeRemainsOpenForAValidWinnerOrAnAuthorizedRejection()
    {
        var view = Open(Choice(), 3);
        foreach (var signature in Officers)
            view = Apply(view, Command(view, signature.Signer, signature.StepId));
        Assert.Equal(RequestStatus.InProgress, view.Status);
        Assert.Equal(Prefix(view) + "board", Assert.Single(view.WorkflowStates, s =>
            s.Type == WorkflowNodeType.Approval && s.Phase == WorkflowPhase.Active).Id);
        var reject = Command(view, "D1", "board", "reject");
        Assert.Throws<UnauthorizedAccessException>(() =>
            RequestExecution.Decide(view, Command(view, "CEO", "executive", "reject"), false));
        Assert.Throws<UnauthorizedAccessException>(() => Apply(view, reject with { Actor = "Alice" }));
        Assert.Throws<InvalidOperationException>(() => Apply(view, reject with { ExpectedVersion = 2 }));
        var terminal = Apply(view, reject);
        Assert.Equal(RequestStatus.Rejected, terminal.Status);
        Assert.DoesNotContain(terminal.WorkflowStates, s => s.Phase == WorkflowPhase.Active);
        Assert.True(RequestExecution.Decide(terminal, reject, true).IsReplay);
        Assert.Throws<InvalidOperationException>(() => Apply(terminal, Command(terminal, "D1", "board")));
        Assert.Throws<InvalidOperationException>(() =>
            Apply(terminal with { Status = RequestStatus.InProgress }, Command(terminal, "D1", "board")));

        foreach (var actor in new[] { "D1", "D2" })
        {
            view = Apply(view, Command(view, actor, "board"));
            Assert.Equal(RequestStatus.InProgress, view.Status);
        }
        var result = RequestExecution.Decide(view, Command(view, "D3", "board"), true);
        Assert.Equal(RequestStatus.Approved, result.Status);
        Assert.Equal(Prefix(view) + "board", Assert.Single(result.Approval!.Evidence.Winners).BranchId);
        Assert.Equal(new[] { "D1", "D2", "D3" }, result.Approval.Evidence.Signers);
    }

    [Fact]
    public void UnorderedCommandsCannotCombineShortAndPartialAllocations()
    {
        var view = Open(null, 3, expression: new(SignatureNodeType.Or, Children: [
            new(SignatureNodeType.AllOf, "Officers"), new(SignatureNodeType.AllOf, "Directors")]));
        Assert.Equal(RequestStatus.Pending, RequestExecution.Start(view.Snapshot, view.Workflows!).Status);
        foreach (var actor in new[] { "CFO", "CEO", "D1", "D2" })
        {
            view = Apply(view, Command(view, actor, null));
            Assert.Equal(RequestStatus.InProgress, view.Status);
        }
        var done = RequestExecution.Decide(view, Command(view, "D3", null), true);
        Assert.Equal(new[] { "D1", "D2", "D3" }, done.Approval!.Evidence.Signers);
    }
}
