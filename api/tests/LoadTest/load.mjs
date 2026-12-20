// Load test against a local server with fake feeds. Usage: see README.md
import { spawn, execFileSync } from 'node:child_process';
import { writeFileSync, rmSync, createWriteStream } from 'node:fs';
import { resolve, join } from 'node:path';

const [apiDir, fakeDll] = process.argv.slice(2).map((p) => resolve(p));
const only = process.argv[4]; // run just one section: cold, steady, signedin, slow
const PORT = 5199;
const BASE = `http://127.0.0.1:${PORT}`; // never point this at the live site
const DB = 'Host=127.0.0.1;Port=5439;Database=premleague;Username=postgres;Password=loadtest';
const SECONDS = Number(process.env.SECONDS_EACH || 8);
const DOWN = join(apiDir, 'feeds-down');

let server, upstream = [], errorsLogged = 0;
async function start() {
  rmSync(DOWN, { force: true });
  upstream = [];
  const log = createWriteStream(join(apiDir, 'server.log'), { flags: 'a' });
  server = spawn('dotnet', [join(apiDir, 'PremLeague.Api.dll')], {
    cwd: apiDir,
    env: {
      ...process.env, ASPNETCORE_ENVIRONMENT: 'Production', ASPNETCORE_URLS: BASE, ConnectionStrings__League: DB,
      DATABASE_URL: '', DATABASE_URL_UNPOOLED: '', AWS_ENDPOINT_URL_S3: '', FootballData__ApiKey: 'fake',
      DOTNET_STARTUP_HOOKS: fakeDll, FAKE_DOWN_FILE: DOWN,
    },
  });
  const read = (chunk) => {
    log.write(chunk);
    for (const line of chunk.toString().split('\n')) {
      if (line.startsWith('UPSTREAM ')) upstream.push(line.slice(9).trim());
      if (line.startsWith('fail:')) errorsLogged++;
    }
  };
  server.stdout.on('data', read);
  server.stderr.on('data', read);
  for (let i = 0; i < 120; i++) {
    await sleep(500);
    try { if ((await fetch(`${BASE}/healthz`)).ok) { await sleep(3000); return; } } catch { /* not up yet */ }
  }
  throw new Error('The server did not start; see server.log');
}
const stop = async () => { server.kill(); await new Promise((r) => server.once('exit', r)); };
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const cpu = () => Number(execFileSync('powershell', ['-NoProfile', '-Command',
  `$p=Get-Process -Id ${server.pid}; "$($p.TotalProcessorTime.TotalMilliseconds) $($p.WorkingSet64)"`]).toString().trim().split(' ')[0].replace(',', '.'));
const memory = () => Math.round(Number(execFileSync('powershell', ['-NoProfile', '-Command',
  `(Get-Process -Id ${server.pid}).WorkingSet64`]).toString()) / 1048576);

async function call(path, options) {
  const from = performance.now();
  try {
    const response = await fetch(BASE + path, { signal: AbortSignal.timeout(30000), ...options });
    const body = await response.arrayBuffer();
    return { ms: performance.now() - from, status: response.status, bytes: body.byteLength };
  } catch {
    return { ms: performance.now() - from, status: 0, bytes: 0 };
  }
}

function summary(results) {
  const ms = results.map((r) => r.ms).sort((a, b) => a - b);
  const at = (q) => Math.round(ms[Math.min(ms.length - 1, Math.floor(q * ms.length))]);
  const statuses = {};
  for (const r of results) statuses[r.status] = (statuses[r.status] || 0) + 1;
  return { n: results.length, p50: at(0.5), p95: at(0.95), max: at(1), statuses };
}

/** `users` callers asking for the same thing again and again for a few seconds. */
async function hammer(name, path, { users = 50, seconds = SECONDS, options } = {}) {
  await call(path, options); // warm, so this measures the normal case
  const results = [], before = cpu(), asked = upstream.length, from = performance.now();
  const until = from + seconds * 1000;
  await Promise.all(Array.from({ length: users }, async (_, i) => {
    while (performance.now() < until) results.push(await call(typeof path === 'function' ? path(i) : path, options));
  }));
  const took = (performance.now() - from) / 1000;
  const s = summary(results);
  console.log(`${name.padEnd(22)} ${String(Math.round(s.n / took)).padStart(5)} req/s  p50 ${String(s.p50).padStart(5)} ms  p95 ${String(s.p95).padStart(5)} ms  ` +
    `cpu ${((cpu() - before) / s.n).toFixed(2).padStart(6)} ms/req  ${(results[0].bytes / 1024).toFixed(1).padStart(6)} KB  ${JSON.stringify(s.statuses)}  upstream ${upstream.length - asked}`);
}

/** Many different requests at the same moment. */
async function burst(name, paths) {
  const asked = upstream.length, from = performance.now();
  const s = summary(await Promise.all(paths.map((p) => call(p))));
  console.log(`${name.padEnd(36)} ${s.n} at once, all done in ${Math.round(performance.now() - from)} ms (p50 ${s.p50}) ${JSON.stringify(s.statuses)} upstream ${upstream.length - asked}`);
}

const OPEN = ['/api/competitions', '/api/matches', '/api/table', '/api/badges?competition=PL'];
const times = (n, list) => Array.from({ length: n }, () => list).flat();
const ESPN_BASE = 1_000_000_000;
const section = async (name, run) => {
  if (only && only !== name) return;
  console.log(`\n=== ${name}`);
  await start();
  try { await run(); } finally { console.log(`memory ${memory()} MB, server errors logged ${errorsLogged}`); await stop(); }
};

await section('cold', async () => {
  await burst('100 people open the app', times(100, OPEN));
  await burst('100 open a past season', times(100, ['/api/history/table?season=2003']));
  await burst('100 open an ESPN league', times(100, ['/api/competitions/L1/matches', '/api/competitions/L1/table']));
  await burst('100 open player stats', times(100, ['/api/players']));
});

await section('steady', async () => {
  await hammer('health check', '/healthz');
  await hammer('matches (PL)', '/api/matches');
  await hammer('matches (La Liga)', '/api/competitions/PD/matches');
  await hammer('matches (League One)', '/api/competitions/L1/matches');
  await hammer('table', '/api/table');
  await hammer('player stats', '/api/players');
  await hammer('badges', '/api/badges?competition=PL');
  await hammer('past season table', '/api/history/table?season=2003');
  await hammer('head to head', '/api/history/head-to-head?first=Club%2001&second=Club%2002');
  await hammer('match detail', '/api/matches/100/detail');
});

await section('signedin', async () => {
  const json = (body, token) => ({ method: 'POST', headers: { 'Content-Type': 'application/json', ...(token && { Authorization: `Bearer ${token}` }) }, body: JSON.stringify(body) });
  const account = (i) => ({ email: `load${i}@example.test`, password: 'Load-test-1!' });
  // Sign-ups are limited per address, so each pretend player gets their own (as Render's proxy would report it)
  const from = (i, options) => ({ ...options, headers: { ...options.headers, 'X-Forwarded-For': `10.0.${i >> 8}.${i & 255}` } });
  await Promise.all(Array.from({ length: 50 }, (_, i) => call('/api/auth/register', from(i, json(account(i))))));
  const login = await fetch(`${BASE}/api/auth/login`, json(account(0)));
  const token = (await login.json()).accessToken;
  const sql = (text) => execFileSync('docker', ['exec', 'topcorner-lt-db', 'psql', '-U', 'postgres', '-d', 'premleague', '-tAc', text]).toString().trim();
  // A whole season of predictions from 50 players
  sql(`update "AspNetUsers" set "DisplayName" = "Email"`);
  sql(`insert into "Predictions" ("UserId","MatchId","HomeGoals","AwayGoals","UpdatedUtc") select u."Id", m."Id", 1, 0, now() from "AspNetUsers" u cross join "Matches" m on conflict do nothing`);
  console.log(`predictions stored: ${sql('select count(*) from "Predictions"')}`);
  const auth = { headers: { Authorization: `Bearer ${token}` } };
  await hammer('leaderboard', '/api/leaderboard', { options: auth, users: 20 });
  await hammer('my predictions', '/api/me/predictions', { options: auth, users: 20 });
  await hammer('sign in', '/api/auth/login', { options: json(account(1)), users: 20 });
  let made = 0;
  for (let i = 100; i < 400; i++) made += (await call('/api/auth/register', json(account(i)))).status === 200; // all from this machine
  console.log(`accounts created from one address: ${made} of 300`);
});

await section('slow', async () => {
  // Every feed hangs for 10 seconds, then fails
  await call('/api/competitions/L1/table');
  writeFileSync(DOWN, '');
  await burst('10 different matches, feeds hanging', Array.from({ length: 10 }, (_, i) => `/api/matches/${ESPN_BASE + i}/detail`));
  await burst('cached league table meanwhile', times(20, ['/api/competitions/L1/table']));
  rmSync(DOWN);
  await burst('20 made-up match ids', Array.from({ length: 20 }, (_, i) => `/api/matches/${9000 + i}/detail`));
  await burst('then a real match', ['/api/matches/100/detail']);
});
