import path from 'node:path';
import { mkdir, writeFile } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { queueCompatibilitySources, queueTransports } from '../contracts/queue-compatibility.js';
import { DesktopCodex } from '#legacy-bff/codex/desktop-adapter';
import { ServerCodex } from '#legacy-bff/codex/session-adapter';
import type { QueuePage } from '../contracts/types.js';

export async function adapterQueueCases() {
  const uploadRoot = path.join(path.parse(process.cwd()).root, 'synthetic-queue-uploads').replaceAll('\\', '/');
  const cases: { id: string; page: QueuePage; expectedEdit: boolean }[] = [];
  for (const transport of queueTransports) for (const source of queueCompatibilitySources(uploadRoot)) {
    const adapter = transport === 'server-native' ? new ServerCodex('unused-synthetic') : new DesktopCodex('unused-synthetic');
    adapter.configureUploads(uploadRoot);
    adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
    const native = { id: 'synthetic-native', clientUserMessageId: 'synthetic-client', input: structuredClone(source.input) };
    adapter.rpc.request = async method => {
      if (method === 'thread/read') return { thread: { id: 'reference-chat', cwd: '/synthetic-project', source: 'user' } };
      if (method === 'thread/queue/list') return { data: transport === 'desktop-pending' ? [] : [native], nextCursor: null };
      throw Error(`Unexpected synthetic read: ${method}`);
    };
    if (adapter instanceof DesktopCodex) {
      (adapter as any).currentOwner = async () => ({ owner: 'synthetic-desktop', settings: { resumeState: 'resumed' }, activeTurnId: 'synthetic-turn' });
      adapter.pendingQueue.read = async () => transport === 'desktop-pending' ? [{ id: 'synthetic-pending', text: source.text, context: source.context, submission: { status: 'queued' } }] : [];
    }
    const page = await adapter.readSharedQueue('reference-chat');
    // No handcrafted editable flag enters the exported mobile fixture.
    cases.push({ id: `${transport}-${source.form}`, page, expectedEdit: true });
  }
  return cases;
}
export function verifyQueueCases(cases: Awaited<ReturnType<typeof adapterQueueCases>>) {
  assert.equal(cases.length, 18);
  assert.equal(new Set(cases.map(item => item.id)).size, 18);
  for (const scenario of cases) {
    assert.equal(scenario.page.items.length, 1, scenario.id);
    assert.equal(scenario.page.items[0]!.editable, scenario.expectedEdit, `${scenario.id}: accepted Edit action disappeared`);
    assert.equal(scenario.page.items[0]!.canSendNow, true, `${scenario.id}: accepted Send now action disappeared`);
    assert.equal(scenario.page.items[0]!.message.text.trimEnd(), 'Keep this request', `${scenario.id}: user text became transport markup`);
  }
}
export async function writeQueueCases(output: string) {
  const cases = await adapterQueueCases(); verifyQueueCases(cases);
  const stable = cases.map(item => ({ ...item, page: { ...item.page, observedAt: 1 } }));
  const serialized = JSON.stringify({ schema: 1, provenance: 'Production ServerCodex/DesktopCodex projections over synthetic native RPC/IPC input', cases: stable }, null, 2);
  await mkdir(output, { recursive: true }); await writeFile(path.join(output, 'queue-compatibility.json'), serialized);
  return { cases: cases.length, sha256: createHash('sha256').update(serialized).digest('hex') };
}
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  console.log(JSON.stringify(await writeQueueCases(path.resolve('artifacts/feature-fixtures/android'))));
}
