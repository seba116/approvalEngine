using System.Collections.ObjectModel;

namespace Approval;

/// <summary>Initial values bound to one exact revision of the consuming schema.</summary>
public interface IWorkflowContext
{
    string Code { get; }
    int SchemaVersion { get; }
    IReadOnlyDictionary<string, FieldValue> Values { get; }
}

public sealed class ApprovalContext : IWorkflowContext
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
    /// <summary>Bind the complete initial request to the exact field and option domains.</summary>
    public static ApprovalContext PrepareInitial(Schema schema, IReadOnlyDictionary<string, FieldValue> input)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(input);
        var values = new Dictionary<string, FieldValue>(input, StringComparer.Ordinal);
        foreach (var field in schema.Fields)
        {
            if (values.TryGetValue(field.Key, out var actual) && actual is null)
                throw new ArgumentException("Null context value for " + field.Key, nameof(input));
            CriteriaComparison.ValidateActual(field, actual);
        }

        var unknown = values.Keys.Except(schema.Fields.Select(f => f.Key), StringComparer.Ordinal).FirstOrDefault();
        if (unknown is not null)
            throw new ArgumentException("Unknown context field: " + unknown, nameof(input));
        return new ApprovalContext(schema, values);
    }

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
