import test from 'node:test';
import assert from 'node:assert/strict';
import { reconcileQueueDelivery } from '#legacy-bff/codex/queue-reconciliation';
import type { QueuePage } from '../contracts/types.js';
const item = { id: 'queued-id', clientUserMessageId: 'client-id', input: [{ type: 'text', text: 'Repeated text' }] };
const queue = (): QueuePage => ({ schemaVersion: 1, threadId: 'chat', items: [], revision: 'stable', observedAt: 1, source: 'codex' });
const user = (id: string, clientId: string) => ({ turnId: 'turn', item: { type: 'userMessage', id, clientId, content: [{ type: 'text', text: 'Repeated text' }] } });
test('delivery matches native userMessage.clientId, not equal text or assistant IDs', async () => {
  let reads = 0;
  const outcome = await reconcileQueueDelivery([item], async () => queue(), async cursor => {
    reads++;
    return cursor ? { data: [user('different-canonical-id', 'client-id')], nextCursor: null } : { data: [user('different-message', 'other-client'), { item: { type: 'agentMessage', id: 'client-id' } }], nextCursor: 'older' };
  }, async () => {});
  assert.equal(outcome, 'delivered'); assert.equal(reads, 2);
});
test('verified absence requires EOF, unchanged head and a complete fresh queue', async () => {
  let reads = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => queue(), async cursor => { reads++; return cursor ? { data: [], nextCursor: null } : { data: [user('other', 'unrelated')], nextCursor: 'older' }; }, async () => {}), 'absent');
  assert.equal(reads, 3, 'EOF is followed by a fresh head check');
  let n = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => queue(), async () => ({ data: [user(`changed-${n++}`, 'other')], nextCursor: null }), async () => {}), 'unknown');
});
test('failed, partial, looping, malformed and changing sources cannot grant recovery', async () => {
  for (const read of [async () => { throw Error('offline'); }, async () => ({ data: [], nextCursor: 'same-cursor' }), async () => ({ data: [{ item: { id: 'broken' } }] })])
    assert.equal(await reconcileQueueDelivery([item], async () => queue(), read, async () => {}), 'unknown');
  assert.equal(await reconcileQueueDelivery([item], async () => ({ ...queue(), truncated: true }), async () => { throw Error('No scan of an incomplete queue'); }, async () => {}), 'unknown');
  let checks = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => queue(), async () => ({ data: [], nextCursor: null }), async () => { if (++checks > 1) throw Error('revoked'); }), 'unknown');
});
test('an acknowledged queue or stable recovery/replacement identity resolves without replay', async () => {
  const q = queue(); q.items = [{ id: 'new-server-id', message: { operationId: 'replacement-id', text: '', model: null, effort: null, pluginIds: [], attachmentIds: [] }, attachments: [], state: 'queued', error: null, createdAt: 0 }];
  assert.equal(await reconcileQueueDelivery([item, { ...item, id: 'replacement-id', clientUserMessageId: 'replacement-id' }], async () => q, async () => { throw Error('Must not fetch history'); }, async () => {}), 'queued');
  assert.equal(await reconcileQueueDelivery([{ ...item, recoveryClientId: 'recovery-id' }], async () => queue(), async () => ({ data: [user('canonical', 'recovery-id')], nextCursor: null }), async () => {}), 'delivered');
});

test('ongoing tool output and appended agent events do not block complete delivery verification', async () => {
  const anchor = { turnId: 'turn', item: { type: 'commandExecution', id: 'anchor', aggregatedOutput: 'running' } };
  let heads = 0;
  const result = await reconcileQueueDelivery([item], async () => queue(), async cursor => {
    if (cursor === 'older') return { data: [user('old-user', 'other-client')], nextCursor: null };
    if (cursor === 'catch-up') return { data: [{ ...anchor, item: { ...anchor.item, aggregatedOutput: 'more output' } }], nextCursor: 'older' };
    if (++heads === 1) return { data: [anchor], nextCursor: 'older' };
    return { data: [{ turnId: 'turn', item: { type: 'agentMessage', id: 'new-comment', text: 'Still working' } }], nextCursor: 'catch-up' };
  }, async () => {});
  assert.equal(result, 'absent');
  assert.equal(heads, 2);
});

test('delivery arriving in the new history prefix is detected before granting recovery', async () => {
  let heads = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => queue(), async cursor => {
    if (cursor === 'older') return { data: [], nextCursor: null };
    return ++heads === 1 ? { data: [user('old-user', 'other-client')], nextCursor: 'older' }
      : { data: [user('new-user', 'client-id'), user('old-user', 'other-client')], nextCursor: null };
  }, async () => {}), 'delivered');
});

test('changed, reordered or missing old history boundaries remain unknown', async () => {
  for (const latest of [[], [user('replaced', 'other-client')], [user('second', 'other-client'), user('first', 'other-client')]]) {
    let heads = 0;
    assert.equal(await reconcileQueueDelivery([item], async () => queue(), async () => ({ data: ++heads === 1 ? [user('first', 'other-client'), user('second', 'other-client')] : latest, nextCursor: null }), async () => {}), 'unknown');
  }
});

test('an initially empty history still checks every page of its new prefix', async () => {
  let heads = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => queue(), async cursor => {
    if (cursor) return { data: [user('newly-delivered', 'client-id')], nextCursor: null };
    return ++heads === 1 ? { data: [], nextCursor: null }
      : { data: [{ item: { type: 'agentMessage', id: 'new-comment' } }], nextCursor: 'new-prefix' };
  }, async () => {}), 'delivered');
});

test('a queue handoff during prefix catch-up invalidates absence', async () => {
  let queues = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => ({ ...queue(), revision: ++queues === 3 ? 'changed' : 'stable' }), async () => ({ data: [user('old', 'other-client')], nextCursor: null }), async () => {}), 'unknown');
});

test('new asynchronous agent events may interleave an otherwise unchanged ordered history boundary', async () => {
  const first = { item: { type: 'commandExecution', id: 'first' } }, last = { item: { type: 'commandExecution', id: 'last' } };
  let heads = 0;
  assert.equal(await reconcileQueueDelivery([item], async () => queue(), async () => ({ data: ++heads === 1 ? [first, last] : [first, { item: { type: 'agentMessage', id: 'new-between' } }, last], nextCursor: null }), async () => {}), 'absent');
});
