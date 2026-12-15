const {
  defineConfig
} = require('@playwright/test');
const os = require('node:os');
const path = require('node:path');
module.exports = defineConfig({
  testDir: './specs',
  workers: 1,
  fullyParallel: false,
  reporter: [['list'], ['html', {
    open: 'never'
  }]],
  use: {
    baseURL: 'http://127.0.0.1:5187',
    browserName: 'chromium',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure'
  },
  webServer: {
    command: 'dotnet run --project Approval.Api.csproj --configuration Release --no-build --no-launch-profile --urls http://127.0.0.1:5187',
    cwd: path.resolve(__dirname, '../Approval.Api'),
    url: 'http://127.0.0.1:5187/api/schemas',
    reuseExistingServer: false,
    timeout: 120000,
    env: {
      Approval__Mode: 'Demo',
      ConnectionStrings__DemoApproval: 'Data Source=' + path.join(os.tmpdir(), 'approval-ui-' + process.pid + '-' + Date.now() + '.db')
    }
  }
});
