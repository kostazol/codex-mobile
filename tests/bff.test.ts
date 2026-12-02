import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm, readFile, mkdir, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { performance } from 'node:perf_hooks';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { TailCache } from '#legacy-bff/cache';
import { LIMITS, type Session, type HistoryPage } from '../contracts/types.js';
import { bytes } from '#legacy-bff/domain';
import { projectTurn, RealCodex } from '#legacy-bff/codex/adapter';

test('history includes accepted steering input once with its canonical stable message id', () => {
  const turn = projectTurn({ id: 'turn', status: 'completed', items: [
    { type: 'userMessage', id: 'initial', content: [{ type: 'text', text: 'Initial request' }] },
    { type: 'steeringUserMessage', id: 'local-steer', serverUserMessageId: 'canonical', status: 'accepted', input: [{ type: 'text', text: 'Accepted follow-up' }] },
    { type: 'userMessage', id: 'canonical', content: [{ type: 'text', text: 'Accepted follow-up' }] },
    { type: 'steeringUserMessage', id: 'pending', status: 'pending', input: [{ type: 'text', text: 'Not yet accepted' }] },
    { type: 'steeringUserMessage', id: 'failed', status: 'failed', input: [{ type: 'text', text: 'Rejected' }] },
    { type: 'steeringUserMessage', id: 'accepted-only', status: 'accepted', input: [{ type: 'text', text: 'Accepted without canonical duplicate' }, { type: 'localImage', path: 'not exposed' }] },
    { type: 'agentMessage', id: 'result', text: 'Done' },
  ] });
  assert.deepEqual(turn.messages.map(m => m.id), ['initial', 'canonical', 'accepted-only', 'result']);
  assert.equal(turn.messages[2]!.role, 'user'); assert.equal(turn.messages[2]!.text, 'Accepted without canonical duplicate');
  assert.equal(turn.truncated, true); assert.ok(!JSON.stringify(turn).includes('not exposed'));
});

test('initial history merges the bounded latest turn tail and retains accepted follow-ups', async () => {
  const adapter = new RealCodex('unused'), reads: any[] = []; let oversized = false;
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  const initial = { id: 'initial', type: 'userMessage', content: [{ type: 'text', text: 'Initial' }] };
  adapter.rpc.request = async (method, params: any) => {
    reads.push({ method, params });
    if (method === 'thread/turns/list') return { data: Array.from({ length: 10 }, (_, i) => ({ id: `turn-${i}`, status: 'completed', items: [initial, { id: 'final', type: 'agentMessage', text: 'Final' }] })), nextCursor: 'older' };
    assert.equal(method, 'thread/items/list');
    if (oversized) return { data: [{ item: { type: 'reasoning', content: ['private'.repeat(700000)] } }] };
    return { data: [
      { item: { id: 'final', type: 'agentMessage', text: 'Final' } },
      { item: { id: 'comment-2', type: 'agentMessage', text: 'Second commentary' } },
      { item: { id: 'comment-1', type: 'agentMessage', text: 'First commentary' } },
      { item: { id: 'follow-up', type: 'userMessage', content: [{ type: 'text', text: 'Accepted image follow-up' }, { type: 'localImage', path: 'never-inline' }] } },
    ], nextCursor: 'earlier-items' };
  };
  try {
    const first = await adapter.history('thread');
    assert.equal(first.turns.length, 10); assert.equal(first.nextCursor, 'older');
    assert.deepEqual(first.turns.at(-1)!.messages.map(m => m.id), ['initial', 'follow-up', 'comment-2', 'final']);
    assert.equal(first.truncated, true); assert.ok(!JSON.stringify(first).includes('never-inline'));
    assert.deepEqual(reads.filter(r => r.method === 'thread/items/list').map(r => r.params), [{ threadId: 'thread', turnId: 'turn-0', limit: 20, sortDirection: 'desc' }]);
    reads.length = 0; await adapter.history('thread', 'older'); assert.equal(reads.length, 1);
    oversized = true; const fallback = await adapter.history('thread'); assert.equal(fallback.turns.length, 10); assert.equal(fallback.truncated, true); assert.ok(!JSON.stringify(fallback).includes('private'));
  } finally { await adapter.close(); }
});
import { phase, patchStatus } from '#legacy-bff/codex/ipc';
import { ReadRpc } from '#legacy-bff/codex/rpc';
import { Ajv } from 'ajv';
import { threadPageSchema, historyPageSchema, sessionSchema } from '../contracts/schemas.js';

async function fixture(now?: () => number) {
  const prefix = path.join(os.tmpdir(), 'codex-mobile-test-'); const directory = await mkdtemp(prefix);
  const adapter = new MockCodex(); const backend = await createBff({ adapter, stateDir: directory, adminToken: 'pc-only-test-token', maintenance: false, now });
  const pair = async () => {
    const enrollment = await backend.auth.enrollment();
    const response = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Test Android', operationId: randomUUID() } });
    assert.equal(response.statusCode, 200, response.body); return response.json<Session>();
  };
  return { ...backend, adapter, directory, pair, close: async () => { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}
test('all private and future routes reject missing authentication before exposing data', async () => {
  const f = await fixture(); try {
    for (const url of ['/v1/threads', '/v1/threads/chat-01/turns', '/v1/events', '/v1/diagnostics', '/v1/attachments/x', '/v1/push/register', '/internal/devices']) {
      const r = await f.app.inject({ url }); assert.equal(r.statusCode, 401, url); assert.equal(r.json().error, 'unauthorized');
    }
    assert.deepEqual((await f.app.inject({ url: '/healthz' })).json(), { ok: true, apiVersion: 1 });
    assert.equal(f.adapter.historyCalls.length, 0);
  } finally { await f.close(); }
});
test('pairing is one-use, exact retries recover lost acknowledgements, tokens are hashed at rest', async () => {
  const f = await fixture(); try {
    const { secret } = await f.auth.enrollment(); const payload = { secret, deviceName: 'Test', operationId: randomUUID() };
    const first = await f.app.inject({ method: 'POST', url: '/v1/auth/pair', payload });
    assert.equal(first.statusCode, 200);
    const retry = await f.app.inject({ method: 'POST', url: '/v1/auth/pair', payload }); assert.deepEqual(retry.json(), first.json());
    const duplicate = await f.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { ...payload, operationId: randomUUID() } }); assert.equal(duplicate.statusCode, 401);
    const conflict = await f.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { ...payload, deviceName: 'Changed' } }); assert.equal(conflict.statusCode, 409);
    const stored = await readFile(path.join(f.directory, 'devices.json'), 'utf8'); const session = first.json<Session>();
    for (const value of [secret, session.accessToken, session.refreshToken]) assert.ok(!stored.includes(value));
  } finally { await f.close(); }
});
test('access expiry, stable device refresh, lost reply and explicit revocation are enforced', async () => {
  let now = 100000; const f = await fixture(() => now); try {
    const session = await f.pair(); const headers = { authorization: `Bearer ${session.accessToken}` };
    now += LIMITS.accessMs + 1; assert.equal((await f.app.inject({ url: '/v1/session', headers })).statusCode, 401);
    const payload = { refreshToken: session.refreshToken, operationId: randomUUID() };
    const refresh = await f.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload }); assert.equal(refresh.statusCode, 200);
    const next = refresh.json<Session>(); assert.equal(next.refreshToken, session.refreshToken); assert.notEqual(next.accessToken, session.accessToken);
    assert.deepEqual((await f.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload })).json(), next);
    assert.equal((await f.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload: { ...payload, operationId: randomUUID() } })).statusCode, 200);
    await f.auth.revoke(next.deviceId);
    assert.equal((await f.app.inject({ url: '/v1/session', headers: { authorization: `Bearer ${next.accessToken}` } })).statusCode, 401);
    assert.equal((await f.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload })).statusCode, 401);
  } finally { await f.close(); }
});
test('enrollment expires and unsuccessful attempts are rate limited', async () => {
  let now = 1; const f = await fixture(() => now); try {
    const { secret } = await f.auth.enrollment(); now += LIMITS.enrollMs + 1;
    const payload = { secret, deviceName: 'Test', operationId: randomUUID() };
    for (let i = 0; i < 10; i++) assert.equal((await f.app.inject({ method: 'POST', url: '/v1/auth/pair', payload })).statusCode, 401);
    assert.equal((await f.app.inject({ method: 'POST', url: '/v1/auth/pair', payload })).statusCode, 429);
  } finally { await f.close(); }
});
test('recording a different source does not revoke host device credentials', async () => {
  const f = await fixture(); try { const s = await f.pair(); await f.auth.setSourceEpoch('another-account');
    assert.equal(f.auth.authorize(s.accessToken), s.deviceId);
    assert.equal(f.auth.identity.accountEpoch, s.accountEpoch);
  } finally { await f.close(); }
});
test('an adapter account change uses the current source without requiring another pair', async () => {
  const f = await fixture(); try {
    const session = await f.pair(); f.adapter.epoch = 'new-account';
    const response = await f.app.inject({ url: '/v1/threads', headers: { authorization: `Bearer ${session.accessToken}` } });
    assert.equal(response.statusCode, 200); assert.equal(f.adapter.listCalls, 1);
    assert.equal(f.auth.identity.accountEpoch, session.accountEpoch);
  } finally { await f.close(); }
});
test('priority and ten recent chats arrive without loading slow history; pages have no duplicate rows', async () => {
  const f = await fixture(); try {
    f.adapter.delayMs = 100; const s = await f.pair(); const headers = { authorization: `Bearer ${s.accessToken}` };
    const first = await f.app.inject({ url: '/v1/threads', headers }); const list = first.json();
    assert.equal(first.statusCode, 200); assert.equal(list.priority.length, 2); assert.equal(list.recent.length, 10);
    assert.equal(f.adapter.historyCalls.length, 0);
    const second = (await f.app.inject({ url: `/v1/threads?cursor=${encodeURIComponent(list.nextCursor)}`, headers })).json();
    assert.equal(second.recent.filter((a: any) => list.recent.some((b: any) => b.id === a.id)).length, 0);
    assert.ok(bytes(list) < LIMITS.listBytes);
  } finally { await f.close(); }
});
test('latest ten turns and native older cursor, conditional GET and concurrent deduplication', async () => {
  const f = await fixture(); try {
    f.adapter.delayMs = 30; const s = await f.pair(); const headers = { authorization: `Bearer ${s.accessToken}` };
    const [a,b] = await Promise.all([f.app.inject({ url: '/v1/threads/chat-01/turns', headers }), f.app.inject({ url: '/v1/threads/chat-01/turns', headers })]);
    assert.deepEqual(a.json(), b.json()); const first = a.json(); assert.equal(first.turns.length, 10); assert.equal(first.turns[0].id, 'chat-01-turn-26'); assert.equal(f.adapter.historyCalls.length, 1);
    const unchanged = await f.app.inject({ url: '/v1/threads/chat-01/turns', headers: { ...headers, 'if-none-match': a.headers.etag as string } }); assert.equal(unchanged.statusCode, 304); assert.equal(unchanged.body, ''); assert.equal(f.adapter.historyCalls.length, 1);
    const older = (await f.app.inject({ url: `/v1/threads/chat-01/turns?cursor=${encodeURIComponent(first.nextCursor)}`, headers })).json();
    assert.equal(older.turns.length, 10); assert.equal(older.turns[0].id, 'chat-01-turn-16'); assert.equal(older.turns.filter((t: any) => first.turns.some((u: any) => t.id === u.id)).length, 0);
    assert.ok(bytes(first) <= LIMITS.historyBytes);
  } finally { await f.close(); }
});
test('idle cache expires at ten minutes, active and in-flight readers survive', async () => {
  let now = 1; const mock = new MockCodex(), cache = new TailCache(mock, () => now);
  const held = await cache.get('chat-03'); now += LIMITS.idleMs - 1; cache.sweep(); assert.equal(cache.size, 1);
  now++; cache.sweep(); assert.equal(cache.size, 0); assert.equal(held.turns.length, 10);
  await cache.maintain(mock.observed()); assert.equal(cache.size, 2);
  now += LIMITS.idleMs; cache.sweep(); assert.equal(cache.size, 2);
  mock.threads[0]!.phase = 'idle'; mock.threads[1]!.phase = 'idle'; await cache.maintain(mock.observed());
  now += LIMITS.idleMs; cache.sweep(); assert.equal(cache.size, 0);
  mock.delayMs = 30; const pending = cache.get('chat-03'); now += LIMITS.idleMs; cache.sweep(); assert.equal(cache.size, 1); await pending; assert.equal(cache.size, 1);
});
test('clearing cache during a delayed request prevents private data reinsertion', async () => {
  const mock = new MockCodex(); mock.delayMs = 20; const cache = new TailCache(mock);
  const pending = cache.get('chat-03'); cache.clear(); await pending; assert.equal(cache.size, 0);
});
test('large and multi-byte source text is bounded and reports omissions', () => {
  const turn = projectTurn({ id: 'turn', status: 'completed', items: Array.from({ length: 100 }, (_, i) => ({ type: 'agentMessage', id: `${i}`, text: '🙂'.repeat(200000) })) });
  assert.equal(turn.messages.length, 4); assert.ok(turn.truncated); assert.ok(turn.messages.every(m => m.truncated)); assert.ok(bytes(Array(10).fill(turn)) < LIMITS.historyBytes);
});

test('a long turn keeps its initiating request and latest result in the bounded preview', () => {
  const turn = projectTurn({ id: 'turn', status: 'completed', items: [
    { type: 'userMessage', id: 'u', content: [{ type: 'text', text: 'The request' }] },
    ...Array.from({length: 8}, (_, i) => ({ type: 'agentMessage', id: `a-${i}`, text: `Progress ${i}` })),
    { type: 'agentMessage', id: 'final', text: 'The completed result' },
  ] });
  assert.equal(turn.messages.length, 4); assert.equal(turn.messages[0]?.role, 'user');
  assert.equal(turn.messages.at(-1)?.text, 'The completed result'); assert.equal(turn.truncated, true);
});
test('status patches preserve authoritative phase without retaining message bodies', () => {
  const original = { resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, requests: [], turns: [{ turnId: 't', status: 'inProgress' }] };
  const next = patchStatus(original, [{ op: 'replace', path: ['threadRuntimeStatus', 'type'], value: 'idle' }, { op: 'replace', path: ['turns', 0, 'status'], value: 'completed' }, { op: 'add', path: ['turns', 0, 'items'], value: ['private body'] }]);
  assert.equal(phase(original), 'running'); assert.equal(phase(next), 'idle'); assert.ok(!JSON.stringify(next).includes('private body'));
  assert.throws(() => patchStatus(original, [{ op: 'add', path: ['__proto__', 'polluted'], value: true }]));
  assert.equal(phase(), 'unknown');
});
test('read transport rejects writer and read-state RPC even before connecting', async () => {
  const rpc = new ReadRpc('unused');
  for (const method of ['thread/start', 'thread/resume', 'thread/markRead', 'turn/start', 'turn/interrupt']) await assert.rejects(rpc.request(method), /only permits audited read/);
});
test('real HTTP boundary: pairing → list → tail → history → reconnect budgets', async () => {
  const f = await fixture(); try {
    const address = await f.app.listen({ port: 0, host: '127.0.0.1' });
    const { secret } = await f.auth.enrollment();
    const response = await fetch(address + '/v1/auth/pair', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ secret, deviceName: 'HTTP test', operationId: randomUUID() }) });
    const session = await response.json() as Session; assert.equal(response.status, 200);
    const headers = { authorization: `Bearer ${session.accessToken}` }; const timings: number[] = [];
    const list = await fetch(address + '/v1/threads', { headers }); assert.equal(list.status, 200);
    let etag = '';
    for (let i = 0; i < 12; i++) { const start = performance.now(); const r = await fetch(address + '/v1/threads/chat-01/turns', { headers: { ...headers, ...(etag ? { 'if-none-match': etag } : {}) } }); timings.push(performance.now() - start); if (!etag) { const data = await r.json() as HistoryPage; assert.equal(data.turns.length, 10); } else { assert.equal(r.status, 304); assert.equal(await r.text(), ''); } etag = r.headers.get('etag')!; }
    const p95 = [...timings].sort((a,b) => a-b)[Math.ceil(timings.length * .95)-1]!; assert.ok(p95 < 250, `Synthetic local HTTP p95 ${p95}ms exceeds 250ms`);
    await mkdir('artifacts', { recursive: true }); await writeFile('artifacts/bff-measurements.json', JSON.stringify({ environment: 'Windows/Linux host, real loopback HTTP, synthetic Codex', requests: timings.length, p95Ms: p95, firstTailMs: timings[0], mobile: f.metrics, source: f.adapter.metrics }, null, 2));
  } finally { await f.close(); }
});

test('live BFF responses match versioned schemas and the exact fixtures decoded by Android', async () => {
  const f = await fixture(() => 1790000000000); try {
    const session = await f.pair(); const ajv = new Ajv({ allErrors: true });
    assert.equal(ajv.validate(sessionSchema, session), true, JSON.stringify(ajv.errors));
    const headers = { authorization: `Bearer ${session.accessToken}` };
    for (const [route, file, schema] of [
      ['/v1/threads', 'threads', threadPageSchema],
      ['/v1/threads/chat-01/turns', 'history', historyPageSchema],
    ] as const) {
      const response = await f.app.inject({ url: route, headers }); assert.equal(response.statusCode, 200);
      const actual = response.json(); const fixture = JSON.parse(await readFile(`contracts/fixtures/${file}.json`, 'utf8'));
      assert.equal(ajv.validate(schema, actual), true, JSON.stringify(ajv.errors));
      assert.deepEqual({ ...actual, observedAt: fixture.observedAt }, fixture);
      assert.equal(ajv.validate(schema, { ...actual, schemaVersion: 999 }), false);
    }
  } finally { await f.close(); }
});

test('an old-account list finishing late cannot refill the next account cache', async () => {
  const f = await fixture(); try {
    const old = await f.pair(); const nativeList = f.adapter.list.bind(f.adapter);
    let release!: () => void, started!: () => void;
    const gate = new Promise<void>(r => { release = r; }), began = new Promise<void>(r => { started = r; });
    let first = true;
    f.adapter.list = async cursor => {
      const result = structuredClone(await nativeList(cursor));
      if (first) { first = false; started(); await gate; }
      return result;
    };
    const pending = f.app.inject({ url: '/v1/threads', headers: { authorization: `Bearer ${old.accessToken}` } });
    await began; f.adapter.epoch = 'new-account'; f.adapter.threads[0]!.title = 'New account title';
    assert.equal((await f.app.inject({ url: '/v1/session', headers: { authorization: `Bearer ${old.accessToken}` } })).statusCode, 200);
    release(); const stale = await pending; assert.equal(stale.statusCode, 409); assert.equal(stale.json().error, 'source_changed');
    const page = await f.app.inject({ url: '/v1/threads', headers: { authorization: `Bearer ${old.accessToken}` } });
    assert.equal(page.statusCode, 200); assert.equal(page.json().priority[0].title, 'New account title');
  } finally { await f.close(); }
});
