using System.Text.Json;
using System.Text.Json.Serialization;

namespace Approval.Api;

/// <summary>Reject ambiguous envelopes and repeated field grants before binding the V2 commands.</summary>
internal sealed class CriteriaRequestJsonConverter<T> : JsonConverter<T> where T : class
{
    // Generated request DTOs declare their exact wire names. Keep the existing V1 settings untouched.
    private static readonly JsonSerializerOptions Strict = new() { AllowDuplicateProperties = false };

    public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<T>(ref reader, Strict);

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, Strict);
}
