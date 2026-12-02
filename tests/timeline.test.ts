import test from 'node:test';
import assert from 'node:assert/strict';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { bytes } from '#legacy-bff/domain';
import { Ajv } from 'ajv';
import { timelinePageSchema } from '../contracts/schemas.js';

const child = { id: 'child', parentThreadId: 'parent', name: 'Bohr', agentNickname: 'Bohr', updatedAt: 1, status: { type: 'notLoaded' }, source: { subAgent: { thread_spawn: { parent_thread_id: 'parent', agent_path: '/root/native_chat_ui' } } } };
const message = (id: string) => ({ id, type: 'agentMessage', text: id });
function fixture(initial: any[]) {
  const adapter = new RealCodex('unused'), calls: { method: string; params: any }[] = [];
  let items = initial, epoch = 'first';
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.track = () => { throw new Error('Timeline must not follow child history'); };
  adapter.rpc.request = async (method, params: any) => {
    calls.push({ method, params });
    if (method === 'account/read') return { account: { type: 'chatgpt', id: epoch } };
    if (method === 'thread/read') return { thread: params.threadId === 'child' ? child : { id: params.threadId } };
    if (method === 'thread/list') return { data: [child] };
    if (method === 'thread/items/read') return { data: items.filter(item => params.itemIds.includes(item.id)).map(item => ({ turnId: params.turnId, item })) };
    if (method === 'thread/items/list') {
      assert.equal(params.limit, 30); assert.equal(params.sortDirection, 'desc');
      const end = params.cursor ? items.findIndex(item => item.id === params.cursor) : items.length;
      assert.ok(end >= 0, 'Only actual source item cursors can be forwarded');
      const data = items.slice(Math.max(0, end - 30), end);
      return { data: [...data].reverse().map(item => ({ item })), nextCursor: end > 30 ? data[0].id : null };
    }
    throw new Error(`Unexpected source read ${method}`);
  };
  return { adapter, calls, replace(value: any[]) { items = value; }, account(value: string) { epoch = value; } };
}

test('timeline preserves text, each named agent lifecycle event and running command in source order', async () => {
  const { adapter, calls } = fixture([
    message('before'),
    { id: 'started', type: 'subAgentActivity', agentThreadId: 'child', agentPath: '/root/native_chat_ui', kind: 'started' },
    { id: 'command', type: 'commandExecution', command: 'synthetic-check', status: 'inProgress' },
    message('between'),
    { id: 'completed', type: 'subAgentActivity', agentThreadId: 'child', agentPath: '/root/native_chat_ui', kind: 'completed' },
    message('after'),
  ]);
  try {
    const page = await (adapter as any).events('parent', 'turn');
    assert.deepEqual(page.events.map((entry: any) => [entry.id, entry.kind]), [['before', 'message'], ['started', 'subagent'], ['command', 'activity'], ['between', 'message'], ['completed', 'subagent'], ['after', 'message']]);
    assert.equal(page.events[1].participant.agent.title, 'Native chat ui');
    assert.equal(page.events[4].participant.event, 'completed');
    assert.equal(page.events[2].activity.status, 'running');
    assert.equal(page.truncated, false);
    assert.equal(new Ajv().validate(timelinePageSchema, page), true);
    assert.ok(calls.every(call => ['thread/items/list', 'thread/read', 'thread/list'].includes(call.method)));
  } finally { await adapter.close(); }
});

test('timeline pages retain actual source cursor and older command details after a newer tail arrives', async () => {
  const oldCommand = { id: 'old-command', type: 'commandExecution', command: 'synthetic-old', aggregatedOutput: 'Earlier result', status: 'completed', exitCode: 0 };
  const items = [oldCommand, ...Array.from({ length: 39 }, (_, i) => message(`m${i}`))];
  const source = fixture(items);
  try {
    const latest = await (source.adapter as any).events('parent', 'turn');
    assert.equal(latest.events.length, 30); assert.ok(latest.olderCursor); assert.equal(latest.truncated, false);
    const older = await (source.adapter as any).events('parent', 'turn', latest.olderCursor);
    assert.equal(older.olderCursor, null); assert.equal(older.events[0].id, 'old-command');
    source.replace([...items, ...Array.from({ length: 40 }, (_, i) => message(`new${i}`))]);
    const detail = await source.adapter.activityDetail('parent', 'turn', 'old-command');
    assert.equal(detail.command, 'synthetic-old'); assert.equal(detail.output, 'Earlier result');
    await assert.rejects(() => (source.adapter as any).events('foreign', 'turn', latest.olderCursor), /cursor/i);
    assert.deepEqual(source.calls.filter(call => call.method === 'thread/items/read'), [{ method: 'thread/items/read', params: { threadId: 'parent', turnId: 'turn', itemIds: ['old-command'] } }]);
  } finally { await source.adapter.close(); }
});

test('timeline preserves unlinked historical child event and never publishes raw reasoning or arguments', async () => {
  const { adapter } = fixture([
    { id: 'unlinked', type: 'subAgentActivity', agentThreadId: 'missing', agentPath: '/root/old_reviewer', kind: 'completed' },
    { id: 'reasoning', type: 'reasoning', summary: ['Published summary'], content: ['PRIVATE RAW REASONING'] },
    { id: 'tool', type: 'dynamicToolCall', tool: 'example', arguments: { secret: 'PRIVATE ARGUMENT' }, status: 'completed' },
  ]);
  try {
    const page = await (adapter as any).events('parent', 'turn');
    assert.equal(page.events[0].kind, 'activity'); assert.match(page.events[0].activity.title, /Old reviewer/);
    assert.equal(page.events[0].activity.status, 'completed'); assert.equal(page.events[0].participant, undefined);
    assert.ok(!JSON.stringify(page).includes('PRIVATE'));
  } finally { await adapter.close(); }
});

test('timeline preserves every bounded event key under escaped text pressure and deduplicates accepted steering', async () => {
  const { adapter } = fixture(Array.from({ length: 28 }, (_, i) => ({ ...message(`m${i}`), text: '\u0001'.repeat(8192) })).concat([
    { id: 'optimistic', type: 'steeringUserMessage', status: 'accepted', serverUserMessageId: 'canonical', input: [{ type: 'text', text: 'Follow up' }] },
    { id: 'canonical', type: 'userMessage', content: [{ type: 'text', text: 'Follow up' }] },
  ] as any));
  try {
    const page = await (adapter as any).events('parent', 'turn');
    assert.ok(bytes(page) <= 131072); assert.equal(page.events.length, 29);
    assert.equal(page.events.filter((entry: any) => entry.message?.id === 'canonical').length, 1);
    assert.equal(page.truncated, true);
  } finally { await adapter.close(); }
});

test('exact timeline detail rejects a mismatched source turn envelope', async () => {
  const source = fixture([{ id: 'command', type: 'commandExecution', command: 'example', aggregatedOutput: 'Private account result', status: 'completed' }]);
  try {
    source.adapter.rpc.request = async () => ({ data: [{ turnId: 'foreign', item: { id: 'command', type: 'commandExecution', aggregatedOutput: 'Foreign output' } }] });
    await assert.rejects(() => source.adapter.activityDetail('parent', 'turn', 'command'), /source|turn/i);
  } finally { await source.adapter.close(); }
});

test('multi-receiver timeline events are bounded and preserve the source event identity', async () => {
  const { adapter } = fixture(Array.from({ length: 30 }, (_, index) => ({ id: `event-${index}`, type: 'collabAgentToolCall', tool: 'spawnAgent', receiverThreadIds: ['child', 'missing', 'other'] })));
  try {
    const page = await adapter.events('parent', 'turn');
    assert.equal(page.events.length, 60); assert.equal(page.truncated, true);
    const first = page.events[0]!;
    assert.equal(first.id, 'event-0:child');
    assert.equal(first.kind === 'subagent' && first.participant.eventId, 'event-0');
    assert.deepEqual([...new Set(page.events.map(event => event.id.split(':')[0]))], Array.from({ length: 30 }, (_, index) => `event-${index}`), 'A receiver-heavy early event cannot consume the newer source events');
    assert.equal(new Ajv().validate(timelinePageSchema, page), true);
  } finally { await adapter.close(); }
});

test('timeline retains three participants in one source envelope when page capacity permits', async () => {
  const { adapter } = fixture([{ id: 'group', type: 'collabAgentToolCall', tool: 'spawnAgent', receiverThreadIds: ['child', 'missing', 'other'] }, message('after')]);
  try {
    const page = await adapter.events('parent', 'turn');
    assert.deepEqual(page.events.map(event => event.id), ['group:child', 'group:missing', 'group:other', 'after']);
    assert.equal(page.truncated, false);
  } finally { await adapter.close(); }
});

test('explicit timeline paging retains all 223 source events and 12 messages without summary reduction', async () => {
  const items = Array.from({ length: 223 }, (_, index) => index % 20 === 0 ? message(`comment-${index}`) : index === 17 || index === 207 ? { id: `agent-${index}`, type: 'subAgentActivity', agentThreadId: 'child', agentPath: '/root/native_chat_ui', kind: index === 17 ? 'started' : 'completed' } : { id: `tool-${index}`, type: 'commandExecution', command: `synthetic-check-${index}`, status: 'completed' });
  const { adapter } = fixture(items);
  try {
    let cursor: string | undefined; const pages: any[] = [];
    do { const page = await adapter.events('parent', 'turn', cursor); pages.unshift(page); assert.equal(page.truncated, false); cursor = page.olderCursor || undefined; } while (cursor);
    const events = pages.flatMap(page => page.events);
    assert.deepEqual(events.map(event => event.id), items.map(item => item.id));
    assert.equal(events.filter(event => event.kind === 'message').length, 12);
    assert.deepEqual(events.filter(event => event.kind === 'subagent').map(event => event.participant.event), ['started', 'completed']);
  } finally { await adapter.close(); }
});
