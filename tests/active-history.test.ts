import test from 'node:test';
import assert from 'node:assert/strict';
import { LazyHistory } from '#legacy-bff/lazy-history';
import { MockCodex } from '#legacy-bff/mock';
import type { TimelineEvent } from '../contracts/types.js';
import { createBff } from '#legacy-bff/server';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { historyPageSchema, activitySchema } from '../contracts/schemas.js';
import { projectTimeline } from '#legacy-bff/codex/timeline';
import { projectActivityDetail } from '#legacy-bff/codex/activity-detail';

test('active mixed outcomes and singleton tools stay behind lazy summaries without losing failure details', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-active-outcomes-'));
  const adapter = new MockCodex(true, true);
  const native = [
    { id: 'intro', type: 'agentMessage', text: 'Checking the candidate.' },
    { id: 'ok', type: 'commandExecution', command: 'HIDDEN successful command', status: 'completed', exitCode: 0 },
    { id: 'error', type: 'commandExecution', command: 'HIDDEN failed command', status: 'failed', exitCode: 7, aggregatedOutput: 'Exact synthetic failure output.' },
    { id: 'heading', type: 'reasoning', summary: ['HIDDEN intermediate heading'] },
    { id: 'edit', type: 'fileChange', changes: [{ path: 'HIDDEN/path.kt' }], status: 'failed' },
    { id: 'comment', type: 'agentMessage', text: 'Checking the next step.' },
    { id: 'single', type: 'dynamicToolCall', namespace: 'synthetic', tool: 'HIDDEN call', status: 'failed', contentItems: [{ type: 'inputText', text: 'Exact tool error.' }] },
    { id: 'image', type: 'imageView' },
    { id: 'question', type: 'agentMessage', text: 'Continue?' },
    { id: 'unknown', type: 'commandExecution', command: 'HIDDEN unknown result' },
  ];
  const original = adapter.events.bind(adapter);
  adapter.events = async (id, turn, cursor) => turn === 'chat-07-turn-35' ? projectTimeline(id, turn, native, null) : original(id, turn, cursor);
  adapter.activityDetail = async (id, turn, item) => projectActivityDetail(id, turn, item, native.find(row => row.id === item));
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const closed = await backend.app.inject({ url: '/v1/threads/chat-07/turns?view=desktop', headers });
    assert.equal(closed.statusCode, 200);
    const root: TimelineEvent[] = closed.json().turns.at(-1).outline.events;
    assert.equal(closed.body.includes('HIDDEN'), false, 'Closed active groups must not leak failed/single/unknown command previews');
    assert.deepEqual(root.filter(e => e.kind === 'activity').map(e => e.id), ['image']);
    assert.deepEqual(root.filter(e => e.kind === 'message').map(e => e.id), ['intro', 'comment', 'question']);
    const groups = root.flatMap(e => e.kind === 'group' ? [e.group] : []);
    assert.deepEqual(groups.map(group => group.count), [3, 1, 1]);
    assert.deepEqual(groups.map(group => group.categories), [['commands', 'files'], ['tools'], ['commands']]);
    assert.equal((await backend.app.inject({ url: '/v1/diagnostics', headers })).json().groupedHistory.groupReads, 0);
    const first = await backend.app.inject({ url: `/v1/threads/chat-07/turns/chat-07-turn-35/groups/${groups[0]!.id}`, headers });
    assert.equal(first.statusCode, 200);
    assert.deepEqual(first.json().events.map((e: TimelineEvent) => e.id), ['ok', 'error', 'edit']);
    assert.equal(first.json().events[1].activity.status, 'failed');
    const detail = await backend.app.inject({ url: '/v1/threads/chat-07/activity/detail?turnId=chat-07-turn-35&itemId=error', headers });
    assert.equal(detail.statusCode, 200);
    assert.equal(detail.json().status, 'failed'); assert.equal(detail.json().exitCode, 7);
    assert.equal(detail.json().output, 'Exact synthetic failure output.');
    const single = await backend.app.inject({ url: `/v1/threads/chat-07/turns/chat-07-turn-35/groups/${groups[1]!.id}`, headers });
    assert.equal(single.statusCode, 200); assert.equal(single.json().events[0].id, 'single');
    assert.equal(single.json().events[0].activity.status, 'failed');
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-active-outcomes-'))); await rm(directory, { recursive: true }); }
});

test('active Desktop outline hides reasoning and closed action bodies, refreshes growing groups and preserves boundaries', async () => {
  const adapter = new MockCodex(); let now = 1000, completed = false, reads = 0;
  const message = (id: string, text: string, role: 'user' | 'assistant' = 'assistant'): TimelineEvent => ({ id, kind: 'message', message: { id, text, role, truncated: false } });
  const tool = (id: string, status: 'completed' | 'running' | 'failed' = 'completed'): TimelineEvent => ({ id, kind: 'activity', activity: { id, kind: 'tool', title: 'Terminal', text: `PRIVATE ${id}`, status, truncated: false } });
  const events: TimelineEvent[] = [message('user', 'Check the candidate', 'user'), message('intro', 'Checking now'),
    { id: 'reason', kind: 'activity', activity: { id: 'reason', kind: 'reasoning', title: 'Reasoning summary', text: 'Intermediate heading', status: 'unknown', truncated: false } }, tool('one'), tool('two', 'running')];
  adapter.history = async id => ({ schemaVersion: 1, threadId: id, turns: [{ id: 'turn', status: completed ? 'completed' : 'inProgress', startedAt: 1, messages: [], truncated: false }], nextCursor: null, revision: 'summary-unchanged', observedAt: now, truncated: false });
  adapter.events = async (id, turnId) => { reads++; return { schemaVersion: 1, threadId: id, turnId, events: structuredClone(events), olderCursor: null, revision: String(now), observedAt: now, truncated: false }; };
  const service = new LazyHistory(adapter, () => 'epoch', { now: () => now });
  const history = () => service.history('chat', undefined, true);
  const first = (await history()).turns[0]!.outline;
  assert.ok(first, 'Active turns need a server outline instead of raw events');
  assert.equal(JSON.stringify(first).includes('PRIVATE'), false);
  assert.equal(JSON.stringify(first).includes('Intermediate heading'), false);
  assert.deepEqual(first.events.filter((e: TimelineEvent) => e.kind === 'message').map((e: TimelineEvent) => e.id), ['user', 'intro']);
  const group = first.events.find((e: TimelineEvent) => e.kind === 'group')!;
  assert.equal(group.kind, 'group'); if (group.kind !== 'group') throw Error('Missing group');
  const descriptor = group.group;
  assert.equal(descriptor.count, 2);
  assert.equal(descriptor.running, true);
  assert.equal((await service.group('chat', 'turn', descriptor.id)).events.length, 2);
  const scanned = reads; await history(); assert.equal(reads, scanned, 'Coalesce current active projections');
  events[4] = tool('two'); events.push(tool('three', 'running')); now += 3000;
  const nextEvent = (await history()).turns[0]!.outline!.events.find(e => e.kind === 'group')!;
  if (nextEvent.kind !== 'group') throw Error('Missing group'); const next = nextEvent.group;
  assert.equal(next.key, descriptor.key, 'Append must retain the disclosure key'); assert.notEqual(next.id, descriptor.id);
  assert.equal(next.count, 3);
  await assert.rejects(service.group('chat', 'turn', descriptor.id), (e: any) => e.status === 409);
  assert.equal((await service.group('chat', 'turn', next.id)).events.length, 3);
  events.push(tool('failure', 'failed'), message('followup', 'Also check images', 'user'), message('comment', 'Continuing'));
  now += 3000;
  const boundary = (await history()).turns[0]!.outline!;
  // The later user request moves ordinary failed tools inside their group;
  // retain their exact source identity/outcome on explicit expansion.
  assert.ok(!boundary.events.some((e: TimelineEvent) => e.id === 'failure'));
  const withFailure = boundary.events.find(e => e.kind === 'group')!;
  assert.equal((await service.group('chat', 'turn', withFailure.id)).events.find(e => e.id === 'failure')?.kind, 'activity');
  assert.ok(boundary.events.some((e: TimelineEvent) => e.id === 'followup'));
  completed = true; events[5] = tool('three'); events.push(message('final', 'Done')); now += 3000;
  const finished = (await history()).turns[0]!.outline!;
  assert.ok(finished.events.some((e: any) => e.group?.kind === 'work'));
  assert.ok(finished.events.some((e: any) => e.message?.text === 'Done'));
  assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
});

test('authenticated desktop view is opt-in and compact activity never sends closed tool previews', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-active-history-'));
  const adapter = new MockCodex(true, true), backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  const ajv = new Ajv();
  try {
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    assert.equal((await backend.app.inject({ url: '/v1/threads/chat-01/turns?view=desktop' })).statusCode, 401);
    const old = await backend.app.inject({ url: '/v1/threads/chat-01/turns?view=grouped', headers });
    assert.equal(old.json().turns.at(-1).outline, undefined, 'Existing APK keeps its legacy active timeline');
    const response = await backend.app.inject({ url: '/v1/threads/chat-01/turns?view=desktop', headers });
    assert.equal(response.statusCode, 200); assert.ok(ajv.validate(historyPageSchema, response.json()), JSON.stringify(ajv.errors));
    assert.ok(response.json().turns.at(-1).outline.grouped);
    assert.equal(response.body.includes('Checking the synthetic workspace before applying the change.'), false);
    assert.equal(response.body.includes('Inspecting synthetic source files'), false);
    const root = await backend.app.inject({ url: '/v1/threads/chat-01/turns/chat-01-turn-35/events?view=desktop', headers });
    assert.equal(root.statusCode, 200); assert.ok(root.json().grouped);
    assert.equal(root.body.includes('Inspecting synthetic source files'), false);
    const tools = await backend.app.inject({ url: '/v1/threads/chat-07/turns?view=desktop', headers });
    assert.equal(tools.statusCode, 200); assert.ok(ajv.validate(historyPageSchema, tools.json()), JSON.stringify(ajv.errors));
    const toolGroup = tools.json().turns.at(-1).outline.events.find((e: any) => e.group?.categories.includes('tools')).group;
    assert.equal(toolGroup.running, true); assert.equal(toolGroup.count, 3);
    assert.equal(tools.body.includes('synthetic-active-check'), false);
    const toolBody = await backend.app.inject({ url: `/v1/threads/chat-07/turns/chat-07-turn-35/groups/${toolGroup.id}`, headers });
    assert.equal(toolBody.statusCode, 200); assert.equal(toolBody.json().events.length, 3);
    assert.equal(toolBody.json().events.find((e: TimelineEvent) => e.id === 'live-error').activity.status, 'failed');
    const activity = await backend.app.inject({ url: '/v1/threads/chat-01/activity?view=compact', headers });
    assert.equal(activity.statusCode, 200); assert.ok(ajv.validate(activitySchema, activity.json()), JSON.stringify(ajv.errors));
    assert.deepEqual(activity.json().items, []); assert.ok(activity.json().progress.text);
    assert.equal(activity.body.includes('Inspecting synthetic source files'), false);
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-active-history-'))); await rm(directory, { recursive: true }); }
});
