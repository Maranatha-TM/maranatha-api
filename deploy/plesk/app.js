// The API's front door on Plesk (deploy/plesk/README.md).
//
// Plesk runs Node.js apps under Phusion Passenger and nothing else long-lived. This file is
// that Node.js app: it starts the .NET API (one process, whatever Passenger does) and passes
// every request through to it. Passenger may stop this launcher when the site is idle; the
// API keeps running (its own session), so queued emails still go out, and the next launcher
// finds it again through run/api.json.
//
// No dependencies: Node's own http, net, fs and child_process.
'use strict';

const http = require('http');
const net = require('net');
const fs = require('fs');
const path = require('path');
const { spawn } = require('child_process');

// Which environment this app root serves, written by deploy.sh: "prod" or "stage".
const ENV_NAME = fs.readFileSync(path.join(__dirname, 'maranatha-env'), 'utf8').trim();
if (!/^[a-z]+$/.test(ENV_NAME)) throw new Error(`bad maranatha-env: ${ENV_NAME}`);

const BASE = path.join(process.env.HOME, 'maranatha-api', ENV_NAME);
const RUN = path.join(BASE, 'run');
const STATE = path.join(RUN, 'api.json');
const LOCK = path.join(RUN, 'start.lock');
const LOG = path.join(RUN, 'api.log');
// While this file exists the API is not started and requests get 503: for work on the
// database with the API stopped (README: "Maintenance").
const MAINTENANCE = path.join(BASE, 'maintenance');
const START_TIMEOUT_MS = 120_000; // a first start runs the migrations
const LOG_ROTATE_BYTES = 5 * 1024 * 1024;

const ADMIN_REQUESTS = path.join(RUN, 'admin-requests');

fs.mkdirSync(RUN, { recursive: true });
fs.mkdirSync(ADMIN_REQUESTS, { recursive: true, mode: 0o700 });

const pause = (ms) => new Promise((r) => setTimeout(r, ms));

function readState() {
  try {
    return JSON.parse(fs.readFileSync(STATE, 'utf8'));
  } catch {
    return null;
  }
}

function isAlive(pid) {
  try {
    process.kill(pid, 0);
    return true;
  } catch (e) {
    return e.code === 'EPERM';
  }
}

function accepts(port) {
  return new Promise((resolve) => {
    const socket = net.connect({ host: '127.0.0.1', port });
    const done = (ok) => {
      socket.destroy();
      resolve(ok);
    };
    socket.setTimeout(1000, () => done(false));
    socket.once('connect', () => done(true));
    socket.once('error', () => done(false));
  });
}

async function running() {
  const s = readState();
  return s && isAlive(s.pid) && (await accepts(s.port)) ? s : null;
}

function freePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

// KEY=VALUE lines, '#' comments. "{base}" in a value is this environment's folder, so the
// file holds no absolute paths and survives a move of the webspace.
function readEnvFile(file) {
  const env = {};
  for (const raw of fs.readFileSync(file, 'utf8').split('\n')) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    const eq = line.indexOf('=');
    if (eq < 1) continue;
    env[line.slice(0, eq).trim()] = line.slice(eq + 1).trim().split('{base}').join(BASE);
  }
  return env;
}

// One launcher at a time starts the API: a lock directory, taken over when it is stale.
async function withStartLock(fn) {
  const deadline = Date.now() + START_TIMEOUT_MS;
  for (;;) {
    try {
      fs.mkdirSync(LOCK);
      break;
    } catch (e) {
      if (e.code !== 'EEXIST') throw e;
      try {
        if (Date.now() - fs.statSync(LOCK).mtimeMs > START_TIMEOUT_MS) fs.rmdirSync(LOCK);
      } catch {}
      if (Date.now() > deadline) throw new Error('timed out waiting for another launcher to start the API');
      await pause(250);
    }
  }
  try {
    return await fn();
  } finally {
    try {
      fs.rmdirSync(LOCK);
    } catch {}
  }
}

async function start() {
  const stale = readState();
  if (stale && isAlive(stale.pid)) {
    // Alive but not answering: hung. It is replaced.
    try {
      process.kill(stale.pid, 'SIGKILL');
    } catch {}
  }

  const release = fs.readFileSync(path.join(BASE, 'current'), 'utf8').trim();
  const dir = path.join(BASE, 'releases', release);
  const port = await freePort();

  try {
    if (fs.statSync(LOG).size > LOG_ROTATE_BYTES) fs.renameSync(LOG, `${LOG}.1`);
  } catch {}
  const out = fs.openSync(LOG, 'a');
  fs.writeSync(out, `\n=== ${new Date().toISOString()} starting ${release} on port ${port}\n`);

  const child = spawn(path.join(dir, 'Maranatha.Api'), [], {
    cwd: dir,
    detached: true, // its own session: Passenger stopping this launcher doesn't stop the API
    stdio: ['ignore', out, out],
    env: {
      PATH: '/usr/local/bin:/usr/bin:/bin',
      HOME: process.env.HOME,
      ASPNETCORE_ENVIRONMENT: 'Production',
      // maranatha-admin drops its requests here (src/Maranatha.Api/Setup/AdminRequests.cs).
      AdminRequests__Path: ADMIN_REQUESTS,
      DOTNET_CLI_TELEMETRY_OPTOUT: '1',
      ...readEnvFile(path.join(BASE, 'api.env')),
      ASPNETCORE_URLS: `http://127.0.0.1:${port}`,
    },
  });
  child.unref();
  fs.closeSync(out);

  const state = { pid: child.pid, port, release, startedAt: new Date().toISOString() };
  fs.writeFileSync(`${STATE}.tmp`, JSON.stringify(state));
  fs.renameSync(`${STATE}.tmp`, STATE);

  const deadline = Date.now() + START_TIMEOUT_MS;
  while (Date.now() < deadline) {
    if (await accepts(port)) return state;
    if (!isAlive(child.pid)) throw new Error(`the API exited while starting; see ${LOG}`);
    await pause(250);
  }
  throw new Error(`the API did not start listening within ${START_TIMEOUT_MS / 1000}s; see ${LOG}`);
}

async function backend() {
  return (await running()) ?? (await withStartLock(async () => (await running()) ?? (await start())));
}

// Headers nginx and Passenger add, which the API must not see as the visitor's.
const DROP = new Set(['connection', 'keep-alive', 'x-real-ip', 'x-accel-internal', 'x-forwarded-for', 'x-forwarded-proto']);

http
  .createServer(async (req, res) => {
    if (fs.existsSync(MAINTENANCE)) {
      res.writeHead(503, { 'content-type': 'text/plain; charset=utf-8', 'retry-after': '60' });
      return res.end('The API is down for maintenance.\n');
    }

    let api;
    try {
      api = await backend();
    } catch (e) {
      console.error(e);
      res.writeHead(503, { 'content-type': 'text/plain; charset=utf-8', 'retry-after': '10' });
      return res.end('The API is not available right now.\n');
    }

    const headers = {};
    for (const [name, value] of Object.entries(req.headers)) {
      if (!name.startsWith('!~') && !DROP.has(name)) headers[name] = value;
    }
    // The visitor's address as nginx saw it. The X-Forwarded-For a visitor sends is dropped
    // above: the API trusts this hop (loopback) and rate-limits by what it says.
    headers['x-forwarded-for'] =
      req.headers['!~passenger-client-address'] || req.headers['x-real-ip'] || req.socket.remoteAddress;
    headers['x-forwarded-proto'] = req.headers['!~passenger-proto'] || 'https';

    const upstream = http.request(
      { host: '127.0.0.1', port: api.port, method: req.method, path: req.url, headers },
      (r) => {
        res.writeHead(r.statusCode, r.headers);
        r.pipe(res);
      },
    );
    upstream.on('error', (e) => {
      console.error(e);
      if (!res.headersSent) res.writeHead(502, { 'content-type': 'text/plain; charset=utf-8' });
      res.end();
    });
    req.pipe(upstream);
  })
  .listen(process.env.PORT || 3000);
