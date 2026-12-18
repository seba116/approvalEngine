namespace Approval.Application;

/// <summary>Authoring boundary. The runtime resolver and approval paths never call the solver.</summary>
public interface ICriteriaInspector
{
    CriteriaReport Inspect(ResolvedCriteria criteria, ResolvedCriteria? compareWith = null);
    CriteriaReport InspectWorkflow(WorkflowNode root, ResolvedCriteria? entry, Criterion[] flat);
}

public sealed record CriteriaFinding(string Kind, string Certainty, string Severity, string Subject,
    string? Related, string? Status, string? Reason, IReadOnlyDictionary<string, FieldValue>? Witness);

public sealed record CriteriaReport(bool BlocksPublication, string IncompleteReason, CriteriaFinding[] Findings)
{
    internal void RequirePublishable()
    {
        if (BlocksPublication)
            throw new ArgumentException("Cannot publish criteria. " + string.Join(", ",
                Findings.Where(f => f.Severity == "BlockPublication").Select(f => f.Kind + " " + f.Subject)));
    }
}

public sealed record CriteriaInspection(CriteriaReport Report, IReadOnlyList<CriteriaReferenceUse> References,
    CriteriaTrace[] Trace);
