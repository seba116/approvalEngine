using System.Text.Json;
using System.Text.Json.Serialization;

namespace Approval;
public record Field(string Key, string Label, [property: JsonRequired] FieldKind Kind, CriterionOperator[] Operators, string[] Options, bool RequiredInContext = true, bool RequiredInRule = false);
public record Schema(string Code, int Version, Field[] Fields);
public record Criterion(string Key, [property: JsonRequired] CriterionOperator Op, JsonElement[] Values);
public record Node([property: JsonRequired] SignatureNodeType Type, string? Target = null, int N = 1, Node[]? Children = null);
public record Policy(string Name, int Priority, Criterion[] Criteria, Node Expression);

/// <summary>Validates approval configuration and evaluates criteria and signature expressions.</summary>
public static class Engine
{
    /// <summary>Validates a new schema version before it is saved.</summary>
    public static void ValidateSchema(Schema schema)
    {
        if (schema.Version < 1 || string.IsNullOrWhiteSpace(schema.Code) || schema.Fields == null)
            throw new ArgumentException("Schema code, positive version, and fields are required");

        // Field keys identify the same attribute in the schema, context, and rule criteria.
        var keys = new HashSet<string>();
        foreach (var field in schema.Fields)
        {
            if (field == null || string.IsNullOrWhiteSpace(field.Key) || !keys.Add(field.Key))
                throw new ArgumentException("Field keys must be nonempty and unique");
            if (field.RequiredInRule && !field.RequiredInContext)
                throw new ArgumentException("Required rule field must also be required in context: " + field.Key);
            if (!Enum.IsDefined(field.Kind) || field.Operators == null || field.Options == null)
                throw new ArgumentException("Field kind, operators, and options are required: " + field.Key);

            // Validate the allowlist up front so the rule builder only offers compatible operators.
            foreach (var op in field.Operators)
            {
                var compatible = op switch
                {
                    CriterionOperator.Eq or CriterionOperator.In => true,
                    CriterionOperator.Between => field.Kind == FieldKind.Number,
                    CriterionOperator.Gt or CriterionOperator.Gte or CriterionOperator.Lt or CriterionOperator.Lte =>
                        field.Kind is FieldKind.Number or FieldKind.String,
                    _ => false
                };
                if (!compatible)
                    throw new ArgumentException($"Operator {op} is not supported for {field.Kind} field {field.Key}");
            }
        }
    }

    // Apply the same JSON type rules to incoming context and saved criterion values.
    static bool IsValueOfKind(JsonElement value, FieldKind kind) => kind switch
    {
        FieldKind.String => value.ValueKind == JsonValueKind.String,
        FieldKind.Number => value.ValueKind == JsonValueKind.Number,
        FieldKind.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        _ => false
    };

    /// <summary>Checks required context fields and the JSON type of each supplied schema field.</summary>
    public static void ValidateContext(Schema s, Dictionary<string, JsonElement> ctx)
    {
        foreach (var f in s.Fields)
        {
            if (!ctx.TryGetValue(f.Key, out var v))
            {
                if (f.RequiredInContext)
                    throw new ArgumentException("Missing " + f.Key);
                continue;
            }

            if (!IsValueOfKind(v, f.Kind))
                throw new ArgumentException("Invalid context type: " + f.Key);
        }
    }

    /// <summary>Matches a rule when all its criteria pass. An empty criteria list matches any validated context.</summary>
    public static bool Match(Policy p, Dictionary<string, JsonElement> ctx) => p.Criteria.All(c =>
    {
        // A criterion needs its field even when the schema allows that field to be omitted.
        if (!ctx.TryGetValue(c.Key, out var a))
            throw new ArgumentException("Missing " + c.Key);

        // Compare numeric context as decimals and other context values by their ordinal text.
        int Compare(JsonElement b) => a.ValueKind == JsonValueKind.Number ? a.GetDecimal().CompareTo(b.GetDecimal()) : StringComparer.Ordinal.Compare(a.ToString(), b.ToString());
        return c.Op switch
        {
            CriterionOperator.Eq => Compare(c.Values.Single()) == 0,
            CriterionOperator.In => c.Values.Any(b => Compare(b) == 0),
            CriterionOperator.Gt => Compare(c.Values.Single()) > 0,
            CriterionOperator.Gte => Compare(c.Values.Single()) >= 0,
            CriterionOperator.Lt => Compare(c.Values.Single()) < 0,
            CriterionOperator.Lte => Compare(c.Values.Single()) <= 0,
            // Both bounds are inclusive.
            CriterionOperator.Between => Compare(c.Values[0]) >= 0 && Compare(c.Values[1]) <= 0,
            _ => throw new ArgumentException("Operator")
        };
    });

    /// <summary>Yields possible sets of signers that satisfy a signature expression.</summary>
    public static IEnumerable<HashSet<string>> Resolve(Node n, HashSet<string> available, Dictionary<string, string[]> groups)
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

    static IEnumerable<HashSet<string>> Walk(Node[] nodes, int i, HashSet<string> remaining, Dictionary<string, string[]> groups)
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

    /// <summary>Checks a rule against its schema and current group memberships before saving or publishing it.</summary>
    public static void Validate(Policy p, Schema s, Dictionary<string, string[]> groups)
    {
        if (string.IsNullOrWhiteSpace(p.Name))
            throw new ArgumentException("Name required");
        // Require the criteria the schema makes mandatory in every rule.
        foreach (var f in s.Fields.Where(f => f.RequiredInRule))
            if (!p.Criteria.Any(c => c.Key == f.Key))
                throw new ArgumentException("Required criterion: " + f.Key);
        // Check that each criterion uses a declared field, an allowed operator, and valid values.
        foreach (var c in p.Criteria)
        {
            var f = s.Fields.Single(x => x.Key == c.Key);
            if (!f.Operators.Contains(c.Op) || c.Values.Length == 0 ||
                (c.Op == CriterionOperator.Between ? c.Values.Length != 2 : c.Op != CriterionOperator.In && c.Values.Length != 1))
                throw new ArgumentException("Invalid criterion");
            foreach (var v in c.Values)
            {
                if (!IsValueOfKind(v, f.Kind))
                    throw new ArgumentException("Invalid value type");
                if (f.Options.Length > 0 && !f.Options.Contains(v.ToString()))
                    throw new ArgumentException("Unknown option");
            }
        }

        // Reject numeric ranges whose lower bound exceeds their upper bound.
        foreach (var c in p.Criteria.Where(c => c.Op == CriterionOperator.Between))
            if (s.Fields.Single(f => f.Key == c.Key).Kind == FieldKind.Number && c.Values[0].GetDecimal() > c.Values[1].GetDecimal())
                throw new ArgumentException("Invalid range: " + c.Key);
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

        Check(p.Expression, 0);
        // Even a valid tree can be impossible if multiple branches need the same signer.
        // Test whether any allocation exists with every configured member available.
        if (!Resolve(p.Expression, groups.Values.SelectMany(x => x).ToHashSet(), groups).Any())
            throw new ArgumentException("Unsatisfiable expression");
    }
}
