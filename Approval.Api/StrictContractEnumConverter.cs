using System.Reflection;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Approval.Api;

// Only generated transport enums need exact OpenAPI wire names.
public sealed class StrictContractEnumConverter : JsonConverterFactory
{
    public override bool CanConvert(Type type) => type.IsEnum && type.Namespace == "Approval.Contracts";
    public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
        (JsonConverter)Activator.CreateInstance(typeof(StrictEnum<>).MakeGenericType(type), nonPublic: true)!;

    sealed class StrictEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        static string Name(T value)
        {
            var member = typeof(T).GetField(value.ToString())!;
            var name = member.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name
                ?? member.GetCustomAttribute<EnumMemberAttribute>()?.Value ?? value.ToString();
            return typeof(T).Name switch
            {
                "FieldKind" => name.ToLowerInvariant(),
                "CriterionOperator" => name.ToUpperInvariant(),
                "SignatureNodeType" => name.Replace("_", "").ToUpperInvariant() switch
                {
                    "NOF" => "N_OF", "ALLOF" => "ALL_OF", var other => other
                },
                _ => name
            };
        }
        static readonly Dictionary<string,T> Values = Enum.GetValues<T>().ToDictionary(Name, StringComparer.Ordinal);
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value)) return value;
            throw new JsonException($"Expected a valid {typeof(T).Name} name.");
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (!Enum.IsDefined(value)) throw new JsonException($"Invalid {typeof(T).Name}.");
            writer.WriteStringValue(Name(value));
        }
    }
}
