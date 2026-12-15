namespace Approval;

/// <summary>Entry criteria select a policy; in-flow criteria select a decision branch.</summary>
public enum CriteriaUsage
{
    Entry = 1,
    InFlow = 2
}

public enum CriteriaValidationStatus
{
    Valid,
    Invalid,
    RequiresReferenceResolution
}

public enum CriteriaDiagnosticCode
{
    UnsupportedSemanticsVersion,
    InvalidUsage,
    InvalidSchema,
    InvalidRoot,
    UnconditionalNotAllowed,
    EmptyGroup,
    InvalidExpression,
    MissingFieldKey,
    UnknownField,
    OperatorNotEnabled,
    OperatorNotAllowed,
    IncompatibleOperator,
    InvalidOperandCount,
    InvalidOperandType,
    UnknownOption,
    InvalidRange,
    InvalidReference,
    ReferenceResolutionRequired,
    RequiredFieldMissing,
    DepthLimitExceeded,
    NodeLimitExceeded,
    OperandLimitExceeded
}

/// <summary>Stable diagnostic code and positional document path, independent of persistence or UI.</summary>
public sealed record CriteriaDiagnostic(CriteriaDiagnosticCode Code, string Path, string? Field, string Message);

// Validation diagnostics and evaluation explanations address the same occurrences.
internal static class CriteriaPath
{
    public const string Expression = "$/expression";
    public static string Child(string path) => path + "/child";
    public static string Child(string path, int index) =>
        path + "/children/" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class CriteriaStructureValidationResult
{
    internal CriteriaStructureValidationResult(CriteriaValidationStatus status, IEnumerable<CriteriaDiagnostic> diagnostics)
    {
        Status = status;
        Diagnostics = Array.AsReadOnly(diagnostics.ToArray());
    }

    /// <summary>Valid means structural validation only, not publication or runtime evaluation readiness.</summary>
    public CriteriaValidationStatus Status { get; }
    public IReadOnlyList<CriteriaDiagnostic> Diagnostics { get; }
}

/// <summary>
/// Validates V2 structure against the exact consuming schema. Does not evaluate,
/// resolve references, prove satisfiability, or modify any criteria/schema.
/// Legacy policies continue to use PolicyValidator and SchemaValidator.
/// </summary>
public static class CriteriaStructureValidator
{
    public static CriteriaStructureValidationResult Validate(CriteriaDefinition definition, Schema schema,
        CriteriaUsage usage, CriteriaTraversalLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(schema);
        return new Validation(schema, usage, limits ?? new CriteriaTraversalLimits()).Run(definition);
    }

    public static CriteriaStructureValidationResult ValidateV2(CriteriaDefinition definition, CriteriaSchema schema,
        CriteriaUsage usage, CriteriaTraversalLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(schema);
        return new Validation(schema.Snapshot, usage, limits ?? new CriteriaTraversalLimits(), schema).Run(definition);
    }

    private sealed class Validation(Schema schema, CriteriaUsage usage, CriteriaTraversalLimits limits,
        CriteriaSchema? permissions = null)
    {
        private readonly List<CriteriaDiagnostic> diagnostics = [];
        private readonly Dictionary<string, Field> fields = new(StringComparer.Ordinal);
        private int nodes;
        private int operands;
        private bool exhausted;
        private bool requiresReferences;
        private bool invalid;

        public CriteriaStructureValidationResult Run(CriteriaDefinition definition)
        {
            if (definition is not CriteriaDefinition.BooleanCriteria boolean)
            {
                Error(CriteriaDiagnosticCode.UnsupportedSemanticsVersion, "$", null, "Only BooleanTreeV2 is validated here.");
                return Result();
            }
            if (usage is not (CriteriaUsage.Entry or CriteriaUsage.InFlow))
            {
                Error(CriteriaDiagnosticCode.InvalidUsage, "$", null, "Unknown criteria usage.");
                return Result();
            }
            if (!ReadSchema())
                return Result();

            switch (boolean.Root)
            {
                case CriteriaRoot.Unconditional:
                    if (usage != CriteriaUsage.Entry)
                        Error(CriteriaDiagnosticCode.UnconditionalNotAllowed, "$", null, "Unconditional is an Entry-only root mode.");
                    else
                        CheckRequired([], "$");
                    break;
                case CriteriaRoot.Conditional conditional:
                    var coverage = Visit(conditional.Expression, CriteriaPath.Expression, 1, false);
                    // Never certify coverage from partial, malformed, or unresolved trees.
                    // Resolve pinned references and check the expanded tree in M1.06.
                    if (usage == CriteriaUsage.Entry && !invalid && !requiresReferences)
                        CheckRequired(coverage, CriteriaPath.Expression);
                    break;
                default:
                    Error(CriteriaDiagnosticCode.InvalidRoot, "$", null, "Unknown criteria root.");
                    break;
            }
            return Result();
        }

        private CriteriaStructureValidationResult Result() => new(
            invalid ? CriteriaValidationStatus.Invalid :
            requiresReferences ? CriteriaValidationStatus.RequiresReferenceResolution : CriteriaValidationStatus.Valid,
            diagnostics);

        private void Error(CriteriaDiagnosticCode code, string path, string? field, string message)
        {
            invalid = true;
            diagnostics.Add(new(code, path, field, message));
        }

        // Check the minimum invariants of an exact consuming schema, without
        // applying new-schema registration rules to historical schema versions.
        private bool ReadSchema()
        {
            if (schema.Version < 1 || string.IsNullOrWhiteSpace(schema.Code) || schema.Fields is null)
            {
                Error(CriteriaDiagnosticCode.InvalidSchema, "$", null, "A consuming schema with a positive version is required.");
                return false;
            }
            foreach (var field in schema.Fields)
            {
                if (field is null || string.IsNullOrWhiteSpace(field.Key) || !Enum.IsDefined(field.Kind) ||
                    field.Operators is null || field.Options is null || (field.RequiredInRule && !field.RequiredInContext) ||
                    !fields.TryAdd(field.Key, field))
                {
                    Error(CriteriaDiagnosticCode.InvalidSchema, "$", field?.Key, "Invalid or duplicate consuming schema field.");
                    return false;
                }
            }
            return true;
        }

        private static HashSet<string> Empty() => new(StringComparer.Ordinal);

        // Visit counts occurrences (not distinct instances). Each group combines
        // child coverage by polarity, without constructing DNF or rewriting the AST.
        private HashSet<string> Visit(CriteriaExpression expression, string path, int depth, bool negated)
        {
            if (exhausted)
                return Empty();
            if (depth > limits.MaxDepth)
                return Exceed(CriteriaDiagnosticCode.DepthLimitExceeded, path, null, "Criteria depth limit exceeded.");
            if (++nodes > limits.MaxNodes)
                return Exceed(CriteriaDiagnosticCode.NodeLimitExceeded, path, null, "Criteria node limit exceeded.");

            switch (expression)
            {
                case CriteriaExpression.And conjunction:
                    return Group(conjunction.Children, path, depth, negated, isAnd: true);
                case CriteriaExpression.Or disjunction:
                    return Group(disjunction.Children, path, depth, negated, isAnd: false);
                case CriteriaExpression.Not negation:
                    return Visit(negation.Child, CriteriaPath.Child(path), depth + 1, !negated);
                case CriteriaExpression.Comparison comparison:
                    if (comparison.Values.Count > limits.MaxValues - operands)
                        return Exceed(CriteriaDiagnosticCode.OperandLimitExceeded, path, comparison.FieldKey, "Criteria operand limit exceeded.");
                    operands += comparison.Values.Count;
                    CheckComparison(comparison, path);
                    return new HashSet<string>(StringComparer.Ordinal) { comparison.FieldKey };
                case CriteriaExpression.Reference reference:
                    if (reference.DefinitionId == Guid.Empty || reference.Version <= 0)
                        Error(CriteriaDiagnosticCode.InvalidReference, path, null, "A named reference requires an ID and positive pinned version.");
                    else
                    {
                        requiresReferences = true;
                        diagnostics.Add(new(CriteriaDiagnosticCode.ReferenceResolutionRequired, path, null,
                            "Resolve the pinned named criteria before certifying structure and coverage."));
                    }
                    return Empty();
                default:
                    Error(CriteriaDiagnosticCode.InvalidExpression, path, null, "Missing or unknown criteria expression.");
                    return Empty();
            }
        }

        private HashSet<string> Exceed(CriteriaDiagnosticCode code, string path, string? field, string message)
        {
            // Stop the whole traversal, not only the offending subtree.
            exhausted = true;
            Error(code, path, field, message);
            return Empty();
        }

        private HashSet<string> Group(IReadOnlyList<CriteriaExpression> children, string path, int depth,
            bool negated, bool isAnd)
        {
            if (children.Count == 0)
            {
                Error(CriteriaDiagnosticCode.EmptyGroup, path, null, "AND and OR must each have at least one child.");
                return Empty();
            }
            // Positive AND -> union; positive OR -> intersection.
            // Under NOT, De Morgan swaps these two operations.
            bool intersect = isAnd == negated;
            HashSet<string>? coverage = null;
            for (int i = 0; i < children.Count && !exhausted; i++)
            {
                var child = Visit(children[i], CriteriaPath.Child(path, i), depth + 1, negated);
                if (coverage is null)
                    coverage = child;
                else if (intersect)
                    coverage.IntersectWith(child);
                else
                    coverage.UnionWith(child);
            }
            return coverage ?? Empty();
        }

        private void CheckRequired(HashSet<string> coverage, string path)
        {
            // Schema order, never HashSet enumeration order.
            foreach (var field in schema.Fields)
                if (field.RequiredInRule && !coverage.Contains(field.Key))
                    Error(CriteriaDiagnosticCode.RequiredFieldMissing, path, field.Key,
                        "Required Entry field must occur in every structural logical alternative: " + field.Key);
        }

        private void CheckComparison(CriteriaExpression.Comparison comparison, string path)
        {
            var key = comparison.FieldKey;
            if (string.IsNullOrWhiteSpace(key))
            {
                Error(CriteriaDiagnosticCode.MissingFieldKey, path, key, "A nonempty schema field key is required.");
                return;
            }
            if (!fields.TryGetValue(key, out var field))
            {
                Error(CriteriaDiagnosticCode.UnknownField, path, key, "Unknown consuming schema field: " + key);
                return;
            }

            // The schema-only compatibility path supports legacy positive operators.
            // Explicit V2 permissions always replace that mapping.
            var legacy = PositiveOperator(comparison.Operator);
            if (permissions is null && legacy is null)
                Error(CriteriaDiagnosticCode.OperatorNotEnabled, path, key, "Boolean comparison operator not enabled: " + comparison.Operator);
            else if (!(permissions?.Allows(key, comparison.Operator) ??
                       (legacy is { } op && field.Operators.Contains(op))))
                Error(CriteriaDiagnosticCode.OperatorNotAllowed, path, key, "Operator not allowed on the consuming schema field.");

            bool range = comparison.Operator is BooleanComparisonOperator.Between or BooleanComparisonOperator.NotBetween;
            bool ordered = range || comparison.Operator is BooleanComparisonOperator.Gt or BooleanComparisonOperator.Gte
                or BooleanComparisonOperator.Lt or BooleanComparisonOperator.Lte;
            if (ordered && field.Kind is not (FieldKind.Number or FieldKind.String))
                Error(CriteriaDiagnosticCode.IncompatibleOperator, path, key, "Ordered comparisons require a number or string field.");

            var count = comparison.Values.Count;
            bool arity = comparison.Operator switch
            {
                BooleanComparisonOperator.In or BooleanComparisonOperator.NotIn => count > 0,
                BooleanComparisonOperator.Between or BooleanComparisonOperator.NotBetween =>
                    count == 2 || (count == 1 && field.Kind == FieldKind.Number),
                _ => count == 1
            };
            if (!arity)
                Error(CriteriaDiagnosticCode.InvalidOperandCount, path, key, "Invalid operand count for comparison.");

            bool comparable = true;
            foreach (var value in comparison.Values)
            {
                if (value is null || value.Kind != field.Kind || value is FieldValue.Text { Value: null })
                {
                    comparable = false;
                    Error(CriteriaDiagnosticCode.InvalidOperandType, path, key, "Every operand must match the schema field kind.");
                }
                else if (field.Options.Length > 0 && !field.Options.Contains(value.OptionText, StringComparer.Ordinal))
                    Error(CriteriaDiagnosticCode.UnknownOption, path, key, "Operand is not an allowed schema option.");
            }

            // Decimal comparisons are exact. A historical schema explicitly
            // permitting string BETWEEN retains two ordinal text bounds.
            if (range && count == 2 && comparable)
            {
                bool reversed = (comparison.Values[0], comparison.Values[1]) switch
                {
                    (FieldValue.Number lower, FieldValue.Number upper) => lower.Value > upper.Value,
                    (FieldValue.Text lower, FieldValue.Text upper) => StringComparer.Ordinal.Compare(lower.Value, upper.Value) > 0,
                    _ => false
                };
                if (reversed)
                    Error(CriteriaDiagnosticCode.InvalidRange, path, key, "Range lower bound exceeds upper bound.");
            }
        }

        private static CriterionOperator? PositiveOperator(BooleanComparisonOperator op) => op switch
        {
            BooleanComparisonOperator.Eq => CriterionOperator.Eq,
            BooleanComparisonOperator.In => CriterionOperator.In,
            BooleanComparisonOperator.Gt => CriterionOperator.Gt,
            BooleanComparisonOperator.Gte => CriterionOperator.Gte,
            BooleanComparisonOperator.Lt => CriterionOperator.Lt,
            BooleanComparisonOperator.Lte => CriterionOperator.Lte,
            BooleanComparisonOperator.Between => CriterionOperator.Between,
            _ => null
        };
    }
}
