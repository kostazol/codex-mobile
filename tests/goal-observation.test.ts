import test from 'node:test';
import assert from 'node:assert/strict';
import { RealCodex } from '#legacy-bff/codex/adapter';

test('activity includes the installed goal without loading the conversation and clears absent goals', async () => {
  const adapter = new RealCodex('unused') as any;
  adapter.start = async () => {};
  adapter.status.observed = () => [];
  const methods: string[] = [];
  let goal: any = { threadId: 'synthetic', objective: 'Finish the synthetic task', status: 'active', tokensUsed: 123, tokenBudget: 1000, timeUsedSeconds: 12, createdAt: 1, updatedAt: 2 };
  adapter.rpc.request = async (method: string) => {
    methods.push(method);
    if (method === 'thread/turns/list') return { data: [] };
    if (method === 'thread/goal/get') return { goal };
    throw new Error(`Unexpected read: ${method}`);
  };
  const first = await adapter.activity('synthetic');
  assert.equal(first.goal?.objective, goal.objective);
  assert.equal(first.goalKnown, true);
  assert.deepEqual(methods.sort(), ['thread/goal/get', 'thread/turns/list']);
  goal = null; adapter.activityCache.clear();
  const cleared = await adapter.activity('synthetic');
  assert.equal(cleared.goal, null); assert.equal(cleared.goalKnown, true); assert.notEqual(cleared.revision, first.revision);
  goal = { threadId: 'another-chat', objective: 'Must not leak', status: 'active' }; adapter.activityCache.clear();
  const invalid = await adapter.activity('synthetic');
  assert.equal(invalid.goal, null); assert.equal(invalid.goalKnown, false);
});
