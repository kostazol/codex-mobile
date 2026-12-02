import test from 'node:test';
import assert from 'node:assert/strict';
import net from 'node:net';
import { DesktopStatus } from '#legacy-bff/codex/ipc';
import { StatusFrames } from '#legacy-bff/codex/stream';
import { patchStatus, phase } from '#legacy-bff/codex/ipc';
const send = (socket: net.Socket, value: unknown) => { const data = Buffer.from(JSON.stringify(value)); const header = Buffer.alloc(4); header.writeUInt32LE(data.length); socket.write(header); socket.write(data); };

test('a large Desktop transcript snapshot preserves live status without retaining transcript bodies', async () => {
  const sockets = new Set<net.Socket>();
  const server = net.createServer(socket => {
    sockets.add(socket); socket.on('error', () => {}); let buffer = Buffer.alloc(0);
    socket.on('data', chunk => {
      buffer = Buffer.concat([buffer, chunk]);
      while (buffer.length >= 4 && buffer.length >= buffer.readUInt32LE(0) + 4) {
        const size = buffer.readUInt32LE(0); const message = JSON.parse(buffer.subarray(4, 4 + size).toString()); buffer = buffer.subarray(4 + size);
        if (message.method === 'initialize') send(socket, { type: 'response', requestId: message.requestId, resultType: 'success', result: { clientId: 'observer' } });
        if (message.method === 'thread-owner-discovery') send(socket, { type: 'response', requestId: message.requestId, resultType: 'success', handledByClientId: 'owner', result: {} });
        if (message.method === 'thread-stream-following-changed' && message.params.following) {
          send(socket, { type: 'broadcast', method: 'thread-stream-state-changed', sourceClientId: 'owner', version: 11, params: { hostId: 'local', conversationId: 'synthetic', change: { type: 'snapshot', revision: 1, conversationState: { resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, requests: [], turns: [{ turnId: 'turn-1', status: 'inProgress', items: [{ body: 'private-placeholder'.repeat(1024 * 1024) }] }] } } } });
        }
      }
    });
  });
  await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
  const port = (server.address() as net.AddressInfo).port; const status = new DesktopStatus({ host: '127.0.0.1', port });
  try {
    await status.connect(); status.track({ id: 'synthetic', title: 'Synthetic', phase: 'unknown', queued: false, project: null, updatedAt: 1 });
    const until = Date.now() + 8000;
    while (Date.now() < until && status.available && status.observed()[0]?.phase !== 'running') await new Promise(r => setTimeout(r, 20));
    assert.equal(status.available, true, status.lastFailure || 'IPC unexpectedly disconnected');
    assert.equal(status.observed()[0]?.phase, 'running');
    assert.ok(status.bytesReceived > 16 * 1024 * 1024);
    assert.ok(status.projectionPeakBytes > 0 && status.projectionPeakBytes < 4096);
    assert.ok(JSON.stringify(status.observed()).length < 1024);
  } finally { status.close(); for (const socket of sockets) socket.destroy(); await new Promise<void>(resolve => server.close(() => resolve())); }
});

test('fragmented frames discard long text patches but preserve ordered status patches', async () => {
  const output: any[] = []; const decoder = new StatusFrames(value => output.push(value));
  const message = { type: 'broadcast', method: 'thread-stream-state-changed', version: 11, params: { conversationId: 'synthetic', hostId: 'local', change: { type: 'patches', revision: 2, baseRevision: 1, patches: [
    { op: 'replace', value: '🙂'.repeat(10000), path: ['turns', 0, 'items', 0, 'text'] },
    { op: 'replace', path: ['threadRuntimeStatus', 'type'], value: 'idle' },
    { op: 'replace', path: ['turns', 0, 'status'], value: 'completed' },
  ] } } };
  const body = Buffer.from(JSON.stringify(message)), header = Buffer.alloc(4); header.writeUInt32LE(body.length);
  const frame = Buffer.concat([header, body]);
  for (let offset = 0; offset < frame.length; offset += 7) await decoder.feed(frame.subarray(offset, offset + 7));
  assert.equal(output.length, 1);
  const state = patchStatus({ resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, turns: [{ turnId: 't', status: 'inProgress' }], requests: [] }, output[0].params.change.patches);
  assert.equal(phase(state), 'idle'); assert.ok(!JSON.stringify(output).includes('🙂')); assert.ok(decoder.projectionPeakBytes < 4096);
});

test('queue claims retain bounded original inputs only for an explicitly pending claim response', async () => {
  const output: any[] = [], decoder: StatusFrames = new (StatusFrames as any)((value: any) => output.push(value), (requestId: string) => requestId === 'reserved-claim');
  const removed = { message: { id: 'client-id', context: { cwd: 'synthetic', restoredPromptContext: 'context' } }, serverSubmission: { id: 'queued-id', clientUserMessageId: 'client-id', input: [{ type: 'text', text: 'x'.repeat(4000) }] } };
  for (const requestId of ['unsolicited', 'reserved-claim']) {
    const body = Buffer.from(JSON.stringify({ type: 'response', requestId, method: 'thread-follower-remove-queued-message', resultType: 'success', result: { removed } })), header = Buffer.alloc(4); header.writeUInt32LE(body.length); await decoder.feed(Buffer.concat([header, body]));
  }
  assert.equal(output[0].result.removed, undefined);
  assert.equal(output[1].result.removed.serverSubmission.input[0].text.length, 4000);
  assert.equal(output[1].result.removed.message.context.restoredPromptContext, 'context');
  assert.ok(decoder.projectionPeakBytes < 16384);
});

test('image-bearing claims exceed the old scalar cap while unsolicited image bytes are discarded', async () => {
  const src = 'data:image/png;base64,' + 'YQ=='.repeat(300000);
  const body = (requestId: string) => {
    const json = Buffer.from(JSON.stringify({ type: 'response', requestId, method: 'thread-follower-remove-queued-message', result: { removed: { message: { context: { imageAttachments: [{ src }] } } } } }));
    const size = Buffer.alloc(4); size.writeUInt32LE(json.length); return Buffer.concat([size, json]);
  };
  const unsolicited: any[] = [], discard = new StatusFrames(value => unsolicited.push(value));
  await discard.feed(body('unknown'));
  assert.equal(unsolicited[0].result.removed, undefined);
  assert.ok(discard.projectionPeakBytes < 1024);
  const output: any[] = [], requested = new StatusFrames(value => output.push(value), id => id === 'ours');
  await requested.feed(body('ours'));
  assert.equal(output[0].result.removed.message.context.imageAttachments[0].src, src);
  assert.ok(requested.projectionPeakBytes > 1024 * 1024 && requested.projectionPeakBytes < 2 * 1024 * 1024);
});

test('default speed from Desktop is the canonical Normal tier', () => {
  const projected = patchStatus({ latestThreadSettings: { serviceTier: 'priority' } }, [{ op: 'replace', path: ['latestThreadSettings', 'serviceTier'], value: 'default' }]);
  assert.equal(projected.latestThreadSettings.serviceTier, null);
});

test('oversized collaboration scalar patch requests a fresh snapshot instead of losing instructions', async () => {
  const output: any[] = [], decoder = new StatusFrames(value => output.push(value));
  const body = Buffer.from(JSON.stringify({ type: 'broadcast', method: 'thread-stream-state-changed', params: { change: { type: 'patches', patches: [{ op: 'replace', value: 'x'.repeat(4000), path: ['latestCollaborationMode', 'settings', 'developer_instructions'] }] } } }));
  const header = Buffer.alloc(4); header.writeUInt32LE(body.length); await decoder.feed(Buffer.concat([header, body]));
  assert.equal(output[0].params.change.type, 'incomplete');
});
