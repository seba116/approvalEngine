namespace Approval;

public enum WorkflowNodeType { Approval, Sequence, Parallel, Alternative }

public sealed record WorkflowNode(string Id, WorkflowNodeType Type,
    Node? Requirement = null, WorkflowNode[]? Children = null);

public sealed record WorkflowSignature(string StepId, string Signer);

/// <summary>Evaluates an ordered history of step-specific signatures.
/// Sequence requires strictly ordered allocations; parallel requires disjoint
/// allocations; alternative requires one complete branch.</summary>
public static class Workflow
{
    private sealed record Allocation(HashSet<string> Users, int First, int Last);

    public static bool IsComplete(WorkflowNode root,
        IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups,
        Node? finalRequirement = null)
    {
        Validate(root);
        return Resolve(root, history, groups).Any(a =>
            finalRequirement is null ||
            Engine.Resolve(finalRequirement, a.Users, groups).Any());
    }

    public static IEnumerable<WorkflowNode> ActiveSteps(WorkflowNode root,
        IReadOnlyList<WorkflowSignature> history, IReadOnlyDictionary<string, string[]> groups)
    {
        if (IsComplete(root, history, groups)) yield break;
        if (root.Type == WorkflowNodeType.Approval) { yield return root; yield break; }
        foreach (var child in root.Children!)
        {
            if (IsComplete(child, history, groups)) continue;
            foreach (var step in ActiveSteps(child, history, groups)) yield return step;
            if (root.Type == WorkflowNodeType.Sequence) yield break;
        }
    }

    // Check whether a prefix can still be extended using the frozen membership.
    // Append potential signatures only to currently active steps; preserve real history.
    public static bool CanComplete(WorkflowNode root, IReadOnlyList<WorkflowSignature> history,
        IReadOnlyDictionary<string, string[]> groups, Node? finalRequirement = null)
    {
        Validate(root);
        var users = groups.Values.SelectMany(x => x).ToHashSet();
        void Collect(Node n)
        {
            if (n.Type == SignatureNodeType.User && n.Target != null) users.Add(n.Target);
            foreach (var child in n.Children ?? []) Collect(child);
        }
        void Visit(WorkflowNode n)
        {
            if (n.Requirement != null) Collect(n.Requirement);
            foreach (var child in n.Children ?? []) Visit(child);
        }
        Visit(root);
        // A bounded search fails closed rather than allowing an unverified transition.
        int budget = 10000;
        bool Search(IReadOnlyList<WorkflowSignature> prefix)
        {
            if (--budget < 0) throw new InvalidOperationException("Workflow feasibility search limit exceeded");
            if (IsComplete(root, prefix, groups, finalRequirement)) return true;
            foreach (var step in ActiveSteps(root, prefix, groups))
            {
                foreach (var allocation in Engine.Resolve(step.Requirement!, users, groups))
                {
                    var additions = allocation.Where(user => !prefix.Any(e => e.StepId == step.Id && e.Signer == user))
                        .Select(user => new WorkflowSignature(step.Id, user)).ToArray();
                    // Each real command adds exactly one signature. Re-evaluate active
                    // steps after every addition: a locally completed step closes,
                    // even if its allocation cannot satisfy the enclosing workflow.
                    foreach (var addition in additions)
                        if (Search(prefix.Append(addition).ToArray())) return true;
                }
            }
            return false;
        }
        return Search(history);
    }

    public static void Validate(WorkflowNode root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void Visit(WorkflowNode node, int depth)
        {
            if (depth > 8 || string.IsNullOrWhiteSpace(node.Id) || !ids.Add(node.Id))
                throw new ArgumentException("Invalid or duplicate workflow node ID");
            if (node.Type == WorkflowNodeType.Approval)
            {
                if (node.Requirement is null || node.Children is { Length: > 0 })
                    throw new ArgumentException("Approval requires a signature expression only");
                return;
            }
            if (!Enum.IsDefined(node.Type) || node.Requirement is not null ||
                node.Children is not { Length: > 0 and <= 12 })
                throw new ArgumentException("Invalid composite workflow node");
            foreach (var child in node.Children) Visit(child, depth + 1);
        }
        Visit(root, 0);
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
                    yield return allocation;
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
                Math.Min(current.First, next.First), Math.Max(current.Last, next.Last));
            foreach (var result in Combine(children, index + 1, merged, ordered, history, groups))
                yield return result;
        }
    }
}
