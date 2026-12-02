import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm, readFile } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { revision, HttpError } from '#legacy-bff/domain';

const message = (text: string) => ({ operationId: randomUUID(), text, model: 'example-fast', effort: 'high', pluginIds: [], attachmentIds: [], delivery: 'queue' as const });
const row = (text: string) => ({ id: randomUUID(), message: message(text), attachments: [], state: 'queued', error: null, createdAt: 1, canSendNow: true, editable: true });

test('PC queue maintenance requires loopback admin authorization and an active paired device', async () => {
  const f = await fixture();
  try {
    const deviceId = f.backend.auth.devices()[0]!.id, payload = { deviceId, threadId: 'chat-03' };
    assert.equal((await f.backend.app.inject({ method: 'POST', url: '/internal/queue/reconcile', payload })).statusCode, 401);
    assert.equal((await f.backend.app.inject({ method: 'POST', url: '/internal/queue/reconcile', headers: f.headers, payload })).statusCode, 401);
    assert.equal((await f.backend.app.inject({ method: 'POST', url: '/internal/queue/reconcile', headers: { 'x-pc-admin': 'test' }, remoteAddress: '192.0.2.2', payload })).statusCode, 401);
    const response = await f.backend.app.inject({ method: 'POST', url: '/internal/queue/reconcile', headers: { 'x-pc-admin': 'test' }, payload });
    assert.equal(response.statusCode, 200); assert.equal(response.json().items.length, 1); assert.equal(f.writes, 0);
    await f.backend.auth.revoke(deviceId);
    assert.equal((await f.backend.app.inject({ method: 'POST', url: '/internal/queue/reconcile', headers: { 'x-pc-admin': 'test' }, payload })).statusCode, 409);
  } finally { await f.close(); }
});
async function fixture() {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-shared-queue-'));
  const rows: any[] = [row('Desktop item')]; let nativeWrites = 0, failUnknown = false;
  const nativePage = () => ({ schemaVersion: 1, threadId: 'chat-03', source: 'codex', paused: false, canPause: false, items: structuredClone(rows), revision: revision(rows), observedAt: 1 });
  const adapter = new MockCodex(); Object.assign(adapter.capabilities, { sharedQueue: true });
  Object.assign(adapter, {
    readSharedQueue: async () => nativePage(),
    enqueueShared: async (_id: string, input: any) => { nativeWrites++; if (failUnknown) throw new HttpError(504, 'command_outcome_unknown', 'Unknown native delivery'); rows.push({ ...row(input.text), message: input }); },
    mutateShared: async (_id: string, request: any) => { assert.equal(request.expectedRevision, nativePage().revision); nativeWrites++; if (failUnknown) throw new HttpError(504, 'command_outcome_unknown', 'Unknown native delivery'); const index = rows.findIndex(row => row.id === request.itemId); if (request.action === 'remove' || request.action === 'send_now') rows.splice(index, 1); else if (request.action === 'edit') rows[index].message.text = request.text; },
  });
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  const pair = async () => { const e = await backend.auth.enrollment(); const s = (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: e.secret, deviceName: 'Synthetic shared queue', operationId: randomUUID() } })).json(); return { authorization: `Bearer ${s.accessToken}` }; };
  const headers = await pair(), url = '/v1/threads/chat-03/queue';
  return { directory, adapter, rows, headers, url, pair, get backend() { return backend; }, get writes() { return nativeWrites; }, unknown(value: boolean) { failUnknown = value; },
    async page(custom = headers) { return (await backend.app.inject({ url, headers: custom })).json(); },
    async mutate(payload: object) { return backend.app.inject({ method: 'POST', url, headers, payload }); },
    async restart() { await backend.app.close(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false }); },
    async close() { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true }); },
  };
}

test('native queue is shared across paired devices and contains Desktop items without a second dispatcher', async () => {
  const f = await fixture(); try {
    const a = await f.page(), other = await f.pair();
    assert.equal(a.source, 'codex'); assert.equal(a.canPause, false); assert.equal(a.items[0].message.text, 'Desktop item');
    assert.deepEqual((await f.page(other)).items, a.items);
    const input = message('Mobile item');
    for (let i = 0; i < 2; i++) assert.equal((await f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload: input })).statusCode, 200);
    assert.equal(f.writes, 1); assert.equal((await f.page(other)).items.length, 2);
    assert.equal((await f.backend.queue.page(`${f.backend.identity().accountEpoch}:${f.backend.auth.devices()[0]!.id}`, 'chat-03')).items.length, 0);
  } finally { await f.close(); }
});

test('native adapter immediate delivery is reported as send and is not retried', async () => {
  const f = await fixture(); let sends = 0;
  Object.assign(f.adapter, { enqueueShared: async () => { sends++; return 'send'; } });
  try {
    const input = message('Immediate synthetic message');
    for (let i = 0; i < 2; i++) {
      const response = await f.backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload: input });
      assert.equal(response.statusCode, 200); assert.equal(response.json().action, 'send');
    }
    assert.equal(sends, 1); assert.equal((await f.page()).items.length, 1);
  } finally { await f.close(); }
});

test('native item mutation checks the shared revision and never replays an uncertain dispatch after restart', async () => {
  const f = await fixture(); try {
    const page = await f.page(), request = { operationId: randomUUID(), expectedRevision: page.revision, action: 'remove', itemId: page.items[0].id };
    f.rows.push(row('Concurrent Desktop append'));
    assert.equal((await f.mutate(request)).statusCode, 409); assert.equal(f.writes, 0);
    const fresh = { ...request, operationId: randomUUID(), expectedRevision: (await f.page()).revision };
    f.unknown(true); assert.equal((await f.mutate(fresh)).statusCode, 504); assert.equal(f.writes, 1);
    await f.restart(); f.unknown(false);
    assert.equal((await f.mutate(fresh)).statusCode, 504); assert.equal(f.writes, 1);
    assert.equal(f.rows.length, 2);
  } finally { await f.close(); }
});

test('paused legacy rows remain visible without automatic migration and move only on explicit recovery', async () => {
  const f = await fixture(); try {
    const scope = `${f.backend.identity().accountEpoch}:${f.backend.auth.devices()[0]!.id}`, saved = message('Saved paused item');
    await f.backend.queue.enqueue(scope, 'chat-03', saved, []); await f.backend.queue.pauseThread(scope, 'chat-03');
    const original = await readFile(path.join(f.directory, 'mobile-queue.json'), 'utf8');
    let page = await f.page(); assert.equal(page.items.length, 1); assert.equal(page.legacyItems.length, 1); assert.equal(f.writes, 0);
    assert.equal(await readFile(path.join(f.directory, 'mobile-queue.json'), 'utf8'), original);
    const request = { operationId: randomUUID(), expectedRevision: page.revision, itemId: saved.operationId, action: 'migrate' };
    assert.equal((await f.mutate(request)).statusCode, 200); assert.equal((await f.mutate(request)).statusCode, 200);
    page = await f.page(); assert.equal(page.legacyItems.length, 0); assert.equal(page.items.length, 2); assert.equal(f.writes, 1);
    const journal = JSON.parse(await readFile(path.join(f.directory, 'mobile-queue.json'), 'utf8')); assert.ok(Object.keys(journal.receipts).length > 0, 'Legacy idempotency receipts are preserved');
  } finally { await f.close(); }
});
