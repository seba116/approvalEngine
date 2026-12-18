const {
  defineConfig
} = require('@playwright/test');
module.exports = defineConfig({
  testDir: './specs',
  workers: 1,
  fullyParallel: false,
  reporter: [['list'], ['html', {
    open: 'never'
  }]],
  use: {
    browserName: 'chromium',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure'
  },
  globalSetup: require.resolve('./demo-server')
});
