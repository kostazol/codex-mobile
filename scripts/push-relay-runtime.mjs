import { spawn, spawnSync } from 'node:child_process';
import { createServer } from 'node:net';
import { generateKeyPairSync, randomUUID, verify } from 'node:crypto';
import { mkdir, mkdtemp, writeFile } from 'node:fs/promises';
import { createWriteStream } from 'node:fs';
import path from 'node:path';
import assert from 'node:assert/strict';
import { root, run, win } from './bootstrap.mjs';
import { signedEnvelope } from '../dist/services/push-relay/protocol.js';

const cli = path.join(root, 'node_modules/wrangler/bin/wrangler.js');
const env = { ...process.env, WRANGLER_SEND_METRICS: 'false' };
await mkdir(path.join(root, '.local/push-relay'), { recursive: true });
const directory = await mkdtemp(path.join(root, '.local/push-relay/runtime-'));
const config = path.join(directory, 'wrangler.json');
const rsa = generateKeyPairSync('rsa', { modulusLength: 2048 });
const account = JSON.stringify({ project_id: 'synthetic-project', client_email: 'test@synthetic-project.iam.gserviceaccount.com', private_key: rsa.privateKey.export({ type: 'pkcs8', format: 'pem' }).toString() });
await writeFile(config, JSON.stringify({ name: 'synthetic-push-runtime', main: path.join(root, 'tests/fixtures/push-runtime-worker.ts'), compatibility_date: '2026-10-30', compatibility_flags: ['nodejs_compat'], vars: { TEST_ACCOUNT: account }, d1_databases: [{ binding: 'DB', database_name: 'synthetic-push-runtime', database_id: '00000000-0000-0000-0000-000000000000', migrations_dir: path.join(root, 'services/push-relay/migrations') }] }));
run(process.execPath, [cli, 'd1', 'migrations', 'apply', 'synthetic-push-runtime', '--local', '--config', config, '--persist-to', directory], { env });
const port = await new Promise(resolve => { const server = createServer(); server.listen(0, '127.0.0.1', () => { const port = server.address().port; server.close(() => resolve(port)); }); });
const log = createWriteStream(path.join(directory, 'worker.log'));
const child = spawn(process.execPath, [cli, 'dev', '--local', '--ip', '127.0.0.1', '--port', String(port), '--config', config, '--persist-to', directory], { env, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
child.stdout.pipe(log); child.stderr.pipe(log);
let startError; child.once('error', error => { startError = error; });
const base = `http://127.0.0.1:${port}`;
try {
  let ready = false;
  for (let attempt = 0; attempt < 120; attempt++) {
    if (startError || child.exitCode !== null) throw startError || Error('Local Worker exited; inspect its private log');
    try { ready = (await fetch(base + '/healthz', { signal: AbortSignal.timeout(500) })).ok; } catch {}
    if (ready) break;
    await new Promise(resolve => setTimeout(resolve, 250));
  }
  assert.ok(ready, 'Local workerd must start');
  const key = generateKeyPairSync('ec', { namedCurve: 'prime256v1' }).privateKey;
  const call = (action, payload) => fetch(base + '/v1/push', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(signedEnvelope(key, action, payload)), signal: AbortSignal.timeout(10000) });
  const registration = await call('register', { deviceId: 'synthetic-phone', token: 'synthetic-token-'.repeat(8) });
  assert.equal(registration.status, 202, await registration.clone().text());
  const { bindingId } = await registration.json();
  const delivery = await (await fetch(base + '/synthetic-deliveries')).json();
  assert.equal((await call('confirm', { bindingId, challenge: delivery[0].data.challenge })).status, 200);
  const payload = { bindingId, eventId: randomUUID(), sealed: 'a'.repeat(64) };
  assert.equal((await call('send', payload)).status, 200);
  assert.equal((await call('send', payload)).status, 200);
  const notices = await (await fetch(base + '/synthetic-deliveries')).json();
  assert.equal(notices.filter(value => value.data.kind === 'event').length, 1);
  await call('revoke', { bindingId });
  assert.equal((await call('send', { ...payload, eventId: randomUUID() })).status, 403);
  const upstream = await (await fetch(base + '/synthetic-fcm')).json();
  assert.equal(upstream[0].url, 'https://oauth2.googleapis.com/token');
  const jwt = new URLSearchParams(upstream[0].body).get('assertion').split('.');
  assert.ok(verify('RSA-SHA256', Buffer.from(jwt.slice(0, 2).join('.')), rsa.publicKey, Buffer.from(jwt[2], 'base64url')));
  assert.equal(upstream[1].url, 'https://fcm.googleapis.com/v1/projects/synthetic-project/messages:send');
  const result = { passed: true, scope: 'Real local workerd + D1 + signatures/enrollment/dedupe/revoke; synthetic FCM transport, no Google/cloud delivery', at: new Date().toISOString() };
  await writeFile(path.join(root, '.local/push-relay/runtime-result.json'), JSON.stringify(result, null, 2));
  console.log(JSON.stringify(result, null, 2));
} finally {
  if (child.pid && child.exitCode === null) {
    // Stop only this test-owned Wrangler/workerd process tree, never other services.
    if (win) spawnSync('taskkill.exe', ['/pid', String(child.pid), '/t', '/f'], { windowsHide: true, stdio: 'ignore' });
    else child.kill('SIGTERM');
  }
  log.end();
}
