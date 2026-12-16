namespace Approval;

public enum WorkflowNodeType { Approval, Sequence, Parallel, Alternative, Decision }

public sealed record WorkflowNode(string Id, WorkflowNodeType Type,
    Node? Requirement = null, WorkflowNode[]? Children = null)
{
    public WorkflowDecision? Decision { get; init; }
    public WorkflowFallback? OnAllChildrenSkipped { get; init; }

    /// <summary>Definition order, including a dedicated fallback after all normal children.</summary>
    public IEnumerable<WorkflowNode> Subworkflows()
    {
        if (Decision is not null) return Decision.Subworkflows();
        var children = Children ?? [];
        return OnAllChildrenSkipped?.Workflow is { } fallback ? children.Append(fallback) : children;
    }
}

public sealed record WorkflowSignature(string StepId, string Signer);
public enum WorkflowFeasibility { Feasible, Infeasible, Undetermined }

/// <summary>Evaluates an ordered history of step-specific signatures.
/// Sequence requires strictly ordered allocations; parallel requires disjoint
/// allocations; alternative requires one complete branch.</summary>
public static partial class Workflow
{
    private sealed record Allocation(HashSet<string> Users, int First, int Last)
    {
        public AlternativeWinner[] Winners { get; init; } = [];
    }

    public static bool IsComplete(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, Node? finalRequirement = null, IWorkflowContext? context = null,
        CompletionRules? rules = null) =>
        Evaluate(root, history, groups, context, finalRequirement, rules: rules).IsComplete;

    public static IEnumerable<WorkflowNode> ActiveSteps(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, IWorkflowContext? context = null, CompletionRules? rules = null) =>
        Evaluate(root, history, groups, context, rules: rules).ActiveSteps;

    public static IReadOnlyList<WorkflowNodeState> Inspect(WorkflowNode root,
        IReadOnlyList<WorkflowSignature> history, IReadOnlyDictionary<string, string[]> groups, bool closed = false,
        IWorkflowContext? context = null, CompletionRules? rules = null) =>
        Evaluate(root, history, groups, context, closed: closed, rules: rules).States;

    public static WorkflowExecution Evaluate(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, IWorkflowContext? context = null,
        Node? finalRequirement = null, bool closed = false, CompletionRules? rules = null) =>
        new Execution(root, groups, context, rules).Evaluate(history, finalRequirement, closed);

    // Check whether a prefix can still be extended using the frozen membership.
    // Append potential signatures only to currently active steps; preserve real history.
    public static bool CanComplete(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, Node? finalRequirement = null, IWorkflowContext? context = null,
        CompletionRules? rules = null) =>
        Assess(root, history, groups, finalRequirement, context, rules) switch
        {
            WorkflowFeasibility.Feasible => true,
            WorkflowFeasibility.Infeasible => false,
            _ => throw new InvalidOperationException("Workflow feasibility search limit exceeded")
        };

    /// <summary>Budget exhaustion is inconclusive. Configuration and technical failures propagate.</summary>
    public static WorkflowFeasibility Assess(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, Node? finalRequirement = null, IWorkflowContext? context = null,
        CompletionRules? rules = null)
    {
        var execution = new Execution(root, groups, context, rules);
        var users = groups.Values.SelectMany(x => x).ToHashSet();
        void Collect(Node n)
        {
            if (n.Type == SignatureNodeType.User && n.Target != null) users.Add(n.Target);
            foreach (var child in n.Children ?? []) Collect(child);
        }
        void Visit(WorkflowNode n)
        {
            if (n.Requirement != null) Collect(n.Requirement);
            foreach (var child in n.Subworkflows()) Visit(child);
        }
        Visit(root);
        // A bounded search fails closed rather than allowing an unverified transition.
        int budget = 10000;
        WorkflowFeasibility Search(IReadOnlyList<WorkflowSignature> prefix)
        {
            if (--budget < 0) return WorkflowFeasibility.Undetermined;
            var result = execution.Evaluate(prefix, finalRequirement, closed: false);
            if (result.IsComplete) return WorkflowFeasibility.Feasible;
            foreach (var step in result.ActiveSteps)
            {
                foreach (var allocation in Engine.Resolve(step.Requirement!, users, groups))
                {
                    var additions = allocation.Where(user => !prefix.Any(e => e.StepId == step.Id && e.Signer == user))
                        .Select(user => new WorkflowSignature(step.Id, user)).ToArray();
                    // Each real command adds exactly one signature. Re-evaluate active
                    // steps after every addition: a locally completed step closes,
                    // even if its allocation cannot satisfy the enclosing workflow.
                    foreach (var addition in additions)
                    {
                        var outcome = Search(prefix.Append(addition).ToArray());
                        if (outcome != WorkflowFeasibility.Infeasible) return outcome;
                    }
                }
            }
            return WorkflowFeasibility.Infeasible;
        }
        return Search(history);
    }

    public static void Validate(WorkflowNode root) => ValidateTree(root);

    /// <summary>Publication check for a resolved workflow with known membership and routing.</summary>
    public static void Validate(WorkflowNode root, IReadOnlyDictionary<string, string[]> groups,
        CompletionRules rules, Node? finalRequirement = null, IWorkflowContext? context = null)
    {
        if (!CanComplete(root, [], groups, finalRequirement, context, rules))
            throw new ArgumentException("Workflow cannot satisfy the policy.");
    }

    private static CriteriaSchema? ValidateTree(WorkflowNode root)
    {
        CriteriaSchema? schema = null;
        bool hasFallback = false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Visit(WorkflowNode node, int depth)
        {
            if (depth > 8 || node is null || string.IsNullOrWhiteSpace(node.Id) || !ids.Add(node.Id))
                throw new ArgumentException("Invalid or duplicate workflow node ID");
            if (node.OnAllChildrenSkipped is { } fallback)
            {
                if (node.Type is not (WorkflowNodeType.Sequence or WorkflowNodeType.Parallel or WorkflowNodeType.Alternative))
                    throw new ArgumentException("Only composites support On All Children Skipped.");
                fallback.Validate();
                hasFallback = true;
            }
            if ((hasFallback || schema is not null) && ids.Count > 100)
                throw new ArgumentException("A workflow with Decisions or fallbacks may contain at most 100 nodes.");
            if (node.Type == WorkflowNodeType.Decision)
            {
                if (node.Decision is null || node.Requirement is not null || node.Children is { Length: > 0 })
                    throw new ArgumentException("A Decision requires a Decision payload only.");
                foreach (var branch in node.Decision.Branches)
                {
                    schema ??= branch.Condition.Schema;
                    if (!schema.SameBinding(branch.Condition.Schema))
                        throw new ArgumentException("Resolve every condition against the same schema snapshot.");
                }
                foreach (var child in node.Subworkflows()) Visit(child, depth + 1);
                return;
            }
            if (node.Decision is not null) throw new ArgumentException("Unexpected Decision payload.");
            if (node.Type == WorkflowNodeType.Approval)
            {
                if (node.Requirement is null || node.Children is { Length: > 0 })
                    throw new ArgumentException("Approval requires a signature expression only");
                return;
            }
            if (!Enum.IsDefined(node.Type) || node.Requirement is not null ||
                node.Children is not { Length: > 0 and <= 12 })
                throw new ArgumentException("Invalid composite workflow node");
            foreach (var child in node.Subworkflows()) Visit(child, depth + 1);
        }
        Visit(root, 0);
        return schema;
    }

    private static IEnumerable<Allocation> Resolve(WorkflowNode node,
        IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups)
    {
        if (node.Type == WorkflowNodeType.Approval)
        {
            var positions = history.Select((s, i) => (s, i))
                .Where(x => x.s.StepId == node.Id)
                .GroupBy(x => x.s.Signer)
                .ToDictionary(g => g.Key, g => g.Select(x => x.i).ToArray());
            foreach (var users in Engine.Resolve(node.Requirement!, positions.Keys.ToHashSet(), groups))
            {
                // A signer may have multiple events; enumerate their positions rather than
                // prematurely fixing an allocation that could invalidate a later step.
                foreach (var indices in Positions(users.ToArray(), 0, positions))
                    if (indices.Length > 0)
                        yield return new Allocation(users, indices.Min(), indices.Max());
            }
            yield break;
        }
        if (node.Type == WorkflowNodeType.Alternative)
        {
            foreach (var child in node.Children!)
                foreach (var allocation in Resolve(child, history, groups))
                    yield return allocation with { Winners = [new(node.Id, child.Id), .. allocation.Winners] };
            yield break;
        }
        foreach (var allocation in Combine(node.Children!, 0,
            new Allocation(new HashSet<string>(), int.MaxValue, -1),
            node.Type == WorkflowNodeType.Sequence, history, groups))
            yield return allocation;
    }

    private static IEnumerable<int[]> Positions(string[] users, int index,
        Dictionary<string, int[]> positions)
    {
        if (index == users.Length) { yield return []; yield break; }
        foreach (var position in positions[users[index]])
            foreach (var tail in Positions(users, index + 1, positions))
                yield return [position, ..tail];
    }

    private static IEnumerable<Allocation> Combine(WorkflowNode[] children, int index,
        Allocation current, bool ordered, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups)
    {
        if (index == children.Length) { yield return current; yield break; }
        foreach (var next in Resolve(children[index], history, groups))
        {
            if (current.Users.Overlaps(next.Users) || (ordered && next.First <= current.Last))
                continue;
            var merged = new Allocation(current.Users.Union(next.Users).ToHashSet(),
                Math.Min(current.First, next.First), Math.Max(current.Last, next.Last))
            {
                Winners = [.. current.Winners, .. next.Winners]
            };
            foreach (var result in Combine(children, index + 1, merged, ordered, history, groups))
                yield return result;
        }
    }
}
