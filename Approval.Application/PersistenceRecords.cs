namespace Approval.Application;

public class SchemaRow
{
    public string Code { get; set; } = "";
    public int Version { get; set; }
    public List<SchemaFieldRow> Fields { get; set; } = [];

    public static SchemaRow FromSchema(Schema schema) => new()
    {
        Code = schema.Code,
        Version = schema.Version,
        Fields = schema.Fields.Select((field, position) => SchemaFieldRow.FromField(field, position)).ToList()
    };

    public Schema ToSchema() => new(Code, Version, Fields.OrderBy(field => field.Position).Select(field => field.ToField()).ToArray());
}

public class SchemaFieldRow
{
    public int Position { get; set; }
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public FieldKind Kind { get; set; }
    public bool RequiredInContext { get; set; }
    public bool RequiredInRule { get; set; }
    public List<FieldOperatorRow> Operators { get; set; } = [];
    public List<FieldOptionRow> Options { get; set; } = [];

    public static SchemaFieldRow FromField(Field field, int position) => new()
    {
        Position = position,
        Key = field.Key,
        Label = field.Label,
        Kind = field.Kind,
        RequiredInContext = field.RequiredInContext,
        RequiredInRule = field.RequiredInRule,
        Operators = field.Operators.Select((value, index) => new FieldOperatorRow { Position = index, Operator = value }).ToList(),
        Options = field.Options.Select((value, index) => new FieldOptionRow { Position = index, Value = value }).ToList()
    };

    public Field ToField() => new(Key, Label, Kind,
        Operators.OrderBy(item => item.Position).Select(item => item.Operator).ToArray(),
        Options.OrderBy(item => item.Position).Select(item => item.Value).ToArray(),
        RequiredInContext, RequiredInRule);
}

public class FieldOperatorRow
{
    public int Position { get; set; }
    public CriterionOperator Operator { get; set; }
}

public class FieldOptionRow
{
    public int Position { get; set; }
    public string Value { get; set; } = "";
}

public class RuleRow
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExecutionJson { get; set; }
    internal ExecutionPlan? Plan() => ExecutionJson is null ? null :
        Approval.Application.ExecutionJson.Read<ExecutionPlan>(ExecutionJson);
    public string? ExecutionDocument => Plan() is { } plan
        ? Approval.Application.ExecutionJson.Write(plan.Definition) : null;
    internal RuleCandidate Candidate(Schema schema)
    {
        var plan = Plan();
        return new(Id, Version, Code, SchemaVersion, ToPolicy())
        {
            MinimumDistinctSignatures = plan?.Definition.MinimumDistinctSignatures,
            Entry = plan?.ResolveEntry(schema)
        };
    }
    public Guid Id { get; set; }
    public int Version { get; set; }
    public string Customer { get; set; } = "";
    public string Code { get; set; } = "";
    public int SchemaVersion { get; set; }
    public string Status { get; set; } = "Draft";
    public string Name { get; set; } = "";
    public int Priority { get; set; }
    public string Maker { get; set; } = "";
    public string? Checker { get; set; }
    public List<RuleCriterionRow> Criteria { get; set; } = [];
    public List<SignatureNodeRow> SignatureNodes { get; set; } = [];

    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public List<RequestWorkflowNodeRow>? Workflow { get; set; }

    public void SetPolicy(Policy policy)
    {
        Name = policy.Name;
        Priority = policy.Priority;
        Criteria = policy.Criteria.Select((criterion, index) => new RuleCriterionRow
        {
            Position = index,
            FieldKey = criterion.Key,
            Operator = criterion.Op,
            Values = criterion.Values.Select(CriterionValueRow.FromValue).ToList()
        }).ToList();
        SignatureNodes = [];
        if (policy.Expression is not null) AddNode(policy.Expression, null, 0);
    }

    void AddNode(Node node, int? parent, int siblingPosition)
    {
        var index = SignatureNodes.Count;
        SignatureNodes.Add(new SignatureNodeRow
        {
            Position = index,
            ParentPosition = parent,
            SiblingPosition = siblingPosition,
            Type = node.Type,
            Target = node.Target,
            Count = node.N,
            HasChildren = node.Children != null
        });
        if (node.Children is { } children)
            for (var i = 0; i < children.Length; i++)
                AddNode(children[i], index, i);
    }

    public Policy ToPolicy()
    {
        var descendants = SignatureNodes.ToLookup(node => node.ParentPosition);
        Node Build(SignatureNodeRow row) => new(row.Type, row.Target, row.Count,
            row.HasChildren ? descendants[row.Position].OrderBy(child => child.SiblingPosition).Select(Build).ToArray() : null);
        return new Policy(Name, Priority,
            Criteria.OrderBy(row => row.Position).Select(row => new Criterion(row.FieldKey, row.Operator,
                row.Values.OrderBy(value => value.Position).Select(value => value.ToValue()).ToArray())).ToArray(),
            SignatureNodes.Count == 0 ? null : Build(descendants[null].Single()));
    }
}

public class RuleCriterionRow
{
    public int Position { get; set; }
    public string FieldKey { get; set; } = "";
    public CriterionOperator Operator { get; set; }
    public List<CriterionValueRow> Values { get; set; } = [];
}

public class CriterionValueRow
{
    public int Position { get; set; }
    public FieldKind Kind { get; set; }
    public string? NumberText { get; set; }
    public string? TextValue { get; set; }
    public bool? BooleanValue { get; set; }

    public static CriterionValueRow FromValue(FieldValue value, int position)
    {
        var row = new CriterionValueRow { Position = position, Kind = value.Kind };
        switch (value)
        {
            case FieldValue.Number number:
                row.NumberText = number.SourceText ?? number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                break;
            case FieldValue.Text text:
                row.TextValue = text.Value;
                break;
            case FieldValue.Boolean boolean:
                row.BooleanValue = boolean.Value;
                break;
        }
        return row;
    }

    public FieldValue ToValue() => Kind switch
    {
        FieldKind.Number => FieldValue.Number.Parse(NumberText!),
        FieldKind.String => new FieldValue.Text(TextValue!),
        FieldKind.Boolean => new FieldValue.Boolean(BooleanValue!.Value),
        _ => throw new InvalidOperationException("Unknown stored criterion value kind.")
    };
}

public class SignatureNodeRow
{
    public Guid RuleId { get; set; }
    public int RuleVersion { get; set; }
    public int Position { get; set; }
    public int? ParentPosition { get; set; }
    public int SiblingPosition { get; set; }
    public SignatureNodeType Type { get; set; }
    public string? Target { get; set; }
    public int Count { get; set; }
    public bool HasChildren { get; set; }
}

public class GroupRow
{
    public string Customer { get; set; } = "";
    public string Id { get; set; } = "";
    public List<GroupMemberRow> Members { get; set; } = [];

    public string[] GetMembers() => Members.OrderBy(member => member.Position).Select(member => member.Name).ToArray();

    public void SetMembers(IEnumerable<string> names)
    {
        var ordered = names.Distinct().ToArray();
        var positions = ordered.Select((name, position) => (name, position)).ToDictionary(item => item.name, item => item.position);
        Members.RemoveAll(member => !positions.ContainsKey(member.Name));
        foreach (var member in Members)
            member.Position = positions[member.Name];
        var existing = Members.Select(member => member.Name).ToHashSet();
        Members.AddRange(ordered.Where(name => !existing.Contains(name))
            .Select(name => new GroupMemberRow { Name = name, Position = positions[name] }));
    }
}

public class GroupMemberRow
{
    public string Name { get; set; } = "";
    public int Position { get; set; }
}

public class AuditRow
{
    public long Id { get; set; }
    public string Customer { get; set; } = "";
    public string Event { get; set; } = "";
    public string Actor { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Guid? RuleId { get; set; }
    public int? RuleVersion { get; set; }
}

