import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import { DesktopCodex } from '#legacy-bff/codex/desktop-adapter';
import type { GoalPage } from '../contracts/types.js';

/** Real adapters over synthetic native responses, never handcrafted capabilities. */
export async function adapterGoalCases() {
  const id = 'reference-chat', adapter = new ServerCodex('unused-synthetic');
  let goal: any = null;
  const writes: string[] = [];
  adapter.rpc.start = async () => {}; adapter.connectSession = async () => {};
  adapter.identity = async () => 'synthetic-epoch';
  adapter.rpc.request = async method => {
    if (method === 'thread/read') return { thread: { id, source: 'user' } };
    if (method === 'thread/goal/get') return { goal };
    throw Error(`Unexpected goal fixture read: ${method}`);
  };
  adapter.rpc.goalCommand = async (method, params: any) => {
    writes.push(method);
    if (method === 'clear') { goal = null; return { cleared: true }; }
    goal = { threadId: id, tokensUsed: 0, timeUsedSeconds: 0, tokenBudget: null, createdAt: 1, ...goal, ...params };
    return { goal };
  };
  const cases: Record<string, GoalPage> = { empty: await adapter.goal(id) };
  for (const action of ['create', 'edit', 'pause', 'resume', 'remove'] as const) {
    const before = await adapter.goal(id);
    await adapter.mutateGoal(id, { operationId: `synthetic-${action}`, expectedRevision: before.revision, action,
      ...(action === 'create' || action === 'edit' ? { objective: action === 'create' ? 'New synthetic objective' : 'Revised synthetic objective' } : {}) }, 'synthetic-epoch');
    cases[action] = await adapter.goal(id);
  }
  assert.deepEqual(writes, ['set', 'set', 'set', 'set', 'clear']);
  assert.equal(cases.empty!.canCreate, true); assert.equal(cases.remove!.canCreate, true);
  const desktop = new DesktopCodex('unused-synthetic');
  (desktop as any).route = async () => 'desktop'; desktop.rpc.start = async () => {}; desktop.status.connect = async () => {};
  desktop.rpc.request = adapter.rpc.request;
  cases.desktopEmpty = await desktop.goal(id);
  assert.equal(cases.desktopEmpty.canCreate, false);
  assert.deepEqual(cases.desktopEmpty.actions, []);
  return cases;
}
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const output = path.resolve('artifacts/feature-fixtures/android');
  await mkdir(output, { recursive: true });
  const cases = await adapterGoalCases();
  await writeFile(path.join(output, 'goal-compatibility.json'), JSON.stringify(cases, null, 2));
  console.log(`Exported ${Object.keys(cases).length} production goal projection cases.`);
}
