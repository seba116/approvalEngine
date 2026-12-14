namespace Approval;

public enum CriterionOperator
{
    Eq,
    In,
    Gt,
    Gte,
    Lt,
    Lte,
    Between
}

public enum SignatureNodeType
{
    User,
    NOf,
    AllOf,
    And,
    Or
}

public record Criterion(string Key, CriterionOperator Op, FieldValue[] Values);
public record Node(SignatureNodeType Type, string? Target = null, int N = 1, Node[]? Children = null);
public record Policy(string Name, int Priority, Criterion[] Criteria, Node? Expression);
