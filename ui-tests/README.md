# Browser tests

From the repository root, run `dotnet build Approval.Api/Approval.Api.csproj -c Release`, then `cd ui-tests`, `npm install`, `npx playwright install chromium`, `npm test`. The suite starts the real API and UI with a fresh temporary SQLite database. It runs in Chromium and uses demo data. CI uploads HTML reports and failure traces.

[The Classic retirement inventory](../docs/m1-classic-retirement.md) maps all ten migrated scenarios. To run these against Studio before running the full catalogue, use `npm test -- specs/approval.spec.js specs/workflow.spec.js` in `ui-tests`. The old URL is covered separately as a bookmark in `studio.spec.js`.
