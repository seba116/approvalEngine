using System.Text.Json.Serialization;

namespace Approval;

public record RuleCandidate(Guid Id, int Version, string Code, int SchemaVersion, Policy Policy)
{
    // Supplied by a versioned definition, never by a request command. Null denotes a legacy version.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinimumDistinctSignatures { get; init; }

    // The durable plan stores the definition and pins. Rebind the runtime tree on restore.
    [JsonIgnore] public ResolvedCriteria? Entry { get; init; }

    public CompletionRules? BindCompletion(bool allowApprovalWithoutSignatures = false) =>
        MinimumDistinctSignatures is int minimum ? new(minimum, allowApprovalWithoutSignatures) : null;
}
public record RuleEvaluation(Guid Id, int Version, string Name, int Priority, IReadOnlySet<string>? Used);

public record CriterionExplanation(string Key, CriterionOperator Operator, FieldValue[] Expected, FieldValue? Actual, bool Matched);
public sealed record CriteriaTrace(string Path, string Result)
{
    public static CriteriaTrace[] From(CriteriaExplanation explanation) =>
        explanation.Nodes.Select(n => new CriteriaTrace(n.Path, n.Result.ToString())).ToArray();
}

public record PolicySelectionExplanation(Guid Id, int Version, string Name, int Priority, string Reason, CriterionExplanation[] Criteria)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CriteriaTrace[]? EntryTrace { get; init; }
}

public record ApprovalDecision(IReadOnlyList<RuleEvaluation> Selected)
{
    public bool Approved => Selected.Any(rule => rule.Used != null);
}

/// <summary>Evaluates rules and resolves signature expressions.</summary>
public static class Engine
{
    /// <summary>Evaluates a validated context against the supplied rule versions and signers.</summary>
    public static ApprovalDecision Evaluate(
        ApprovalContext context,
        IReadOnlyList<RuleCandidate> rules,
        IEnumerable<string> signers,
        IReadOnlyDictionary<string, string[]> groups)
    {
        var matches = SelectPolicies(context, rules);
        var available = signers.ToHashSet();
        var selected = matches
            .Select(rule => new RuleEvaluation(rule.Id, rule.Version, rule.Policy.Name, rule.Policy.Priority,
                rule.Policy.Expression is null ? null :
                    Completion.Evaluate(rule.Policy.Expression, available, groups, rule.BindCompletion())?.Signers.ToHashSet()))
            .ToArray();

        return new ApprovalDecision(selected);
    }

    public static IReadOnlyList<RuleCandidate> SelectPolicies(
        ApprovalContext context, IReadOnlyList<RuleCandidate> rules)
    {
        if (rules.Any(rule => rule.Code != context.Code))
            throw new ArgumentException("Rule use case does not match context");
        if (rules.Any(rule => rule.SchemaVersion != context.SchemaVersion))
            throw new ArgumentException("Mixed schema versions");
        var matches = rules.Where(rule => rule.Entry?.Evaluate(context).Matched ?? Match(rule.Policy, context.Values)).ToArray();
        if (matches.Length == 0) return [];
        var priority = matches.Max(rule => rule.Policy.Priority);
        return matches.Where(rule => rule.Policy.Priority == priority).ToArray();
    }

    public static PolicySelectionExplanation[] ExplainSelection(ApprovalContext context, IReadOnlyList<RuleCandidate> rules)
    {
        var selected = SelectPolicies(context, rules);
        return rules.Select(r => {
            var criteria = r.Policy.Criteria.Select(c => new CriterionExplanation(c.Key, c.Op, c.Values,
                context.Values.GetValueOrDefault(c.Key), context.Values.ContainsKey(c.Key) && Match(r.Policy with { Criteria = [c] }, context.Values))).ToArray();
            var entry = r.Entry?.Evaluate(context);
            return new PolicySelectionExplanation(r.Id, r.Version, r.Policy.Name, r.Policy.Priority,
                selected.Any(x => x.Id == r.Id && x.Version == r.Version) ? "Selected" :
                (entry?.Matched ?? criteria.All(c => c.Matched)) ? "LowerPriority" : "CriteriaNotMatched", criteria)
                { EntryTrace = entry is null ? null : CriteriaTrace.From(entry.Explanation) };
        }).ToArray();
    }

    /// <summary>Matches a rule when all its criteria pass. An empty criteria list matches any validated context.</summary>
    public static bool Match(Policy p, IReadOnlyDictionary<string, FieldValue> ctx) => p.Criteria.All(c =>
    {
        // A criterion needs its field even when the schema allows that field to be omitted.
        if (!ctx.TryGetValue(c.Key, out var a))
            throw new ArgumentException("Missing " + c.Key);

        int Compare(FieldValue b) => (a, b) switch
        {
            (FieldValue.Number left, FieldValue.Number right) => left.Value.CompareTo(right.Value),
            (FieldValue.Text left, FieldValue.Text right) => StringComparer.Ordinal.Compare(left.Value, right.Value),
            (FieldValue.Boolean left, FieldValue.Boolean right) => left.Value.CompareTo(right.Value),
            _ => throw new ArgumentException("Incompatible values: " + c.Key)
        };
        return c.Op switch
        {
            CriterionOperator.Eq => Compare(c.Values.Single()) == 0,
            CriterionOperator.In => c.Values.Any(b => Compare(b) == 0),
            CriterionOperator.Gt => Compare(c.Values.Single()) > 0,
            CriterionOperator.Gte => Compare(c.Values.Single()) >= 0,
            CriterionOperator.Lt => Compare(c.Values.Single()) < 0,
            CriterionOperator.Lte => Compare(c.Values.Single()) <= 0,
            // Both bounds are inclusive.
            CriterionOperator.Between => Compare(c.Values[0]) >= 0 && (c.Values.Length == 1 || Compare(c.Values[1]) <= 0),
            _ => throw new ArgumentException("Operator")
        };
    });

    /// <summary>Yields possible sets of signers that satisfy a signature expression.</summary>
    public static IEnumerable<HashSet<string>> Resolve(Node n, HashSet<string> available, IReadOnlyDictionary<string, string[]> groups)
    {
        // USER contributes exactly the named signer if that signer is still available.
        if (n.Type == SignatureNodeType.User)
        {
            if (n.Target != null && available.Contains(n.Target))
                yield return new()
                {
                    n.Target
                };
            yield break;
        }

        // Each OR child is an alternative and starts with the same available signers.
        if (n.Type == SignatureNodeType.Or)
        {
            foreach (var child in n.Children ?? [])
                foreach (var result in Resolve(child, available, groups))
                    yield return result;
            yield break;
        }

        // All AND children must succeed using disjoint sets of signers.
        if (n.Type == SignatureNodeType.And)
        {
            if (n.Children is not { Length: > 0 })
                yield break;
            foreach (var result in Walk(n.Children, 0, available, groups))
                yield return result;
            yield break;
        }

        if (n.Target == null || !groups.TryGetValue(n.Target, out var members))
            yield break;
        // Duplicate group entries represent the same signer.
        var unique = members.Distinct().ToArray();
        if (n.Type == SignatureNodeType.AllOf)
        {
            // ALL_OF consumes every member of a nonempty group.
            if (unique.Length > 0 && unique.All(available.Contains))
                yield return unique.ToHashSet();
            yield break;
        }

        if (n.Type != SignatureNodeType.NOf || n.N < 1)
            yield break;

        // N_OF offers every distinct choice of N available members to the parent expression.
        foreach (var result in Choose(unique.Where(available.Contains).ToArray(), n.N, 0))
            yield return result;
    }

    static IEnumerable<HashSet<string>> Walk(Node[] nodes, int i, HashSet<string> remaining, IReadOnlyDictionary<string, string[]> groups)
    {
        // Every child succeeded, so the rest of the expression needs no additional signers.
        if (i == nodes.Length)
        {
            yield return new();
            yield break;
        }

        // Remove the current allocation only for this branch. If a later child cannot be
        // satisfied, try another allocation here so an overlapping member can be used there.
        foreach (var used in Resolve(nodes[i], remaining, groups))
            foreach (var tail in Walk(nodes, i + 1, remaining.Except(used).ToHashSet(), groups))
                yield return used.Union(tail).ToHashSet();
    }

    static IEnumerable<HashSet<string>> Choose(string[] a, int n, int start)
    {
        // An empty set completes a choice once all N slots have been filled.
        if (n == 0)
        {
            yield return new();
            yield break;
        }

        // Advance the index so each combination is emitted once, in input order.
        // Stop when the suffix is too short to fill the remaining slots.
        for (int i = start; i <= a.Length - n; i++)
            foreach (var tail in Choose(a, n - 1, i + 1))
            {
                tail.Add(a[i]);
                yield return tail;
            }
    }
}
