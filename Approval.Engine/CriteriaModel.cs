namespace Approval;

/// <summary>
/// Evaluation semantics, not a policy, schema or named-criteria version.
/// Existing flat criteria keep their original interpretation.
/// </summary>
public enum CriteriaSemanticsVersion
{
    LegacyFlatV1 = 1,
    BooleanTreeV2 = 2
}

/// <summary>
/// Operators representable in a Boolean tree. Enabling them in a schema and
/// evaluating them are subsequent tasks; the legacy operator enum is unchanged.
/// </summary>
public enum BooleanComparisonOperator
{
    Eq = 1,
    Ne = 2,
    In = 3,
    NotIn = 4,
    Gt = 5,
    Gte = 6,
    Lt = 7,
    Lte = 8,
    Between = 9,
    NotBetween = 10
}

/// <summary>
/// Closed, immutable definitions for the two semantics. The version is derived
/// from the variant; callers cannot label a tree as legacy or a list as V2.
/// </summary>
public abstract class CriteriaDefinition
{
    private CriteriaDefinition() { }

    public abstract CriteriaSemanticsVersion SemanticsVersion { get; }

    public sealed class LegacyFlatCriteria : CriteriaDefinition
    {
        public LegacyFlatCriteria(IEnumerable<Criterion> criteria)
        {
            ArgumentNullException.ThrowIfNull(criteria);
            Criteria = Array.AsReadOnly(criteria.Select(criterion => new LegacyCriterionSnapshot(criterion)).ToArray());
        }

        public override CriteriaSemanticsVersion SemanticsVersion => CriteriaSemanticsVersion.LegacyFlatV1;
        public IReadOnlyList<LegacyCriterionSnapshot> Criteria { get; }
    }

    public sealed class BooleanCriteria : CriteriaDefinition
    {
        public BooleanCriteria(CriteriaRoot root)
        {
            ArgumentNullException.ThrowIfNull(root);
            Root = root;
        }

        public override CriteriaSemanticsVersion SemanticsVersion => CriteriaSemanticsVersion.BooleanTreeV2;
        public CriteriaRoot Root { get; }
    }
}

/// <summary>
/// A snapshot of one legacy criterion, retaining its original operator, value
/// order and typed scalar values without exposing the original mutable array.
/// Conversion back to the existing Policy boundary is a separate adapter task.
/// </summary>
public sealed class LegacyCriterionSnapshot
{
    internal LegacyCriterionSnapshot(Criterion criterion)
    {
        ArgumentNullException.ThrowIfNull(criterion);
        ArgumentNullException.ThrowIfNull(criterion.Key);
        Key = criterion.Key;
        Operator = criterion.Op;
        Values = CriteriaCollections.Copy(criterion.Values, nameof(criterion.Values));
    }

    public string Key { get; }
    public CriterionOperator Operator { get; }
    public IReadOnlyList<FieldValue> Values { get; }
}

/// <summary>
/// A V2 document has an explicit root. Unconditional is a root-only mode,
/// structurally distinct from an empty group, missing expression or leaf.
/// Usage (Entry/InFlow) and schema admissibility are checked separately.
/// </summary>
public abstract class CriteriaRoot
{
    private CriteriaRoot() { }

    public sealed class Conditional : CriteriaRoot
    {
        public Conditional(CriteriaExpression expression)
        {
            ArgumentNullException.ThrowIfNull(expression);
            Expression = expression;
        }

        public CriteriaExpression Expression { get; }
    }

    public sealed class Unconditional : CriteriaRoot { }
}

/// <summary>
/// Independent Boolean criteria syntax; no signature nodes, tenant payload,
/// persistence, evaluation or reference resolution. Empty groups and invalid
/// comparison cardinality can be represented for later structural diagnostics,
/// but never mean unconditional. Required child references cannot be null.
/// </summary>
public abstract class CriteriaExpression
{
    private CriteriaExpression() { }

    public sealed class And : CriteriaExpression
    {
        public And(IEnumerable<CriteriaExpression> children) =>
            Children = CriteriaCollections.Copy(children, nameof(children));

        public IReadOnlyList<CriteriaExpression> Children { get; }
    }

    public sealed class Or : CriteriaExpression
    {
        public Or(IEnumerable<CriteriaExpression> children) =>
            Children = CriteriaCollections.Copy(children, nameof(children));

        public IReadOnlyList<CriteriaExpression> Children { get; }
    }

    public sealed class Not : CriteriaExpression
    {
        public Not(CriteriaExpression child)
        {
            ArgumentNullException.ThrowIfNull(child);
            Child = child;
        }

        public CriteriaExpression Child { get; }
    }

    public sealed class Comparison : CriteriaExpression
    {
        public Comparison(string fieldKey, BooleanComparisonOperator op, IEnumerable<FieldValue> values)
        {
            ArgumentNullException.ThrowIfNull(fieldKey);
            if (!Enum.IsDefined(op))
                throw new ArgumentOutOfRangeException(nameof(op), op, "Unknown Boolean comparison operator.");

            FieldKey = fieldKey;
            Operator = op;
            Values = CriteriaCollections.Copy(values, nameof(values));
        }

        public string FieldKey { get; }
        public BooleanComparisonOperator Operator { get; }
        public IReadOnlyList<FieldValue> Values { get; }
    }

    public sealed class Reference : CriteriaExpression
    {
        public Reference(Guid definitionId, int version)
        {
            if (definitionId == Guid.Empty)
                throw new ArgumentException("A criteria definition ID is required.", nameof(definitionId));
            if (version <= 0)
                throw new ArgumentOutOfRangeException(nameof(version), version, "A positive pinned version is required.");

            DefinitionId = definitionId;
            Version = version;
        }

        public Guid DefinitionId { get; }
        public int Version { get; }
    }
}

/// <summary>Copy on construction and expose only a read-only wrapper.</summary>
internal static class CriteriaCollections
{
    internal static IReadOnlyList<T> Copy<T>(IEnumerable<T> source, string parameterName) where T : class
    {
        ArgumentNullException.ThrowIfNull(source, parameterName);
        var copy = source.ToArray();
        if (copy.Any(item => item is null))
            throw new ArgumentException("Null collection members are not allowed.", parameterName);
        return Array.AsReadOnly(copy);
    }
}
