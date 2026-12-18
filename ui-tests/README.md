# Browser tests

From the repository root, run `dotnet build Approval.Api/Approval.Api.csproj -c Release`, then `cd ui-tests`, `npm install`, `npx playwright install chromium`, `npm test`. The suite starts the real API and UI on a private loopback port with a fresh temporary SQLite database by default. It runs in Chromium and uses demo data. CI uploads HTML reports and failure traces.

To exercise PostgreSQL, set `APPROVAL_TEST_POSTGRES` in the test process environment to a local test owner connection such as `Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=<test password>`. Use simple unquoted values without semicolons and a test role with `CREATEDB`. On PostgreSQL 13 or later the suite creates a random `approval_demo_<uuid>` database and drops it on teardown. The owner database is used only to create and drop test databases.

Run `npm test -- -g AUD-03` for the restart check. It uses a second disposable database, kills the API after the first signature, checks the request, event and command outcome directly in PostgreSQL, restarts on the same database, retries the command and completes the workflow in Studio.

[The Classic retirement inventory](../docs/m1-classic-retirement.md) maps all ten migrated scenarios. To run these against Studio before running the full catalogue, use `npm test -- specs/approval.spec.js specs/workflow.spec.js` in `ui-tests`. The old URL is covered separately as a bookmark in `studio.spec.js`.
