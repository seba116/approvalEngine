using Op = Approval.BooleanComparisonOperator;

namespace Approval;

/// <summary>Read-only scalar domain of one field in the consuming schema.</summary>
public sealed record CriteriaFieldDomain(string Key, FieldKind Kind, bool RequiredInContext, IReadOnlyList<string> Options);

/// <summary>Domain-only V2 permissions bound to one snapshot of a consuming schema.</summary>
public sealed class CriteriaSchema
{
    private readonly Dictionary<string, HashSet<Op>> allowed = new(StringComparer.Ordinal);
    internal Schema Snapshot { get; }
    public string Code => Snapshot.Code;
    public int Version => Snapshot.Version;

    public IEnumerable<CriteriaFieldDomain> Domains => Snapshot.Fields.Select(f =>
        new CriteriaFieldDomain(f.Key, f.Kind, f.RequiredInContext, Array.AsReadOnly(f.Options)));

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
