namespace Approval;

/// <summary>Convert only at the explicit legacy boundary; V2 is never flattened.</summary>
public static class LegacyCriteriaAdapter
{
    public static CriteriaDefinition.LegacyFlatCriteria FromLegacy(IEnumerable<Criterion> criteria) => new(criteria);

    public static Criterion[] ToLegacy(CriteriaDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition is not CriteriaDefinition.LegacyFlatCriteria legacy)
            throw new NotSupportedException("Boolean-tree criteria cannot be converted to legacy flat criteria.");

        return legacy.Criteria.Select(c => new Criterion(c.Key, c.Operator, c.Values.ToArray())).ToArray();
    }
}
