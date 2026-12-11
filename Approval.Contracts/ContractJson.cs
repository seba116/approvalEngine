using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Approval.Contracts;

public static class ContractJson
{
    public static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options);
        return options;
    }

    public static void Configure(JsonSerializerOptions options)
    {
        options.Converters.Insert(0, new WireEnumFactory());
        options.Converters.Insert(0, new ScalarFactory());
    }

    // NSwag represents the scalar oneOf as a generated type. Preserve its exact
    // JSON token, including decimal precision, across both mapping directions.
    sealed class ScalarFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => type.Namespace == typeof(ContractJson).Namespace && type.Name == "FieldValue";
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(ScalarConverter<>).MakeGenericType(type), nonPublic: true)!;
    }

    sealed class ScalarConverter<T> : JsonConverter<T> where T : class
    {
        static readonly ConditionalWeakTable<T, Holder> Tokens = new();
        sealed record Holder(JsonElement Value);
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var token = document.RootElement;
            if (token.ValueKind is not (JsonValueKind.Number or JsonValueKind.String or JsonValueKind.True or JsonValueKind.False))
                throw new JsonException("A field value must be a JSON number, string, or boolean.");
            var value = (T)Activator.CreateInstance(typeof(T))!;
            Tokens.Add(value, new(token.Clone()));
            return value;
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (!Tokens.TryGetValue(value, out var token))
                throw new JsonException("Missing scalar field value.");
            token.Value.WriteTo(writer);
        }
    }

    sealed class WireEnumFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => type.IsEnum && type.Namespace == typeof(ContractJson).Namespace;
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(WireEnumConverter<>).MakeGenericType(type), nonPublic: true)!;
    }

    sealed class WireEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        static readonly Dictionary<T, string> Names = typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static)
            .ToDictionary(f => (T)f.GetValue(null)!, f => f.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()?.Name
                ?? f.GetCustomAttribute<EnumMemberAttribute>()?.Value
                ?? (typeof(T).Name == "FieldKind" ? f.Name.ToLowerInvariant()
                    : typeof(T).Name == "CriterionOperator" ? f.Name.ToUpperInvariant()
                    : typeof(T).Name == "SignatureNodeType" ? f.Name.Replace("NOf", "N_OF").Replace("AllOf", "ALL_OF").ToUpperInvariant()
                    : f.Name));
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
                foreach (var pair in Names)
                    if (pair.Value == reader.GetString()) return pair.Key;
            throw new JsonException($"Expected a valid {typeof(T).Name} name.");
        }
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Names[value]);
    }
}
