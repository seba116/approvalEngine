using System.Text.Json;
using System.Text.Json.Serialization;
using Wire = Approval.Contracts;

namespace Approval.Api;

/// <summary>
/// The existing draft endpoint accepts only the unversioned legacy Policy
/// contract. Reject explicit future criteria markers before model binding can
/// ignore them and accidentally admit a flat (possibly empty) criteria list.
/// Delegate all other legacy JSON behavior to the existing serializer.
/// </summary>
internal sealed class LegacyDraftRequestJsonConverter : JsonConverter<Wire.DraftRequest>
{
    private static bool IsReserved(string name) =>
        name.Equals("entry", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("criteriaDefinition", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("minimumDistinctSignatures", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("allowApprovalWithoutSignatures", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("criteriaSemanticsVersion", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("semanticsVersion", StringComparison.OrdinalIgnoreCase);

    public override Wire.DraftRequest? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        RejectVersionedMarkers(root);
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.EnumerateObject().Count(p => p.Name.Equals("executionDocument", StringComparison.OrdinalIgnoreCase)) > 1)
                throw new JsonException("Duplicate execution document.");
            // Inspect every policy occurrence, including casing variants, rather
            // than letting a later duplicate hide an explicit version marker.
            foreach (var property in root.EnumerateObject())
                if (property.Name.Equals("policy", StringComparison.OrdinalIgnoreCase))
                    RejectVersionedMarkers(property.Value);
        }
        return root.Deserialize<Wire.DraftRequest>(WithoutGuard(options));
    }

    public override void Write(Utf8JsonWriter writer, Wire.DraftRequest value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, WithoutGuard(options));

    private static void RejectVersionedMarkers(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object &&
            value.EnumerateObject().Any(property => IsReserved(property.Name)))
            throw new JsonException("Unexpected versioned criteria or execution setting in a legacy policy.");
    }

    private static JsonSerializerOptions WithoutGuard(JsonSerializerOptions options)
    {
        var legacy = new JsonSerializerOptions(options);
        for (var i = legacy.Converters.Count - 1; i >= 0; i--)
            if (legacy.Converters[i] is LegacyDraftRequestJsonConverter)
                legacy.Converters.RemoveAt(i);
        return legacy;
    }
}
