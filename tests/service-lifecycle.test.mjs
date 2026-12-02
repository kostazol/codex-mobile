import assert from 'node:assert/strict';
import test from 'node:test';
import { once } from 'node:events';
import { randomUUID } from 'node:crypto';
import { lstat, mkdtemp, readFile, realpath, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { WebSocketServer } from 'ws';
import { createServer } from 'node:net';
import { spawn } from 'node:child_process';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { HttpError } from '../dist/legacy/services/bff/domain.js';
import { ReadRpc } from '../dist/legacy/services/bff/codex/rpc.js';
import { DesktopStatus } from '../dist/legacy/services/bff/codex/ipc.js';
import { ReconnectBackoff } from '../dist/legacy/services/bff/reconnect-backoff.js';
import { serviceXml, stageServiceRuntime } from '../scripts/service.mjs';
import { ensureLocalDaemon } from '../dist/legacy/services/bff/codex/managed-daemon.js';

async function until(predicate) {
  const deadline = performance.now() + 5000;
  while (!await predicate()) { if (performance.now() >= deadline) throw Error('Synthetic lifecycle condition timed out'); await new Promise(resolve => setTimeout(resolve, 10)); }
}

test('BFF starts without a source and preserves pairing across offline restart and recovery', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-service-offline-'));
  const adapter = new MockCodex();
  let online = false, backend;
  adapter.identity = async () => { if (!online) throw new HttpError(503, 'codex_unavailable', 'Synthetic source offline', true); return adapter.epoch; };
  try {
    backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', maintenance: false });
    assert.equal((await backend.app.inject('/healthz')).statusCode, 200);
    const probe = () => backend.app.inject({ url: '/internal/readiness', headers: { 'x-pc-admin': 'synthetic-admin' } });
    assert.equal((await probe()).json().source, 'unavailable');
    assert.equal((await backend.app.inject('/v1/threads')).statusCode, 401);
    online = true;
    const { secret } = await backend.auth.enrollment();
    const paired = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic phone', operationId: randomUUID() } });
    assert.equal(paired.statusCode, 200);
    const session = paired.json(), original = JSON.parse(await readFile(join(directory, 'devices.json'), 'utf8'));
    await backend.app.close(); backend = undefined;
    online = false;
    backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', maintenance: false });
    const offline = await backend.app.inject({ url: '/v1/threads', headers: { authorization: `Bearer ${session.accessToken}` } });
    assert.equal(offline.statusCode, 503);
    const restored = JSON.parse(await readFile(join(directory, 'devices.json'), 'utf8'));
    assert.equal(restored.serverId, original.serverId);
    assert.equal(restored.accountEpoch, original.accountEpoch);
    assert.equal(restored.sourceEpoch, original.sourceEpoch);
    assert.equal(restored.devices[0].refreshHash, original.devices[0].refreshHash);
    online = true;
    assert.equal((await backend.app.inject({ url: '/v1/threads', headers: { authorization: `Bearer ${session.accessToken}` } })).statusCode, 200);
    assert.equal((await probe()).statusCode, 200);
  } finally { await backend?.app.close(); await rm(directory, { recursive: true, force: true }); }
});

test('RPC reconnects after lost acknowledgement without replaying the command', async () => {
  const peer = new WebSocketServer({ host: '127.0.0.1', port: 0 });
  await once(peer, 'listening');
  let connections = 0, commands = 0;
  peer.on('connection', socket => {
    connections++;
    socket.on('message', data => {
      const message = JSON.parse(String(data));
      if (message.method === 'initialize') socket.send(JSON.stringify({ id: message.id, result: { userAgent: 'synthetic/0.166.0 (test)' } }));
      else if (message.method === 'thread/name/set') { commands++; socket.terminate(); }
      else if (message.id) socket.send(JSON.stringify({ id: message.id, result: { account: { id: 'synthetic' } } }));
    });
  });
  const rpc = new ReadRpc('unused', `ws://127.0.0.1:${peer.address().port}/${'a'.repeat(64)}`);
  try {
    await rpc.start();
    await assert.rejects(rpc.setThreadName('synthetic', 'Synthetic title'), { code: 'command_outcome_unknown' });
    await new Promise(resolve => setTimeout(resolve, 1600));
    await Promise.all([rpc.start(), rpc.start(), rpc.start()]);
    assert.deepEqual(await rpc.request('account/read'), { account: { id: 'synthetic' } });
    assert.equal(connections, 2);
    assert.equal(commands, 1);
    rpc.close();
    await assert.rejects(rpc.start(), { code: 'codex_disconnected' });
    assert.equal(connections, 2);
  } finally { rpc.close(); for (const client of peer.clients) client.terminate(); await new Promise(resolve => peer.close(resolve)); }
});

test('PC shutdown is authenticated, source independent and waits for response completion', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-service-stop-'));
  const adapter = new MockCodex();
  let stopped = 0;
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', maintenance: false, onShutdown: () => { stopped++; } });
  try {
    adapter.identity = async () => { throw new HttpError(503, 'codex_unavailable', 'Synthetic source offline', true); };
    const stop = headers => backend.app.inject({ method: 'POST', url: '/internal/shutdown', headers, payload: {} });
    assert.equal((await stop({})).statusCode, 401);
    assert.equal(stopped, 0);
    assert.equal((await stop({ 'x-pc-admin': 'synthetic-admin' })).statusCode, 202);
    await new Promise(resolve => setImmediate(resolve));
    assert.equal(stopped, 1);
  } finally { await backend.app.close(); await rm(directory, { recursive: true, force: true }); }
});

test('IPC reconnect restores retained interests and close never reconnects', async () => {
  const sockets = new Set(); let connections = 0, follows = 0;
  const peer = createServer(socket => {
    connections++; sockets.add(socket); socket.on('error', () => {}); socket.once('close', () => sockets.delete(socket));
    let buffer = Buffer.alloc(0);
    socket.on('data', data => {
      buffer = Buffer.concat([buffer, data]);
      while (buffer.length >= 4 && buffer.length >= buffer.readUInt32LE(0) + 4) {
        const size = buffer.readUInt32LE(0), message = JSON.parse(buffer.subarray(4, size + 4).toString()); buffer = buffer.subarray(size + 4);
        if (message.type !== 'request') continue;
        const result = message.method === 'initialize' ? { clientId: `synthetic-${connections}` } : {};
        if (message.method === 'thread-owner-discovery') follows++;
        const payload = Buffer.from(JSON.stringify({ type: 'response', requestId: message.requestId, resultType: 'success', result, handledByClientId: 'synthetic-owner' }));
        const header = Buffer.alloc(4); header.writeUInt32LE(payload.length); socket.write(Buffer.concat([header, payload]));
      }
    });
  });
  peer.listen(0, '127.0.0.1'); await once(peer, 'listening');
  const status = new DesktopStatus({ host: '127.0.0.1', port: peer.address().port });
  let clock = 0; status.retry = new ReconnectBackoff(() => clock, () => 0);
  status.track({ id: 'synthetic-chat', title: 'Synthetic', phase: 'unknown', updatedAt: 0, queued: false, project: null });
  try {
    await Promise.all([status.connect(), status.connect()]); await until(() => follows === 1);
    assert.equal(connections, 1);
    for (const socket of sockets) socket.destroy(); await until(() => !status.available);
    await status.connect(); assert.equal(connections, 1, 'Backoff must suppress immediate reconnect storms');
    clock = 1000;
    await Promise.all([status.connect(), status.connect()]); await until(() => follows === 2);
    assert.equal(connections, 2); assert.equal(status.available, true);
    status.close(); clock = 100000;
    await status.connect(); assert.equal(connections, 2);
  } finally { status.close(); for (const socket of sockets) socket.destroy(); await new Promise(resolve => peer.close(resolve)); }
});

test('reconnect backoff is bounded and resets after a successful connection', () => {
  let clock = 0; const retry = new ReconnectBackoff(() => clock, () => 0);
  assert.equal(retry.allowed(), true);
  retry.failed(); assert.equal(retry.allowed(), false);
  clock = 749; assert.equal(retry.allowed(), false);
  clock = 750; assert.equal(retry.allowed(), true);
  for (let index = 0; index < 20; index++) { retry.failed(); clock += 30000; assert.equal(retry.allowed(), true); }
  retry.failed(); retry.reset(); assert.equal(retry.allowed(), true);
});

test('Windows service configuration uses the shared entry point and rejects expansion injection', () => {
  const config = { release: 'C:\\Synthetic\\release', stateDir: 'C:\\Synthetic\\state', codexHome: 'C:\\Synthetic\\codex', executable: 'C:\\Synthetic\\codex.exe', port: 8787, domain: 'SYNTHETIC', user: 'synthetic-user' };
  const xml = serviceXml(config);
  assert.match(xml, /<startmode>Automatic<\/startmode>/); assert.match(xml, /<delayedAutoStart\/>/);
  assert.match(xml, /<stoparguments>.*--stop.*<\/stoparguments>/);
  assert.match(xml, /<stoptimeout>90sec<\/stoptimeout>/);
  assert.match(xml, /name="CODEX_MOBILE_STATE"/);
  for (const name of ['USERPROFILE','HOME','LOCALAPPDATA','APPDATA','TEMP','TMP']) assert.ok(xml.includes(`name="${name}"`));
  assert.match(xml, /<keepFiles>5<\/keepFiles>/);
  assert.ok(!xml.includes('<password>') && !xml.includes('LocalSystem'));
  assert.match(serviceXml({ ...config, user: 'synthetic&user' }), /synthetic&amp;user/);
  for (const user of ['%USERNAME%', 'bad\nuser']) assert.throws(() => serviceXml({ ...config, user }));
});

test('managed provider bootstrap only starts an audited daemon and respects cancellation', async () => {
  const calls = [], controller = new AbortController();
  const invoke = async (_executable, args, options) => { calls.push(args); assert.equal(options.signal, controller.signal); return { stdout: 'codex-cli 0.166.0\n' }; };
  await ensureLocalDaemon('synthetic-provider', controller.signal, invoke);
  assert.deepEqual(calls, [['--version'], ['app-server', 'daemon', 'start']]);
  calls.length = 0;
  await assert.rejects(ensureLocalDaemon('synthetic-provider', controller.signal, async (_exe, args) => { calls.push(args); return { stdout: 'codex-cli 999.0.0\n' }; }), { code: 'codex_version_unsupported' });
  assert.deepEqual(calls, [['--version']]);
  calls.length = 0;
  await assert.rejects(ensureLocalDaemon('synthetic-provider', controller.signal, async (_exe, args) => { calls.push(args); controller.abort(); return { stdout: 'codex-cli 0.166.0\n' }; }), { code: 'codex_unavailable' });
  assert.deepEqual(calls, [['--version']]);
});

test('a refused daemon start cannot hide an already-running audited proxy', async () => {
  const previous = process.env.CODEX_MOBILE_START_DAEMON; process.env.CODEX_MOBILE_START_DAEMON = '1';
  let connected = 0;
  const rpc = new ReadRpc('synthetic', undefined, 'proxy', async () => { throw new HttpError(503, 'codex_unavailable', 'Synthetic daemon start refusal'); });
  rpc.connectProxy = async () => { connected++; };
  rpc.request = async () => ({ userAgent: 'synthetic/0.166.0 (test)' }); rpc.write = () => {};
  const blocked = new ReadRpc('synthetic', undefined, 'proxy', async () => { throw new HttpError(503, 'codex_version_unsupported', 'Synthetic unaudited provider'); });
  blocked.connectProxy = async () => { throw Error('Must not bypass version admission'); };
  try {
    await rpc.start(); assert.equal(connected, 1); assert.equal(rpc.phase, 'ready');
    await assert.rejects(blocked.start(), { code: 'codex_version_unsupported' });
  } finally { rpc.close(); blocked.close(); if(previous === undefined) delete process.env.CODEX_MOBILE_START_DAEMON; else process.env.CODEX_MOBILE_START_DAEMON = previous; }
});

test('the foreground BFF process stops through the portable authenticated bridge and releases its lease', { timeout: 60000 }, async () => {
  const parent = await realpath(tmpdir());
  const directory = await mkdtemp(join(parent, 'codex-service-process-'));
  const owner = await lstat(directory, { bigint: true });
  try {
    const release = join(directory, 'release'), stateDir = join(directory, 'state');
    const node = await stageServiceRuntime(release), entry = join(release, 'dist/services/bff/main.js');
    assert.ok(await readFile(join(release, 'dist/services/push-relay/protocol.js'), 'utf8'));
    await assert.rejects(readFile(join(release, 'node_modules/typescript/package.json')), { code: 'ENOENT' });
    const probe = createServer(); probe.listen(0, '127.0.0.1'); await once(probe, 'listening');
    const port = probe.address().port; await new Promise(resolve => probe.close(resolve));
    const env = { ...process.env, CODEX_MOBILE_STATE: stateDir, CODEX_MOBILE_PORT: String(port) };
    const child = spawn(node, [entry, '--mock'], { cwd: release, env, windowsHide: true, stdio: 'ignore' });
    const exited = once(child, 'exit');
    try {
      await until(async () => { if (child.exitCode !== null) throw Error('Synthetic BFF exited during startup'); try { return (await fetch(`http://127.0.0.1:${port}/healthz`)).ok && Boolean(await readFile(join(stateDir, 'admin.json'), 'utf8')); } catch { return false; } });
      const stop = spawn(node, [entry, '--stop'], { cwd: release, env, windowsHide: true, stdio: 'ignore' });
      assert.deepEqual(await once(stop, 'exit'), [0, null]);
      assert.deepEqual(await exited, [0, null]);
      await assert.rejects(readFile(join(stateDir, 'instance.lock')), { code: 'ENOENT' });
      await assert.rejects(readFile(join(stateDir, 'admin.json')), { code: 'ENOENT' });
      assert.ok(JSON.parse(await readFile(join(stateDir, 'devices.json'), 'utf8')).serverId);
    } finally {
      if (child.exitCode === null) { child.kill(); await exited; }
    }
  } finally {
    const current = await lstat(directory, { bigint: true });
    assert.ok(dirname(directory) === parent && await realpath(directory) === directory && current.isDirectory()
      && current.dev === owner.dev && current.ino === owner.ino, 'Service test directory ownership changed');
    await rm(directory, { recursive: true, force: true });
  }
});

test('a hosted BFF drains on parent pipe loss without leaving its state lease', { timeout: 30000 }, async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-tray-eof-'));
  const probe = createServer(); probe.listen(0, '127.0.0.1'); await once(probe, 'listening');
  const port = probe.address().port; await new Promise(resolve => probe.close(resolve));
  const child = spawn(process.execPath, ['dist/legacy/services/bff/main.js', '--mock', '--hosted'], {
    cwd: process.cwd(), env: { ...process.env, CODEX_MOBILE_STATE: directory, CODEX_MOBILE_PORT: String(port) },
    windowsHide: true, stdio: ['pipe', 'ignore', 'ignore']
  });
  const exited = once(child, 'exit');
  try {
    await until(async () => { try { return JSON.parse(await readFile(join(directory, 'admin.json'), 'utf8')).pid === child.pid; } catch { return false; } });
    child.stdin.end(); assert.deepEqual(await exited, [0, null]);
    await assert.rejects(readFile(join(directory, 'instance.lock')), { code: 'ENOENT' });
    assert.ok(JSON.parse(await readFile(join(directory, 'devices.json'), 'utf8')).serverId);
  } finally { if (child.exitCode === null) { child.kill(); await exited; } await rm(directory, { recursive: true, force: true }); }
});
