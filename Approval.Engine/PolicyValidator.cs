namespace Approval;

public static class PolicyValidator
{
    /// <summary>Checks a rule against its schema and current group memberships before saving or publishing it.</summary>
    public static void Validate(Policy p, Schema s, IReadOnlyDictionary<string, string[]> groups,
        bool autonomousWorkflow = false, CompletionRules? rules = null, ResolvedCriteria? entry = null)
    {
        if (string.IsNullOrWhiteSpace(p.Name))
            throw new ArgumentException("Name required");
        // The resolver already checked mandatory coverage on every expanded V2 path.
        if (entry is not null && (p.Criteria.Length != 0 || entry.Usage != CriteriaUsage.Entry ||
            entry.Schema.Code != s.Code || entry.Schema.Version != s.Version))
            throw new ArgumentException("Choose either flat criteria or a Boolean Entry for this schema.");
        foreach (var f in s.Fields.Where(f => entry is null && f.RequiredInRule))
            if (!p.Criteria.Any(c => c.Key == f.Key))
                throw new ArgumentException("Required criterion: " + f.Key);
        // Check that each criterion uses a declared field, an allowed operator, and valid values.
        foreach (var c in p.Criteria)
        {
            var f = s.Fields.Single(x => x.Key == c.Key);
            if (!f.Operators.Contains(c.Op) || c.Values.Length == 0 ||
                (c.Op == CriterionOperator.Between ? (c.Values.Length != 2 && !(f.Kind == FieldKind.Number && c.Values.Length == 1)) : c.Op != CriterionOperator.In && c.Values.Length != 1))
                throw new ArgumentException("Invalid criterion");
            foreach (var v in c.Values)
            {
                if (v.Kind != f.Kind)
                    throw new ArgumentException("Invalid value type");
                if (f.Options.Length > 0 && !f.Options.Contains(v.OptionText))
                    throw new ArgumentException("Unknown option");
            }

            // Reject numeric ranges whose lower bound exceeds their upper bound.
            if (c.Op == CriterionOperator.Between && c.Values is [FieldValue.Number lower, FieldValue.Number upper] &&
                lower.Value > upper.Value)
                throw new ArgumentException("Invalid range: " + c.Key);
        }

        if (autonomousWorkflow)
        {
            if (p.Expression is not null) throw new ArgumentException("Workflow must not have a global expression");
            return;
        }
        if (p.Expression is null) throw new ArgumentException("Signature expression required");
        ValidateExpression(p.Expression, groups, rules);
    }

    public static void ValidateExpression(Node expression, IReadOnlyDictionary<string, string[]> groups,
        CompletionRules? rules = null)
    {
        // Validate tree limits and signer references before searching for a combination.
        void Check(Node n, int depth)
        {
            if (depth > 8)
                throw new ArgumentException("Expression too deep");
            if (n.Type is SignatureNodeType.And or SignatureNodeType.Or)
            {
                if (n.Children is not { Length: > 0 and <= 12 })
                    throw new ArgumentException("Invalid children");
                foreach (var c in n.Children)
                    Check(c, depth + 1);
            }
            else if (n.Type == SignatureNodeType.User)
            {
                if (!groups.Values.SelectMany(x => x).Contains(n.Target))
                    throw new ArgumentException("Unknown user");
            }
            else if (n.Type is SignatureNodeType.NOf or SignatureNodeType.AllOf)
            {
                if (n.Target == null || !groups.TryGetValue(n.Target, out var m) || m.Length == 0 ||
                    n.Type == SignatureNodeType.NOf && (n.N < 1 || n.N > m.Distinct().Count()))
                    throw new ArgumentException("Invalid group requirement");
            }
            else
                throw new ArgumentException("Unknown node");
        }

        Check(expression, 0);
        // Even a valid tree can be impossible if multiple branches need the same signer.
        // Test whether any allocation exists with every configured member available.
        if (Completion.Evaluate(expression, groups.Values.SelectMany(x => x).ToHashSet(), groups, rules) is null)
            throw new ArgumentException("Unsatisfiable expression");
    }
}
