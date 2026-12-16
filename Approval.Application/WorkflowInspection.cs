using Approval.Application.Security;

namespace Approval.Application;

public sealed record WorkflowInspection(CriteriaReport Report, int EffectiveMinimum,
    string? Outcome = null, WorkflowFeasibility? Feasibility = null, WorkflowExecution? Execution = null);

public sealed partial class ApprovalService
{
    /// <summary>Bind the proposed document using the real tenant catalogue. No draft,
    /// command, signature or approval request is created, even for an automatic route.</summary>
    public async Task<WorkflowInspection> InspectWorkflow(string code, int version, string document,
        string flatCriteria, string? context)
    {
        if (!Scope.Secured) throw new UnauthorizedAccessException("Secure tenant required.");
        Scope.Demand(ApprovalPermission.ReadSchema);
        Scope.Demand(ApprovalPermission.ReadGroup);
        Scope.Demand(ApprovalPermission.ReadPolicy);
        Scope.Demand(ApprovalPermission.EditPolicy);
        if (context is not null) Scope.Demand(ApprovalPermission.Simulate);
        var flat = ExecutionJson.Read<Criterion[]>(flatCriteria);
        if (flat.Any(c => c is null || c.Values.Any(v => v is null)))
            throw new ArgumentException("Expected valid flat criteria.");

        Schema schema;
        Dictionary<string, string[]> groups;
        ExecutionPlan plan;
        await using (var tx = await approvalRepository.BeginTransactionAsync())
        {
            schema = (await approvalRepository.Find<SchemaRow>(code, version))?.ToSchema()
                ?? throw new KeyNotFoundException("Unknown schema version.");
            groups = await Groups();
            plan = await ExecutionPlan.Bind(document, schema, approvalRepository, Scope, groups);
            await tx.CommitAsync();
        }

        if (flat.Any(c => !schema.Fields.Any(f => f.Key == c.Key)))
            throw new ArgumentException("Unknown flat criterion field.");
        var root = plan.Restore(schema) ?? throw new ArgumentException("Expected a workflow root.");
        var entry = plan.ResolveEntry(schema);
        var rules = new CompletionRules(plan.Definition.MinimumDistinctSignatures,
            settings?.AllowApprovalWithoutSignatures ?? false);
        var policy = new Policy("Preview", 0, flat, null);
        PolicyValidator.Validate(policy, schema, groups, true, rules, entry);
        var values = context is null ? null :
            ContextProcessor.PrepareInitial(schema, ExecutionJson.Read<Dictionary<string, FieldValue>>(context));
        var report = (inspector ?? throw new InvalidOperationException("Criteria analysis is unavailable."))
            .InspectWorkflow(root, entry, flat);
        if (values is null) return new(report, rules.EffectiveMinimum);
        try
        {
            if (!(entry?.Evaluate(values).Matched ?? Engine.Match(policy, values.Values)))
                return new(report, rules.EffectiveMinimum, "EntryNotMatched");
        }
        catch (IndeterminateCriteriaException)
        {
            return new(report, rules.EffectiveMinimum, "UnknownEntry");
        }

        var run = Workflow.Evaluate(root, [], groups, values, rules: rules);
        var feasibility = Workflow.Assess(root, [], groups, context: values, rules: rules);
        var outcome = run.ErrorCode ?? (run.IsComplete ? "AutomaticallyComplete" : run.States[0].Phase.ToString());
        return new(report, rules.EffectiveMinimum, outcome, feasibility, run);
    }
}
