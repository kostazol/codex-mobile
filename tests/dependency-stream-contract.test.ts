import test from 'node:test';
import assert from 'node:assert/strict';
import { StatusFrames } from '#legacy-bff/codex/stream';

function frame(value: unknown): Buffer {
  const body = typeof value === 'string' ? Buffer.from(value) : Buffer.from(JSON.stringify(value));
  const header = Buffer.alloc(4); header.writeUInt32LE(body.length);
  return Buffer.concat([header, body]);
}
async function fragmented(decoder: StatusFrames, bytes: Buffer, chunk: number) {
  for (let offset = 0; offset < bytes.length; offset += chunk) await decoder.feed(bytes.subarray(offset, offset + chunk));
}
const plain = (value: unknown) => JSON.parse(JSON.stringify(value));

test('framed tokenizer preserves UTF-8 scalar types and adjacent messages at arbitrary byte splits', async () => {
  const unicode = 'Synthetic Ω Привет 漢字 🙂 𝄞 "quoted"\n\t\u0000';
  const values = [
    { type: 'response', requestId: 'one', resultType: 'success', result: { clientId: 'observer-🙂', ok: true, applied: false, interruptedTurnId: null,
      settings: { model: unicode, modelProvider: 'openai', reasoningEffort: 'high', resumeState: 'resumed', mode: 'default' } } },
    { type: 'response', requestId: 'two', resultType: 'success', result: { result: { turn: { id: 'turn-🙂', status: 'inProgress' }, turnId: 'turn-🙂' } } },
    { type: 'broadcast', method: 'thread-stream-state-changed', sourceClientId: 'owner', version: 11, params: { hostId: 'local', conversationId: 'synthetic', change: {
      type: 'snapshot', revision: 7, conversationState: { resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, turns: [{ turnId: 'turn-🙂', status: 'inProgress' }], requests: [] } } } },
  ];
  const bytes = Buffer.concat(values.map(frame));
  for (const chunk of [1, 2, 3, 7, 64, 65536]) {
    const output: unknown[] = [], decoder = new StatusFrames(value => output.push(value));
    await fragmented(decoder, bytes, chunk);
    assert.deepEqual(plain(output), values, `Changed framed values at byte split ${chunk}`);
    assert.ok(decoder.projectionPeakBytes > 0 && decoder.projectionPeakBytes < 4096);
  }
});

test('framed tokenizer keeps bounded source projection and rejects prototype fields without packing transcript text', async () => {
  const state = { ...JSON.parse('{"__proto__":{"polluted":true},"constructor":{"prototype":{"polluted":true}},"prototype":{"polluted":true}}'),
    resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, requests: [],
    turns: [{ turnId: 'turn-1', status: 'inProgress', items: [{ text: 'discarded-private-placeholder'.repeat(80000) }] }] };
  const input = { type: 'broadcast', method: 'thread-stream-state-changed', sourceClientId: 'owner', params: { hostId: 'local', conversationId: 'synthetic', change: { type: 'snapshot', revision: 2, conversationState: state } } };
  const output: any[] = [], decoder = new StatusFrames(value => output.push(value));
  await fragmented(decoder, frame(input), 65521);
  assert.equal(output.length, 1);
  assert.deepEqual(plain(output[0].params.change.conversationState), { resumeState: 'resumed', threadRuntimeStatus: { type: 'active' }, requests: [], turns: [{ turnId: 'turn-1', status: 'inProgress' }] });
  function checkObjects(value: unknown) {
    if (!value || typeof value !== 'object') return;
    if (!Array.isArray(value)) {
      assert.equal(Object.getPrototypeOf(value), null);
      for (const key of ['__proto__', 'constructor', 'prototype']) assert.equal(Object.hasOwn(value, key), false);
    }
    for (const child of Object.values(value)) checkObjects(child);
  }
  checkObjects(output[0]);
  assert.equal(Object.hasOwn(Object.prototype, 'polluted'), false);
  assert.ok(!JSON.stringify(output).includes('discarded-private-placeholder'));
  assert.ok(decoder.projectionPeakBytes > 0 && decoder.projectionPeakBytes < 4096);
});

test('framed tokenizer rejects malformed JSON and preserves header depth key scalar and projection budgets', async () => {
  async function refuses(bytes: Buffer, pattern?: RegExp) {
    const output: unknown[] = [], decoder = new StatusFrames(value => output.push(value));
    if (pattern) await assert.rejects(fragmented(decoder, bytes, 65521), pattern);
    else await assert.rejects(fragmented(decoder, bytes, 65521));
    assert.deepEqual(output, [], 'An incomplete or rejected frame must publish nothing');
  }
  await refuses(Buffer.alloc(4), /frame-budget/);
  const excessive = Buffer.alloc(4); excessive.writeUInt32LE(64 * 1024 * 1024 + 1);
  await refuses(excessive, /frame-budget/);
  for (const json of ['{"type":"response","result":', '{} trailing', '{"result":[1,}']) await refuses(frame(json));
  await refuses(frame('{"discarded":' + '['.repeat(130) + 'null' + ']'.repeat(130) + '}'), /nesting budget/);
  await refuses(frame({ ['k'.repeat(257)]: true }), /key budget/);
  await refuses(frame({ type: 'response', requestId: 's'.repeat(2049) }), /scalar budget/);
  await refuses(frame({ type: 'broadcast', params: { change: { conversationState: { turns: Array.from({ length: 2700 }, (_, index) => ({ turnId: `${index}-${'t'.repeat(200)}`, status: 'completed' })) } } } }), /projection budget/);
});

test('framed tokenizer retains exact rich pending claims while discarding unrelated claim contents', async () => {
  const removed = { message: { id: 'client-id', context: { cwd: 'C:\\synthetic', restoredPromptContext: 'Context Ω 🙂', imageAttachments: [
    { src: 'data:image/png;base64,' + 'YQ=='.repeat(300000), localPath: 'C:\\synthetic\\image.png' } ] } },
    serverSubmission: { id: 'queued-id', clientUserMessageId: 'client-id', input: [{ type: 'text', text: 'Source Ω Привет 漢字 🙂'.repeat(200) }, { type: 'text', text: '@C:\\synthetic\\file.txt' }],
      settings: { model: 'synthetic-model', reasoningEffort: 'high', mode: 'default' } } };
  const values = ['unsolicited', 'pending'].map(requestId => ({ type: 'response', requestId, method: 'thread-follower-remove-queued-message', resultType: 'success', result: { removed } }));
  const output: any[] = [], decoder = new StatusFrames(value => output.push(value), id => id === 'pending');
  await fragmented(decoder, Buffer.concat(values.map(frame)), 65521);
  assert.equal(output.length, 2);
  assert.equal(output[0].result.removed, undefined);
  assert.deepEqual(plain(output[1].result.removed), removed);
  assert.ok(decoder.projectionPeakBytes > 1024 * 1024 && decoder.projectionPeakBytes < 2 * 1024 * 1024);
});
