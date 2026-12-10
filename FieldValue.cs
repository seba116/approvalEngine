using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Approval;

[JsonConverter(typeof(FieldValueJsonConverter))]
public abstract record FieldValue
{
    private FieldValue() { }

    public abstract FieldKind Kind { get; }
    internal abstract string OptionText { get; }

    public sealed record Number : FieldValue
    {
        public Number(decimal value) : this(value, null) { }

        internal Number(decimal value, string? jsonText)
        {
            Value = value;
            JsonText = jsonText;
        }

        public decimal Value { get; }
        public override FieldKind Kind => FieldKind.Number;
        // Existing schema options are strings and can distinguish 1.00 from 1.
        internal string? JsonText { get; }
        internal override string OptionText => JsonText ?? Value.ToString(CultureInfo.InvariantCulture);
    }

    public sealed record Text(string Value) : FieldValue
    {
        public override FieldKind Kind => FieldKind.String;
        internal override string OptionText => Value;
    }

    public sealed record Boolean(bool Value) : FieldValue
    {
        public override FieldKind Kind => FieldKind.Boolean;
        internal override string OptionText => Value.ToString();
    }
}

internal sealed class FieldValueJsonConverter : JsonConverter<FieldValue>
{
    public override bool HandleNull => true;

    public override FieldValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Number when reader.TryGetDecimal(out var number) => new FieldValue.Number(
                number,
                reader.HasValueSequence
                    ? Encoding.UTF8.GetString(reader.ValueSequence.ToArray())
                    : Encoding.UTF8.GetString(reader.ValueSpan)),
            JsonTokenType.Number => throw new JsonException("Number is outside the supported decimal range."),
            JsonTokenType.String => new FieldValue.Text(reader.GetString()!),
            JsonTokenType.True => new FieldValue.Boolean(true),
            JsonTokenType.False => new FieldValue.Boolean(false),
            _ => throw new JsonException("A field value must be a JSON number, string, or boolean.")
        };

    public override void Write(Utf8JsonWriter writer, FieldValue value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case FieldValue.Number { JsonText: { } jsonText }:
                writer.WriteRawValue(jsonText);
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
