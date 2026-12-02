import test from 'node:test';
import assert from 'node:assert/strict';
import { DesktopCodex } from '#legacy-bff/codex/desktop-adapter';

function fixture() {
  const adapter = new DesktopCodex('unused');
  adapter.rpc.start = async () => {};
  adapter.identity = async () => 'epoch';
  (adapter as any).choices = async () => ({ models: [{ id: 'gpt-6-luna', efforts: ['low'], defaultEffort: 'low' }], plugins: [], pluginsAvailable: true });
  adapter.status.connect = async () => {};
  adapter.status.ownerSettings = async () => ({ owner: 'desktop', settings: { resumeState: 'resumed', model: 'gpt-6-luna', reasoningEffort: 'low' }, mode: 'default', activeTurnId: 'active' });
  adapter.projectSource.decorate = async rows => rows;
  adapter.pendingQueue.read = async () => [];
  adapter.rpc.request = async method => {
    if (method === 'thread/read') return { thread: { id: 'chat', name: 'Server chat title', preview: 'First request', updatedAt: 123, source: 'user' } };
    if (method === 'thread/list' || method === 'thread/queue/list') return { data: [], nextCursor: null };
    throw Error('Unexpected source read: ' + method);
  };
  return adapter;
}

test('sending and queue refresh preserve real title and timestamp in the priority list', async () => {
  const adapter = fixture();
  const expected = { id: 'chat', title: 'A named conversation', updatedAt: 123000, phase: 'running' as const, queued: false, project: 'Project' };
  adapter.status.track(expected);
  let sends = 0;
  adapter.status.command = async () => { sends++; };
  // Keep the real currentOwner/track implementation; mocking it hid this regression.
  for (let n = 0; n < 3; n++) {
    await adapter.send('chat', { operationId: `message-${n}`, text: 'Synthetic message', model: 'gpt-6-luna', effort: 'low', pluginIds: [], attachmentIds: [] }, [], 'epoch');
    await adapter.readSharedQueue('chat');
    assert.deepEqual(adapter.observed(), [expected]);
    assert.deepEqual((await adapter.list()).priority, [expected]);
  }
  assert.equal(sends, 3);
  adapter.status.track({ ...expected, title: 'Renamed by the source', updatedAt: 456000 });
  await adapter.readSharedQueue('chat');
  assert.equal((await adapter.list()).priority[0]?.title, 'Renamed by the source');
  adapter.status.close();
});

test('opening an unlisted chat obtains bounded source metadata before tracking it', async () => {
  const adapter = fixture();
  await adapter.readSharedQueue('chat');
  const observed = adapter.observed()[0];
  assert.equal(observed?.title, 'Server chat title');
  assert.equal(observed?.updatedAt, 123000);
  adapter.status.close();
});

test('metadata initialization does not replace a concurrent catalog registration', async () => {
  const adapter = fixture();
  const request = adapter.rpc.request.bind(adapter.rpc);
  const current = { id: 'chat', title: 'New catalog name', updatedAt: 456000, phase: 'running' as const, queued: false, project: 'Project' };
  adapter.rpc.request = async (method, ...args) => {
    if (method === 'thread/read') adapter.status.track(current);
    return request(method, ...args);
  };
  await adapter.readSharedQueue('chat');
  assert.deepEqual(adapter.observed(), [current]);
  adapter.status.close();
});
