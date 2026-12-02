import test, { before, after } from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { access, mkdtemp, mkdir, open, readFile, readdir, rm, rmdir, stat, symlink, unlink, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { root } from '../scripts/bootstrap.mjs';
import { advanceCSharpAcceptanceRateWindow, prepareCSharpAcceptanceHost, startCSharpAcceptanceHost, stopCSharpAcceptanceHost } from '../scripts/server-acceptance.mjs';

let prepared;
before(async () => { prepared = await prepareCSharpAcceptanceHost(); });
after(async () => {
  if (!prepared) return;
  await prepared.dispose();
  await assert.rejects(access(path.dirname(prepared.dll)), { code: 'ENOENT' });
});
const pause = () => new Promise(resolve => setTimeout(resolve, 100));
async function owned() { return mkdtemp(path.join(root, '.local/ui-bff-csharp-test-')); }
async function removeOwned(directory) {
  assert.ok(path.resolve(directory).startsWith(path.join(root, '.local/ui-bff-csharp-test-')));
  await rm(directory, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
}
function probe(workspace, state, args = [], extraEnvironment = {}) {
  return new Promise((resolve, reject) => {
    const child = spawn(prepared.dotnet, [prepared.dll, ...args], { cwd: root, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'],
      env: { ...prepared.environment, CODEX_MOBILE_FIXTURE_WORKSPACE: workspace, CODEX_MOBILE_STATE: state, CODEX_MOBILE_FIXTURE_NODE: process.execPath, ...extraEnvironment } });
    prepared.track(child);
    let output = ''; const collect = bytes => { output += bytes.toString(); if (output.length > 1024 * 1024) child.kill(); };
    child.stdout.on('data', collect); child.stderr.on('data', collect); child.on('error', reject);
    const timer = setTimeout(() => child.kill(), 30000);
    child.on('close', (code, signal) => { clearTimeout(timer); resolve({ code, signal, output }); });
    child.stdin.end();
  });
}

test('the actual C# HTTP host preserves reads queue edit claim delivery and durable journals against a synthetic upstream', { timeout: 60000 }, async () => {
  const state = await owned(); const output = await open(path.join(state, 'host.log'), 'w');
  const child = startCSharpAcceptanceHost(prepared, state, { ...process.env, CODEX_MOBILE_LIVE_PUSH_TEST: '1', Bff__PushRelay: 'https://ambient-must-not-enable.example.workers.dev' }, output.fd); await output.close();
  const origin = 'http://127.0.0.1:8788'; let token;
  try {
    let admin; const until = Date.now() + 30000;
    while (Date.now() < until) {
      assert.equal(child.exitCode, null, 'The owned C# host must stay alive.');
      try { admin = JSON.parse(await readFile(path.join(state, 'admin.json'))); if ((await fetch(origin + '/healthz')).ok) break; } catch { }
      await pause();
    }
    assert.ok(admin); const paired = await fetch(origin + '/internal/pair', { method: 'POST', headers: { 'x-pc-admin': admin.token } });
    assert.equal(paired.status, 200); const { secret } = await paired.json();
    const request = async (route, body) => {
      const response = await fetch(origin + route, { method: body ? 'POST' : 'GET',
        headers: { ...(token ? { authorization: 'Bearer ' + token } : {}), ...(body ? { 'content-type': 'application/json' } : {}) },
        ...(body ? { body: JSON.stringify(body) } : {}) });
      const text = await response.text(); assert.ok(response.ok, route + ' ' + response.status + ' ' + text); return text ? JSON.parse(text) : null;
    };
    token = (await request('/v1/auth/pair', { secret, operationId: randomUUID(), deviceName: 'Synthetic C# acceptance' })).accessToken;
    const unconfiguredPush = await fetch(origin + '/v1/push', { headers: { authorization: 'Bearer ' + token } });
    assert.equal(unconfiguredPush.status, 501, 'Default synthetic checks must not inherit live relay configuration');
    assert.equal((await unconfiguredPush.json()).error, 'push_unconfigured');
    for (const route of ['session', 'threads', 'projects', ...['turns?view=desktop', 'activity?view=compact', 'questions', 'composer', 'status', 'subagents', 'queue'].map(name => 'threads/chat-01/' + name)]) await request('/v1/' + route);
    const diagnostics = await request('/v1/diagnostics');
    assert.ok(diagnostics.source.rpcBytes > 0); assert.ok(diagnostics.source.reads > 0); assert.ok(diagnostics.source.rpcMs > 0);
    assert.equal(diagnostics.source.ipcBytes, 0); assert.equal(diagnostics.groupedHistory.groupReads, 0);
    await request('/v1/threads/chat-01/messages', { operationId: randomUUID(), text: 'Synthetic C# queued message', model: null, effort: null, attachmentIds: [], pluginIds: [], delivery: 'queue' });
    let queue = await request('/v1/threads/chat-01/queue'); assert.equal(queue.items.length, 1); const item = queue.items[0]; assert.equal(item.editable, true);
    await request('/v1/threads/chat-01/queue', { operationId: randomUUID(), action: 'edit', itemId: item.id, text: 'Edited synthetic C# message', expectedRevision: queue.revision });
    queue = await request('/v1/threads/chat-01/queue'); assert.equal(queue.items[0].message.text, 'Edited synthetic C# message');
    await request('/v1/threads/chat-01/queue', { operationId: randomUUID(), action: 'send_now', itemId: item.id, expectedRevision: queue.revision });
    assert.equal((await request('/v1/threads/chat-01/queue')).items.length, 0);
    assert.ok((await request('/v1/threads/chat-01/turns?view=desktop')).turns.some(turn => turn.messages.some(message => message.text === 'Edited synthetic C# message')));
    assert.ok((await readFile(path.join(state, 'operations.json'))).length);
    const attachments = await request('/v1/threads/chat-04/turns?view=desktop');
    const mediaTurn = attachments.turns.find(turn => turn.messages.some(message => message.id === 'chat-04:attachments:user'));
    assert.ok(mediaTurn); const message = mediaTurn.messages.find(message => message.id === 'chat-04:attachments:user');
    const missing = message.attachments.find(attachment => attachment.name === 'missing-history.png'); assert.ok(missing);
    const file = message.attachments.find(attachment => attachment.name === 'mobile-history.txt'); assert.ok(file);
    const readable = await fetch(origin + '/v1/threads/chat-04/turns/' + mediaTurn.id + '/items/' + encodeURIComponent(message.id) + '/attachments/' + file.id, { headers: { authorization: 'Bearer ' + token } });
    assert.equal(readable.status, 200); assert.equal(readable.headers.get('content-type'), 'text/plain; charset=utf-8');
    assert.equal(await readable.text(), 'Synthetic historical file contents.\n');
    const unavailable = await fetch(origin + '/v1/threads/chat-04/turns/' + mediaTurn.id + '/items/' + encodeURIComponent(message.id) + '/attachments/' + missing.id, { headers: { authorization: 'Bearer ' + token } });
    assert.equal(unavailable.status, 404);
    assert.deepEqual(await unavailable.json(), { error: 'attachment_unavailable', message: 'The original synthetic attachment is missing.', retryable: false });
    const evidence = JSON.parse(await readFile(path.join(state, 'source-fixture-evidence.json'))); assert.equal(evidence.httpApi, false); assert.equal(evidence.sent, 1);
    const post = async (route, body) => fetch(origin + route, { method: 'POST', headers: { authorization: 'Bearer ' + token, 'content-type': 'application/json' }, body: JSON.stringify(body) });
    await request('/v1/threads/chat-01/messages', { operationId: randomUUID(), text: 'Retain this original during a private writer fault', model: null, effort: null, attachmentIds: [], pluginIds: [], delivery: 'queue' });
    queue = await request('/v1/threads/chat-01/queue'); const original = queue.items[0], blocker = path.join(state, 'queue-claims.json.tmp'); await mkdir(blocker);
    try {
      const refused = await post('/v1/threads/chat-01/queue', { operationId: randomUUID(), action: 'send_now', itemId: original.id, expectedRevision: queue.revision });
      assert.equal(refused.status, 503); assert.equal((await refused.json()).error, 'queue_storage_unavailable');
      queue = await request('/v1/threads/chat-01/queue'); assert.ok(queue.items.some(row => row.id === original.id));
    } finally { await rmdir(blocker); }
    await request('/v1/threads/chat-01/queue', { operationId: randomUUID(), action: 'send_now', itemId: original.id, expectedRevision: queue.revision });
    assert.equal((await request('/v1/threads/chat-01/queue')).items.length, 0);
    for (const mode of ['low', 'outage']) {
      const nonce = randomUUID(), operation = randomUUID(), prefix = Buffer.alloc(512 * 1024, 73), bytes = Buffer.concat([prefix, prefix]);
      await writeFile(path.join(state, 'capacity-fixture.json'), JSON.stringify({ nonce, mode }));
      try {
        const route = '/v1/attachment-transfers/' + operation;
        await request('/v1/attachment-transfers', { operationId: operation, name: 'capacity-' + mode + '.bin', mimeType: 'application/octet-stream', size: bytes.length });
        await request(route + '/chunks', { offset: 0, dataBase64: prefix.toString('base64') });
        for (let attempt = 0; attempt < (mode === 'low' ? 1 : 4); attempt++) {
          const refused = await post(route + '/chunks', { offset: prefix.length, dataBase64: prefix.toString('base64') });
          assert.equal(refused.status, mode === 'low' ? 507 : 503);
          assert.equal((await refused.json()).error, mode === 'low' ? 'upload_storage_reserve' : 'storage_capacity_unavailable');
        }
        const fault = JSON.parse(await readFile(path.join(state, 'capacity-fault-evidence.json')));
        assert.equal(fault.savedPrefixBytes, prefix.length); assert.equal(fault.savedPrefixSha256, createHash('sha256').update(prefix).digest('hex'));
        assert.equal(fault.failures, mode === 'low' ? 1 : 4);
        await request(route + '/chunks', { offset: prefix.length, dataBase64: prefix.toString('base64') });
        const completed = await request(route + '/complete', { size: bytes.length, sha256: createHash('sha256').update(bytes).digest('hex') });
        assert.equal(completed.id, fault.originalId);
        const uploaded = Object.values(JSON.parse(await readFile(path.join(state, 'uploads.json'))).entries).find(row => row.data.id === completed.id);
        assert.deepEqual(await readFile(uploaded.data.path), bytes);
      } finally { await unlink(path.join(state, 'capacity-fixture.json')); }
    }
    await stopCSharpAcceptanceHost(child); assert.equal(child.exitCode, 0);
  } finally { await stopCSharpAcceptanceHost(child); await removeOwned(state); }
});

test('the C# lazy history diagnostics count actual closed outlines and explicit group reads', { timeout: 60000 }, async () => {
  const state = await owned(); const output = await open(path.join(state, 'host.log'), 'w');
  const child = startCSharpAcceptanceHost(prepared, state, process.env, output.fd, { lazy: true }); await output.close();
  const origin = 'http://127.0.0.1:8788'; let token;
  try {
    let admin; const until = Date.now() + 30000;
    while (Date.now() < until) {
      assert.equal(child.exitCode, null);
      try { admin = JSON.parse(await readFile(path.join(state, 'admin.json'))); if ((await fetch(origin + '/healthz')).ok) break; } catch { }
      await pause();
    }
    assert.ok(admin);
    const enrollment = await fetch(origin + '/internal/pair', { method: 'POST', headers: { 'x-pc-admin': admin.token } });
    assert.equal(enrollment.status, 200); const { secret } = await enrollment.json();
    const pairing = await fetch(origin + '/v1/auth/pair', { method: 'POST', headers: { 'content-type': 'application/json' },
      body: JSON.stringify({ secret, operationId: randomUUID(), deviceName: 'Synthetic C# lazy history' }) });
    assert.equal(pairing.status, 200); token = (await pairing.json()).accessToken;
    const read = async route => {
      const response = await fetch(origin + route, { headers: { authorization: 'Bearer ' + token } });
      assert.equal(response.status, 200, route); return response.json();
    };
    const outlineRoute = '/v1/threads/chat-07/turns/chat-07-turn-35/events?view=desktop';
    const before = await read('/v1/diagnostics');
    const outline = await read(outlineRoute); const groups = outline.events.filter(event => event.group).map(event => event.group);
    assert.equal(groups.length, 3); assert.equal(groups[0].count, 40);
    assert.ok(outline.events.every(event => !event.activity || event.activity.kind !== 'tool'));
    const closed = await read('/v1/diagnostics');
    assert.ok(closed.groupedHistory.builds > before.groupedHistory.builds);
    assert.equal(closed.groupedHistory.groupReads, before.groupedHistory.groupReads);
    assert.ok(closed.source.rpcBytes > before.source.rpcBytes); assert.ok(closed.source.reads > before.source.reads);
    const body = await read('/v1/threads/chat-07/turns/chat-07-turn-35/groups/' + groups[0].id);
    assert.equal(body.events.length, 40);
    const opened = await read('/v1/diagnostics');
    assert.equal(opened.groupedHistory.groupReads, closed.groupedHistory.groupReads + 1);
    assert.equal(opened.groupedHistory.sourcePages, closed.groupedHistory.sourcePages);
    await stopCSharpAcceptanceHost(child); assert.equal(child.exitCode, 0);
  } finally { await stopCSharpAcceptanceHost(child); await removeOwned(state); }
});

test('the isolated C# rate clock preserves HTTP limits and advances without aging the paired device', { timeout: 60000 }, async () => {
  const state = await owned();
  const output = await open(path.join(state, 'host.log'), 'w');
  const child = startCSharpAcceptanceHost(prepared, state, process.env, output.fd);
  await output.close();
  const origin = 'http://127.0.0.1:8788';
  const advance = '/internal/acceptance/rate-window/advance';
  const ordinary = '/v1/threads/chat-01/activity?view=retired';
  const upload = '/v1/attachment-transfers';
  const request = async (route, status, options) => {
    const response = await fetch(origin + route, options);
    const text = await response.text();
    assert.equal(response.status, status, route);
    return text ? JSON.parse(text) : null;
  };
  try {
    let admin;
    const until = Date.now() + 30000;
    while (Date.now() < until) {
      assert.equal(child.exitCode, null, 'The owned C# host must stay alive.');
      try {
        const candidate = JSON.parse(await readFile(path.join(state, 'admin.json')));
        if (candidate.pid === child.pid && candidate.port === 8788 && (await fetch(origin + '/healthz')).ok) {
          admin = candidate;
          break;
        }
      } catch { }
      await pause();
    }
    assert.ok(admin);
    const pc = { method: 'POST', headers: { 'x-pc-admin': admin.token } };
    const pair = async () => {
      const { secret } = await request('/internal/pair', 200, pc);
      return request('/v1/auth/pair', 200, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ secret, operationId: randomUUID(), deviceName: 'Synthetic rate check' }),
      });
    };
    const session = await pair();
    const other = await pair();
    assert.notEqual(session.deviceId, other.deviceId);
    const phone = { headers: { authorization: 'Bearer ' + session.accessToken } };
    const secondPhone = { headers: { authorization: 'Bearer ' + other.accessToken } };
    const credentials = await readFile(path.join(state, 'devices.json'));
    const limited = async route => {
      const body = await request(route, 429, phone);
      assert.equal(body.error, 'rate_limited');
      assert.equal(body.retryable, true);
    };

    // Invalid activity views and upload methods exercise both real admission
    // buckets without reading Codex or mutating the attachment store.
    for (let i = 0; i < 180; i++) await request(ordinary, 400, phone);
    await limited(ordinary);
    for (let i = 0; i < 1200; i++) await request(upload, 405, phone);
    await limited(upload);
    await request(ordinary, 400, secondPhone);
    await request(upload, 405, secondPhone);

    await request(advance, 401, { method: 'POST' });
    await request(advance, 401, { ...phone, method: 'POST' });
    await request(advance + '?ms=60000', 400, pc);
    await request(advance, 400, { ...pc, body: '{}' });
    await assert.rejects(advanceCSharpAcceptanceRateWindow(child, { ...admin, pid: child.pid + 1 }), /running owned/);
    await limited(ordinary);
    await limited(upload);

    await advanceCSharpAcceptanceRateWindow(child, admin);
    await request(ordinary, 400, phone);
    await request(upload, 405, phone);
    for (let i = 0; i < 5; i++) await advanceCSharpAcceptanceRateWindow(child, admin);
    const identity = await request('/v1/session', 200, phone);
    assert.equal(identity.serverId, session.serverId);
    assert.equal(identity.accountEpoch, session.accountEpoch);
    assert.deepEqual(await readFile(path.join(state, 'devices.json')), credentials);
  } finally { await stopCSharpAcceptanceHost(child); await removeOwned(state); }
});

test('the C# acceptance host rejects linked state before creating a provider or changing protected sentinel files', { timeout: 30000 }, async () => {
  const workspace = await owned(), local = path.join(workspace, '.local'), protectedState = path.join(local, 'bff'), linked = path.join(local, 'ui-bff-linked');
  await mkdir(protectedState, { recursive: true }); const sentinel = path.join(protectedState, 'sentinel'); await writeFile(sentinel, 'unchanged');
  const original = await stat(sentinel); await symlink(protectedState, linked, process.platform === 'win32' ? 'junction' : 'dir');
  try {
    const result = await probe(workspace, linked); assert.notEqual(result.code, 0); assert.match(result.output, /Linked private state/);
    assert.deepEqual(await readdir(protectedState), ['sentinel']); assert.equal(await readFile(sentinel, 'utf8'), 'unchanged');
    const after = await stat(sentinel); assert.equal(after.mode, original.mode); assert.equal(after.ino, original.ino);
  } finally { await unlink(linked); await removeOwned(workspace); }
});

test('a timed-out synthetic peer is retired before any later call or stale checkpoint can acquire its stream', { timeout: 30000 }, async () => {
  const state = await owned();
  try {
    const result = await probe(root, state, ['--probe-peer-retirement']); assert.equal(result.code, 0, result.output);
    assert.deepEqual(JSON.parse(result.output.trim()), { peerRetired: true, laterCallRefused: true, staleCallbacks: 0 });
  } finally { await removeOwned(state); }
});

test('the C# native harness requires explicit live-push opt-in and never inherits it from ambient env', { timeout: 30000 }, async () => {
  const state = await owned();
  try {
    const result = await probe(root, state, [], { CODEX_MOBILE_LIVE_PUSH_TEST: 'unexpected' });
    assert.notEqual(result.code, 0, 'Unknown live mode must be refused before starting a peer or listener');
    assert.deepEqual(await readdir(state), []);
    const ci = await probe(root, state, [], { CODEX_MOBILE_LIVE_PUSH_TEST: '1', GITHUB_ACTIONS: 'true' });
    assert.notEqual(ci.code, 0, 'Hosted CI must refuse real relay/FCM mode before any state/provider creation');
    assert.deepEqual(await readdir(state), []);
    assert.throws(() => startCSharpAcceptanceHost(prepared, state, { GITHUB_ACTIONS: 'true' }, 'ignore', { livePush: true }), /local only/);
  } finally { await removeOwned(state); }
});
