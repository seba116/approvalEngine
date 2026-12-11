using System.Text.Json;
namespace Approval.Application;

public sealed record ApprovalResult(bool Success, object? Value, string? Error);

public sealed class ApprovalService(IApprovalRepository approvalRepository)
{
    readonly JsonSerializerOptions json = ApprovalJson.CreateOptions();
    static ApprovalResult Ok(object? value = null) => new(true, value, null);
    static ApprovalResult BadRequest(string error) => new(false, null, error);
    string Pack<T>(T value) => JsonSerializer.Serialize(value, json);
    T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, json)!;

    async Task<Dictionary<string, string[]>> Groups() =>
        (await approvalRepository.List<GroupRow>(group => group.Customer == "demo"))
            .ToDictionary(group => group.Id, group => Read<string[]>(group.MembersJson));

    public async Task<ApprovalResult> ListSchemas() => Ok((await approvalRepository.List<SchemaRow>()).Select(x => Read<Schema>(x.Json)).ToArray());
    public async Task<ApprovalResult> RegisterSchema(Schema body)
    {
        try
        {
            SchemaValidator.Validate(body);
        }
        catch (ArgumentException e)
        {
            return BadRequest(e.Message);
        }

        approvalRepository.Add<SchemaRow>(new() { Code = body.Code, Version = body.Version, Json = Pack(body) });
        await approvalRepository.SaveChangesAsync();
        return Ok();
    }

    public async Task<ApprovalResult> ListGroups() => Ok(await Groups());
    public async Task<ApprovalResult> SaveGroup(string id, IEnumerable<string> body)
    {
        var g = await approvalRepository.Find<GroupRow>("demo", id);
        if (g == null)
        {
            g = new()
            {
                Customer = "demo",
                Id = id
            };
            approvalRepository.Add<GroupRow>(g);
        }

        g.MembersJson = Pack(body.Distinct());
        await approvalRepository.SaveChangesAsync();
        return Ok();
    }

    public async Task<ApprovalResult> ListRules() => Ok(await approvalRepository.List<RuleRow>(x => x.Customer == "demo"));
    public async Task<ApprovalResult> SaveDraft(DraftRequest d)
    {
        var s = await approvalRepository.Find<SchemaRow>(d.Code, d.SchemaVersion);
        if (s == null)
            return BadRequest("Unknown schema");
        try
        {
            PolicyValidator.Validate(d.Policy, Read<Schema>(s.Json), await Groups());
        }
        catch (Exception e)
        {
            return BadRequest(e.Message);
        }

        var id = d.Id ?? Guid.NewGuid();
        var previous = await approvalRepository.List<RuleRow>(x => x.Id == id && x.Customer == "demo");
        if (d.Id != null && (previous.Count == 0 || previous.Any(x => x.Code != d.Code)))
            return BadRequest("Unknown rule");
        var row = new RuleRow
        {
            Id = id,
            Version = previous.Select(x => x.Version).DefaultIfEmpty().Max() + 1,
            Customer = "demo",
            Code = d.Code,
            SchemaVersion = d.SchemaVersion,
            Json = Pack(d.Policy),
            Maker = d.Actor
        };
        approvalRepository.Add<RuleRow>(row);
        await approvalRepository.SaveChangesAsync();
        return Ok(row);
    }

    public async Task<ApprovalResult> PublishDraft(Guid id, int version, PublishRequest a)
    {
        await using var tx = await approvalRepository.BeginTransactionAsync();
        var r = await approvalRepository.Find<RuleRow>(id, version);
        if (r == null || r.Customer != "demo" || r.Status != "Draft" || r.Maker == a.Name || string.IsNullOrWhiteSpace(a.Name))
            return BadRequest("Separate checker required");
        var s = await approvalRepository.Find<SchemaRow>(r.Code, r.SchemaVersion);
        try
        {
            PolicyValidator.Validate(Read<Policy>(r.Json), Read<Schema>(s!.Json), await Groups());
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
        approvalRepository.Add<AuditRow>(new() { Customer = "demo", Actor = a.Name, Event = $"Published {id}/{version}" });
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
        var schema = Read<Schema>(s.Json);
        var context = ContextProcessor.Prepare(schema,
            key => q.Context.TryGetValue(key, out var value) ? ReadContextValue(key, value) : null);
        // 2. Load published rules. A regression run can swap in one draft without saving the change.
        var rows = await approvalRepository.List<RuleRow>(x => x.Customer == "demo" && x.Code == q.Code && x.Status == "Published");
        if (draftId.HasValue)
        {
            var draft = await approvalRepository.Find<RuleRow>(draftId.Value, draftVersion ?? 0);
            if (draft == null || draft.Customer != "demo" || draft.Code != q.Code || draft.Status != "Draft")
                throw new Exception("Invalid draft");
            rows.RemoveAll(x => x.Id == draft.Id);
            rows.Add(draft);
        }

        // 3. Give the engine the candidate versions and current group memberships.
        var candidates = rows.Select(r => new RuleCandidate(r.Id, r.Version, r.Code, r.SchemaVersion, Read<Policy>(r.Json))).ToArray();
        var groups = await Groups();
        var decision = Engine.Evaluate(context, candidates, q.Signers, groups);

        // 4. Return the decision with the configuration used for this evaluation.
        return new SimulationResult(decision.Approved, decision.Selected,
            rows.Select(x => new RuleVersion(x.Id, x.Version, x.Status)).ToArray(), groups);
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
        try
        {
            return Ok(await Evaluate(q));
        }
        catch (Exception e)
        {
            return BadRequest(e.Message);
        }
    }

    public async Task<ApprovalResult> ListTestCases() => Ok(await approvalRepository.List<TestCaseRow>(x => x.Customer == "demo"));
    public async Task<ApprovalResult> SaveTestCase(BusinessCase q)
    {
        if (string.IsNullOrWhiteSpace(q.Name) || string.IsNullOrWhiteSpace(q.Suite))
            return BadRequest("Name and suite required");
        if (await approvalRepository.Find<SchemaRow>(q.Input.Code, q.Input.SchemaVersion) == null)
            return BadRequest("Unknown schema");
        var row = new TestCaseRow
        {
            Id = Guid.NewGuid(),
            Customer = "demo",
            Suite = q.Suite,
            Name = q.Name,
            Json = Pack(q)
        };
        approvalRepository.Add<TestCaseRow>(row);
        await approvalRepository.SaveChangesAsync();
        return Ok(row);
    }

    public async Task<ApprovalResult> ListTestExecutions() => Ok(await approvalRepository.List<TestExecutionRow>(x => x.Customer == "demo"));
    public async Task<ApprovalResult> RunTests(TestRunRequest q)
    {
        var cases = await approvalRepository.List<TestCaseRow>(x => x.Customer == "demo" && (q.CaseId == null || x.Id == q.CaseId) && (q.Suite == null || x.Suite == q.Suite));
        if (cases.Count == 0)
            return BadRequest("No test cases");
        var runs = new List<TestExecutionRow>();
        foreach (var row in cases)
        {
            var test = Read<BusinessCase>(row.Json);
            try
            {
                // Capture the published baseline and compare the selected configuration to the expected decision.
                var published = await Evaluate(test.Input);
                var actual = q.DraftId.HasValue ? await Evaluate(test.Input, q.DraftId, q.DraftVersion) : published;
                var passed = actual.Approved == test.ExpectedApproved;
                var execution = new TestExecutionRow
                {
                    Id = Guid.NewGuid(),
                    Customer = "demo",
                    CaseId = row.Id,
                    Passed = passed,
                    Json = Pack(new { Test = test, Published = published, Actual = actual, DraftId = q.DraftId, DraftVersion = q.DraftVersion })
                };
                runs.Add(execution);
            }
            catch (Exception e)
            {
                runs.Add(new() { Id = Guid.NewGuid(), Customer = "demo", CaseId = row.Id, Passed = false, Json = Pack(new { Test = test, Error = e.Message }) });
            }
        }

        approvalRepository.AddRange<TestExecutionRow>(runs);
        await approvalRepository.SaveChangesAsync();
        return Ok(runs);
    }

}
