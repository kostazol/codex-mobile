import { compileTooling } from './legacy-reference.mjs';
import { mkdir, mkdtemp, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { root, run, exists } from './bootstrap.mjs';

const [action = 'check', ...args] = process.argv.slice(2);
const directory = path.join(root, '.local/push-relay');
const configFile = path.join(directory, 'wrangler.json');
const cli = path.join(root, 'node_modules/wrangler/bin/wrangler.js');
if (!await exists(cli)) throw Error('Run scripts/mobile.ps1 bootstrap to install the locked Wrangler CLI.');
if (['capture', 'edge-check'].includes(action)) { const { assertReleasePath } = await import('./release-paths.mjs'); await assertReleasePath(directory); }
await mkdir(directory, { recursive: true });
const environment = { ...process.env, WRANGLER_SEND_METRICS: 'false' };
function wrangler(...values) { return run(process.execPath, [cli, ...values], { env: environment }); }
if (action === 'capture') {
  if (args.length > 1 || !await exists(configFile)) throw Error('Capture requires the existing private relay configuration and an optional prepared fence UUID.');
  const { relayFreezePlan, relayCaptureSql, relayCaptureFromResults, validateRelayCapture } = await import('./server-relay-state.mjs');
  const fenceId = args.length ? relayFreezePlan(args[0]).id : null;
  const stage = await mkdtemp(path.join(directory, 'capture-'));
  const configuration = JSON.parse(await readFile(configFile, 'utf8'));
  const targets = configuration.d1_databases?.filter(row => row.binding === 'DB' && row.database_name === 'codex-mobile-push');
  if (targets?.length !== 1 || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(targets[0].database_id)) throw Error('Capture requires one explicit existing relay database.');
  const selected = targets[0], capturedConfig = path.join(stage, 'wrangler.json');
  await writeFile(capturedConfig, JSON.stringify({ name: 'codex-mobile-relay-capture', compatibility_date: '2026-10-30',
    ...(configuration.account_id ? { account_id: configuration.account_id } : {}),
    d1_databases: [{ binding: 'DB', database_name: selected.database_name, database_id: selected.database_id }] }), { flag: 'wx', mode: 0o600 });
  const result = spawnSync(process.execPath, [cli, 'd1', 'execute', 'codex-mobile-push', '--remote', '--config', capturedConfig, '--json', '--command', relayCaptureSql()],
    { cwd: root, windowsHide: true, encoding: 'utf8', timeout: 90000, maxBuffer: 16 * 1024 * 1024,
      env: { ...environment, WRANGLER_LOG_PATH: path.join(stage, 'logs') } });
  // Never inherit stdout: D1 rows include private phone tokens and proofs.
  await writeFile(path.join(stage, 'provider.log'), (result.stdout || '') + '\n' + (result.stderr || ''), { mode: 0o600 });
  if (result.error || result.status !== 0) throw Error('Read-only relay capture failed; inspect its private provider log.');
  const capture = relayCaptureFromResults(result.stdout);
  const verified = await validateRelayCapture(capture, fenceId);
  const file = path.join(stage, 'capture.json');
  await writeFile(file, JSON.stringify({ ...capture, fenceId, capturedAt: new Date().toISOString(),
    provider: { kind: 'cloudflare-d1', databaseId: selected.database_id, databaseName: selected.database_name } }) + '\n', { mode: 0o600, flag: 'wx' });
  console.log(JSON.stringify({ file, counts: verified.counts, recordsSha256: verified.recordsSha256, sourceWriteFenced: verified.sourceWriteFenced, productionActivated: false }));
  process.exit(0);
}
if (action === 'edge-check') {
  if (args.length) throw Error('Edge validation is a local dry run and takes no deployment arguments.');
  const stage = await mkdtemp(path.join(directory, 'edge-check-'));
  const edge = JSON.parse(await readFile(path.join(root, 'services/push-relay/wrangler-edge.example.jsonc'), 'utf8'));
  edge.name = 'codex-mobile-relay-edge-check'; edge.main = path.join(root, 'services/push-relay/edge.ts');
  edge.vars.RELAY_ORIGIN = 'https://192.0.2.10:8443';
  environment.WRANGLER_LOG_PATH = path.join(stage, 'logs');
  const edgeConfig = path.join(stage, 'wrangler.json'); await writeFile(edgeConfig, JSON.stringify(edge, null, 2));
  wrangler('deploy', '--dry-run', '--config', edgeConfig, '--outdir', path.join(stage, 'bundle'));
  process.exit(0);
}
if (action === 'prepare' || !await exists(configFile)) {
  const base = JSON.parse(await readFile(path.join(root, 'services/push-relay/wrangler.example.jsonc'), 'utf8'));
  base.main = path.join(root, 'services/push-relay/worker.ts');
  base.d1_databases[0].migrations_dir = path.join(root, 'services/push-relay/migrations');
  base.d1_databases[0].database_id = process.env.CODEX_MOBILE_PUSH_DATABASE_ID || '00000000-0000-0000-0000-000000000000';
  if (!await exists(configFile)) await writeFile(configFile, JSON.stringify(base, null, 2));
}
if (action === 'cloud-check') {
  if (args.length !== 1 || !path.isAbsolute(args[0])) throw Error('Provide an absolute private secrets file; this performs real Google authorization without sending a notification.');
  const secret = JSON.parse(await readFile(args[0], 'utf8')).FIREBASE_SERVICE_ACCOUNT;
  await compileTooling();
  const { FcmTransport } = await import('../dist/services/push-relay/fcm.js');
  const { signedEnvelope, publicIdentity, digest } = await import('../dist/services/push-relay/protocol.js');
  const { generateKeyPairSync } = await import('node:crypto');
  const { pushConfigPath } = await import('./push-config.mjs');
  const publicConfig = JSON.parse(await readFile(await pushConfigPath(root), 'utf8'));
  if (!publicConfig.relayOrigin) throw Error('Set the relay origin in the local Push configuration before probing the relay.');
  const probeKey = generateKeyPairSync('ec', { namedCurve: 'prime256v1' }).privateKey;
  const probe = await fetch(`${publicConfig.relayOrigin}/v1/push`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(signedEnvelope(probeKey, 'status', { bindingId: '0'.repeat(64) }, Date.now())), signal: AbortSignal.timeout(25000) });
  const probeBody = await probe.json();
  console.log(JSON.stringify({ relaySignedStatus: probe.status, active: probeBody.active ?? null, error: typeof probeBody.error === 'string' && /^[a-z_]{1,64}$/.test(probeBody.error) ? probeBody.error : null }));
  const relayCall = (action, payload) => fetch(`${publicConfig.relayOrigin}/v1/push`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(signedEnvelope(probeKey, action, payload, Date.now())), signal: AbortSignal.timeout(25000) });
  // A deliberately invalid token cannot address a phone. This probes deployed
  // Worker OAuth/FCM, not just the local sender. Always remove its pending row.
  let workerSend;
  try {
    const reply = await relayCall('register', { deviceId: 'cloud-diagnostic', token: 'diagnostic-invalid-token-'.repeat(3) });
    const value = await reply.json();
    workerSend = { status: reply.status, error: typeof value.error === 'string' && /^[a-z_]{1,64}$/.test(value.error) ? value.error : null, upstreamStatus: Number.isInteger(value.upstreamStatus) ? value.upstreamStatus : null };
    console.log(JSON.stringify({ workerInvalidTokenProbe: workerSend }));
  } finally { await relayCall('revoke', { bindingId: digest(`${publicIdentity(probeKey)}:cloud-diagnostic`) }); }
  const statuses = [];
  const sender = new FcmTransport(secret, async (input, options) => {
    if (String(input).startsWith('https://fcm.googleapis.com/')) {
      // Google validates this payload but never delivers it to any device.
      options = { ...options, body: JSON.stringify({ ...JSON.parse(options.body), validate_only: true }) };
    }
    const response = await fetch(input, options);
    const data = await response.clone().json().catch(() => ({}));
    const code = typeof data.error === 'string' ? data.error : data.error?.status;
    statuses.push({ endpoint: new URL(input).hostname, status: response.status, code: typeof code === 'string' && /^[A-Za-z_]{1,64}$/.test(code) ? code : null });
    return response;
  });
  try { await sender.send('deliberately-invalid-diagnostic-token', { kind: 'test' }); } catch { /* Expected invalid token; only safe status codes are reported. */ }
  console.log(JSON.stringify({ scope: 'Real Google OAuth and validate-only FCM; no notification sent', statuses }, null, 2));
  if (probe.status !== 200 || workerSend?.error !== 'firebase_delivery_unavailable' || workerSend.upstreamStatus !== 400 || statuses[0]?.status !== 200 || statuses.length !== 2) process.exitCode = 1;
}
else if (action === 'runtime-test') {
  await compileTooling();
  run(process.execPath, ['scripts/push-relay-runtime.mjs'], { env: environment });
}
else if (action === 'prepare') console.log('Prepared private .local/push-relay/wrangler.json. Existing configuration was preserved.');
else if (action === 'check') wrangler('deploy', '--dry-run', '--config', configFile, '--outdir', path.join(directory, 'bundle'));
else if (action === 'login') wrangler('login', '--browser=false', '--scopes', 'account:read', 'user:read', 'workers_scripts:write', 'd1:write');
else if (action === 'whoami') wrangler('whoami');
else if (action === 'tail') wrangler('tail', '--format', 'json', '--config', configFile);
else if (action === 'quota-status') wrangler('d1', 'execute', 'codex-mobile-push', '--remote', '--config', configFile, '--command', "SELECT datetime(expires/1000, 'unixepoch') AS expiry_utc, COUNT(*) AS buckets, MAX(count) AS maximum_count FROM limits WHERE expires > unixepoch()*1000 GROUP BY expires ORDER BY expires LIMIT 10");
else if (action === 'create-db') wrangler('d1', 'create', 'codex-mobile-push', '--config', configFile);
else if (action === 'migrate-local') wrangler('d1', 'migrations', 'apply', 'codex-mobile-push', '--local', '--config', configFile, '--persist-to', path.join(directory, 'local-state'));
else if (action === 'dev') wrangler('dev', '--local', '--ip', '127.0.0.1', '--port', '8799', '--config', configFile, '--persist-to', path.join(directory, 'local-state'));
else if (action === 'deploy' || action === 'migrate') {
  const config = JSON.parse(await readFile(configFile, 'utf8'));
  if (!/^[a-f0-9-]{36}$/.test(config.d1_databases[0].database_id) || config.d1_databases[0].database_id.startsWith('00000000')) throw Error('Create the production D1 database and set its ID in the private configuration first.');
  if (action === 'deploy') wrangler('deploy', '--config', configFile);
  else wrangler('d1', 'migrations', 'apply', 'codex-mobile-push', '--remote', '--config', configFile);
} else if (action === 'secrets') {
  // The private JSON maps FIREBASE_SERVICE_ACCOUNT to the service-account JSON string.
  if (args.length !== 1 || !path.isAbsolute(args[0])) throw Error('Provide the absolute path to a private Wrangler secrets JSON file. Never put secret contents on the command line.');
  const secrets = JSON.parse(await readFile(args[0], 'utf8'));
  if (Object.keys(secrets).join() !== 'FIREBASE_SERVICE_ACCOUNT' || typeof secrets.FIREBASE_SERVICE_ACCOUNT !== 'string') throw Error('Expected one FIREBASE_SERVICE_ACCOUNT string.');
  wrangler('secret', 'bulk', args[0], '--config', configFile);
} else throw Error('Use push-relay prepare|check|edge-check|capture [fence-uuid]|runtime-test|cloud-check <private-file>|quota-status|tail|login|whoami|create-db|migrate-local|dev|migrate|secrets <private-file>|deploy');
