using Microsoft.EntityFrameworkCore;

namespace Approval.Infrastructure;

/// <summary>PostgreSQL baseline for a dedicated, pre-created database. Only an empty
/// schema can be initialized. A demo and a secure deployment cannot share it.</summary>
public static class PostgresDatabase
{
    internal const string CheckForeignKeys = "SELECT (current_setting('session_replication_role') = 'origin')::integer";

    public static Task InitializeAsync(TenantBusinessStore db) => InitializeAsync(db, null);

    internal static async Task InitializeAsync(DbContext db, Func<Task>? seed)
    {
        if (!db.Database.IsNpgsql()) throw new InvalidOperationException("PostgreSQL required.");
        var mode = db is TenantBusinessStore ? "Secure" : "Demo";
        await using var tx = await db.Database.BeginTransactionAsync();
        // Serialize concurrent first starts, including demo data and the security catalogue.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(183490, 1)");
        if (await db.Database.SqlQueryRaw<int>(CheckForeignKeys).ToListAsync() is not [1])
            throw new InvalidOperationException("PostgreSQL requires foreign key and trigger enforcement.");

        var tables = await db.Database.SqlQueryRaw<string>("""
            SELECT relname::text FROM pg_class WHERE relnamespace = 'public'::regnamespace
                AND relkind IN ('r','p','v','m','f','S')
            """).ToListAsync();
        if (tables.Count == 0)
        {
            await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());
            if (db is TenantBusinessStore)
                await db.Database.ExecuteSqlRawAsync(PostgresTenantMembershipSource.CatalogueSql);
            await db.Database.ExecuteSqlRawAsync(Baseline);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""INSERT INTO "ApprovalStorage" ("Version","Mode") VALUES (1,{mode})""");
            if (seed is not null) await seed();
        }
        else
        {
            if (!tables.Contains("ApprovalStorage") ||
                await db.Database.SqlQueryRaw<string>("""SELECT "Mode" FROM "ApprovalStorage" WHERE "Version" = 1""")
                    .ToListAsync() is not [var stored] || stored != mode)
                throw new InvalidOperationException("Incompatible PostgreSQL storage version or mode. Use a dedicated database.");

            var expected = db.Model.GetRelationalModel().Tables.Select(t => t.Name);
            if (db is TenantBusinessStore)
                expected = expected.Concat(["SecurityMemberships", "SecurityGrants", "SecurityRefusals"]);
            if (expected.Except(tables).Any() ||
                await db.Database.SqlQueryRaw<int>(CheckProtections).ToListAsync() is not [3])
                throw new InvalidOperationException("Incomplete PostgreSQL storage or missing execution evidence protection.");
        }
        await tx.CommitAsync();
    }

    private const string CheckProtections = """
        SELECT COUNT(*)::integer FROM pg_trigger t
        WHERE t.tgenabled IN ('O','A') AND t.tgfoid = 'approval_immutable()'::regprocedure
          AND (t.tgrelid, t.tgname) IN (
            ('"Rules"'::regclass, 'FreezeExecution'),
            ('"ApprovalRequests"'::regclass, 'FreezeManifest'),
            ('"RequestOutcomes"'::regclass, 'FreezeOutcome'))
        """;

    // Match ExecutionMigration's immutable policy, manifest and command outcome protections.
    private const string Baseline = """
        CREATE TABLE "ApprovalStorage" (
            "Version" integer PRIMARY KEY CHECK ("Version" = 1),
            "Mode" text NOT NULL CHECK ("Mode" IN ('Secure', 'Demo')));
        CREATE FUNCTION approval_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Immutable approval evidence' USING ERRCODE = '23514';
        END;
        $$;
        CREATE TRIGGER "FreezeExecution" BEFORE UPDATE OF "ExecutionJson" ON "Rules"
            FOR EACH ROW WHEN (OLD."ExecutionJson" IS DISTINCT FROM NEW."ExecutionJson")
            EXECUTE FUNCTION approval_immutable();
        CREATE TRIGGER "FreezeManifest" BEFORE UPDATE OF "ManifestJson" ON "ApprovalRequests"
            FOR EACH ROW WHEN (OLD."ManifestJson" IS DISTINCT FROM NEW."ManifestJson")
            EXECUTE FUNCTION approval_immutable();
        CREATE TRIGGER "FreezeOutcome" BEFORE UPDATE OR DELETE ON "RequestOutcomes"
            FOR EACH ROW EXECUTE FUNCTION approval_immutable();
        """;
}
