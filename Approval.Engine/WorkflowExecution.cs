namespace Approval;

public sealed record WorkflowExecution(IReadOnlyList<WorkflowNodeState> States,
    IReadOnlyList<WorkflowNode> ActiveSteps, IReadOnlyList<DecisionTrace> Decisions, bool IsComplete)
{
    public string? ErrorCode => States[0].ErrorCode;
}

public static partial class Workflow
{
    // Only completed, selected subtrees participate in the existing signature allocator.
    private readonly record struct Subtree(WorkflowNodeState State, WorkflowNode? Completed = null);

    // One immutable context per evaluation or feasibility search. Hypothetical prefixes
    // can reach later Decisions but never change the outcome of an earlier one.
    private sealed class Execution
    {
        private readonly WorkflowNode root;
        private readonly IReadOnlyDictionary<string, string[]> groups;
        private readonly ApprovalContext? context;
        private readonly Dictionary<string, DecisionTrace> routes = new(StringComparer.Ordinal);

        internal Execution(WorkflowNode root, IReadOnlyDictionary<string, string[]> groups, IWorkflowContext? input)
        {
            this.root = root;
            this.groups = groups;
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
            var completed = Visit(root, enter: true).Completed;
            if (closed) CloseOpen(0);
            var active = approvals.Where(a => states[a.Index].Phase == WorkflowPhase.Active)
                .Select(a => a.Step).ToArray();
            bool satisfied = completed is not null && (finalRequirement is null ||
                Resolve(completed, history, groups).Any(a => Engine.Resolve(finalRequirement, a.Users, groups).Any()));
            return new(states.AsReadOnly(), Array.AsReadOnly(active), decisions.AsReadOnly(), satisfied);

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
                        Visit(child, false, node.Decision is null ? WorkflowSelection.NotApplicable : WorkflowSelection.AwaitingSelection);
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

                if (result.State.Phase is WorkflowPhase.StructurallyComplete or WorkflowPhase.Error)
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
                foreach (var child in decision.Subworkflows())
                {
                    if (child.Id == route.SelectedId) selected = Visit(child, true, WorkflowSelection.Selected);
                    else Visit(child, false, WorkflowSelection.NotSelected);
                }

                if (selected is { } branch)
                {
                    if (branch.State.ErrorCode is { } error) return new(state.Fail(error));
                    if (branch.State.Phase == WorkflowPhase.Skipped) return new(state.Skip());
                    return branch.Completed is null ? new(state) : new(state.CompleteStructure(), branch.Completed);
                }
                return route.Outcome switch
                {
                    DecisionOutcome.Unknown => new(state.Fail("UnknownCriteria")),
                    DecisionOutcome.Ambiguous => new(state.Fail("AmbiguousDecision")),
                    DecisionOutcome.NoMatchError => new(state.Fail("NoMatch")),
                    DecisionOutcome.Skip => new(state.Skip()),
                    _ => throw new InvalidOperationException("Selected subworkflow not found.")
                };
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
                    if (subtree.Completed is not null) completedChildren.Add(subtree.Completed);
                    else if (subtree.State.Phase == WorkflowPhase.Skipped) skipped++;
                    else if (node.Type == WorkflowNodeType.Sequence) advance = false;
                    error ??= subtree.State.ErrorCode;
                }

                if (error is not null) return new(state.Fail(error));
                if (skipped == node.Children.Length) return new(state.Fail("MissingCollectiveFallback"));
                if (completedChildren.Count == 0 ||
                    (node.Type != WorkflowNodeType.Alternative && completedChildren.Count + skipped != node.Children.Length))
                    return new(state);

                // Keep all complete Alternative candidates for global signer allocation.
                var candidate = node with { Children = completedChildren.ToArray() };
                return Resolve(candidate, history, groups).Any()
                    ? new(state.CompleteStructure(), candidate)
                    : new(state);
            }
        }
    }
}
