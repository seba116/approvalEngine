# Browser tests

From the repository root, run `dotnet build Approval.csproj -c Release`, then `cd ui-tests`, `npm install`, `npx playwright install chromium`, `npm test`. The suite starts the real API and UI with a fresh temporary SQLite database. Chromium only; no production data. CI uploads HTML reports and failure traces.