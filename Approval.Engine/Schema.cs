namespace Approval;

public enum FieldKind
{
    String,
    Number,
    Boolean
}

public record Field(
    string Key,
    string Label,
    FieldKind Kind,
    CriterionOperator[] Operators,
    string[] Options,
    bool RequiredInContext = true,
    bool RequiredInRule = false);

public record Schema(string Code, int Version, Field[] Fields);
