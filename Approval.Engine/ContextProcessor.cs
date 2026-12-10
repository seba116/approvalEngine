using System.Collections.ObjectModel;

namespace Approval;

public sealed class ApprovalContext
{
    internal ApprovalContext(Schema schema, Dictionary<string, FieldValue> values)
    {
        Code = schema.Code;
        SchemaVersion = schema.Version;
        Values = new ReadOnlyDictionary<string, FieldValue>(values);
    }

    public string Code { get; }
    public int SchemaVersion { get; }
    public IReadOnlyDictionary<string, FieldValue> Values { get; }
}

public static class ContextProcessor
{
    /// <summary>Prepares a validated context from typed values supplied by the caller.</summary>
    public static ApprovalContext Prepare(Schema schema, IReadOnlyDictionary<string, FieldValue> input) =>
        Prepare(schema, key => input.GetValueOrDefault(key));

    /// <summary>Reads and validates only the fields declared by the requested schema.</summary>
    public static ApprovalContext Prepare(Schema schema, Func<string, FieldValue?> readField)
    {
        var values = new Dictionary<string, FieldValue>();
        foreach (var field in schema.Fields)
        {
            var value = readField(field.Key);
            if (value is null)
            {
                if (field.RequiredInContext)
                    throw new ArgumentException("Missing " + field.Key);
                continue;
            }

            if (value.Kind != field.Kind)
                throw new ArgumentException("Invalid context type: " + field.Key);

            values.Add(field.Key, value);
        }

        return new ApprovalContext(schema, values);
    }
}
