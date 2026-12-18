const { randomUUID } = require('node:crypto');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');

// The test owner string is shared with the .NET tests. Accept only the local
// connection fields below, never a fallback to libpq's ambient host or user.
function localOwner(connection) {
  const values = new Map();
  for (const pair of connection.split(';')) {
    if (!pair.trim()) continue;
    const match = /^(host|port|database|username|password)\s*=\s*(.*)$/i.exec(pair.trim());
    if (!match || values.has(match[1].toLowerCase()) || /^['"]/.test(match[2]))
      throw Error('APPROVAL_TEST_POSTGRES expects simple Host;Port;Database;Username;Password fields.');
    values.set(match[1].toLowerCase(), match[2]);
  }
  const { host, port = '5432', database, username, password } = Object.fromEntries(values);
  if (!['127.0.0.1', 'localhost', '::1'].includes(host) || !/^\d+$/.test(port)
      || Number(port) < 1 || Number(port) > 65535
      || !database || !username || !password)
    throw Error('APPROVAL_TEST_POSTGRES requires a local test owner and database.');
  return { host, port: Number(port), database, user: username, password, connectionTimeoutMillis: 10000 };
}

async function query(config, sql, parameters) {
  const { Client } = require('pg');
  const client = new Client(config);
  try {
    await client.connect();
    return (await client.query(sql, parameters)).rows;
  } finally {
    await client.end();
  }
}

async function createDemoDatabase() {
  const connection = process.env.APPROVAL_TEST_POSTGRES;
  if (!connection) {
    const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'approval-ui-'));
    const filename = path.join(directory, 'approval.db');
    return {
      provider: 'SQLite',
      connection: 'Data Source=' + filename,
      async checkStored() { return (await fs.stat(filename)).size > 0; },
      dispose: () => fs.rm(directory, { recursive: true, force: true })
    };
  }

  const owner = localOwner(connection);
  const database = 'approval_demo_' + randomUUID().replaceAll('-', '');
  // Only install the cleanup for a database this run created successfully.
  await query(owner, 'CREATE DATABASE ' + database);
  return {
    provider: 'PostgreSQL',
    connection: connection.replace(/(^|;)\s*database\s*=[^;]+/i, '$1Database=' + database),
    redact: text => text.replaceAll(owner.password, '[redacted]'),
    async checkStored(id, command, version) {
      const rows = await query({ ...owner, database }, `
        SELECT r."Version", e."Actor", o."Accepted"
        FROM "ApprovalRequests" r
        JOIN "RequestEvents" e ON e."RequestId" = r."Id"
        JOIN "RequestOutcomes" o ON o."RequestId" = r."Id" AND o."CommandId" = e."CommandId"
        WHERE r."Id" = $1 AND e."CommandId" = $2 AND e."StepId" = $3
          AND o."ResultVersion" = r."Version"`, [id, command.commandId, command.stepId]);
      return rows.length === 1 && rows[0].Version === version
        && rows[0].Actor === command.actor && rows[0].Accepted;
    },
    dispose: () => query(owner, 'DROP DATABASE ' + database + ' WITH (FORCE)')
  };
}

module.exports = { createDemoDatabase };
