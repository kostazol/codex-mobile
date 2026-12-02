import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { sourceAttachments } from '#legacy-bff/codex/message-attachments';
async function fixture(work: (f: Awaited<ReturnType<typeof setup>>) => Promise<void>) { const f = await setup(); try { await work(f); } finally { await f.bff.app.close(); assert.ok(f.directory.startsWith(path.join(os.tmpdir(), 'codex-media-route-'))); await rm(f.directory, { recursive: true, force: true }); } }
async function setup() {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-media-route-')), adapter = new MockCodex(false), bff = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  const e = await bff.auth.enrollment(), session = await bff.auth.pair(e.secret, 'Synthetic', randomUUID(), bff.identity()), headers = { authorization: `Bearer ${session.accessToken}` };
  const history = await adapter.history('chat-04'), descriptors = history.turns.at(-1)!.messages[0]!.attachments!;
  const url = (index: number) => `/v1/threads/chat-04/turns/chat-04-turn-35/items/${encodeURIComponent(descriptors[index]!.itemId)}/attachments/${descriptors[index]!.id}`;
  return { directory, adapter, bff, headers, descriptors, url, deviceId: session.deviceId };
}
test('historical image/file routes require auth and exact source identity, never arbitrary paths or redirects', () => fixture(async f => {
  let reads = 0; const original = f.adapter.historicalAttachment.bind(f.adapter); f.adapter.historicalAttachment = async (...args) => { reads++; return original(...args); };
  assert.equal((await f.bff.app.inject(f.url(0))).statusCode, 401); assert.equal(reads, 0);
  const image = await f.bff.app.inject({ url: f.url(0), headers: f.headers });
  assert.equal(image.statusCode, 200); assert.equal(image.headers['content-type'], 'image/png'); assert.equal(image.headers['cache-control'], 'no-store'); assert.equal(image.headers['x-content-type-options'], 'nosniff'); assert.equal(image.rawPayload[0], 137);
  const file = await f.bff.app.inject({ url: f.url(1), headers: f.headers }); assert.equal(file.statusCode, 200); assert.equal(file.headers['content-type'], 'text/plain; charset=utf-8'); assert.match(String(file.headers['content-disposition']), /^attachment;/); assert.equal(file.body, 'Synthetic historical file contents.\n');
  assert.equal((await f.bff.app.inject({ url: f.url(2), headers: f.headers })).statusCode, 404);
  assert.equal((await f.bff.app.inject({ url: f.url(3), headers: f.headers })).statusCode, 404);
  for (const url of [f.url(0).replace('turn-35', 'turn-34'), f.url(0).replace('chat-04/turns', 'chat-03/turns'), f.url(0).replace(encodeURIComponent(f.descriptors[0]!.itemId), 'different-raw-item'), f.url(0).replace(f.descriptors[0]!.id, '0'.repeat(64))]) assert.equal((await f.bff.app.inject({ url, headers: f.headers })).statusCode, 404);
  assert.equal((await f.bff.app.inject({ url: f.url(0) + '?path=C%3A%5Csecret', headers: f.headers })).statusCode, 400);
}));
test('binary output revalidates account after loading bytes and cannot bypass auth serialization hooks', () => fixture(async f => {
  const epoch = f.adapter.epoch; let checks = 0;
  f.adapter.identity = async () => ++checks >= 4 ? 'changed-account' : epoch;
  const response = await f.bff.app.inject({ url: f.url(0), headers: f.headers });
  assert.equal(response.statusCode, 409, response.body); assert.equal(response.json().error, 'source_changed'); assert.ok(!response.headers['content-type']?.startsWith('image/')); assert.ok(!response.body.includes('iVBOR'));
}));
test('device revocation during a held historical source read prevents private binary delivery', () => fixture(async f => {
  const original = f.adapter.historicalAttachment.bind(f.adapter); let release!: () => void, entered!: () => void;
  const held = new Promise<void>(resolve => { release = resolve; }), started = new Promise<void>(resolve => { entered = resolve; });
  f.adapter.historicalAttachment = async (...args) => { entered(); await held; return original(...args); };
  const pending = Promise.resolve(f.bff.app.inject({ url: f.url(0), headers: f.headers }));
  try {
    await started;
    const revoked = await f.bff.app.inject({ method: 'POST', url: '/internal/revoke', headers: { 'x-pc-admin': 'test' }, payload: { deviceId: f.deviceId } }); assert.equal(revoked.statusCode, 200);
    release(); const response = await pending;
    assert.equal(response.statusCode, 401); assert.ok(!response.headers['content-type']?.startsWith('image/')); assert.ok(!response.body.includes('iVBOR'));
  } finally { release(); await pending; }
}));
test('historical media bounds concurrent source acquisitions and releases permits after completion', () => fixture(async f => {
  const original = f.adapter.historicalAttachment.bind(f.adapter); let entered = 0, release!: () => void; const held = new Promise<void>(resolve => { release = resolve; });
  f.adapter.historicalAttachment = async (...args) => { entered++; await held; return original(...args); };
  const first = f.bff.app.inject({ url: f.url(0), headers: f.headers }), second = f.bff.app.inject({ url: f.url(0), headers: f.headers });
  const work = Promise.all([first, second]);
  try {
    for (let i = 0; i < 100 && entered < 2; i++) await new Promise(resolve => setTimeout(resolve, 5));
    assert.equal(entered, 2); assert.equal((await f.bff.app.inject({ url: f.url(0), headers: f.headers })).statusCode, 429);
  } finally { release(); await work; }
  assert.equal((await f.bff.app.inject({ url: f.url(0), headers: f.headers })).statusCode, 200);
}));
test('media routes accept source IDs up to the decoded 512-character bound, including percent-encoded IDs', () => fixture(async f => {
  const original = f.adapter.historicalAttachment.bind(f.adapter), expected = ['x'.repeat(150), ':'.repeat(512), 'я'.repeat(512)], seen: string[] = [];
  f.adapter.historicalAttachment = async (_id, _turn, itemId) => { seen.push(itemId); return original('chat-04', 'chat-04-turn-35', f.descriptors[0]!.itemId, f.descriptors[0]!.id); };
  for (const id of expected) {
    const url = f.url(0).replace(encodeURIComponent(f.descriptors[0]!.itemId), encodeURIComponent(id));
    const response = await f.bff.app.inject({ url, headers: f.headers }); assert.equal(response.statusCode, 200, response.body);
  }
  assert.deepEqual(seen, expected);
  const oversized = await f.bff.app.inject({ url: f.url(0).replace(encodeURIComponent(f.descriptors[0]!.itemId), 'x'.repeat(513)), headers: f.headers });
  assert.ok(oversized.statusCode >= 400); assert.equal(seen.length, expected.length);
}));
test('native attachment lookup reads one exact source item and metadata without starting a session', async () => {
  const adapter = new RealCodex('unused'), calls: any[] = [], item = { id: 'user:source', type: 'userMessage', content: [{ type: 'localImage', path: 'C:\\Synthetic\\image.png' }] };
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.rpc.request = async (method, params: any) => { calls.push({ method, params }); if (method === 'thread/read') return { thread: { id: 'thread', cwd: 'C:\\Synthetic' } }; return { data: [{ turnId: 'turn', item }] }; };
  try {
    const value = await adapter.historicalAttachment('thread', 'turn', item.id, sourceAttachments(item)[0]!.descriptor.id); assert.equal(value.attachment.source.value, item.content[0]!.path);
    assert.deepEqual(calls.map(call => call.method), ['thread/items/read', 'thread/read']); assert.deepEqual(calls[0].params, { threadId: 'thread', turnId: 'turn', itemIds: ['user:source'] });
    await assert.rejects(adapter.historicalAttachment('thread', 'different-turn', item.id, value.attachment.descriptor.id));
  } finally { await adapter.close(); }
});
