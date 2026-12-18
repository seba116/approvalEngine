const { spawn } = require('node:child_process');
const { once } = require('node:events');
const path = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');
const { createDemoDatabase } = require('./demo-database');

// Shared by the suite and AUD-03. Each fixture owns a fresh database and
// can terminate and restart the API independently of that database.
async function createDemoServer() {
  const db = await createDemoDatabase();
  let child;
  let logs = '';
  const safeLogs = () => db.redact ? db.redact(logs) : logs;
  async function stop() {
    if (child?.pid && child.exitCode === null && child.signalCode === null) {
      const exited = once(child, 'exit');
      child.kill('SIGKILL');
      await exited;
    }
    child = undefined;
  }
  async function start() {
    logs = '';
    const env = {
      ...process.env,
      Approval__Mode: 'Demo',
      Approval__DatabaseProvider: db.provider,
      ConnectionStrings__Approval: '',
      ConnectionStrings__DemoApproval: db.connection,
      'Logging__LogLevel__Microsoft.Hosting.Lifetime': 'Information'
    };
    delete env.APPROVAL_TEST_POSTGRES;
    child = spawn('dotnet', ['bin/Release/net10.0/Approval.Api.dll', '--urls', 'http://127.0.0.1:0'], {
      cwd: path.resolve(__dirname, '../Approval.Api'), env, stdio: ['ignore', 'pipe', 'pipe']
    });
    let spawnError;
    child.on('error', error => { spawnError = error; });
    const capture = data => { logs = (logs + data).slice(-20000); };
    child.stdout.on('data', capture);
    child.stderr.on('data', capture);
    // Let Kestrel bind an ephemeral port so concurrent runs cannot attach
    // to the wrong server, including one running outside the test suite.
    const deadline = Date.now() + 45000;
    while (Date.now() < deadline && !spawnError && child.exitCode === null && !child.signalCode) {
      const url = /Now listening on: (http:\/\/127\.0\.0\.1:\d+)/.exec(logs)?.[1];
      if (url) {
        const response = await fetch(url + '/api/schemas', { signal: AbortSignal.timeout(15000) });
        if (!response.ok) throw Error('Demo API readiness failed with HTTP ' + response.status);
        return url;
      }
      await delay(100);
    }
    throw spawnError || Error('Demo API failed to start.\n' + safeLogs());
  }
  async function dispose() {
    try { await stop(); } finally { await db.dispose(); }
  }
  return { start, stop, dispose, checkStored: db.checkStored, get logs() { return safeLogs(); } };
}

module.exports = async function globalSetup() {
  const server = await createDemoServer();
  try {
    process.env.PLAYWRIGHT_TEST_BASE_URL = await server.start();
    return server.dispose;
  } catch (error) {
    await server.dispose();
    throw error;
  }
};
module.exports.createDemoServer = createDemoServer;
