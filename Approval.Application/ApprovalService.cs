using System.Text.Json;
using Approval.Application.Security;
namespace Approval.Application;

public sealed record ApprovalResult(bool Success, object? Value, string? Error);

public sealed partial class ApprovalService(IApprovalRepository approvalRepository, ApprovalExecutionScope? execution = null,
    ApprovalEngineSettings? settings = null, ICriteriaInspector? inspector = null)
{
    private ApprovalExecutionScope Scope => execution ?? ApprovalExecutionScope.Demo;
    readonly JsonSerializerOptions json = ApprovalJson.CreateOptions();
    static ApprovalResult Ok(object? value = null) => new(true, value, null);
    static ApprovalResult BadRequest(string error) => new(false, null, error);

    async Task<Dictionary<string, string[]>> Groups() =>
        (await approvalRepository.List<GroupRow>(group => group.Customer == Scope.Customer))
            .ToDictionary(group => group.Id, group => group.GetMembers());

    public async Task<ApprovalResult> ListAudit()
    {
        Scope.Demand(ApprovalPermission.ReadAudit);
        var rows = await approvalRepository.List<AuditRow>(r => r.Customer == Scope.Customer);
        return Ok(rows.OrderBy(r => r.Id).Select(r => new TenantAuditEntry(r.Id, r.Event, r.Actor,
            approvalRepository.GetAuditPrincipalId(r), r.At, r.RuleId, r.RuleVersion)).ToArray());
    }

    public async Task<ApprovalResult> ListSchemas()
    {
        Scope.Demand(ApprovalPermission.ReadSchema);
        return Ok((await approvalRepository.List<SchemaRow>()).Select(row => row.ToSchema()).ToArray());
    }
    public async Task<ApprovalResult> RegisterSchema(Schema body)
    {
        Scope.Demand(ApprovalPermission.ManageSchema);
        try
        {
            SchemaValidator.Validate(body);
        }
        catch (ArgumentException e)
        {
            return BadRequest(e.Message);
        }

        approvalRepository.Add(SchemaRow.FromSchema(body));
        await approvalRepository.SaveChangesAsync();
        return Ok();
    }

    public async Task<ApprovalResult> UpdateSchema(Schema body)
    {
        Scope.Demand(ApprovalPermission.ManageSchema);
        await using var tx = await approvalRepository.BeginTransactionAsync();
        SchemaValidator.Validate(body);
        var row = await approvalRepository.Find<SchemaRow>(body.Code, body.Version);
        if (row == null) return BadRequest("Unknown schema version");
        if (Scope.Secured && await approvalRepository.Find<CriteriaPermissionsRow>(body.Code, body.Version) is not null)
            return BadRequest("This schema version is pinned for V2 criteria. Register a new version.");
        var old = row.ToSchema();
        var rules = await approvalRepository.List<RuleRow>(r => r.Code == body.Code && r.SchemaVersion == body.Version && (r.Status == "Draft" || r.Status == "Published"));
        if (!Scope.Secured && rules.Any(r => r.ExecutionJson is not null))
            return BadRequest("This schema version is pinned by a workflow. Register a new version.");
        var errors = new List<string>();
        foreach (var rule in rules)
        {
            foreach (var criterion in rule.ToPolicy().Criteria)
            {
                var field = body.Fields.FirstOrDefault(f => f.Key == criterion.Key);
                if (field == null || field.Kind != old.Fields.First(f => f.Key == criterion.Key).Kind ||
                    !field.Operators.Contains(criterion.Op) ||
                    criterion.Values.Any(v => field.Options.Length > 0 && !field.Options.Contains(v.OptionText)))
                    errors.Add($"{rule.Name} v{rule.Version} ({rule.Status}): incompatible field {criterion.Key} / {criterion.Op}");
            }
            foreach (var field in body.Fields.Where(f => f.RequiredInRule))
                if (!rule.Criteria.Any(c => c.FieldKey == field.Key))
                    errors.Add($"{rule.Name} v{rule.Version}: missing required criterion {field.Key}");
        }
        if (errors.Count > 0) return BadRequest(string.Join("; ", errors));
        row.Fields.Clear();
        await approvalRepository.SaveChangesAsync();
        row.Fields = SchemaRow.FromSchema(body).Fields;
        await approvalRepository.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok();
    }

    public async Task<ApprovalResult> ListGroups()
    {
        Scope.Demand(ApprovalPermission.ReadGroup);
        return Ok(await Groups());
    }
    public async Task<ApprovalResult> SaveGroup(string id, IEnumerable<string> body)
    {
        Scope.Demand(ApprovalPermission.ManageGroup);
        // In the secured host signer identities are stable principal IDs, not
        // display names. Scenario/demo identities remain isolated.
        if (Scope.Secured)
        {
            body = body.ToArray();
            if (body.Any(member => !Guid.TryParseExact(member, "D", out var id) ||
                id == Guid.Empty || member != id.ToString("D")))
                throw new ArgumentException("Group members must be canonical principal IDs.");
        }
        var g = await approvalRepository.Find<GroupRow>(Scope.Customer, id);
        if (g == null)
        {
            g = new()
            {
                Customer = Scope.Customer,
                Id = id
            };
            approvalRepository.Add<GroupRow>(g);
        }

        g.SetMembers(body);
        await approvalRepository.SaveChangesAsync();
        return Ok();
    }

    public async Task<ApprovalResult> ListRules()
    {
        Scope.Demand(ApprovalPermission.ReadPolicy);
        var rows = await approvalRepository.List<RuleRow>(x => x.Customer == Scope.Customer);
        foreach (var row in rows)
            row.Workflow = (await approvalRepository.Find<PublishedWorkflowRow>(row.Id, row.Version))?.Nodes;
        return Ok(rows);
    }
    public async Task<ApprovalResult> SaveDraft(DraftRequest d)
    {
        Scope.Demand(ApprovalPermission.EditPolicy);
        d = d with { Actor = Scope.AssertActor(d.Actor) };
        await using var tx = await approvalRepository.BeginTransactionAsync();
        var s = await approvalRepository.Find<SchemaRow>(d.Code, d.SchemaVersion);
        if (s == null)
            return BadRequest("Unknown schema");
        ExecutionPlan? plan = null;
        try
        {
            var groups = await Groups();
            if (d.ExecutionDocument is not null)
            {
                if (d.Workflow is not null) return BadRequest("Choose a single workflow definition.");
                plan = await ExecutionPlan.Bind(d.ExecutionDocument, s.ToSchema(), approvalRepository, Scope, groups);
            }
            PolicyValidator.Validate(d.Policy, s.ToSchema(), groups, d.Workflow is not null || plan?.Definition.Root is not null,
                plan is null ? null : new(plan.Definition.MinimumDistinctSignatures), plan?.ResolveEntry(s!.ToSchema()));
            if (d.Workflow is not null) ApprovalRequestService.ValidateWorkflow(d.Workflow, null, groups);
        }
        catch (Exception e)
        {
            return BadRequest(e.Message);
        }

        var id = d.Id ?? Guid.NewGuid();
        var previous = await approvalRepository.List<RuleRow>(x => x.Id == id && x.Customer == Scope.Customer);
        if (d.Id != null && (previous.Count == 0 || previous.Any(x => x.Code != d.Code)))
            return BadRequest("Unknown rule");
        var row = new RuleRow
        {
            Id = id,
            Version = previous.Select(x => x.Version).DefaultIfEmpty().Max() + 1,
            Customer = Scope.Customer,
            Code = d.Code,
            SchemaVersion = d.SchemaVersion,
            ExecutionJson = plan is null ? null : ExecutionJson.Write(plan),
            Maker = d.Actor
        };
        row.SetPolicy(d.Policy);
        approvalRepository.Add<RuleRow>(row);
        if (d.Workflow is not null)
            approvalRepository.Add(new PublishedWorkflowRow { RuleId = row.Id, RuleVersion = row.Version, Nodes = d.Workflow.ToList() });
        await approvalRepository.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok(row);
    }

    public async Task<ApprovalResult> PublishDraft(Guid id, int version, PublishRequest a)
    {
        Scope.Demand(ApprovalPermission.PublishPolicy);
        a = a with { Name = Scope.AssertActor(a.Name) };
        await using var tx = await approvalRepository.BeginTransactionAsync();
        var r = await approvalRepository.Find<RuleRow>(id, version);
        if (r == null || r.Customer != Scope.Customer || r.Status != "Draft" || string.IsNullOrWhiteSpace(a.Name))
            return BadRequest("Separate checker required");
        if (Scope.Secured) Scope.DemandPublication(approvalRepository.GetMakerPrincipalId(r));
        else if (r.Maker == a.Name) return BadRequest("Separate checker required");
        var s = await approvalRepository.Find<SchemaRow>(r.Code, r.SchemaVersion);
        try
        {
            var groups = await Groups();
            var policy = r.ToPolicy();
            var definition = await approvalRepository.Find<PublishedWorkflowRow>(id, version);
            var plan = r.Plan();
            if (plan is not null)
            {
                var checkedPlan = await ExecutionPlan.Bind(r.ExecutionDocument!, s!.ToSchema(), approvalRepository, Scope, groups);
                if (definition is not null || ExecutionJson.Write(checkedPlan) != r.ExecutionJson)
                    return BadRequest("Execution dependencies changed. Save a new draft.");
            }
            PolicyValidator.Validate(policy, s!.ToSchema(), groups,
                plan?.Definition.Root is not null || (definition is not null && policy.Expression is null),
                plan is null ? null : new(plan.Definition.MinimumDistinctSignatures), plan?.ResolveEntry(s!.ToSchema()));
            if (plan is not null) plan.CheckPublication(s.ToSchema(), policy.Criteria, inspector);
            if (definition is not null)
            {
                ApprovalRequestService.ValidateWorkflow(definition.Nodes.ToArray(), policy.Expression, groups);
                var workflow = ApprovalRequestService.BuildWorkflow(definition.Nodes, policy.Expression);
                if (!Workflow.CanComplete(workflow, [], groups, policy.Expression))
                    return BadRequest("Workflow cannot satisfy the policy with current group memberships");
            }
        }
        catch (Exception e)
        {
            return BadRequest(e.Message);
        }

        foreach (var old in await approvalRepository.List<RuleRow>(x => x.Id == id && x.Status == "Published"))
            old.Status = "Superseded";
        await approvalRepository.SaveChangesAsync();
        r.Status = "Published";
        r.Checker = a.Name;
        if (Scope.Secured) approvalRepository.SetCheckerPrincipalId(r, Scope.PrincipalId);
        approvalRepository.Add(new AuditRow { Customer = Scope.Customer, Actor = a.Name, Event = "Published", RuleId = id, RuleVersion = version });
        await approvalRepository.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok();
    }

    public async Task<ApprovalResult> RetireDraft(Guid id, int version, PublishRequest actor)
    {
        Scope.Demand(ApprovalPermission.RetirePolicy);
        actor = actor with { Name = Scope.AssertActor(actor.Name) };
        await using var tx = await approvalRepository.BeginTransactionAsync();
        var row = await approvalRepository.Find<RuleRow>(id, version);
        if (row == null || row.Customer != Scope.Customer || (row.Status != "Draft" && row.Status != "Published") || string.IsNullOrWhiteSpace(actor.Name))
            return BadRequest("Active policy and actor required");
        row.Status = "Retired";
        approvalRepository.Add(new AuditRow { Customer = Scope.Customer, Actor = actor.Name, Event = "Retired", RuleId = id, RuleVersion = version });
        await approvalRepository.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok();
    }

    async Task<SimulationResult> Evaluate(SimulationRequest q, Guid? draftId = null, int? draftVersion = null)
    {
        // 1. Convert the declared context fields to typed values and validate them against the schema.
        var s = await approvalRepository.Find<SchemaRow>(q.Code, q.SchemaVersion);
        if (s == null)
            throw new Exception("Unknown schema");
        var schema = s.ToSchema();
        // 2. Load published rules. A regression run can swap in one draft without saving the change.
        var rows = await approvalRepository.List<RuleRow>(x => x.Customer == Scope.Customer && x.Code == q.Code && x.SchemaVersion == q.SchemaVersion && x.Status == "Published");
        if (draftId.HasValue)
        {
            var draft = await approvalRepository.Find<RuleRow>(draftId.Value, draftVersion ?? 0);
            if (draft == null || draft.Customer != Scope.Customer || draft.Code != q.Code || draft.SchemaVersion != q.SchemaVersion || draft.Status != "Draft")
                throw new Exception("Invalid draft");
            rows.RemoveAll(x => x.Id == draft.Id);
            rows.Add(draft);
        }

        // 3. Give the engine the candidate versions and current group memberships.
        var candidates = rows.Select(r => r.Candidate(schema)).ToArray();
        var context = candidates.Any(r => r.Entry is not null)
            ? ContextProcessor.PrepareInitial(schema, q.Context.ToDictionary(p => p.Key, p => ReadContextValue(p.Key, p.Value)))
            : ContextProcessor.Prepare(schema, key => q.Context.TryGetValue(key, out var value) ? ReadContextValue(key, value) : null);
        var groups = await Groups();
        if (Engine.SelectPolicies(context, candidates).Any(r => r.Policy.Expression is null))
            throw new ArgumentException("Autonomous workflows require step-specific signature history; use Approval requests.");
        var decision = Engine.Evaluate(context, candidates, q.Signers, groups);

        // 4. Return the decision with the configuration used for this evaluation.
        return new SimulationResult(decision.Approved, decision.Selected,
            rows.Select(x => new RuleVersion(x.Id, x.Version, x.Status)).ToArray(), groups, Engine.ExplainSelection(context, candidates));
    }

    FieldValue ReadContextValue(string key, JsonElement value)
    {
        try
        {
            return value.Deserialize<FieldValue>(json)!;
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"Invalid context value for {key}: {e.Message}", e);
        }
    }

    public async Task<ApprovalResult> SimulateApproval(SimulationRequest q)
    {
        Scope.Demand(ApprovalPermission.Simulate);
        try
        {
            if (q.DraftId.HasValue != q.DraftVersion.HasValue || q.DraftVersion is <= 0)
                return BadRequest("Draft identity and positive version must be supplied together");
            return Ok(await Evaluate(q, q.DraftId, q.DraftVersion));
        }
        catch (Exception e)
        {
            return BadRequest(e.Message);
        }
    }

    public async Task<ApprovalResult> ListTestCases()
    {
        Scope.Demand(ApprovalPermission.ReadTests);
        return Ok(await approvalRepository.List<TestCaseRow>(x => x.Customer == Scope.Customer));
    }
    public async Task<ApprovalResult> SaveTestCase(BusinessCase q)
    {
        Scope.Demand(ApprovalPermission.ManageTests);
        if (string.IsNullOrWhiteSpace(q.Name) || string.IsNullOrWhiteSpace(q.Suite))
            return BadRequest("Name and suite required");
        if (await approvalRepository.Find<SchemaRow>(q.Input.Code, q.Input.SchemaVersion) == null)
            return BadRequest("Unknown schema");
        var row = new TestCaseRow
        {
            Id = Guid.NewGuid(),
            Customer = Scope.Customer,
            Suite = q.Suite,
            Name = q.Name
        };
        row.SetInput(q);
        approvalRepository.Add<TestCaseRow>(row);
        await approvalRepository.SaveChangesAsync();
        return Ok(row);
    }

    public async Task<ApprovalResult> ListTestExecutions()
    {
        Scope.Demand(ApprovalPermission.ReadTests);
        return Ok(await approvalRepository.List<TestExecutionRow>(x => x.Customer == Scope.Customer));
    }
    public async Task<ApprovalResult> RunTests(TestRunRequest q)
    {
        Scope.Demand(ApprovalPermission.RunTests);
        var cases = await approvalRepository.List<TestCaseRow>(x => x.Customer == Scope.Customer && (q.CaseId == null || x.Id == q.CaseId) && (q.Suite == null || x.Suite == q.Suite));
        if (cases.Count == 0)
            return BadRequest("No test cases");
        var runs = new List<TestExecutionRow>();
        foreach (var row in cases)
        {
            var test = row.ToBusinessCase();
            try
            {
                if (test.WorkflowActions is not null)
                {
                    var input = new StartApprovalRequest(test.Input.Code, test.Input.SchemaVersion,
                        test.Input.Context.ToDictionary(p => p.Key, p => ReadContextValue(p.Key, p.Value)),
                        "regression-" + row.Id, "1", "regression");
                    var result = await new ApprovalRequestService(approvalRepository, Scope, settings)
                        .RunScenario(input, q.DraftId, q.DraftVersion, test.WorkflowActions);
                    var passedWorkflow = result.Checks.All(c => c.Passed)
                        && (result.View.Status == RequestStatus.Approved) == test.ExpectedApproved;
                    var workflowExecution = new TestExecutionRow
                    {
                        Id = Guid.NewGuid(), Customer = Scope.Customer, CaseId = row.Id, Case = row,
                        Passed = passedWorkflow, DraftId = q.DraftId, DraftVersion = q.DraftVersion
                    };
                    workflowExecution.SetWorkflowResult(result);
                    runs.Add(workflowExecution);
                    continue;
                }
                // Capture the published baseline and compare the selected configuration to the expected decision.
                var published = await Evaluate(test.Input);
                var actual = q.DraftId.HasValue ? await Evaluate(test.Input, q.DraftId, q.DraftVersion) : published;
                var passed = actual.Approved == test.ExpectedApproved;
                var execution = new TestExecutionRow
                {
                    Id = Guid.NewGuid(),
                    Customer = Scope.Customer,
                    CaseId = row.Id,
                    Case = row,
                    Passed = passed,
                    DraftId = q.DraftId,
                    DraftVersion = q.DraftVersion
                };
                execution.SetDecisions(published, actual);
                runs.Add(execution);
            }
            catch (Exception e)
            {
                runs.Add(new() { Id = Guid.NewGuid(), Customer = Scope.Customer, CaseId = row.Id, Case = row, Passed = false, Error = e.Message });
            }
        }

        approvalRepository.AddRange<TestExecutionRow>(runs);
        await approvalRepository.SaveChangesAsync();
        return Ok(runs);
    }

}
