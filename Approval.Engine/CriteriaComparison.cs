using Op = Approval.BooleanComparisonOperator;

namespace Approval;

public static class CriteriaComparison
{
    public static CriteriaTruth Evaluate(CriteriaSchema schema, CriteriaExpression.Comparison comparison, FieldValue? actual)
    {
        // A leaf cannot establish mandatory Entry coverage on behalf of the entire tree.
        var definition = new CriteriaDefinition.BooleanCriteria(new CriteriaRoot.Conditional(comparison));
        var validation = CriteriaStructureValidator.ValidateV2(definition, schema, CriteriaUsage.InFlow);
        if (validation.Status != CriteriaValidationStatus.Valid)
            throw new ArgumentException(validation.Diagnostics[0].Message, nameof(comparison));

        var field = schema.Snapshot.Fields.Single(f => f.Key == comparison.FieldKey);
        ValidateActual(field, actual);
        return EvaluateValidated(comparison, actual);
    }

    internal static void ValidateActual(Field field, FieldValue? actual)
    {
        if (actual is null)
        {
            if (field.RequiredInContext)
                throw new ArgumentException("Missing " + field.Key, nameof(actual));
            return;
        }
        if (actual.Kind != field.Kind || actual is FieldValue.Text { Value: null } ||
            (field.Options.Length > 0 && !field.Options.Contains(actual.OptionText, StringComparer.Ordinal)))
            throw new ArgumentException("Invalid context value for " + field.Key, nameof(actual));
    }

    // The full evaluator validates the tree and all supplied fields once before visiting leaves.
    internal static CriteriaTruth EvaluateValidated(CriteriaExpression.Comparison comparison, FieldValue? actual)
    {
        if (actual is null)
            return CriteriaTruth.Unknown;

        int Compare(FieldValue expected) => (actual, expected) switch
        {
            (FieldValue.Number a, FieldValue.Number b) => a.Value.CompareTo(b.Value),
            (FieldValue.Text a, FieldValue.Text b) => StringComparer.Ordinal.Compare(a.Value, b.Value),
            (FieldValue.Boolean a, FieldValue.Boolean b) => a.Value.CompareTo(b.Value),
            _ => throw new InvalidOperationException("Incompatible comparison operands.")
        };

        var values = comparison.Values;
        bool matched = comparison.Operator switch
        {
            Op.Eq or Op.Ne => Compare(values[0]) == 0,
            Op.In or Op.NotIn => values.Any(value => Compare(value) == 0),
            Op.Gt => Compare(values[0]) > 0,
            Op.Gte => Compare(values[0]) >= 0,
            Op.Lt => Compare(values[0]) < 0,
            Op.Lte => Compare(values[0]) <= 0,
            Op.Between or Op.NotBetween => Compare(values[0]) >= 0 &&
                (values.Count == 1 || Compare(values[1]) <= 0),
            _ => throw new ArgumentOutOfRangeException(nameof(comparison))
        };
        var result = matched ? CriteriaTruth.True : CriteriaTruth.False;
        return comparison.Operator is Op.Ne or Op.NotIn or Op.NotBetween ? CriteriaLogic.Not(result) : result;
    }
}
