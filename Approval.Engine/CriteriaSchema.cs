using Op = Approval.BooleanComparisonOperator;

namespace Approval;

/// <summary>Domain-only V2 permissions bound to one snapshot of a consuming schema.</summary>
public sealed class CriteriaSchema
{
    private readonly Dictionary<string, HashSet<Op>> allowed = new(StringComparer.Ordinal);
    internal Schema Snapshot { get; }
    public string Code => Snapshot.Code;
    public int Version => Snapshot.Version;

    public CriteriaSchema(Schema schema, IReadOnlyDictionary<string, Op[]> permissions)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(permissions);
        Snapshot = schema with
        {
            Fields = schema.Fields.Select(f => f with
            {
                Operators = [.. f.Operators], Options = [.. f.Options]
            }).ToArray()
        };
        foreach (var (key, operators) in permissions)
        {
            if (!Snapshot.Fields.Any(f => f.Key == key) || operators is null ||
                operators.Any(op => !Enum.IsDefined(op)))
                throw new ArgumentException("Invalid V2 permissions for " + key, nameof(permissions));
            allowed.Add(key, [.. operators]);
        }
    }

    internal bool Allows(string key, Op op) => allowed.TryGetValue(key, out var set) && set.Contains(op);
}
