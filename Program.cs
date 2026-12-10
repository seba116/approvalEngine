using Approval;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<Store>(o => o.UseSqlite(builder.Configuration.GetConnectionString("Approval") ?? "Data Source=approval.db"));
var app = builder.Build();
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
string Pack<T>(T x) => JsonSerializer.Serialize(x, json);
T Read<T>(string x) => JsonSerializer.Deserialize<T>(x, json)!;
async Task<Dictionary<string, string[]>> Groups(Store db) => (await db.Groups.Where(x => x.Customer == "demo").ToListAsync()).ToDictionary(x => x.Id, x => Read<string[]>(x.MembersJson));
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Store>();
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS TestCases (Id TEXT NOT NULL PRIMARY KEY, Customer TEXT NOT NULL, Suite TEXT NOT NULL, Name TEXT NOT NULL, Json TEXT NOT NULL)""");
    await db.Database.ExecuteSqlRawAsync("""CREATE TABLE IF NOT EXISTS TestExecutions (Id TEXT NOT NULL PRIMARY KEY, Customer TEXT NOT NULL, CaseId TEXT NOT NULL, Passed INTEGER NOT NULL, Json TEXT NOT NULL, At TEXT NOT NULL)""");
    if (!await db.Schemas.AnyAsync())
    {
        Schema[] schemas =
        [
            new("PAYMENT_VALIDATION", 1,
            [
                new("amount", "Amount EUR", FieldKind.Number, [CriterionOperator.Between], [], true, true),
                new("currency", "Currency", FieldKind.String, [CriterionOperator.Eq, CriterionOperator.In], ["EUR"])
            ]),
            new("DOCUMENT_SIGNATURE", 1,
            [
                new("documentType", "Document type", FieldKind.String, [CriterionOperator.Eq, CriterionOperator.In], ["CONTRACT", "REPORT"]),
                new("contractValue", "Contract value EUR", FieldKind.Number, [CriterionOperator.Gt, CriterionOperator.Lte, CriterionOperator.Eq], []),
                new("legalReview", "Legal review", FieldKind.Boolean, [CriterionOperator.Eq], [])
            ])
        ];
        foreach (var s in schemas)
            db.Schemas.Add(new() { Code = s.Code, Version = s.Version, Json = Pack(s) });
        foreach (var g in new Dictionary<string, string[]>
        {
            {
                "CEO",
                ["John", "Sarah"]
            },
            {
                "Treasury",
                ["John", "Alice", "Bob"]
            },
            {
                "Directors",
                ["John", "Sarah", "David"]
            },
            {
                "Legal",
                ["David", "Emma"]
            }
        })
            db.Groups.Add(new() { Customer = "demo", Id = g.Key, MembersJson = Pack(g.Value) });
        Criterion C(string k, CriterionOperator op, FieldValue v) => new(k, op, [v]);
        void Seed(string code, Policy p) => db.Rules.Add(new() { Id = Guid.NewGuid(), Version = 1, Customer = "demo", Code = code, SchemaVersion = 1, Status = "Published", Json = Pack(p), Maker = "seed", Checker = "seed" });
        Seed(schemas[0].Code, new("Standard EUR", 0,
            [
                C("currency", CriterionOperator.Eq, new FieldValue.Text("EUR")),
                new("amount", CriterionOperator.Between, [new FieldValue.Number(0), new FieldValue.Number(100000)])
            ],
            new(SignatureNodeType.NOf, "CEO")));
        Seed(schemas[0].Code, new("High value EUR", 20,
            [
                C("currency", CriterionOperator.Eq, new FieldValue.Text("EUR")),
                new("amount", CriterionOperator.Between, [new FieldValue.Number(100000.01m), new FieldValue.Number(decimal.MaxValue)])
            ],
            new(SignatureNodeType.Or, Children:
            [
                new(SignatureNodeType.NOf, "CEO", 2),
                new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "CEO"), new(SignatureNodeType.NOf, "Treasury", 2)])
            ])));
        Seed(schemas[1].Code, new("Standard document", 0, [], new(SignatureNodeType.NOf, "Directors")));
        Seed(schemas[1].Code, new("Legal review", 10,
            [C("legalReview", CriterionOperator.Eq, new FieldValue.Boolean(true))],
            new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "Directors"), new(SignatureNodeType.NOf, "Legal")])));
        Seed(schemas[1].Code, new("High value contract", 20,
            [C("documentType", CriterionOperator.Eq, new FieldValue.Text("CONTRACT")), C("contractValue", CriterionOperator.Gt, new FieldValue.Number(500000))],
            new(SignatureNodeType.And, Children: [new(SignatureNodeType.NOf, "Directors", 2), new(SignatureNodeType.NOf, "Legal")])));
        await db.SaveChangesAsync();
    }
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/api/schemas", async (Store db) => (await db.Schemas.ToListAsync()).Select(x => Read<Schema>(x.Json)));
app.MapPost("/api/schemas", async (Schema s, Store db) =>
{
    try
    {
        Engine.ValidateSchema(s);
    }
    catch (ArgumentException e)
    {
        return Results.BadRequest(e.Message);
    }

    db.Schemas.Add(new() { Code = s.Code, Version = s.Version, Json = Pack(s) });
    await db.SaveChangesAsync();
    return Results.Ok();
});
app.MapGet("/api/groups", Groups);
app.MapPut("/api/groups/{id}", async (string id, string[] members, Store db) =>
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

    g.MembersJson = Pack(members.Distinct());
    await db.SaveChangesAsync();
    return Results.Ok();
});
app.MapGet("/api/rules", async (Store db) => await db.Rules.Where(x => x.Customer == "demo").ToListAsync());
app.MapPost("/api/rules", async (Draft d, Store db) =>
{
    var s = await db.Schemas.FindAsync(d.Code, d.SchemaVersion);
    if (s == null)
        return Results.BadRequest("Unknown schema");
    try
    {
        Engine.Validate(d.Policy, Read<Schema>(s.Json), await Groups(db));
    }
    catch (Exception e)
    {
        return Results.BadRequest(e.Message);
    }

    var id = d.Id ?? Guid.NewGuid();
    var previous = await db.Rules.Where(x => x.Id == id && x.Customer == "demo").ToListAsync();
    if (d.Id != null && (previous.Count == 0 || previous.Any(x => x.Code != d.Code)))
        return Results.BadRequest("Unknown rule");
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
    return Results.Ok(row);
});
app.MapPost("/api/rules/{id:guid}/{version:int}/publish", async (Guid id, int version, Actor a, Store db) =>
{
    await using var tx = await db.Database.BeginTransactionAsync();
    var r = await db.Rules.FindAsync(id, version);
    if (r == null || r.Customer != "demo" || r.Status != "Draft" || r.Maker == a.Name || string.IsNullOrWhiteSpace(a.Name))
        return Results.BadRequest("Separate checker required");
    var s = await db.Schemas.FindAsync(r.Code, r.SchemaVersion);
    try
    {
        Engine.Validate(Read<Policy>(r.Json), Read<Schema>(s!.Json), await Groups(db));
    }
    catch (Exception e)
    {
        return Results.BadRequest(e.Message);
    }

    foreach (var old in await db.Rules.Where(x => x.Id == id && x.Status == "Published").ToListAsync())
        old.Status = "Superseded";
    await db.SaveChangesAsync();
    r.Status = "Published";
    r.Checker = a.Name;
    db.Audit.Add(new() { Customer = "demo", Actor = a.Name, Event = $"Published {id}/{version}" });
    await db.SaveChangesAsync();
    await tx.CommitAsync();
    return Results.Ok();
});
async Task<object> Evaluate(Simulation q, Store db, Guid? draftId = null, int? draftVersion = null)
{
    // 1. Convert the declared context fields to typed values and validate them against the schema.
    var s = await db.Schemas.FindAsync(q.Code, q.SchemaVersion);
    if (s == null)
        throw new Exception("Unknown schema");
    var schema = Read<Schema>(s.Json);
    var context = new Dictionary<string, FieldValue>();
    foreach (var field in schema.Fields)
    {
        if (q.Context.TryGetValue(field.Key, out var value))
            context.Add(field.Key, ReadContextValue(field.Key, value));
    }

    Engine.ValidateContext(schema, context);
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

    // 3. Check schema compatibility, then retain only matching rules at the highest priority.
    // Lower-priority rules cannot approve the request if the selected rules fail.
    if (rows.Any(x => x.SchemaVersion != q.SchemaVersion))
        throw new Exception("Mixed schema versions");
    var matches = rows.Select(r => (r, p: Read<Policy>(r.Json))).Where(x => Engine.Match(x.p, context)).ToArray();
    var selected = matches.Where(x => x.p.Priority == matches.Max(y => y.p.Priority));
    // 4. Try to satisfy each selected expression independently with the supplied signers.
    // Keep the first valid allocation for each rule. A null allocation means the rule failed.
    var groups = await Groups(db);
    var results = selected.Select(x => new { x.r.Id, x.r.Version, x.p.Name, x.p.Priority, Used = Engine.Resolve(x.p.Expression, q.Signers.ToHashSet(), groups).FirstOrDefault() }).ToArray();
    // 5. One satisfied rule is enough. Include the rule versions and groups used for this evaluation.
    return new
    {
        Approved = results.Any(x => x.Used != null),
        Selected = results,
        Configuration = rows.Select(x => new { x.Id, x.Version, x.Status }).ToArray(),
        Groups = groups
    };
}

static FieldValue ReadContextValue(string key, JsonElement value)
{
    try
    {
        return value.Deserialize<FieldValue>()!;
    }
    catch (JsonException e)
    {
        throw new ArgumentException($"Invalid context value for {key}: {e.Message}", e);
    }
}

app.MapPost("/api/simulate", async (Simulation q, Store db) =>
{
    try
    {
        return Results.Ok(await Evaluate(q, db));
    }
    catch (Exception e)
    {
        return Results.BadRequest(e.Message);
    }
});
app.MapGet("/api/test-cases", async (Store db) => await db.TestCases.Where(x => x.Customer == "demo").ToListAsync());
app.MapPost("/api/test-cases", async (BusinessCase q, Store db) =>
{
    if (string.IsNullOrWhiteSpace(q.Name) || string.IsNullOrWhiteSpace(q.Suite))
        return Results.BadRequest("Name and suite required");
    if (await db.Schemas.FindAsync(q.Input.Code, q.Input.SchemaVersion) == null)
        return Results.BadRequest("Unknown schema");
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
    return Results.Ok(row);
});
app.MapGet("/api/test-executions", async (Store db) => await db.TestExecutions.Where(x => x.Customer == "demo").ToListAsync());
app.MapPost("/api/test-executions", async (TestRun q, Store db) =>
{
    var cases = await db.TestCases.Where(x => x.Customer == "demo" && (q.CaseId == null || x.Id == q.CaseId) && (q.Suite == null || x.Suite == q.Suite)).ToListAsync();
    if (cases.Count == 0)
        return Results.BadRequest("No test cases");
    var runs = new List<TestExecutionRow>();
    foreach (var row in cases)
    {
        var test = Read<BusinessCase>(row.Json);
        try
        {
            // Capture the published baseline and compare the selected configuration to the expected decision.
            var published = JsonSerializer.SerializeToElement(await Evaluate(test.Input, db), json);
            var actual = q.DraftId.HasValue ? JsonSerializer.SerializeToElement(await Evaluate(test.Input, db, q.DraftId, q.DraftVersion), json) : published;
            var passed = actual.GetProperty("approved").GetBoolean() == test.ExpectedApproved;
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
    return Results.Ok(runs);
});
app.Run();
record Draft(Guid? Id, string Code, int SchemaVersion, Policy Policy, string Actor);
record Actor(string Name);
record Simulation(string Code, int SchemaVersion, Dictionary<string, JsonElement> Context, string[] Signers);
record BusinessCase(string Name, string Suite, Simulation Input, bool ExpectedApproved);
record TestRun(Guid? CaseId, string? Suite, Guid? DraftId, int? DraftVersion);
public partial class Program
{
}
