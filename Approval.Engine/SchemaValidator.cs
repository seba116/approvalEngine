namespace Approval;

public static class SchemaValidator
{
    /// <summary>Validates a new schema version before it is saved.</summary>
    public static void Validate(Schema schema)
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
}
