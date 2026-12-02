import test from 'node:test';
import assert from 'node:assert/strict';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { Ajv } from 'ajv';
import { activitySchema } from '../contracts/schemas.js';

function fixture(items: any[]) {
  const adapter = new RealCodex('unused'), calls: { method: string; params: any }[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.status.track = () => { throw new Error('Discovery must not follow child snapshots'); };
  adapter.rpc.request = async (method, params: any) => {
    calls.push({ method, params });
    if (method === 'thread/turns/list') return { data: [{ id: 'turn', status: 'inProgress', items: [] }] };
    if (method === 'thread/items/list') return { data: [...items].reverse(), nextCursor: 'older' };
    if (method === 'thread/read') return { thread: { id: 'parent' } };
    if (method === 'thread/list') return { data: ['child-a', 'child-b', 'historical-child'].map(id => ({ id, parentThreadId: 'parent', name: id, updatedAt: 1, status: { type: 'notLoaded' }, source: { subAgent: { thread_spawn: { parent_thread_id: 'parent', agent_path: '/root/' + id } } } })) };
    throw new Error('Unexpected source read');
  };
  return { adapter, calls };
}

test('live activity exposes published headline and only source-linked current-turn participants', async () => {
  const { adapter, calls } = fixture([
    { type: 'reasoning', id: 'reasoning', summary: ['Reading table contract', 'Published explanation'], content: ['PRIVATE RAW REASONING'] },
    { type: 'subAgentActivity', id: 'start', agentThreadId: 'child-a', agentPath: '/root/child-a', kind: 'started' },
    { type: 'subAgentActivity', id: 'done', agentThreadId: 'child-a', agentPath: '/root/child-a', kind: 'completed' },
    { type: 'collabAgentToolCall', id: 'collab', tool: 'spawnAgent', senderThreadId: 'parent', receiverThreadIds: ['child-b', 'foreign-child'], agentsStates: { 'child-b': { status: 'running', message: 'PRIVATE MESSAGE' } }, prompt: 'PRIVATE PROMPT' },
    { type: 'reasoning', id: 'raw-only', summary: [], content: ['PRIVATE NEWER REASONING'] },
  ]);
  try {
    const page: any = await adapter.activity('parent');
    assert.deepEqual(page.progress, { itemId: 'reasoning', text: 'Reading table contract', truncated: false });
    assert.deepEqual(page.participants.map((p: any) => [p.agent.id, p.eventId, p.event]), [['child-a', 'done', 'completed'], ['child-b', 'collab', 'started']]);
    assert.equal(page.participants[1].agent.phase, 'unknown');
    assert.equal(page.participantsTruncated, true);
    assert.ok(!JSON.stringify(page).includes('PRIVATE'));
    assert.equal(new Ajv().validate(activitySchema, page), true);
    assert.equal(calls.filter(c => c.method === 'thread/items/list').length, 1);
    assert.ok(calls.filter(c => c.method === 'thread/items/list').every(c => c.params.threadId === 'parent'));
  } finally { await adapter.close(); }
});

test('live activity has no invented headline and preserves readable items when participant metadata fails', async () => {
  const { adapter } = fixture([{ id: 'tool', type: 'commandExecution', command: 'synthetic-check', status: 'inProgress' }, { id: 'event', type: 'subAgentActivity', agentThreadId: 'child-a', kind: 'started' }]);
  adapter.subagents = async () => { throw new Error('Unavailable child metadata'); };
  try {
    const page: any = await adapter.activity('parent');
    assert.equal(page.progress, null); assert.deepEqual(page.participants, []); assert.equal(page.participantsTruncated, true);
    assert.equal(page.items[0].text, 'synthetic-check');
  } finally { await adapter.close(); }
});
