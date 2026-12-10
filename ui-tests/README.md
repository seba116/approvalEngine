# Browser tests

From the repository root, run `dotnet build Approval.Api/Approval.Api.csproj -c Release`, then `cd ui-tests`, `npm install`, `npx playwright install chromium`, `npm test`. The suite starts the real API and UI with a fresh temporary SQLite database. It runs in Chromium and uses demo data. CI uploads HTML reports and failure traces.
