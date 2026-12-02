import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { LazyHistory } from '#legacy-bff/lazy-history';
import type { TimelineEvent } from '../contracts/types.js';
import { Ajv } from 'ajv';
import { historyPageSchema, timelinePageSchema } from '../contracts/schemas.js';
const ajv = new Ajv();

test('collapsed history returns server group counts without hidden bodies or repeated mobile event pages', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-lazy-history-'));
  const adapter = new MockCodex(); let reads = 0;
  const events = adapter.events.bind(adapter);
  adapter.events = async (...args) => { reads++; return events(...args); };
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment();
    const session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const response = await backend.app.inject({ url: '/v1/threads/chat-06/turns?view=grouped', headers });
    assert.equal(response.statusCode, 200);
    assert.equal(ajv.validate(historyPageSchema, response.json()), true, JSON.stringify(ajv.errors));
    const turn = response.json().turns.at(-1);
    assert.ok(turn.outline, 'The history page must include the collapsed turn outline');
    const group = turn.outline.events.find((event: any) => event.kind === 'group').group;
    assert.equal(group.count, 19); assert.equal(group.partial, false);
    assert.ok(turn.outline.events.some((event: any) => event.message?.text === 'Also check the synthetic output.'));
    assert.equal(JSON.stringify(response.json()).includes('Inspecting the synthetic candidate.'), false);
    assert.equal(JSON.stringify(response.json()).includes('synthetic-desktop-check'), false);
    const scanned = reads;
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat-06/turns?view=grouped', headers: { ...headers, 'if-none-match': response.headers.etag! } })).statusCode, 304);
    assert.equal(reads, scanned, 'Stable completed groups must reuse the PC index');
    const expanded = await backend.app.inject({ url: `/v1/threads/chat-06/turns/chat-06-turn-35/groups/${group.id}`, headers });
    assert.equal(expanded.statusCode, 200);
    assert.equal(ajv.validate(timelinePageSchema, expanded.json()), true, JSON.stringify(ajv.errors));
    assert.ok(expanded.json().events.some((event: any) => event.message?.id === 'desktop-intro'));
    const inner = expanded.json().events.find((event: any) => event.kind === 'group').group;
    assert.equal(inner.kind, 'actions'); assert.equal(inner.count, 14);
    assert.equal(JSON.stringify(expanded.json()).includes('synthetic-desktop-check'), false);
    const commands = await backend.app.inject({ url: `/v1/threads/chat-06/turns/chat-06-turn-35/groups/${inner.id}`, headers });
    assert.equal(commands.statusCode, 200); assert.equal(commands.json().events.length, 14);
    assert.equal(reads, scanned, 'Expansion should use the server index, not rescan source pages');
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-lazy-history-'))); await rm(directory, { recursive: true }); }
});

test('ten PC pages become one small closed outline; an opened group uses byte-bounded aggregate bodies', async t => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-lazy-history-'));
  const adapter = new MockCodex(), original = adapter.events.bind(adapter); let sourcePages = 0;
  const events: TimelineEvent[] = [
    { id: 'many-user', kind: 'message', message: { id: 'many-user', role: 'user', text: 'Inspect many commands', truncated: false } },
    ...Array.from({ length: 270 }, (_, i): TimelineEvent => ({ id: `many-${i}`, kind: 'activity', activity: { id: `many-${i}`, kind: 'tool', title: 'Terminal', text: `HIDDEN COMMAND ${i}`, status: 'completed', truncated: false } })),
    { id: 'many-final', kind: 'message', message: { id: 'many-final', role: 'assistant', text: 'Done', truncated: false } },
  ];
  adapter.events = async (id, turn, cursor) => {
    if (turn !== 'chat-06-turn-35') return original(id, turn, cursor);
    sourcePages++; const end = cursor ? Number(cursor) : events.length, start = Math.max(0, end - 30);
    return { schemaVersion: 1, threadId: id, turnId: turn, events: events.slice(start, end), olderCursor: start ? String(start) : null, revision: `p-${end}`, observedAt: 1, truncated: false };
  };
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const closed = await backend.app.inject({ url: '/v1/threads/chat-06/turns?view=grouped', headers });
    assert.equal(closed.statusCode, 200); assert.equal(sourcePages, 10);
    assert.equal(closed.body.includes('HIDDEN COMMAND'), false);
    const outer = closed.json().turns.at(-1).outline.events.find((e: any) => e.kind === 'group').group;
    assert.equal(outer.count, 270); assert.equal(outer.partial, false);
    const prefix = '/v1/threads/chat-06/turns/chat-06-turn-35/groups/';
    const expanded = await backend.app.inject({ url: prefix + outer.id, headers });
    const inner = expanded.json().events[0].group; assert.equal(inner.count, 270); assert.equal(expanded.body.includes('HIDDEN COMMAND'), false);
    let cursor: string | undefined; const ids: string[] = []; let mobileBodyPages = 0;
    do {
      const response = await backend.app.inject({ url: prefix + inner.id + (cursor ? `?cursor=${encodeURIComponent(cursor)}` : ''), headers });
      assert.equal(response.statusCode, 200); assert.ok(response.rawPayload.length <= 131072);
      assert.equal(ajv.validate(timelinePageSchema, response.json()), true, JSON.stringify(ajv.errors));
      assert.equal(ajv.validate(timelinePageSchema, { ...response.json<any>(), grouped: false }), false, 'Legacy/root responses retain the 60-node bound');
      ids.unshift(...response.json().events.map((e: any) => e.id)); cursor = response.json().olderCursor || undefined; mobileBodyPages++;
    } while (cursor);
    assert.deepEqual(ids, Array.from({ length: 270 }, (_, i) => `many-${i}`)); assert.equal(mobileBodyPages, 1); assert.equal(sourcePages, 10);
    t.diagnostic(JSON.stringify({ sourcePagesOnPc: sourcePages, closedMobileHistoryRequests: 1, closedWireBytes: closed.rawPayload.length, hiddenBodiesOnPhoneBeforeExpansion: 0, expandedBodyPages: mobileBodyPages }));
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat-05/turns/chat-05-turn-35/groups/' + inner.id, headers })).statusCode, 409);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-lazy-history-'))); await rm(directory, { recursive: true }); }
});

test('server index single-flight, bounded builders, restart, invalidation and unknown counts are honest', async () => {
  const adapter = new MockCodex(), original = adapter.events.bind(adapter); let active = 0, maximum = 0, reads = 0, now = 1000;
  adapter.events = async (...args) => { active++; maximum = Math.max(maximum, active); reads++; try { await new Promise(resolve => setTimeout(resolve, 2)); return await original(...args); } finally { active--; } };
  const service = new LazyHistory(adapter, () => 'epoch', { now: () => now, ttlMs: 100 });
  const [one, two] = await Promise.all([service.history('chat-06'), service.history('chat-06')]);
  assert.equal(one.revision, two.revision); assert.equal(maximum, 2); assert.equal(reads, 10);
  const group = one.turns.at(-1)!.outline!.events.find(e => e.kind === 'group')!;
  const rebuilt = new LazyHistory(adapter, () => 'epoch');
  assert.equal((await rebuilt.group('chat-06', 'chat-06-turn-35', group.id)).groupId, group.id);
  now += 101; await service.history('chat-06'); assert.equal(reads, 21);
  service.clear(); await service.history('chat-06'); assert.equal(reads, 31);
  const bounded = new LazyHistory(adapter, () => 'epoch', { maxPages: 0 });
  const unknown = (await bounded.history('chat-06')).turns.at(-1)!.outline!;
  const pending = unknown.events.find(e => e.kind === 'group')!;
  assert.equal(pending.kind === 'group' && pending.group.count, null); assert.equal(pending.kind === 'group' && pending.group.partial, true);
  assert.equal(JSON.stringify(unknown).includes('synthetic-desktop-check'), false);
});

test('large group bodies page by bytes with scoped cursors and content-version references', async () => {
  const adapter = new MockCodex(), original = adapter.events.bind(adapter); let version = 0;
  adapter.events = async (id, turn, cursor) => {
    if (turn !== 'chat-06-turn-35') return original(id, turn, cursor);
    const all: TimelineEvent[] = [
      ...Array.from({ length: 130 }, (_, i): TimelineEvent => ({ id: `large-${i}`, kind: 'activity', activity: { id: `large-${i}`, kind: 'tool', title: 'Terminal', text: `version ${version} ` + 'x'.repeat(1700), status: 'completed', truncated: false } })),
      { id: 'final', kind: 'message', message: { id: 'final', role: 'assistant', text: 'Done', truncated: false } },
    ];
    const end = cursor ? Number(cursor) : all.length, start = Math.max(0, end - 30);
    return { schemaVersion: 1, threadId: id, turnId: turn, events: all.slice(start, end), olderCursor: start ? String(start) : null, revision: `r-${version}-${end}`, observedAt: 1, truncated: false };
  };
  const service = new LazyHistory(adapter, () => 'epoch');
  const history = await service.history('chat-06'), outer = history.turns.at(-1)!.outline!.events.find(e => e.kind === 'group')!;
  const body = await service.group('chat-06', 'chat-06-turn-35', outer.id), inner = body.events[0]!;
  let page = await service.group('chat-06', 'chat-06-turn-35', inner.id); const cursor = page.olderCursor!;
  assert.ok(cursor); assert.ok(page.events.length > 30 && page.events.length < 130);
  const ids = page.events.map(e => e.id);
  assert.ok(Buffer.byteLength(JSON.stringify(page)) <= 131072);
  while (page.olderCursor) {
    page = await service.group('chat-06', 'chat-06-turn-35', inner.id, page.olderCursor);
    ids.unshift(...page.events.map(e => e.id));
    assert.ok(Buffer.byteLength(JSON.stringify(page)) <= 131072);
  }
  assert.deepEqual(ids, Array.from({ length: 130 }, (_, i) => `large-${i}`));
  await assert.rejects(service.group('chat-06', 'chat-06-turn-35', outer.id, cursor), { code: 'group_changed' });
  version++; service.clear();
  await assert.rejects(service.group('chat-06', 'chat-06-turn-35', inner.id), { code: 'group_changed' });
  const changed = await service.history('chat-06'), replacement = changed.turns.at(-1)!.outline!.events.find(e => e.kind === 'group')!;
  assert.notEqual(replacement.id, outer.id);
  assert.equal(replacement.kind === 'group' && outer.kind === 'group' && replacement.group.key, outer.kind === 'group' && outer.group.key);
});

test('source changes and revocation during index construction cannot admit late group bodies', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-lazy-history-'));
  const adapter = new MockCodex(), original = adapter.events.bind(adapter);
  let release: (() => void) | undefined, entered: (() => void) | undefined;
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` }, url = '/v1/threads/chat-06/turns?view=grouped';
    assert.equal((await backend.app.inject(url)).statusCode, 401);
    adapter.events = async (...args) => {
      if (args[1] === 'chat-06-turn-35') await new Promise<void>(resolve => { release = resolve; entered?.(); });
      return original(...args);
    };
    let started = new Promise<void>(resolve => { entered = resolve; });
    const pending = backend.app.inject({ url, headers }); await started;
    await backend.auth.revoke(session.deviceId); release!();
    assert.equal((await pending).statusCode, 401);
    const nextEnrollment = await backend.auth.enrollment(), next = await backend.auth.pair(nextEnrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    // Clear the old index via a source transition, then change it again mid-read.
    adapter.epoch = 'source-two';
    await backend.app.inject({ url: '/v1/identity', headers: { authorization: `Bearer ${next.accessToken}` } });
    started = new Promise<void>(resolve => { entered = resolve; });
    const stale = backend.app.inject({ url, headers: { authorization: `Bearer ${next.accessToken}` } }); await started;
    adapter.epoch = 'source-three'; release!();
    assert.equal((await stale).statusCode, 409);
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
  } finally { release?.(); await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-lazy-history-'))); await rm(directory, { recursive: true }); }
});
