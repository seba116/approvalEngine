using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Approval;

[JsonConverter(typeof(ApprovalEnumConverter<FieldKind>))]
public enum FieldKind
{
    [JsonStringEnumMemberName("string")] String,
    [JsonStringEnumMemberName("number")] Number,
    [JsonStringEnumMemberName("boolean")] Boolean
}

[JsonConverter(typeof(ApprovalEnumConverter<CriterionOperator>))]
public enum CriterionOperator
{
    [JsonStringEnumMemberName("EQ")] Eq,
    [JsonStringEnumMemberName("IN")] In,
    [JsonStringEnumMemberName("GT")] Gt,
    [JsonStringEnumMemberName("GTE")] Gte,
    [JsonStringEnumMemberName("LT")] Lt,
    [JsonStringEnumMemberName("LTE")] Lte,
    [JsonStringEnumMemberName("BETWEEN")] Between
}

[JsonConverter(typeof(ApprovalEnumConverter<SignatureNodeType>))]
public enum SignatureNodeType
{
    [JsonStringEnumMemberName("USER")] User,
    [JsonStringEnumMemberName("N_OF")] NOf,
    [JsonStringEnumMemberName("ALL_OF")] AllOf,
    [JsonStringEnumMemberName("AND")] And,
    [JsonStringEnumMemberName("OR")] Or
}

internal sealed class ApprovalEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    static readonly Dictionary<TEnum, string> Names = Enum.GetValues<TEnum>()
        .ToDictionary(value => value, value =>
        {
            var name = value.ToString();
            return typeof(TEnum).GetField(name)!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name ?? name;
        });

    static readonly Dictionary<string, TEnum> Values = Names
        .ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.Ordinal);

    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value))
            return value;

        throw new JsonException($"Expected a valid {typeof(TEnum).Name} name.");
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        if (!Names.TryGetValue(value, out var name))
            throw new JsonException($"Unknown {typeof(TEnum).Name} value: {value}.");

        writer.WriteStringValue(name);
    }
}
