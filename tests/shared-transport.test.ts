import test from 'node:test';
import assert from 'node:assert/strict';
import { createConnection } from 'node:net';
import { PassThrough } from 'node:stream';
import { EventEmitter } from 'node:events';
import { createServer } from 'node:http';
import { createHash } from 'node:crypto';
import type { Duplex } from 'node:stream';
import { createSharedGateway, validateSharedUrl } from '#legacy-bff/codex/shared-transport';
import { ReadRpc } from '#legacy-bff/codex/rpc';

const key = 'a'.repeat(64);

test('only an exact first-message turns refusal becomes empty history; other read failures stay errors', async () => {
  const server = await peer((message, send) => {
    if (message.method === 'initialize') send({ id: message.id, result: { userAgent: 'codex-mobile/0.166.0 (Windows)' } });
    else if (message.id) send({ id: message.id, error: { code: -32600, message: message.params.threadId === 'different'
      ? 'thread another is not materialized yet; thread/turns/list is unavailable before first user message'
      : message.params.threadId === 'offline' ? 'Source unavailable'
      : `thread ${message.params.threadId} is not materialized yet; thread/turns/list is unavailable before first user message` } });
  });
  const rpc = new ReadRpc('unused', server.url);
  try {
    await rpc.start();
    assert.deepEqual(await rpc.request('thread/turns/list', { threadId: 'new-chat', limit: 10 }), { data: [], nextCursor: null });
    for (const threadId of ['different', 'offline']) await assert.rejects(rpc.request('thread/turns/list', { threadId }), (e: any) => e.code === 'codex_read_failed');
    await assert.rejects(rpc.request('thread/read', { threadId: 'new-chat' }), (e: any) => e.code === 'codex_read_failed');
    await assert.rejects(rpc.request('thread/start', { projectId: 'project' }));
    assert.ok(!server.requests.some(r => r.method === 'thread/start'));
  } finally { rpc.close(); await server.close(); }
});
test('shared transport accepts only a capability-protected literal loopback endpoint', () => {
  assert.equal(validateSharedUrl(`ws://127.0.0.1:19000/${key}`), `ws://127.0.0.1:19000/${key}`);
  for (const value of ['ws://localhost:19000/' + key, 'ws://192.168.1.2:19000/' + key,
    'ws://127.0.0.1:19000/', `ws://user@127.0.0.1:19000/${key}`, `ws://127.0.0.1:19000/${key}?x=1`,
    `ws://127.0.0.1:19000/${key}#x`, `ws://2130706433:19000/${key}`]) assert.throws(() => validateSharedUrl(value));
});

async function exchange(port: number, path: string, origin = '') {
  return new Promise<string>((resolve, reject) => {
    const socket = createConnection(port, '127.0.0.1'); let result = '';
    socket.setTimeout(2000, () => { socket.destroy(); reject(Error('Test socket timed out')); });
    socket.on('error', reject); socket.on('data', data => { result += data; socket.end(); });
    socket.on('close', () => resolve(result));
    socket.on('connect', () => socket.write(`GET ${path} HTTP/1.1\r\nHost: 127.0.0.1:${port}\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: YWJjZGVmZ2hpamtsbW5vcA==\r\n${origin}\r\n`));
  });
}
test('gateway rejects missing credentials and browser origins before spawning a proxy', async () => {
  let spawns = 0;
  const gateway = await createSharedGateway('unused', { token: key, proxyFactory: () => { spawns++; throw Error('Must not spawn'); } });
  try {
    assert.match(await exchange(gateway.port, '/wrong'), /403/);
    assert.match(await exchange(gateway.port, '/' + key, 'Origin: https://example.invalid\r\n'), /403/);
    assert.match(await exchange(gateway.port, '/' + key, 'Origin: null\r\n'), /403/);
    assert.equal(spawns, 0);
  } finally { await gateway.close(); }
});
test('gateway strips its capability before proxying and stops only the per-connection child', async () => {
  let input = '', killed = 0;
  const child = Object.assign(new EventEmitter(), { stdin: new PassThrough(), stdout: new PassThrough(), stderr: new PassThrough(), kill: () => { killed++; return true; } });
  child.stdin.on('data', data => {
    input += data;
    // Upstream stays open: the client's TCP end must tear down this proxy alone.
    if (input.includes('\r\n\r\n')) child.stdout.write('HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n');
  });
  const gateway = await createSharedGateway('unused', { token: key, proxyFactory: () => child as any });
  try {
    assert.match(await exchange(gateway.port, '/' + key), /101/);
    assert.match(input, /^GET \/ HTTP\/1.1/); assert.ok(!input.includes(key));
  } finally { await gateway.close(); }
  assert.equal(killed, 1);
});

/** Minimal synthetic WebSocket peer: never connects to Codex or executes a command. */
async function peer(handle: (message: any, send: (value: unknown) => void, disconnect: () => void) => void, ignoreClose = false) {
  const sockets = new Set<Duplex>(), requests: any[] = [];
  const server = createServer();
  server.on('upgrade', (request, socket) => {
    sockets.add(socket); socket.on('error', () => {}); socket.on('end', () => socket.destroy()); socket.on('close', () => sockets.delete(socket));
    const accept = createHash('sha1').update(request.headers['sec-websocket-key'] + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11').digest('base64');
    socket.write(`HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: ${accept}\r\n\r\n`);
    const send = (value: unknown) => {
      const data = Buffer.from(JSON.stringify(value)), header = Buffer.alloc(data.length < 126 ? 2 : 4);
      header[0] = 0x81; header[1] = data.length < 126 ? data.length : 126;
      if (data.length >= 126) header.writeUInt16BE(data.length, 2);
      socket.write(Buffer.concat([header, data]));
    };
    let buffered = Buffer.alloc(0);
    socket.on('data', data => {
      buffered = Buffer.concat([buffered, data]);
      while (buffered.length >= 2) {
        if ((buffered[0]! & 15) === 8) { if (!ignoreClose) socket.end(Buffer.from([0x88, 0])); buffered = Buffer.alloc(0); return; }
        let length = buffered[1]! & 127, offset = 2;
        if (length === 126) { if (buffered.length < 4) return; length = buffered.readUInt16BE(2); offset = 4; }
        if (buffered.length < offset + 4 + length) return;
        const mask = buffered.subarray(offset, offset + 4), payload = buffered.subarray(offset + 4, offset + 4 + length);
        for (let i = 0; i < payload.length; i++) payload[i] = payload[i]! ^ mask[i % 4]!;
        const message = JSON.parse(payload.toString()); buffered = buffered.subarray(offset + 4 + length);
        requests.push(message); handle(message, send, () => socket.destroy());
      }
    });
  });
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
  return { url: `ws://127.0.0.1:${(server.address() as any).port}/${key}`, requests, connected: () => sockets.size,
    close: async () => { for (const socket of sockets) socket.destroy(); await new Promise<void>(resolve => server.close(() => resolve())); } };
}
test('closing the shared observer releases its connection when upstream ignores close frames', async () => {
  const server = await peer((message, send) => {
    if (message.method === 'initialize') send({ id: message.id, result: { userAgent: 'codex-mobile/0.165.0 (Windows)' } });
  }, true);
  const rpc = new ReadRpc('must-not-spawn', server.url);
  try {
    await rpc.start(); assert.equal(server.connected(), 1);
    rpc.close();
    const deadline = Date.now() + 1500;
    while (server.connected() && Date.now() < deadline) await new Promise(resolve => setTimeout(resolve, 20));
    assert.equal(server.connected(), 0, 'A closed observer must not retain a daemon connection indefinitely');
  } finally { rpc.close(); await server.close(); }
});
test('shared read client retains the RPC allowlist and never resumes a thread to observe its queue', async () => {
  const server = await peer((message, send) => {
    if (!message.id) return;
    if (message.method === 'initialize') send({ id: message.id, result: { userAgent: 'codex-mobile/0.165.0 (Windows)' } });
    else {
      send({ id: message.id, method: 'synthetic/server/request', params: {} });
      send({ id: message.id, result: { data: [{ id: 'native-row' }], nextCursor: null } });
    }
  });
  const rpc = new ReadRpc('must-not-spawn', server.url);
  try {
    await rpc.start();
    assert.deepEqual(await rpc.request('thread/queue/list', { threadId: 'synthetic' }), { data: [{ id: 'native-row' }], nextCursor: null });
    await assert.rejects(rpc.request('thread/resume', {}), (error: any) => error.code === 'rpc_forbidden');
    assert.deepEqual(server.requests.map(r => r.method), ['initialize', 'initialized', 'thread/queue/list']);
  } finally { rpc.close(); await server.close(); }
});
test('shared transport lost acknowledgement is uncertain and never automatically replayed', async () => {
  const server = await peer((message, send, disconnect) => {
    if (message.method === 'initialize') send({ id: message.id, result: { userAgent: 'codex-mobile/0.165.0 (Windows)' } });
    if (message.method === 'thread/queue/add') disconnect();
  });
  const rpc = new ReadRpc('must-not-spawn', server.url);
  try {
    await rpc.start();
    await assert.rejects(rpc.queueCommand('add', { threadId: 'synthetic' }), (error: any) => error.code === 'command_outcome_unknown');
    assert.equal(server.requests.filter(r => r.method === 'thread/queue/add').length, 1);
  } finally { rpc.close(); await server.close(); }
});
test('shared transport rejects an unaudited daemon before any session read', async () => {
  const server = await peer((message, send) => send({ id: message.id, result: { userAgent: 'codex-mobile/9.0.0 (Windows)' } }));
  const rpc = new ReadRpc('must-not-spawn', server.url);
  try { await assert.rejects(rpc.start(), (error: any) => error.code === 'codex_version_unsupported'); assert.equal(server.requests.length, 1); }
  finally { rpc.close(); await server.close(); }
});

test('shared transport admits only exact audited 0.165 0.166 and 0.167 releases before session reads', async () => {
  for (const [version, accepted] of [['0.165.0', true], ['0.166.0', true], ['0.167.0', true], ['0.167.1', false], ['0.167.0-alpha.1', false], ['0.168.0', false]] as const) {
    const server = await peer((message, send) => send({ id: message.id, result: message.method === 'initialize' ? { userAgent: `codex-mobile/${version} (Windows)` } : { data: [], nextCursor: null } }));
    const rpc = new ReadRpc('must-not-spawn', server.url);
    try {
      if (accepted) {
        await rpc.start(); assert.equal(rpc.phase, 'ready');
        assert.deepEqual(await rpc.request('thread/list', { limit: 1 }), { data: [], nextCursor: null });
        assert.equal(server.requests.filter(row => row.method === 'thread/list').length, 1);
      } else {
        await assert.rejects(rpc.start(), (error: any) => error.code === 'codex_version_unsupported');
        assert.equal(server.requests.length, 1);
      }
    } finally { rpc.close(); await server.close(); }
  }
});
