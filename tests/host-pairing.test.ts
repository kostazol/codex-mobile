import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm, readFile, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import type { Session } from '../contracts/types.js';

test('host pairing, refresh and operation receipts survive a Codex account switch and BFF restart', async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'mobile-host-pair-'));
  let adapter = new MockCodex(), bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  try {
    const { secret } = await bff.auth.enrollment();
    const session = (await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic host test', operationId: randomUUID() } })).json<Session>();
    let headers = { authorization: `Bearer ${session.accessToken}` };
    const message = { operationId: randomUUID(), text: 'Synthetic host receipt', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'now' };
    let sends = 0; const send = adapter.send.bind(adapter); adapter.send = async (...args) => { sends++; return send(...args); };
    assert.equal((await bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload: message })).statusCode, 200);
    adapter.epoch = 'changed-source';
    const identity = await bff.app.inject({ url: '/v1/session', headers });
    assert.equal(identity.statusCode, 200, 'Changing Codex account must not revoke this PC pairing');
    assert.equal(identity.json().serverId, session.serverId); assert.equal(identity.json().accountEpoch, session.accountEpoch);
    assert.equal((await bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload: message })).statusCode, 200);
    assert.equal(sends, 1, 'A receipt stays in the same host/device namespace; changing account cannot replay it');
    await bff.app.close(); adapter = new MockCodex(); adapter.epoch = 'third-source';
    const legacy = JSON.parse(await readFile(path.join(directory, 'devices.json'), 'utf8'));
    delete legacy.sourceEpoch;
    await writeFile(path.join(directory, 'devices.json'), JSON.stringify(legacy));
    bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
    const migrated = JSON.parse(await readFile(path.join(directory, 'devices.json'), 'utf8'));
    assert.deepEqual(migrated.devices, legacy.devices, 'Legacy schema-1 migration preserves every credential hash and expiry');
    assert.equal((await bff.app.inject({ url: '/v1/session', headers })).statusCode, 200);
    const refreshed = await bff.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload: { refreshToken: session.refreshToken, operationId: randomUUID() } });
    assert.equal(refreshed.statusCode, 200); const next = refreshed.json<Session>();
    assert.equal(next.deviceId, session.deviceId); assert.equal(next.accountEpoch, session.accountEpoch);
    headers = { authorization: `Bearer ${next.accessToken}` };
    await bff.auth.revoke(next.deviceId);
    assert.equal((await bff.app.inject({ url: '/v1/session', headers })).statusCode, 401);
  } finally { await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.join(path.resolve(tmpdir()), 'mobile-host-pair-'))); await rm(directory, { recursive: true, force: true }); }
});

test('source change retains and pauses queued instructions without dispatching them', async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'mobile-host-queue-'));
  const adapter = new MockCodex(false); let bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  try {
    const { secret } = await bff.auth.enrollment();
    const session = (await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic queue test', operationId: randomUUID() } })).json<Session>();
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const message = { operationId: randomUUID(), text: 'Keep this queued instruction', model: null, effort: null, pluginIds: [], attachmentIds: [], delivery: 'queue' };
    assert.equal((await bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload: message })).statusCode, 200);
    adapter.epoch = 'changed-source';
    const response = await bff.app.inject({ url: '/v1/threads/chat-01/queue', headers });
    assert.equal(response.statusCode, 200); assert.equal(response.json().paused, true);
    assert.equal(response.json().items[0].message.text, message.text);
    await bff.queue.tick();
    const persisted = JSON.parse(await readFile(path.join(directory, 'mobile-queue.json'), 'utf8'));
    assert.equal(persisted.rows.length, 1); assert.equal(persisted.rows[0].item.state, 'queued');
    await bff.app.close();
    bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
    const restarted = await bff.app.inject({ url: '/v1/threads/chat-01/queue', headers });
    assert.equal(restarted.json().paused, true); assert.equal(restarted.json().items[0].message.text, message.text);
  } finally { await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.join(path.resolve(tmpdir()), 'mobile-host-queue-'))); await rm(directory, { recursive: true, force: true }); }
});

test('a source switch during idle lookup cannot dispatch an already selected queue row', async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'mobile-host-race-'));
  const adapter = new MockCodex(false), bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  try {
    const { secret } = await bff.auth.enrollment();
    const session = (await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic race test', operationId: randomUUID() } })).json<Session>();
    const scope = `${session.accountEpoch}:${session.deviceId}`;
    await bff.queue.enqueue(scope, 'chat-01', { operationId: randomUUID(), text: 'Never automatically move this across sources', model: null, effort: null, pluginIds: [], attachmentIds: [] }, []);
    adapter.queueReady = async () => { adapter.epoch = 'changed-during-idle-lookup'; return true; };
    let dispatches = 0; adapter.sendQueued = async () => { dispatches++; };
    await bff.queue.tick();
    assert.equal(dispatches, 0);
    const page = await bff.queue.page(scope, 'chat-01');
    assert.equal(page.paused, true); assert.equal(page.items.length, 1); assert.equal(page.items[0]!.state, 'queued');
  } finally { await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.join(path.resolve(tmpdir()), 'mobile-host-race-'))); await rm(directory, { recursive: true, force: true }); }
});
