using Approval;
using Approval.Application;
using Approval.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

public sealed partial class SecuredApiTests
{
    private const string PostgresEnvironment = "APPROVAL_TEST_POSTGRES";

    private sealed class PostgreSqlFactAttribute : FactAttribute
    {
        public PostgreSqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PostgresEnvironment)))
                Skip = "Set APPROVAL_TEST_POSTGRES to a local PostgreSQL connection with CREATEDB.";
        }
    }

    // The supplied database is only used for administrative commands. Each run
    // exercises secure startup on a new database and drops only what it created.
    private static async Task WithPostgreSql(Func<string, Task> test)
    {
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresEnvironment)!)
            { Pooling = false, SearchPath = "public" };
        Assert.True(settings.Host is "localhost" or "127.0.0.1" or "::1", "Use a local PostgreSQL test server.");
        await using var admin = new NpgsqlConnection(settings.ConnectionString);
        await admin.OpenAsync();
        var database = $"approval_test_{Guid.NewGuid():N}";
        await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            settings.Database = database;
            await test(settings.ConnectionString);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE {database}", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [PostgreSqlFact]
    public Task PostgreSqlRejectsDemoStorageOnSecureStartup() => WithPostgreSql(async cs =>
    {
        await using var demo = new Store(new DbContextOptionsBuilder<Store>().UseNpgsql(cs).Options);
        await DemoData.Initialize(demo, ApprovalJson.CreateOptions());
        var rules = await demo.Rules.CountAsync();
        Assert.True(rules > 0);
        await using var secure = new TenantBusinessStore(new DbContextOptionsBuilder<TenantBusinessStore>().UseNpgsql(cs).Options);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresDatabase.InitializeAsync(secure));
        Assert.Contains("storage version or mode", error.Message);
        await DemoData.Initialize(demo, ApprovalJson.CreateOptions());
        Assert.Equal(rules, await demo.Rules.CountAsync());
    });

    [PostgreSqlFact]
    public Task PostgreSqlRejectsDemoSeedingAndMissingEvidenceProtectionOnSecureStorage() => WithPostgreSql(async cs =>
    {
        await using var secure = new TenantBusinessStore(new DbContextOptionsBuilder<TenantBusinessStore>().UseNpgsql(cs).Options);
        await PostgresDatabase.InitializeAsync(secure);
        await using var demo = new Store(new DbContextOptionsBuilder<Store>().UseNpgsql(cs).Options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => DemoData.Initialize(demo, ApprovalJson.CreateOptions()));
        Assert.False(await secure.Schemas.AnyAsync());
        await secure.Database.ExecuteSqlRawAsync("""ALTER TABLE "RequestOutcomes" DISABLE TRIGGER "FreezeOutcome" """);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresDatabase.InitializeAsync(secure));
        Assert.Contains("evidence protection", error.Message);
    });

    [PostgreSqlFact]
    public Task PostgreSqlRequestSurvivesRestartWithAuditIdempotencyAndHistoricalReplay() => WithPostgreSql(async cs =>
    {
        var initial = new Host(cs);
        var tenant = initial.A;
        var otherTenant = initial.B;
        var signers = new[] { initial.Maker, initial.Checker, initial.Outsider };
        string path, prefix;
        object firstCommand;
        JsonElement signed;
        using (initial)
        {
            await initial.Initialize();
            using var maker = initial.Client("maker", tenant);
            using var checker = initial.Client("checker", tenant);
            var policy = await FinancialDraft(initial, maker, nested: true);
            await PublishFinancial(initial, checker, policy);
            prefix = $"{policy:N}/1/";
            var input = Sample(initial, 75000);
            firstCommand = Signature(initial.Maker, prefix + "risk", 1);

            var simulation = await CriteriaResult(maker.PostAsJsonAsync(Simulations, new { input, commands = new[] { firstCommand } }));
            Assert.Equal(prefix + "manager", Assert.Single(OpenSteps(simulation)));
            Assert.Equal(0L, await initial.Count("SELECT COUNT(*) FROM \"ApprovalRequests\""));
            Assert.Equal(0L, await initial.Count("SELECT COUNT(*) FROM \"RequestOutcomes\""));

            using var start = await maker.PostAsJsonAsync("/api/approval-requests", input);
            Assert.Equal(HttpStatusCode.Created, start.StatusCode);
            var started = await start.Content.ReadFromJsonAsync<JsonElement>();
            path = "/api/approval-requests/" + started.GetProperty("id").GetGuid();
            Assert.Equal(prefix + "risk", Assert.Single(OpenSteps(started)));
            signed = await CriteriaResult(maker.PostAsJsonAsync(path + "/commands", firstCommand));
            Assert.Equal("InProgress", signed.GetProperty("status").GetString());
            Assert.Equal(prefix + "manager", Assert.Single(OpenSteps(signed)));
        }

        // Start a new API host without re-seeding the schema or identities.
        using var restarted = new Host(cs);
        using var anonymous = restarted.Client();
        using var owner = restarted.Client("maker", tenant);
        using var manager = restarted.Client("checker", tenant);
        using var operations = restarted.Client("outsider", tenant);
        using var foreign = restarted.Client("maker", otherTenant);
        await ExpectCriteria(HttpStatusCode.Unauthorized, anonymous.GetAsync(path));
        var session = await CriteriaResult(owner.GetAsync("/auth/session"));
        Assert.Equal(signers[0], session.GetProperty("principalId").GetGuid());
        Assert.Equal(2, session.GetProperty("tenants").GetArrayLength());
        await ExpectCriteria(HttpStatusCode.NotFound, foreign.GetAsync(path));
        await ExpectCriteria(HttpStatusCode.Forbidden, manager.PostAsync(path + "/replay", null));
        var commands = path + "/commands";
        var reloaded = await CriteriaResult(owner.GetAsync(path));
        Assert.True(JsonElement.DeepEquals(signed, reloaded));
        Assert.True(JsonElement.DeepEquals(signed, await CriteriaResult(owner.PostAsJsonAsync(commands, firstCommand))));
        Assert.Equal(2L, await restarted.Count("SELECT COUNT(*) FROM \"RequestEvents\""));
        Assert.Equal(2L, await restarted.Count("SELECT COUNT(*) FROM \"RequestOutcomes\""));

        var secondCommand = Signature(signers[1], prefix + "manager", 2);
        await ExpectCriteria(HttpStatusCode.Forbidden, operations.PostAsJsonAsync(commands, secondCommand));
        var second = await CriteriaResult(manager.PostAsJsonAsync(commands, secondCommand));
        Assert.Equal(prefix + "operations", Assert.Single(OpenSteps(second)));
        var finished = await CriteriaResult(operations.PostAsJsonAsync(commands, Signature(signers[2], prefix + "operations", 3)));
        Assert.Equal("Approved", finished.GetProperty("status").GetString());
        Assert.Equal(4, finished.GetProperty("version").GetInt32());
        Assert.Equal(signers, finished.GetProperty("events").EnumerateArray().Skip(1).Select(e => e.GetProperty("actor").GetGuid()));
        Assert.True(JsonElement.DeepEquals(finished, await CriteriaResult(owner.GetAsync(path))));
        var historical = await CriteriaResult(owner.PostAsync(path + "/replay", null));
        Assert.True(JsonElement.DeepEquals(finished.GetProperty("events"), historical.GetProperty("events")));
        var replay = historical.GetProperty("replay");
        Assert.Equal("Historical", replay.GetProperty("mode").GetString());
        Assert.Equal(4, replay.GetProperty("frames").GetArrayLength());
        Assert.Equal(1L, await restarted.Count("SELECT COUNT(*) FROM \"ApprovalRequests\""));
        Assert.Equal(4L, await restarted.Count("SELECT COUNT(*) FROM \"RequestEvents\""));
        Assert.Equal(4L, await restarted.Count("SELECT COUNT(*) FROM \"RequestOutcomes\""));
        Assert.Equal(4L, await restarted.Count("""
            SELECT COUNT(*) FROM "Audit" WHERE "ActorPrincipalId" IS NOT NULL
            AND "Event" IN ('Accepted: StartRequest', 'Accepted: SignRequest')
            """));
        Assert.Equal(4L, await restarted.Count("SELECT COUNT(*) FROM \"SecurityRefusals\""));
        foreach (var sql in new[]
        {
            """UPDATE "ApprovalRequests" SET "ManifestJson" = 'changed'""",
            """UPDATE "Rules" SET "ExecutionJson" = 'changed'""",
            """UPDATE "RequestOutcomes" SET "Accepted" = "Accepted" """,
            """DELETE FROM "RequestOutcomes" """
        })
        {
            var violation = await Assert.ThrowsAsync<PostgresException>(() => restarted.Write(sql));
            Assert.Equal(PostgresErrorCodes.CheckViolation, violation.SqlState);
        }
        Assert.True(JsonElement.DeepEquals(finished, await CriteriaResult(owner.GetAsync(path))));
    });

    [PostgreSqlFact]
    public Task PostgreSqlConcurrentSignaturesCommitOnlyOncePerVersion() => WithPostgreSql(async cs =>
    {
        using var host = new Host(cs);
        await host.Initialize();
        using var maker = host.Client("maker", host.A);
        using var checker = host.Client("checker", host.A);
        await RegisterCriteriaSchema(maker);
        (await maker.PutAsJsonAsync("/api/groups/signers", new[] { host.Maker, host.Checker })).EnsureSuccessStatusCode();
        var root = new { id = "both", type = "Parallel", children = new[] {
            ApprovalStep("risk", host.Maker), ApprovalStep("finance", host.Checker) } };
        var policy = await PublishPlan(host, maker, checker, root, 2);
        using var start = await maker.PostAsJsonAsync("/api/approval-requests", Sample(host, 100));
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        var view = await start.Content.ReadFromJsonAsync<JsonElement>();
        var path = "/api/approval-requests/" + view.GetProperty("id").GetGuid();
        var commands = path + "/commands";
        var risk = $"{policy:N}/1/risk";
        var finance = $"{policy:N}/1/finance";
        var responses = await Task.WhenAll(
            maker.PostAsJsonAsync(commands, Signature(host.Maker, risk, 1)),
            checker.PostAsJsonAsync(commands, Signature(host.Checker, finance, 1)));
        using var riskResponse = responses[0];
        using var financeResponse = responses[1];
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict);
        var pending = await CriteriaResult(maker.GetAsync(path));
        Assert.Equal(2, pending.GetProperty("version").GetInt32());
        var riskWon = riskResponse.IsSuccessStatusCode;
        Assert.Equal(riskWon ? finance : risk, Assert.Single(OpenSteps(pending)));
        var retry = riskWon ? checker : maker;
        var next = riskWon ? Signature(host.Checker, finance, 2) : Signature(host.Maker, risk, 2);
        var approved = await CriteriaResult(retry.PostAsJsonAsync(commands, next));
        Assert.Equal("Approved", approved.GetProperty("status").GetString());
        Assert.Equal(3L, await host.Count("SELECT COUNT(*) FROM \"RequestEvents\""));
        Assert.Equal(4L, await host.Count("SELECT COUNT(*) FROM \"RequestOutcomes\""));
        var replay = await CriteriaResult(maker.PostAsync(path + "/replay", null));
        Assert.Equal(3, replay.GetProperty("replay").GetProperty("frames").GetArrayLength());
    });
}
