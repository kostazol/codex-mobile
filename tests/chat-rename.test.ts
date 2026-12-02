import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { DesktopCodex } from '#legacy-bff/codex/desktop-adapter';

test('chat rename is authenticated, journaled and visible in fresh project and recent lists', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-chat-rename-'));
  const adapter = new MockCodex();
  let backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const before = (await backend.app.inject({ url: '/v1/threads', headers })).json();
    const chat = [...before.priority, ...before.recent][0];
    const url = `/v1/threads/${chat.id}/name`;
    const payload = { operationId: randomUUID(), name: 'Новая задача' };
    assert.equal((await backend.app.inject({ method: 'POST', url, payload })).statusCode, 401);
    const response = await backend.app.inject({ method: 'POST', url, headers, payload });
    assert.equal(response.statusCode, 200, 'The header menu needs an authenticated rename endpoint');
    assert.deepEqual(response.json(), { operationId: payload.operationId, status: 'accepted', action: 'settings' });
    const changed = (await backend.app.inject({ url: '/v1/threads', headers })).json();
    assert.equal([...changed.priority, ...changed.recent].find(row => row.id === chat.id).title, payload.name);
    assert.notEqual(changed.revision, before.revision);
    if (chat.projectId) {
      const folder = (await backend.app.inject({ url: `/v1/threads?projectId=${chat.projectId}`, headers })).json();
      assert.equal([...folder.priority, ...folder.recent].find(row => row.id === chat.id).title, payload.name);
    }
    adapter.renameThread = async () => { throw Error('An acknowledged rename must never dispatch twice'); };
    await backend.app.close();
    backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload })).json().status, 'accepted');
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { ...payload, name: 'Other' } })).statusCode, 409);
    for (const name of ['', '   ', 'Line\nbreak', 'x'.repeat(161), '😀'.repeat(41)]) {
      assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { operationId: randomUUID(), name } })).statusCode, 400);
    }
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload: { ...payload, operationId: randomUUID(), cwd: '/untrusted' } })).statusCode, 400);
    adapter.epoch = 'other-account';
    assert.equal((await backend.app.inject({ method: 'POST', url, headers, payload })).statusCode, 409, 'An old receipt cannot be replayed through another Codex account');
    assert.equal(adapter.sent.length, 0);
    assert.equal(adapter.stopped.length, 0);
  } finally { await backend.app.close(); await rm(directory, { recursive: true }); }
});

test('an uncertain rename is confirmed by source readback without replaying the native change', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-chat-rename-'));
  const adapter = new MockCodex();
  const rename = adapter.renameThread.bind(adapter); let dispatched = 0, readable = false;
  const readName = adapter.threadName.bind(adapter);
  adapter.renameThread = async (...args) => { dispatched++; await rename(...args); throw new HttpError(504, 'command_outcome_unknown', 'Lost acknowledgement'); };
  adapter.threadName = async id => readable ? readName(id) : 'Old name';
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const payload = { operationId: randomUUID(), name: 'Recovered rename' };
    const send = () => backend.app.inject({ method: 'POST', url: '/v1/threads/chat-01/name', headers, payload });
    assert.equal((await send()).json().status, 'uncertain');
    readable = true;
    assert.equal((await send()).json().status, 'accepted');
    assert.equal((await send()).json().status, 'accepted');
    assert.equal(dispatched, 1);
  } finally { await backend.app.close(); await rm(directory, { recursive: true }); }
});

test('native rename works through direct and Desktop adapters without acquiring a session writer', async () => {
  const adapter = new ServerCodex('unused');
  const native = { id: 'chat', name: 'Before', status: { type: 'active' } };
  const calls: string[] = []; let epoch = 'one', checked = 0;
  adapter.identity = async () => epoch;
  (adapter as any).epochCheck = async (expected: string) => { if (expected !== epoch) throw new HttpError(409, 'source_changed', 'Changed'); };
  (adapter as any).metadata = async () => ({ ...native });
  adapter.rpc.setThreadName = async (id, name) => { assert.equal(id, 'chat'); calls.push('thread/name/set'); native.name = name; return {}; };
  const request = { operationId: randomUUID(), name: 'After' };
  await adapter.renameThread('chat', request, epoch, async () => { checked++; });
  assert.equal(await adapter.threadName('chat'), 'After'); assert.equal(checked, 1);
  assert.deepEqual(calls, ['thread/name/set']);
  (adapter as any).metadata = async () => { epoch = 'two'; return native; };
  await assert.rejects(adapter.renameThread('chat', request, 'one', async () => { checked++; }), { code: 'source_changed' });
  assert.equal(calls.length, 1); assert.equal(checked, 1);
  const desktop = new DesktopCodex('unused');
  (desktop as any).check = async () => {};
  desktop.sessions.renameThread = async (id, input, source, admit) => {
    assert.equal(id, 'chat'); assert.equal(input, request); assert.equal(source, 'two'); await admit();
  };
  await desktop.renameThread('chat', request, 'two', async () => { checked++; });
  assert.equal(checked, 2);
  await desktop.close(); await adapter.close();
});
