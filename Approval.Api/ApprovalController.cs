using Approval.Api.Generated;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace Approval.Api;

[ApiController]
public sealed class ApprovalController(Store db, IOptions<JsonOptions> options) : ApprovalControllerBase
{
    readonly JsonSerializerOptions json = options.Value.JsonSerializerOptions;

    string Pack<T>(T value) => JsonSerializer.Serialize(value, json);
    T Read<T>(string value) => JsonSerializer.Deserialize<T>(value, json)!;

    async Task<Dictionary<string, string[]>> Groups() =>
        (await db.Groups.Where(group => group.Customer == "demo").ToListAsync())
            .ToDictionary(group => group.Id, group => Read<string[]>(group.MembersJson));

    public override async Task<ActionResult<ICollection<Schema>>> ListSchemas() => Ok((await db.Schemas.ToListAsync()).Select(x => Read<Schema>(x.Json)).ToArray());
    public override async Task<IActionResult> RegisterSchema(Schema body)
    {
        try
        {
            SchemaValidator.Validate(body);
        }
        catch (ArgumentException e)
        {
            return BadRequest(e.Message);
        }

        db.Schemas.Add(new() { Code = body.Code, Version = body.Version, Json = Pack(body) });
        await db.SaveChangesAsync();
        return Ok();
    }

    public override async Task<ActionResult<IDictionary<string, ICollection<string>>>> ListGroups() => Ok(await Groups());
    public override async Task<IActionResult> SaveGroup(string id, IEnumerable<string> body)
    {
        var g = await db.Groups.FindAsync("demo", id);
        if (g == null)
        {
            g = new()
            {
                Customer = "demo",
                Id = id
            };
            db.Groups.Add(g);
        }

        g.MembersJson = Pack(body.Distinct());
        await db.SaveChangesAsync();
        return Ok();
    }

    public override async Task<ActionResult<ICollection<RuleRow>>> ListRules() => Ok(await db.Rules.Where(x => x.Customer == "demo").ToListAsync());
    public override async Task<ActionResult<RuleRow>> SaveDraft(DraftRequest d)
    {
        var s = await db.Schemas.FindAsync(d.Code, d.SchemaVersion);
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
        var previous = await db.Rules.Where(x => x.Id == id && x.Customer == "demo").ToListAsync();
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
        db.Rules.Add(row);
        await db.SaveChangesAsync();
        return Ok(row);
    }

    public override async Task<IActionResult> PublishDraft(Guid id, int version, PublishRequest a)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var r = await db.Rules.FindAsync(id, version);
        if (r == null || r.Customer != "demo" || r.Status != "Draft" || r.Maker == a.Name || string.IsNullOrWhiteSpace(a.Name))
            return BadRequest("Separate checker required");
        var s = await db.Schemas.FindAsync(r.Code, r.SchemaVersion);
        try
        {
            PolicyValidator.Validate(Read<Policy>(r.Json), Read<Schema>(s!.Json), await Groups());
        }
        catch (Exception e)
        {
            return BadRequest(e.Message);
        }

        foreach (var old in await db.Rules.Where(x => x.Id == id && x.Status == "Published").ToListAsync())
            old.Status = "Superseded";
        await db.SaveChangesAsync();
        r.Status = "Published";
        r.Checker = a.Name;
        db.Audit.Add(new() { Customer = "demo", Actor = a.Name, Event = $"Published {id}/{version}" });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return Ok();
    }

    async Task<SimulationResult> Evaluate(SimulationRequest q, Guid? draftId = null, int? draftVersion = null)
    {
        // 1. Convert the declared context fields to typed values and validate them against the schema.
        var s = await db.Schemas.FindAsync(q.Code, q.SchemaVersion);
        if (s == null)
            throw new Exception("Unknown schema");
        var schema = Read<Schema>(s.Json);
        var context = ContextProcessor.Prepare(schema,
            key => q.Context.TryGetValue(key, out var value) ? ReadContextValue(key, value) : null);
        // 2. Load published rules. A regression run can swap in one draft without saving the change.
        var rows = await db.Rules.Where(x => x.Customer == "demo" && x.Code == q.Code && x.Status == "Published").ToListAsync();
        if (draftId.HasValue)
        {
            var draft = await db.Rules.FindAsync(draftId.Value, draftVersion ?? 0);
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

    public override async Task<ActionResult<SimulationResult>> SimulateApproval(SimulationRequest q)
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

    public override async Task<ActionResult<ICollection<TestCaseRow>>> ListTestCases() => Ok(await db.TestCases.Where(x => x.Customer == "demo").ToListAsync());
    public override async Task<ActionResult<TestCaseRow>> SaveTestCase(BusinessCase q)
    {
        if (string.IsNullOrWhiteSpace(q.Name) || string.IsNullOrWhiteSpace(q.Suite))
            return BadRequest("Name and suite required");
        if (await db.Schemas.FindAsync(q.Input.Code, q.Input.SchemaVersion) == null)
            return BadRequest("Unknown schema");
        var row = new TestCaseRow
        {
            Id = Guid.NewGuid(),
            Customer = "demo",
            Suite = q.Suite,
            Name = q.Name,
            Json = Pack(q)
        };
        db.TestCases.Add(row);
        await db.SaveChangesAsync();
        return Ok(row);
    }

    public override async Task<ActionResult<ICollection<TestExecutionRow>>> ListTestExecutions() => Ok(await db.TestExecutions.Where(x => x.Customer == "demo").ToListAsync());
    public override async Task<ActionResult<ICollection<TestExecutionRow>>> RunTests(TestRunRequest q)
    {
        var cases = await db.TestCases.Where(x => x.Customer == "demo" && (q.CaseId == null || x.Id == q.CaseId) && (q.Suite == null || x.Suite == q.Suite)).ToListAsync();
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

        db.TestExecutions.AddRange(runs);
        await db.SaveChangesAsync();
        return Ok(runs);
    }

}
