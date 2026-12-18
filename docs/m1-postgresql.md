# M1.19 · PostgreSQL and saved approval requests

**Simulator → Saved requests → Start approval request** uses the live request API and the published policy selection for that deployment. Studio displays the generated **Request ID**. Save it before leaving the page. A new start creates another request, even with the same resource ID.

**Start simulation** and draft comparisons remain temporary. They let a designer exercise an unpublished rule without writing a request, a signature or a command outcome. Choose **Published** before switching to **Saved requests**.

## Local Podman demo

Run from the repository root in PowerShell with the Podman machine running.

```powershell
.\scripts\redeploy-podman.ps1 -DatabaseProvider PostgreSQL
```

Open [Approval Studio](http://127.0.0.1:5080). The script builds the API and starts PostgreSQL 17 on a private Podman network. The database has no published host port. Podman stores the password as a secret and injects it into PostgreSQL and Npgsql. The default container names are `approval-engine` and `approval-engine-postgres`. The database volume is `approval-engine-postgres-data`. Keep that volume and its secret `approval-engine-postgres-password` across deployments.

A new PostgreSQL database starts with the demo fixtures. **Existing SQLite data stays in its own volume.** No policies, groups, drafts or saved requests are copied automatically. Use `-DatabaseProvider SQLite` to return to the original volume. Back up the data before changing environments.

### Browse tables with pgAdmin

Add `-WithPgAdmin` to run pgAdmin 4 alongside the demo. Use `-PgAdminPort 5051` if port 5050 is busy.

```powershell
.\scripts\redeploy-podman.ps1 -DatabaseProvider PostgreSQL -WithPgAdmin
```

1. Open [pgAdmin](http://127.0.0.1:5050) and sign in as `admin@example.com`. Get the initial web password in a private PowerShell window.

   ```powershell
   podman exec approval-engine-pgadmin printenv PGADMIN_DEFAULT_PASSWORD
   ```

2. Expand **Servers → Approval Engine**. When prompted for the PostgreSQL password for `approval_demo`, use the existing database credential.

   ```powershell
   podman exec approval-engine-postgres printenv POSTGRES_PASSWORD
   ```

3. Expand **Databases → approval_demo → Schemas → public → Tables**. Expand **ApprovalRequests → Columns** to inspect its structure, or right-click **ApprovalRequests → View/Edit Data → All Rows** to see saved requests. Look up the same request ID in **RequestEvents** and **RequestOutcomes** to check signatures and command results. The demo database account has write access. Use read-only queries when inspecting records.

The commands above use the default container names and show passwords in your terminal. Keep them private. If you change your pgAdmin password through its UI, use the new password on later launches. The generated secret only initializes the account.

pgAdmin listens on loopback. Its settings live in `approval-engine-pgadmin-data`. The first launch registers the server on the private network, and redeployments keep your settings. Omitting `-WithPgAdmin` leaves an existing pgAdmin container alone. Run `podman stop approval-engine-pgadmin` to close access and `podman start approval-engine-pgadmin` to reopen it. The script refuses to replace an unrelated container with the same name.

### Test a payment across a restart

1. Open **Simulator**, select **PAYMENT_VALIDATION v1** and **Published**, then choose **Saved requests**.
2. Enter amount `100`, currency `EUR`, resource ID `PAY1235` and resource version `1`. Leave **Request ID** empty, click **Start approval request** and copy the generated ID.
3. Restart the local demo. The following commands interrupt only these two local containers.

   ```powershell
   podman stop approval-engine
   podman restart approval-engine-postgres
   podman exec approval-engine-postgres pg_isready -h 127.0.0.1 -U approval_demo -d approval_demo
   # Once PostgreSQL is accepting connections
   podman start approval-engine
   ```

4. Refresh Studio, open **Simulator → Saved requests**, paste the ID and click **Reload request**. Verify the original payment and event history.
5. With the default seeded policies, select **John**, choose **sign** and submit the command. Verify **Approved** and use **Verify historical replay** to inspect the recorded events. For a multi-step test, publish a workflow with two sequential approvals, sign the first step before restarting and complete the second after reloading.

Inspect the PostgreSQL records directly in the demo with the following read-only query.

```powershell
@'
SELECT r."Id", r."ResourceId", r."Version", e."Position", e."Action", e."Actor",
       e."StepId", o."Accepted"
FROM "ApprovalRequests" r
JOIN "RequestEvents" e ON e."RequestId" = r."Id"
JOIN "RequestOutcomes" o ON o."RequestId" = e."RequestId" AND o."CommandId" = e."CommandId"
WHERE r."ResourceId" = 'PAY1235'
ORDER BY r."Id", e."Position";
'@ | podman exec -i approval-engine-postgres psql -U approval_demo -d approval_demo
```

## Secure sandbox and production

Use a separate deployment of the **Secure** host for the sandbox, with its own PostgreSQL database, credentials, OIDC client, test identities and downstream endpoints. Run the same application image and persistence provider in production. Keep the two environments isolated at the network and credential level. No tenant suffix or request flag changes the storage destination.

The Podman demo above uses simulated identities and a single customer. The secure host uses tenant keys, authenticated actors, grants, business audit and security refusal records. For an end-to-end authorization test use the secure sandbox.

1. Provision an empty dedicated database with a private `public` schema. At first startup the deployment role needs creation rights in that schema. Restrict schema creation to trusted roles. Once initialized, use a runtime role with schema usage and privileges on the required tables and sequences. Keep schema ownership and the ability to disable triggers with the deployment role.
2. Configure [secure authentication and grants](v1-secure-host-configuration.md) and inject the following server settings. Provide credentials through a secret manager, for example via `PGPASSWORD`. Use a trusted CA and a host matching the server certificate.

   ```text
   Approval__Mode=Secure
   Approval__DatabaseProvider=PostgreSQL
   ConnectionStrings__Approval=Host=pg.sandbox.example;Database=approval_sandbox;Username=approval_app;SSL Mode=VerifyFull
   ```

3. Start the API. The first start initializes storage version 1 in a transaction. The secure database starts empty. Provision tenants, principals, memberships and permissions via the trusted operator process. Then configure groups, schemas and published policies. Each user signs with their own authenticated identity.
4. Back up and restore the whole database, including the security catalogue, immutable evidence triggers and storage marker. Verify recovery with a known request ID and historical replay.

PostgreSQL rejects a database initialized for the other mode, an unrecognized existing schema or missing evidence protections. The SQLite migration commands are for SQLite files only. Direct .NET launch defaults to SQLite for compatibility. A PostgreSQL launch requires an explicit provider, host and database. For an isolated demo use `Approval__Mode=Demo` and `ConnectionStrings__DemoApproval` instead of the secure connection.

## Automated checks

Set `APPROVAL_TEST_POSTGRES` to a **local disposable server** connection of the form `Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=<test password>`. The test role needs `CREATEDB`. Each suite creates uniquely named databases and removes its own databases on completion.

```sh
dotnet build Approval.slnx -c Release
dotnet test tests/Approval.Tests.csproj -c Release --no-build --filter FullyQualifiedName~SecuredApiTests.PostgreSql
cd ui-tests
npm install
npx playwright install chromium
npm test -- -g AUD-03
```

The secure HTTP suite uses signed tokens with local discovery metadata. It tests tenant isolation, restart, duplicate commands, racing signatures, audit and replay. The browser test kills and restarts the demo API and reads PostgreSQL while the application is down. GitHub Actions provisions a temporary PostgreSQL 17 service for each job. With no test connection the four PostgreSQL tests are skipped locally and Playwright uses temporary SQLite files.
