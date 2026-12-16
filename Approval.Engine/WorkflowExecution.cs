namespace Approval;

public enum FallbackTrigger { NoMatch, AllChildrenSkipped }

/// <summary>One activation per qualified owner within the frozen request execution.</summary>
public sealed record FallbackActivation(string NodeId, FallbackTrigger Trigger, NoMatchAction Action, string? WorkflowId);

public sealed record WorkflowExecution(IReadOnlyList<WorkflowNodeState> States,
    IReadOnlyList<WorkflowNode> ActiveSteps, IReadOnlyList<DecisionTrace> Decisions, CompletionEvidence? Completion)
{
    public bool IsComplete => Completion is not null;
    public string? ErrorCode => States[0].ErrorCode;
    public IReadOnlyList<FallbackActivation> Fallbacks { get; internal init; } = [];

    /// <summary>Only newly reached actions may be emitted by an accepted transition.
    /// Previous activations must still agree, including after reconstruction.</summary>
    public IReadOnlyList<FallbackActivation> FallbacksSince(IReadOnlyList<FallbackActivation> previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (previous.Count == 0) return Fallbacks;
        var pending = Fallbacks.ToDictionary(f => f.NodeId, StringComparer.Ordinal);
        foreach (var recorded in previous)
            if (string.IsNullOrWhiteSpace(recorded?.NodeId) ||
                !pending.Remove(recorded.NodeId, out var current) || recorded != current)
                throw new InvalidOperationException("Fallback history conflicts with the frozen workflow.");
        return Array.AsReadOnly(Fallbacks.Where(f => pending.ContainsKey(f.NodeId)).ToArray());
    }
}

public static partial class Workflow
{
    /// <summary>Reconstruct a committed execution without issuing any new fallback.
    /// The caller supplies the pinned tree, initial context, membership and committed history.</summary>
    public static WorkflowExecution Restore(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, IReadOnlyList<FallbackActivation> recordedFallbacks,
        IWorkflowContext? context = null, Node? finalRequirement = null, bool closed = false,
        CompletionRules? rules = null)
    {
        var restored = Evaluate(root, history, groups, context, finalRequirement, closed, rules);
        if (restored.FallbacksSince(recordedFallbacks).Count != 0)
            throw new InvalidOperationException("Fallback history is incomplete for this execution.");
        return restored;
    }

    // Only completed, selected subtrees participate in the existing signature allocator.
    private readonly record struct Subtree(WorkflowNodeState State, WorkflowNode? Completed = null);

    // One immutable context per evaluation or feasibility search. Hypothetical prefixes
    // can reach later Decisions but never change the outcome of an earlier one.
    private sealed class Execution
    {
        private readonly WorkflowNode root;
        private readonly IReadOnlyDictionary<string, string[]> groups;
        private readonly ApprovalContext? context;
        private readonly CompletionRules? rules;
        private readonly Dictionary<string, DecisionTrace> routes = new(StringComparer.Ordinal);

        internal Execution(WorkflowNode root, IReadOnlyDictionary<string, string[]> groups, IWorkflowContext? input,
            CompletionRules? rules)
        {
            this.root = root;
            this.groups = groups;
            this.rules = rules;
            if (ValidateTree(root) is not { } schema) return;
            if (input is null || input.Code != schema.Code || input.SchemaVersion != schema.Version)
                throw new ArgumentException("A Decision requires the exact consuming schema and initial context.", nameof(input));
            context = ContextProcessor.PrepareInitial(schema.Snapshot, input.Values);
        }

        internal WorkflowExecution Evaluate(IReadOnlyList<WorkflowSignature> history, Node? finalRequirement, bool closed)
        {
            var states = new List<WorkflowNodeState>();
            var approvals = new List<(int Index, WorkflowNode Step)>();
            var decisions = new List<DecisionTrace>();
            var fallbacks = new List<FallbackActivation>();
            var completion = Complete(Visit(root, enter: true));
            if (closed || completion is not null) CloseOpen(0);
            var active = approvals.Where(a => states[a.Index].Phase == WorkflowPhase.Active)
                .Select(a => a.Step).ToArray();
            return new(states.AsReadOnly(), Array.AsReadOnly(active), decisions.AsReadOnly(), completion)
            {
                Fallbacks = fallbacks.AsReadOnly()
            };

            CompletionEvidence? Complete(Subtree tree)
            {
                if (tree.State.Phase == WorkflowPhase.Skipped && finalRequirement is null && history.Count == 0)
                    return Completion.Validate([], rules, [], skippedRoot: true);
                if (tree.Completed is null) return null;
                foreach (var allocation in Resolve(tree.Completed, history, groups))
                {
                    if (finalRequirement is not null && !Engine.Resolve(finalRequirement, allocation.Users, groups).Any())
                        continue;
                    if (Completion.Validate(allocation.Users, rules, allocation.Winners) is { } proof)
                        return proof;
                }
                return null;
            }

            void CloseOpen(int start)
            {
                for (int i = start; i < states.Count; i++)
                    if (states[i].Phase == WorkflowPhase.Active) states[i] = states[i].Close();
            }

            Subtree Visit(WorkflowNode node, bool enter, WorkflowSelection selection = WorkflowSelection.NotApplicable)
            {
                var state = WorkflowNodeState.Initial(node, selection != WorkflowSelection.NotApplicable);
                if (selection is WorkflowSelection.Selected or WorkflowSelection.NotSelected)
                    state = state.Select(selection == WorkflowSelection.Selected);
                int index = states.Count;
                states.Add(state);
                if (!enter)
                {
                    foreach (var child in node.Subworkflows())
                    {
                        bool conditional = node.Decision is not null || ReferenceEquals(child, node.OnAllChildrenSkipped?.Workflow);
                        Visit(child, false, conditional ? WorkflowSelection.AwaitingSelection : WorkflowSelection.NotApplicable);
                    }
                    return new(state);
                }

                state = state.Activate();
                Subtree result;
                if (node.Type == WorkflowNodeType.Approval)
                {
                    if (Resolve(node, history, groups).Any()) result = new(state.CompleteStructure(), node);
                    else
                    {
                        approvals.Add((index, node));
                        result = new(state);
                    }
                }
                else result = node.Decision is { } decision
                    ? VisitDecision(state, decision)
                    : VisitComposite(state, node);

                // Legacy versions close siblings locally. Extended versions defer closure
                // through every ancestor until a complete allocation wins at the root.
                if (result.State.Phase == WorkflowPhase.Error ||
                    (rules is null && result.State.Phase == WorkflowPhase.StructurallyComplete))
                    CloseOpen(index + 1);
                states[index] = result.State;
                return result;
            }

            Subtree VisitDecision(WorkflowNodeState state, WorkflowDecision decision)
            {
                if (!routes.TryGetValue(state.Id, out var route))
                {
                    route = decision.Route(state.Id, context!);
                    routes.Add(state.Id, route);
                }
                decisions.Add(route);
                Subtree? selected = null;
                foreach (var branch in decision.Branches)
                {
                    var child = branch.Workflow;
                    if (child.Id == route.SelectedId) selected = Visit(child, true, WorkflowSelection.Selected);
                    else Visit(child, false, WorkflowSelection.NotSelected);
                }

                if (route.Outcome is DecisionOutcome.FallbackWorkflow or DecisionOutcome.NoMatchError or DecisionOutcome.Skip)
                    return VisitFallback(state, FallbackTrigger.NoMatch, decision.OnNoMatch);
                if (decision.OnNoMatch.Workflow is { } unused)
                    Visit(unused, false, WorkflowSelection.NotSelected);
                if (selected is { } chosen) return Propagate(state, chosen);
                return route.Outcome switch
                {
                    DecisionOutcome.Unknown => new(state.Fail("UnknownCriteria")),
                    DecisionOutcome.Ambiguous => new(state.Fail("AmbiguousDecision")),
                    _ => throw new InvalidOperationException("Selected subworkflow not found.")
                };
            }

            Subtree VisitFallback(WorkflowNodeState state, FallbackTrigger trigger, WorkflowFallback fallback)
            {
                fallbacks.Add(new(state.Id, trigger, fallback.Kind, fallback.Workflow?.Id));
                return fallback.Kind switch
                {
                    NoMatchAction.Workflow => Propagate(state, Visit(fallback.Workflow!, true, WorkflowSelection.Selected)),
                    NoMatchAction.Skip => new(state.Skip()),
                    NoMatchAction.Error => new(state.Fail(trigger.ToString())),
                    _ => throw new InvalidOperationException("Invalid fallback action.")
                };
            }

            static Subtree Propagate(WorkflowNodeState owner, Subtree selected)
            {
                if (selected.State.ErrorCode is { } error) return new(owner.Fail(error));
                if (selected.State.Phase == WorkflowPhase.Skipped) return new(owner.Skip());
                return selected.Completed is null ? new(owner) : new(owner.CompleteStructure(), selected.Completed);
            }

            Subtree VisitComposite(WorkflowNodeState state, WorkflowNode node)
            {
                bool advance = true;
                string? error = null;
                int skipped = 0;
                var completedChildren = new List<WorkflowNode>();
                foreach (var child in node.Children!)
                {
                    var subtree = Visit(child, advance);
                    if (subtree.Completed is { } projected)
                    {
                        // A Decision or fallback projects its chosen subtree. Retain the
                        // direct branch identity for the winner without renaming any step.
                        completedChildren.Add(node.Type == WorkflowNodeType.Alternative && child.Id != projected.Id
                            ? new WorkflowNode(child.Id, WorkflowNodeType.Sequence, Children: [projected])
                            : projected);
                    }
                    else if (subtree.State.Phase == WorkflowPhase.Skipped) skipped++;
                    else if (node.Type == WorkflowNodeType.Sequence) advance = false;
                    error ??= subtree.State.ErrorCode;
                }

                // A fallback is outside the normal child set. Propagate its result directly
                // so even a skipped fallback can never re-enter this same owner.
                if (skipped == node.Children.Length)
                    return node.OnAllChildrenSkipped is { } action
                        ? VisitFallback(state, FallbackTrigger.AllChildrenSkipped, action)
                        : new(state.Fail("MissingCollectiveFallback"));
                if (node.OnAllChildrenSkipped?.Workflow is { } unused)
                    Visit(unused, false, WorkflowSelection.NotSelected);
                if (error is not null) return new(state.Fail(error));
                if (completedChildren.Count == 0 ||
                    (node.Type != WorkflowNodeType.Alternative && completedChildren.Count + skipped != node.Children.Length))
                    return new(state);

                // Keep all complete Alternative candidates for global signer allocation.
                var candidate = node with { Children = completedChildren.ToArray(), OnAllChildrenSkipped = null };
                return Resolve(candidate, history, groups).Any()
                    ? new(state.CompleteStructure(), candidate)
                    : new(state);
            }
        }
    }
}
