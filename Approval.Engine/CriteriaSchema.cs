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

    /// <summary>Analysis only. The caller has already checked V1 criteria and V2 conditions
    /// independently. A joint query must support the operators used by both.</summary>
    public CriteriaSchema ForLegacyAnalysis(IEnumerable<Criterion> validatedCriteria)
    {
        var combined = allowed.ToDictionary(p => p.Key, p => p.Value.ToHashSet(), StringComparer.Ordinal);
        foreach (var criterion in validatedCriteria)
        {
            if (!Snapshot.Fields.Any(f => f.Key == criterion.Key && f.Operators.Contains(criterion.Op)))
                throw new ArgumentException("Unregistered legacy criterion.");
            if (!combined.TryGetValue(criterion.Key, out var operators)) combined.Add(criterion.Key, operators = []);
            operators.Add(Enum.Parse<Op>(criterion.Op.ToString()));
        }
        return new(Snapshot, combined.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal));
    }

    internal bool Allows(string key, Op op) => allowed.TryGetValue(key, out var set) && set.Contains(op);

    // A reloaded version may be a separate instance. Check domains and V2 permissions,
    // since matching identifiers alone cannot guarantee identical condition semantics.
    internal bool SameBinding(CriteriaSchema other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Code != other.Code || Version != other.Version || Snapshot.Fields.Length != other.Snapshot.Fields.Length)
            return false;
        foreach (var field in Snapshot.Fields)
        {
            var peer = other.Snapshot.Fields.SingleOrDefault(f => f.Key == field.Key);
            if (peer is null || field.Kind != peer.Kind || field.RequiredInContext != peer.RequiredInContext ||
                field.RequiredInRule != peer.RequiredInRule || !field.Options.SequenceEqual(peer.Options))
                return false;
            if (!allowed.TryGetValue(field.Key, out var ops)) ops = [];
            if (!other.allowed.TryGetValue(field.Key, out var peerOps)) peerOps = [];
            if (!ops.SetEquals(peerOps)) return false;
        }
        return true;
    }
}
