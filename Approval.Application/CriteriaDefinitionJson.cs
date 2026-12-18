using System.Text;
using System.Text.Json;

namespace Approval;

/// <summary>Limits for the new internal versioned document, not existing Policy JSON.</summary>
public sealed class CriteriaCodecLimits
{
    public const int DefaultDocumentBytes = 256 * 1024;
    public const int DefaultJsonDepth = 64;

    public CriteriaCodecLimits(CriteriaTraversalLimits? traversal = null,
        int maxDocumentBytes = DefaultDocumentBytes, int maxJsonDepth = DefaultJsonDepth)
    {
        Traversal = traversal ?? new CriteriaTraversalLimits();
        MaxDocumentBytes = Bound(maxDocumentBytes, DefaultDocumentBytes, nameof(maxDocumentBytes));
        MaxJsonDepth = Bound(maxJsonDepth, DefaultJsonDepth, nameof(maxJsonDepth));
    }

    public CriteriaTraversalLimits Traversal { get; }
    public int MaxDocumentBytes { get; }
    public int MaxJsonDepth { get; }

    private static int Bound(int value, int maximum, string name) =>
        value is > 0 && value <= maximum ? value : throw new ArgumentOutOfRangeException(name);
}

/// <summary>
/// Strict internal codec with explicit semantics. It is not a Policy wire
/// contract, migration or evaluator. Representable invalid structure is left
/// for structural validation; malformed documents never become unconditional.
/// </summary>
public static class CriteriaDefinitionJson
{
    private static readonly JsonSerializerOptions Scalars = ApprovalJson.CreateOptions();
    private static readonly IReadOnlyDictionary<BooleanComparisonOperator, string> OperatorNames =
        new Dictionary<BooleanComparisonOperator, string>
        {
            [BooleanComparisonOperator.Eq] = "EQ",
            [BooleanComparisonOperator.Ne] = "NE",
            [BooleanComparisonOperator.In] = "IN",
            [BooleanComparisonOperator.NotIn] = "NOT_IN",
            [BooleanComparisonOperator.Gt] = "GT",
            [BooleanComparisonOperator.Gte] = "GTE",
            [BooleanComparisonOperator.Lt] = "LT",
            [BooleanComparisonOperator.Lte] = "LTE",
            [BooleanComparisonOperator.Between] = "BETWEEN",
            [BooleanComparisonOperator.NotBetween] = "NOT_BETWEEN"
        };
    private static readonly IReadOnlyDictionary<string, BooleanComparisonOperator> Operators =
        OperatorNames.ToDictionary(x => x.Value, x => x.Key, StringComparer.Ordinal);

    internal static BooleanComparisonOperator ReadOperator(string name) =>
        name is not null && Operators.TryGetValue(name, out var op)
            ? op : throw new JsonException("Unknown Boolean comparison operator.");

    public static string Serialize(CriteriaDefinition definition, CriteriaCodecLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var budget = new Budget(limits ?? new CriteriaCodecLimits());
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = budget.Limits.MaxJsonDepth });
        writer.WriteStartObject();
        writer.WriteNumber("semanticsVersion", (int)definition.SemanticsVersion);
        switch (definition)
        {
            case CriteriaDefinition.LegacyFlatCriteria legacy:
                writer.WriteStartArray("criteria");
                foreach (var criterion in legacy.Criteria)
                {
                    budget.Node(1);
                    writer.WriteStartObject();
                    WriteString(writer, "key", criterion.Key, budget);
                    writer.WritePropertyName("op");
                    JsonSerializer.Serialize(writer, criterion.Operator, Scalars);
                    WriteValues(writer, criterion.Values, budget);
                    writer.WriteEndObject();
                    budget.Output(writer);
                }
                writer.WriteEndArray();
                break;
            case CriteriaDefinition.BooleanCriteria { Root: CriteriaRoot.Unconditional }:
                writer.WriteString("mode", "unconditional");
                break;
            case CriteriaDefinition.BooleanCriteria { Root: CriteriaRoot.Conditional conditional }:
                writer.WriteString("mode", "conditional");
                writer.WritePropertyName("expression");
                WriteExpression(writer, conditional.Expression, budget, 1);
                break;
            default:
                throw new JsonException("Unsupported criteria definition.");
        }
        writer.WriteEndObject();
        budget.Output(writer);
        writer.Flush();
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    public static CriteriaDefinition Deserialize(string json, CriteriaCodecLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(json);
        var budget = new Budget(limits ?? new CriteriaCodecLimits());
        budget.Text(json);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = budget.Limits.MaxJsonDepth });
        try
        {
            var root = Object(doc.RootElement);
            return Integer(Required(root, "semanticsVersion")) switch
            {
                (int)CriteriaSemanticsVersion.LegacyFlatV1 => ReadLegacy(root, budget),
                (int)CriteriaSemanticsVersion.BooleanTreeV2 => ReadBoolean(root, budget),
                _ => throw new JsonException("Unknown criteria semantics version.")
            };
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new JsonException("Invalid criteria document.", ex);
        }
    }

    private static CriteriaDefinition.LegacyFlatCriteria ReadLegacy(Dictionary<string, JsonElement> root, Budget budget)
    {
        Exact(root, "semanticsVersion", "criteria");
        var criteria = new List<Criterion>();
        foreach (var element in Array(root["criteria"]))
        {
            budget.Node(1);
            var fields = Object(element);
            Exact(fields, "key", "op", "values");
            criteria.Add(new Criterion(String(fields["key"]),
                fields["op"].Deserialize<CriterionOperator>(Scalars),
                ReadValues(fields["values"], budget)));
        }
        return LegacyCriteriaAdapter.FromLegacy(criteria);
    }

    private static CriteriaDefinition.BooleanCriteria ReadBoolean(Dictionary<string, JsonElement> root, Budget budget)
    {
        switch (String(Required(root, "mode")))
        {
            case "unconditional":
                Exact(root, "semanticsVersion", "mode");
                return new(new CriteriaRoot.Unconditional());
            case "conditional":
                Exact(root, "semanticsVersion", "mode", "expression");
                return new(new CriteriaRoot.Conditional(ReadExpression(root["expression"], budget, 1)));
            default:
                throw new JsonException("Unknown Boolean criteria mode.");
        }
    }

    private static CriteriaExpression ReadExpression(JsonElement element, Budget budget, int depth)
    {
        budget.Node(depth);
        var fields = Object(element);
        switch (String(Required(fields, "kind")))
        {
            case "and":
                Exact(fields, "kind", "children");
                return new CriteriaExpression.And(Array(fields["children"]).Select(c => ReadExpression(c, budget, depth + 1)));
            case "or":
                Exact(fields, "kind", "children");
                return new CriteriaExpression.Or(Array(fields["children"]).Select(c => ReadExpression(c, budget, depth + 1)));
            case "not":
                Exact(fields, "kind", "child");
                return new CriteriaExpression.Not(ReadExpression(fields["child"], budget, depth + 1));
            case "comparison":
                Exact(fields, "kind", "fieldKey", "op", "values");
                var op = ReadOperator(String(fields["op"]));
                return new CriteriaExpression.Comparison(String(fields["fieldKey"]), op, ReadValues(fields["values"], budget));
            case "reference":
                Exact(fields, "kind", "definitionId", "version");
                if (!Guid.TryParseExact(String(fields["definitionId"]), "D", out var id))
                    throw new JsonException("Expected a criteria definition ID.");
                return new CriteriaExpression.Reference(id, Integer(fields["version"]));
            default:
                throw new JsonException("Unknown criteria expression kind.");
        }
    }

    private static FieldValue[] ReadValues(JsonElement element, Budget budget)
    {
        var items = Array(element);
        budget.Values(element.GetArrayLength());
        return items.Select(value => value.Deserialize<FieldValue>(Scalars)
            ?? throw new JsonException("A criteria operand cannot be null.")).ToArray();
    }

    private static void WriteExpression(Utf8JsonWriter writer, CriteriaExpression expression, Budget budget, int depth)
    {
        budget.Node(depth);
        writer.WriteStartObject();
        switch (expression)
        {
            case CriteriaExpression.And conjunction:
                WriteGroup(writer, "and", conjunction.Children, budget, depth);
                break;
            case CriteriaExpression.Or disjunction:
                WriteGroup(writer, "or", disjunction.Children, budget, depth);
                break;
            case CriteriaExpression.Not negation:
                writer.WriteString("kind", "not");
                writer.WritePropertyName("child");
                WriteExpression(writer, negation.Child, budget, depth + 1);
                break;
            case CriteriaExpression.Comparison comparison:
                writer.WriteString("kind", "comparison");
                WriteString(writer, "fieldKey", comparison.FieldKey, budget);
                if (!OperatorNames.TryGetValue(comparison.Operator, out var op))
                    throw new JsonException("Unknown Boolean comparison operator.");
                writer.WriteString("op", op);
                WriteValues(writer, comparison.Values, budget);
                break;
            case CriteriaExpression.Reference reference:
                writer.WriteString("kind", "reference");
                writer.WriteString("definitionId", reference.DefinitionId);
                writer.WriteNumber("version", reference.Version);
                break;
            default:
                throw new JsonException("Unknown criteria expression kind.");
        }
        writer.WriteEndObject();
        budget.Output(writer);
    }

    private static void WriteGroup(Utf8JsonWriter writer, string kind, IReadOnlyList<CriteriaExpression> children, Budget budget, int depth)
    {
        writer.WriteString("kind", kind);
        writer.WriteStartArray("children");
        foreach (var child in children)
            WriteExpression(writer, child, budget, depth + 1);
        writer.WriteEndArray();
    }

    private static void WriteValues(Utf8JsonWriter writer, IReadOnlyList<FieldValue> values, Budget budget)
    {
        budget.Values(values.Count);
        writer.WriteStartArray("values");
        foreach (var value in values)
        {
            if (value is FieldValue.Text text) budget.Text(text.Value);
            if (value is FieldValue.Number { SourceText: { } source }) budget.Text(source);
            JsonSerializer.Serialize<FieldValue>(writer, value, Scalars);
            budget.Output(writer);
        }
        writer.WriteEndArray();
    }

    private static void WriteString(Utf8JsonWriter writer, string name, string value, Budget budget)
    {
        budget.Text(value);
        writer.WriteString(name, value);
        budget.Output(writer);
    }

    private static Dictionary<string, JsonElement> Object(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new JsonException("Expected an object");
        var fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!fields.TryAdd(property.Name, property.Value))
                throw new JsonException("Duplicate criteria document property.");
        return fields;
    }

    private static void Exact(Dictionary<string, JsonElement> fields, params string[] names)
    {
        if (fields.Count != names.Length || names.Any(name => !fields.ContainsKey(name)))
            throw new JsonException("Missing, unexpected or mixed criteria document properties.");
    }

    private static JsonElement Required(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out var value) ? value : throw new JsonException("Missing required property: " + name);

    private static string String(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new JsonException("Expected a string.");

    private static int Integer(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number : throw new JsonException("Expected an integer.");

    private static JsonElement.ArrayEnumerator Array(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : throw new JsonException("Expected an array.");

    private sealed class Budget(CriteriaCodecLimits limits)
    {
        private int nodes;
        private int values;
        public CriteriaCodecLimits Limits { get; } = limits;

        public void Node(int depth)
        {
            if (depth > Limits.Traversal.MaxDepth || ++nodes > Limits.Traversal.MaxNodes)
                throw new JsonException("Criteria document exceeds the depth or node limit.");
        }

        public void Values(int count)
        {
            if (count > Limits.Traversal.MaxValues - values)
                throw new JsonException("Criteria document exceeds the operand limit.");
            values += count;
        }

        public void Text(string text)
        {
            if (Encoding.UTF8.GetByteCount(text) > Limits.MaxDocumentBytes)
                throw new JsonException("Criteria document exceeds the byte limit.");
        }

        public void Output(Utf8JsonWriter writer)
        {
            if (writer.BytesCommitted + writer.BytesPending > Limits.MaxDocumentBytes)
                throw new JsonException("Criteria document exceeds the byte limit.");
        }
    }
}
