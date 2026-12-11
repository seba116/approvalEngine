using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Approval;

public static class ApprovalJson
{
    public static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options);
        return options;
    }

    public static void Configure(JsonSerializerOptions options)
    {
        options.Converters.Add(new EnumNames<FieldKind>(
            (FieldKind.String, "string"), (FieldKind.Number, "number"), (FieldKind.Boolean, "boolean")));
        options.Converters.Add(new EnumNames<CriterionOperator>(
            (CriterionOperator.Eq, "EQ"), (CriterionOperator.In, "IN"), (CriterionOperator.Gt, "GT"),
            (CriterionOperator.Gte, "GTE"), (CriterionOperator.Lt, "LT"), (CriterionOperator.Lte, "LTE"),
            (CriterionOperator.Between, "BETWEEN")));
        options.Converters.Add(new EnumNames<SignatureNodeType>(
            (SignatureNodeType.User, "USER"), (SignatureNodeType.NOf, "N_OF"), (SignatureNodeType.AllOf, "ALL_OF"),
            (SignatureNodeType.And, "AND"), (SignatureNodeType.Or, "OR")));
        options.Converters.Add(new FieldValueConverter());
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers = { RequireDiscriminatingProperties }
        };
    }

    static void RequireDiscriminatingProperties(JsonTypeInfo typeInfo)
    {
        var requiredName = typeInfo.Type == typeof(Field) ? nameof(Field.Kind)
            : typeInfo.Type == typeof(Criterion) ? nameof(Criterion.Op)
            : typeInfo.Type == typeof(Node) ? nameof(Node.Type)
            : null;
        if (requiredName is null)
            return;

        var serializedName = typeInfo.Options.PropertyNamingPolicy?.ConvertName(requiredName) ?? requiredName;
        typeInfo.Properties.Single(property => property.Name == serializedName).IsRequired = true;
    }

    sealed class EnumNames<TEnum>(params (TEnum Value, string Name)[] entries) : JsonConverter<TEnum>
        where TEnum : struct, Enum
    {
        readonly Dictionary<TEnum, string> names = entries.ToDictionary(entry => entry.Value, entry => entry.Name);
        readonly Dictionary<string, TEnum> values = entries.ToDictionary(entry => entry.Name, entry => entry.Value, StringComparer.Ordinal);

        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && values.TryGetValue(reader.GetString()!, out var value))
                return value;

            throw new JsonException($"Expected a valid {typeof(TEnum).Name} name.");
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
        {
            if (!names.TryGetValue(value, out var name))
                throw new JsonException($"Unknown {typeof(TEnum).Name} value: {value}.");

            writer.WriteStringValue(name);
        }
    }

    sealed class FieldValueConverter : JsonConverter<FieldValue>
    {
        public override bool HandleNull => true;

        public override FieldValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.Number => ReadNumber(ref reader),
                JsonTokenType.String => new FieldValue.Text(reader.GetString()!),
                JsonTokenType.True => new FieldValue.Boolean(true),
                JsonTokenType.False => new FieldValue.Boolean(false),
                _ => throw new JsonException("A field value must be a JSON number, string, or boolean.")
            };

        static FieldValue.Number ReadNumber(ref Utf8JsonReader reader)
        {
            try
            {
                var text = reader.HasValueSequence
                    ? Encoding.UTF8.GetString(reader.ValueSequence.ToArray())
                    : Encoding.UTF8.GetString(reader.ValueSpan);
                return FieldValue.Number.Parse(text);
            }
            catch (OverflowException e)
            {
                throw new JsonException("Number is outside the supported decimal range.", e);
            }
        }

        public override void Write(Utf8JsonWriter writer, FieldValue value, JsonSerializerOptions options)
        {
            switch (value)
            {
                case FieldValue.Number { SourceText: { } sourceText }:
                    writer.WriteRawValue(sourceText);
                    break;
                case FieldValue.Number number:
                    writer.WriteNumberValue(number.Value);
                    break;
                case FieldValue.Text text:
                    writer.WriteStringValue(text.Value);
                    break;
                case FieldValue.Boolean boolean:
                    writer.WriteBooleanValue(boolean.Value);
                    break;
                default:
                    throw new JsonException("A field value must be a number, string, or boolean.");
            }
        }
    }
}
