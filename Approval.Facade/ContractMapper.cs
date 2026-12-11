using System.Text.Json;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

internal static class ContractMapper
{
    // Generated enum members carry their original OpenAPI wire names.
    static string WireName<T>(T value) where T : struct, Enum
    {
        var member = typeof(T).GetField(value.ToString())!;
        return System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Text.Json.Serialization.JsonStringEnumMemberNameAttribute>(member)?.Name
            ?? System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Runtime.Serialization.EnumMemberAttribute>(member)?.Value
            ?? value.ToString();
    }
    static T ParseWire<T>(string name) where T : struct, Enum =>
        Enum.GetValues<T>().First(v => string.Equals(WireName(v), name, StringComparison.OrdinalIgnoreCase));
    static FieldKind Kind(Wire.FieldKind value) => WireName(value).ToLowerInvariant() switch
    {
        "string" => FieldKind.String, "number" => FieldKind.Number, "boolean" => FieldKind.Boolean,
        _ => throw new ArgumentException("Expected a valid FieldKind name.")
    };
    static CriterionOperator Operator(Wire.CriterionOperator value) =>
        Enum.TryParse<CriterionOperator>(WireName(value), true, out var op) && Enum.IsDefined(op)
            ? op : throw new ArgumentException("Expected a valid CriterionOperator name.");
    static SignatureNodeType NodeType(Wire.SignatureNodeType value) =>
        Enum.TryParse<SignatureNodeType>(WireName(value).Replace("_", ""), true, out var type) && Enum.IsDefined(type)
            ? type : throw new ArgumentException("Expected a valid SignatureNodeType name.");

    static JsonElement Token(object? value) => value is JsonElement token ? token : JsonSerializer.SerializeToElement(value);
    static FieldValue Scalar(object? value)
    {
        var token = Token(value);
        return token.ValueKind switch
        {
            JsonValueKind.Number => FieldValue.Number.Parse(token.GetRawText()),
            JsonValueKind.String => new FieldValue.Text(token.GetString()!),
            JsonValueKind.True => new FieldValue.Boolean(true),
            JsonValueKind.False => new FieldValue.Boolean(false),
            _ => throw new ArgumentException("A field value must be a JSON number, string, or boolean.")
        };
    }

    public static Schema ToDomain(Wire.ApprovalSchema x) => new(x.Code, x.Version, x.Fields.Select(f =>
        new Field(f.Key, f.Label, Kind(f.Kind), f.Operators.Select(Operator).ToArray(), f.Options.ToArray(), f.RequiredInContext ?? true, f.RequiredInRule ?? false)).ToArray());
    public static Policy ToDomain(Wire.Policy x) => new(x.Name, x.Priority, x.Criteria.Select(c =>
        new Criterion(c.Key, Operator(c.Op), c.Values.Select(Scalar).ToArray())).ToArray(), ToDomain(x.Expression));
    static Node ToDomain(Wire.SignatureNode x) => new(NodeType(x.Type), x.Target, x.N ?? 1, x.Children?.Select(ToDomain).ToArray());
    public static App.SimulationRequest ToApplication(Wire.SimulationRequest x) => new(x.Code, x.SchemaVersion,
        x.Context.ToDictionary(p => p.Key, p => Token(p.Value)), x.Signers.ToArray());

    public static Wire.ApprovalSchema ToWire(Schema x) => new() { Code = x.Code, Version = x.Version,
        Fields = x.Fields.Select(f => new Wire.Field { Key = f.Key, Label = f.Label, Kind = ParseWire<Wire.FieldKind>(f.Kind.ToString()),
            Operators = f.Operators.Select(o => ParseWire<Wire.CriterionOperator>(o.ToString())).ToList(), Options = f.Options.ToList(),
            RequiredInContext = f.RequiredInContext, RequiredInRule = f.RequiredInRule }).ToList() };
    public static Wire.RuleRow ToWire(App.RuleRow x) => new() { Id = x.Id, Version = x.Version, Customer = x.Customer, Code = x.Code,
        SchemaVersion = x.SchemaVersion, Status = ParseWire<Wire.RuleRowStatus>(x.Status), Json = StoredPayload(x.ToPolicy()), Maker = x.Maker, Checker = x.Checker };
    public static Wire.TestCaseRow ToWire(App.TestCaseRow x) => new() { Id = x.Id, Customer = x.Customer, Suite = x.Suite, Name = x.Name, Json = StoredPayload(x.ToBusinessCase()) };
    public static Wire.TestExecutionRow ToWire(App.TestExecutionRow x) => new() { Id = x.Id, Customer = x.Customer, CaseId = x.CaseId,
        Passed = x.Passed, Json = StoredPayload(x.ToDetails()), At = x.At };

    static readonly JsonSerializerOptions payloadOptions = ApprovalJson.CreateOptions();
    static string StoredPayload<T>(T payload) => JsonSerializer.Serialize(payload, payloadOptions);
    static Wire.Groups MapGroups(Dictionary<string,string[]> groups)
    {
        var result = new Wire.Groups();
        foreach (var pair in groups) result.Add(pair.Key, new System.Collections.ObjectModel.Collection<string>(pair.Value.ToList()));
        return result;
    }
    public static Wire.SimulationResult ToWire(App.SimulationResult x) => new() { Approved = x.Approved,
        Selected = x.Selected.Select(r => new Wire.SelectedRule { Id = r.Id, Version = r.Version, Name = r.Name, Priority = r.Priority, Used = r.Used?.ToList() }).ToList(),
        Configuration = x.Configuration.Select(r => new Wire.RuleVersion { Id = r.Id, Version = r.Version, Status = ParseWire<Wire.RuleVersionStatus>(r.Status) }).ToList(),
        Groups = MapGroups(x.Groups) };
}
