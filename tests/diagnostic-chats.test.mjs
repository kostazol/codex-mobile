import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdir, mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { createDiagnosticChatJournal, diagnosticChatTitle, withDiagnosticChat } from '../scripts/diagnostic-chats.mjs';

function scenario(overrides = {}) {
  const calls = [], records = [], runId = randomUUID(), ownerThreadId = randomUUID(), threadId = randomUUID();
  let title;
  const options = { runId, ownerThreadId, purpose: 'queue', createdAt: '2026-11-15T06:00:00.000Z',
    journal: {
      async begin(receipt) { calls.push('intent'); records.push(receipt); },
      async record(receipt) { calls.push('persist:' + receipt.phase); records.push(receipt); },
      async close() { calls.push('close'); },
    },
    adapters: {
      async createIdle({ operationId }) {
        calls.push('create'); return { threadId, operationId, created: true, idle: true, empty: true };
      },
      async registerQuiet(input) { calls.push('quiet'); return { ...input, registered: true }; },
      async rename(input) { calls.push('rename'); title = input.title; },
      async readTitle() { calls.push('title'); return title; },
      async startDesktop() { calls.push('start'); return { acknowledged: true }; },
      async readState() { calls.push('state'); return { idle: true, queueComplete: true, queueCount: 0 }; },
      async archive() { calls.push('archive'); },
      async isArchived() { calls.push('archived'); return true; },
      ...overrides,
    } };
  return { options, calls, records, threadId };
}

test('diagnostic names carry the UTC date, purpose and bounded run identity', () => {
  assert.equal(diagnosticChatTitle({ runId: '12345678-1234-1234-1234-123456789012', purpose: 'queue',
    createdAt: '2026-11-15T06:00:00.000Z' }), 'TEST 2026-11-15 — queue — 12345678');
  assert.throws(() => diagnosticChatTitle({ runId: randomUUID(), purpose: 'queue\nprivate', createdAt: 'invalid' }));
  assert.throws(() => diagnosticChatTitle({ runId: randomUUID(), purpose: 'Я'.repeat(80),
    createdAt: '2026-11-15T06:00:00.000Z' }), { code: 'diagnostic_title_oversized' });
});

test('an owned idle chat is persisted, muted and named before any Desktop turn and archived after checking', async () => {
  const { options, calls, records, threadId } = scenario();
  const result = await withDiagnosticChat(options, async chat => {
    assert.equal(chat.threadId, threadId); await chat.startDesktop({ prompt: 'private diagnostic prompt' }); return 'proof';
  });
  assert.equal(result.value, 'proof'); assert.equal(result.receipt.cleanup.state, 'archived');
  for (const [before, after] of [['intent', 'create'], ['persist:create-attempted', 'create'],
    ['persist:created', 'quiet'], ['quiet', 'rename'], ['title', 'start'], ['state', 'archive'], ['archive', 'archived']])
    assert.ok(calls.indexOf(before) < calls.indexOf(after), `${before} precedes ${after}`);
  assert.ok(records.some(row => row.threadId === threadId && row.phase === 'created'));
  assert.ok(!JSON.stringify(records).includes('private diagnostic prompt'));
});

test('quiet registration refusal prevents all turns but still cleans up the confirmed idle creation', async () => {
  const { options, calls } = scenario({ async registerQuiet() { return { registered: false }; } });
  await assert.rejects(withDiagnosticChat(options, async chat => chat.startDesktop('message')), error => {
    assert.equal(error.code, 'diagnostic_quiet_not_confirmed');
    assert.equal(error.diagnosticReceipt.cleanup.state, 'archived'); return true;
  });
  assert.ok(!calls.includes('start')); assert.ok(!calls.includes('rename')); assert.equal(calls.filter(call => call === 'archive').length, 1);
});

test('a lost creation acknowledgement is recorded and never followed by another creation or archive', async () => {
  const { options, calls } = scenario({ async createIdle() { calls.push('create'); throw Error('secret server response'); } });
  await assert.rejects(withDiagnosticChat(options, () => assert.fail()), error => {
    assert.equal(error.diagnosticReceipt.cleanup.code, 'creation_not_confirmed');
    assert.ok(!JSON.stringify(error.diagnosticReceipt).includes('secret server response')); return true;
  });
  assert.equal(calls.filter(call => call === 'create').length, 1); assert.ok(!calls.includes('archive'));
});

test('a protected user chat in a bad creation reply is never renamed, muted or archived', async () => {
  const { options, calls } = scenario();
  options.adapters.createIdle = async ({ operationId }) => ({ threadId: options.ownerThreadId,
    operationId, created: true, idle: true, empty: true });
  await assert.rejects(withDiagnosticChat(options, () => assert.fail()), { code: 'diagnostic_creation_not_confirmed' });
  assert.ok(!calls.includes('quiet')); assert.ok(!calls.includes('rename')); assert.ok(!calls.includes('archive'));
});

test('callback failure retains its bounded cause and still archives a finished test chat', async () => {
  const { options, calls } = scenario();
  await assert.rejects(withDiagnosticChat(options, () => { throw Object.assign(Error('private'), { code: 'fifo_failed' }); }), error => {
    assert.equal(error.code, 'fifo_failed'); assert.equal(error.diagnosticReceipt.cleanup.state, 'archived'); return true;
  });
  assert.equal(calls.filter(call => call === 'archive').length, 1);
});

for (const state of [{ idle: false, queueComplete: true, queueCount: 0 }, { idle: true, queueComplete: false, queueCount: 0 },
  { idle: true, queueComplete: true, queueCount: 1 }])
  test(`cleanup defers rather than interrupting active or incomplete work: ${JSON.stringify(state)}`, async () => {
    const { options, calls } = scenario({ async readState() { return state; } });
    await assert.rejects(withDiagnosticChat(options, () => 'checked'), { code: 'diagnostic_cleanup_deferred' });
    assert.ok(!calls.includes('archive'));
  });

test('a lost start acknowledgement fences further starts and defers archive even when an idle read is available', async () => {
  const { options, calls } = scenario({ async startDesktop() { calls.push('start'); throw Error('lost acknowledgement'); } });
  await assert.rejects(withDiagnosticChat(options, async chat => {
    await assert.rejects(chat.startDesktop('first'));
    await assert.rejects(chat.startDesktop('second'), { code: 'diagnostic_start_not_admitted' });
  }), error => { assert.equal(error.diagnosticReceipt.cleanup.code, 'delivery_uncertain'); return true; });
  assert.equal(calls.filter(call => call === 'start').length, 1); assert.ok(!calls.includes('archive'));
});

test('a retained callback cannot start another turn after the test and its cleanup ended', async () => {
  const { options, calls } = scenario(); let retained;
  await withDiagnosticChat(options, chat => { retained = chat; });
  await assert.rejects(retained.startDesktop('late'), { code: 'diagnostic_start_not_admitted' });
  assert.ok(!calls.includes('start'));
});

test('an unknown native start records the actual executor and preserves the same delivery fence', async () => {
  const { options, calls } = scenario({ async startTurn() { calls.push('native-start'); throw Error('lost native acknowledgement'); } });
  await assert.rejects(withDiagnosticChat(options, async chat => {
    await assert.rejects(chat.startTurn('native prompt'));
    await assert.rejects(chat.startDesktop('fallback'), { code: 'diagnostic_start_not_admitted' });
  }), error => {
    assert.equal(error.diagnosticReceipt.starts[0].executor, 'native');
    assert.equal(error.diagnosticReceipt.starts[0].acknowledged, false);
    assert.equal(error.diagnosticReceipt.cleanup.code, 'delivery_uncertain'); return true;
  });
  assert.equal(calls.filter(call => call === 'native-start').length, 1);
  assert.ok(!calls.includes('start')); assert.ok(!calls.includes('archive'));
});

test('an unawaited start settles before cleanup checks for active work', async () => {
  let release, started;
  const pending = new Promise(resolve => { release = resolve; });
  const entered = new Promise(resolve => { started = resolve; });
  const { options, calls } = scenario({ async startDesktop() { calls.push('start'); started(); await pending; return { acknowledged: true }; },
    async readState() { calls.push('state'); return { idle: false, queueComplete: true, queueCount: 0 }; } });
  const run = withDiagnosticChat(options, chat => { void chat.startDesktop('base'); });
  await entered; assert.ok(!calls.includes('state')); release();
  await assert.rejects(run, { code: 'diagnostic_cleanup_deferred' }); assert.ok(!calls.includes('archive'));
});

test('archive timeout is reconciled by readback without replaying its mutation', async () => {
  const { options, calls } = scenario({ async archive() { calls.push('archive'); throw Error('lost acknowledgement'); } });
  const { receipt } = await withDiagnosticChat(options, () => 'checked');
  assert.equal(receipt.cleanup.state, 'archived'); assert.equal(calls.filter(call => call === 'archive').length, 1);
});

test('an unconfirmed archive remains deferred and is never silently called complete', async () => {
  const { options, calls } = scenario({ async isArchived() { return false; } });
  await assert.rejects(withDiagnosticChat(options, () => 'checked'), error => {
    assert.equal(error.diagnosticReceipt.cleanup.code, 'archive_outcome_unknown'); return true;
  });
  assert.equal(calls.filter(call => call === 'archive').length, 1);
});

test('an isolated Push check still registers production silence and verifies its exact synthetic target before starting', async () => {
  const { options, calls } = scenario({ async admitIsolatedPush(input) { calls.push('isolated'); return { ...input, isolated: true,
    productionPairing: false, pairedDeviceIds: [input.deviceId], registeredThreadId: input.threadId }; } });
  options.mode = 'isolated-push'; options.isolatedPush = { deviceId: randomUUID(), serverId: randomUUID() };
  await withDiagnosticChat(options, chat => chat.startDesktop('prompt'));
  assert.ok(calls.indexOf('quiet') < calls.indexOf('isolated')); assert.ok(calls.indexOf('isolated') < calls.indexOf('start'));
});

test('a production pairing cannot be admitted as the isolated Push target', async () => {
  const { options, calls } = scenario({ async admitIsolatedPush(input) { return { ...input, isolated: true, productionPairing: true }; } });
  options.mode = 'isolated-push'; options.isolatedPush = { deviceId: randomUUID(), serverId: randomUUID() };
  await assert.rejects(withDiagnosticChat(options, chat => chat.startDesktop('prompt')), { code: 'diagnostic_isolated_push_not_confirmed' });
  assert.ok(!calls.includes('start')); assert.ok(calls.includes('archive'));
});

test('an isolated Push host with any additional paired recipient is rejected before a turn', async () => {
  const { options, calls } = scenario({ async admitIsolatedPush(input) { return { ...input, isolated: true,
    productionPairing: false, pairedDeviceIds: [input.deviceId, randomUUID()], registeredThreadId: input.threadId }; } });
  options.mode = 'isolated-push'; options.isolatedPush = { deviceId: randomUUID(), serverId: randomUUID() };
  await assert.rejects(withDiagnosticChat(options, chat => chat.startDesktop('prompt')), { code: 'diagnostic_isolated_push_not_confirmed' });
  assert.ok(!calls.includes('start'));
});

test('the durable journal owns an exclusive run file, preserves ordered metadata and refuses recreation', async t => {
  const directory = await mkdtemp(path.join(tmpdir(), 'codex-diagnostic-journal-'));
  t.after(async () => { assert.equal(path.dirname(directory), path.resolve(tmpdir())); await rm(directory, { recursive: true, force: true }); });
  await mkdir(path.join(directory, 'runs')); const file = path.join(directory, 'runs', 'test.jsonl');
  const { options } = scenario(); options.journal = await createDiagnosticChatJournal(file);
  const { receipt } = await withDiagnosticChat(options, () => 'checked');
  const rows = (await readFile(file, 'utf8')).trim().split('\n').map(line => JSON.parse(line));
  assert.equal(rows[0].phase, 'intent'); assert.equal(rows.at(-1).cleanup.state, 'archived');
  assert.ok(rows.every((row, index) => row.sequence === index + 1 && row.runId === receipt.runId && row.ownerId === receipt.ownerId));
  await assert.rejects(createDiagnosticChatJournal(file), { code: 'EEXIST' });
});
