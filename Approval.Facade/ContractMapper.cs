using System.Text.Json;
using App = Approval.Application;
using Wire = Approval.Contracts;

namespace Approval.Facade;

internal static class ContractMapper
{
    static FieldKind Kind(string value) => value switch
    {
        "string" => FieldKind.String, "number" => FieldKind.Number, "boolean" => FieldKind.Boolean,
        _ => throw new ArgumentException("Expected a valid FieldKind name.")
    };
    static CriterionOperator Operator(string value) => value switch
    {
        "EQ" => CriterionOperator.Eq, "IN" => CriterionOperator.In, "GT" => CriterionOperator.Gt,
        "GTE" => CriterionOperator.Gte, "LT" => CriterionOperator.Lt, "LTE" => CriterionOperator.Lte,
        "BETWEEN" => CriterionOperator.Between, _ => throw new ArgumentException("Expected a valid CriterionOperator name.")
    };
    static SignatureNodeType NodeType(string value) => value switch
    {
        "USER" => SignatureNodeType.User, "N_OF" => SignatureNodeType.NOf, "ALL_OF" => SignatureNodeType.AllOf,
        "AND" => SignatureNodeType.And, "OR" => SignatureNodeType.Or,
        _ => throw new ArgumentException("Expected a valid SignatureNodeType name.")
    };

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
        Fields = x.Fields.Select(f => new Wire.Field { Key = f.Key, Label = f.Label, Kind = f.Kind.ToString().ToLowerInvariant(),
            Operators = f.Operators.Select(o => o.ToString().ToUpperInvariant()).ToList(), Options = f.Options.ToList(),
            RequiredInContext = f.RequiredInContext, RequiredInRule = f.RequiredInRule }).ToList() };
    public static Wire.RuleRow ToWire(App.RuleRow x) => new() { Id = x.Id, Version = x.Version, Customer = x.Customer, Code = x.Code,
        SchemaVersion = x.SchemaVersion, Status = x.Status, Json = x.Json, Maker = x.Maker, Checker = x.Checker };
    public static Wire.TestCaseRow ToWire(App.TestCaseRow x) => new() { Id = x.Id, Customer = x.Customer, Suite = x.Suite, Name = x.Name, Json = x.Json };
    public static Wire.TestExecutionRow ToWire(App.TestExecutionRow x) => new() { Id = x.Id, Customer = x.Customer, CaseId = x.CaseId,
        Passed = x.Passed, Json = x.Json, At = x.At };
    static Wire.Groups MapGroups(Dictionary<string,string[]> groups)
    {
        var result = new Wire.Groups();
        foreach (var pair in groups) result.Add(pair.Key, pair.Value.ToList());
        return result;
    }
    public static Wire.SimulationResult ToWire(App.SimulationResult x) => new() { Approved = x.Approved,
        Selected = x.Selected.Select(r => new Wire.SelectedRule { Id = r.Id, Version = r.Version, Name = r.Name, Priority = r.Priority, Used = r.Used?.ToList() }).ToList(),
        Configuration = x.Configuration.Select(r => new Wire.RuleVersion { Id = r.Id, Version = r.Version, Status = r.Status }).ToList(),
        Groups = MapGroups(x.Groups) };
}
