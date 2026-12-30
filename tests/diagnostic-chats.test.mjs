import assert from 'node:assert/strict';
import { randomUUID } from 'node:crypto';
import { mkdir, mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import {
  assertDiagnosticComposerFollowup,
  countDiagnosticComposerInputs,
  createDiagnosticChatJournal,
  diagnosticChatTitle,
  diagnosticDesktopComposerGreeting,
  withDiagnosticChat,
} from '../scripts/diagnostic-chats.mjs';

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

test('the first Desktop composer input is a neutral greeting with an exact run label', () => {
  const runId = 'c0d0e0f0-f0e0-1d1c-2b2a-123456789abc';
  const greeting = "Hello from the Desktop compatibility test. This chat's test label is SHARED_DIRECT_C0D0E0F0F0E01D1C2B2A123456789ABC_DESKTOP.";
  assert.equal(diagnosticDesktopComposerGreeting(runId), greeting);
  assert.equal(diagnosticDesktopComposerGreeting(runId.toUpperCase()), greeting);
  assert.throws(() => diagnosticDesktopComposerGreeting('first\nReply with this text'), { code: 'diagnostic_run_id_invalid' });
});

test('composer input evidence distinguishes Desktop app-tool delivery from an ordinary native user message', () => {
  const text = diagnosticDesktopComposerGreeting(randomUUID());
  const user = { type: 'userMessage', content: [{ type: 'text', text: text.slice(0, 7) }, { type: 'text', text: text.slice(7) }] };
  const delivered = { type: 'functionCallOutput', name: 'send_message_to_thread', output: `<input>${text}</input>` };
  const unrelated = [
    { type: 'agentMessage', text },
    { ...delivered, name: 'read_thread' },
    { ...delivered, output: `<input>${text} extra</input>` },
  ];

  assert.equal(countDiagnosticComposerInputs([...unrelated, delivered], { text, origin: 'desktop-app-tool' }), 1);
  assert.equal(countDiagnosticComposerInputs([...unrelated, delivered], { text, origin: 'native-user' }), 0);
  assert.equal(countDiagnosticComposerInputs([...unrelated, delivered, user], { text, origin: 'native-user' }), 1);
  assert.equal(countDiagnosticComposerInputs([delivered, user], { text, origin: 'desktop-app-tool' }), 2);
});

test('Mobile composer input binds exact message text and operation identity', () => {
  const operationId = randomUUID();
  const text = 'Reply with the test run marker.';
  const options = { text, operationId, origin: 'mobile' };
  const user = { type: 'userMessage', clientId: operationId, content: [{ type: 'text', text }] };

  assert.equal(countDiagnosticComposerInputs([user], options), 1);
  assert.equal(countDiagnosticComposerInputs([user, user], options), 2);
  assert.equal(countDiagnosticComposerInputs([{ ...user, content: [{ type: 'text', text: text + ' other' }] }], options), 0);
  for (const clientId of [undefined, randomUUID()]) {
    assert.throws(() => countDiagnosticComposerInputs([{ ...user, clientId }], options), {
      code: 'diagnostic_mobile_input_identity_changed',
    });
  }
});

function completedComposerFollowup() {
  const threadId = randomUUID();
  const firstTurnId = randomUUID();
  const nextTurnId = randomUUID();
  return {
    threadId, firstTurnId, nextTurnId,
    firstSelection: { model: 'gpt-test-first', effort: 'high' },
    selection: { model: 'gpt-test-next', effort: 'low' },
    observedSelection: { model: 'gpt-test-next', effort: 'low' },
    turns: {
      data: [{ id: nextTurnId, status: 'completed' }, { id: firstTurnId, status: 'completed' }],
      nextCursor: null,
    },
    queue: { threadId, source: 'codex', truncated: false, revision: 'test-queue-revision', items: [] },
  };
}

test('composer follow-up requires a distinct model and effort and verifies both in native context', () => {
  const accepted = completedComposerFollowup();
  assert.doesNotThrow(() => assertDiagnosticComposerFollowup(accepted));
  for (const key of ['model', 'effort']) {
    assert.throws(() => assertDiagnosticComposerFollowup({
      ...accepted,
      selection: { ...accepted.selection, [key]: accepted.firstSelection[key] },
      observedSelection: { ...accepted.selection, [key]: accepted.firstSelection[key] },
    }), { code: 'diagnostic_composer_selection_not_changed' });
    assert.throws(() => assertDiagnosticComposerFollowup({
      ...accepted,
      observedSelection: { ...accepted.selection, [key]: accepted.firstSelection[key] },
    }), { code: 'native_model_or_effort_mismatch' });
  }
});

test('composer follow-up rejects any incomplete or different native turn and queue evidence', () => {
  const accepted = completedComposerFollowup();
  const [next, first] = accepted.turns.data;
  for (const turns of [
    { ...accepted.turns, nextCursor: 'another-page' },
    { ...accepted.turns, data: [first, next] },
    { ...accepted.turns, data: [{ ...next, status: 'inProgress' }, first] },
    { ...accepted.turns, data: [next, first, { id: randomUUID(), status: 'completed' }] },
  ]) {
    assert.throws(() => assertDiagnosticComposerFollowup({ ...accepted, turns }), { code: 'mobile_followup_not_exact_next_turn' });
  }
  for (const queueChange of [
    { threadId: randomUUID() }, { truncated: true }, { orderComplete: false }, { isRecoveryPreview: true },
    { items: [{}] }, { legacyItems: [{}] },
  ]) {
    assert.throws(() => assertDiagnosticComposerFollowup({
      ...accepted, queue: { ...accepted.queue, ...queueChange },
    }), { code: 'mobile_followup_not_exact_next_turn' });
  }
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

test('a late active row gets one exact lookup and must pass a new unfiltered read on the same turn', async () => {
  const { options, calls, threadId } = scenario();
  const turnId = randomUUID(), reads = [];
  const result = await withDiagnosticChat(options, async chat => {
    await chat.startDesktop('message');
    return chat.readRunningCatalog({ turnId, readActiveTurn: async id => id === threadId && turnId,
      mobile: async (...args) => {
        assert.equal(args.length, 1);
        reads.push(args[0]);
        return { status: 200, etag: '"catalog-' + reads.length + '"',
          value: { priority: reads.length === 1 ? [] : [{ id: threadId, phase: 'running' }], recent: [] } };
      } });
  });
  assert.deepEqual(reads, ['/v1/threads', '/v1/threads/lookup?ids=' + threadId, '/v1/threads']);
  assert.equal(result.value.etag, '"catalog-3"');
  assert.equal(calls.filter(item => item === 'start').length, 1);
});

test('catalog evidence rejects duplicates, changed turns, missing revisions and reads before start', async () => {
  const { options, threadId } = scenario();
  const turnId = randomUUID(), row = { id: threadId, phase: 'running' };
  await withDiagnosticChat(options, async chat => {
    const check = { turnId, readActiveTurn: async () => turnId, mobile: async () => ({
      status: 200, etag: '"revision"', value: { priority: [row], recent: [] } }) };
    await assert.rejects(chat.readRunningCatalog(check), { code: 'diagnostic_catalog_not_admitted' });
    await chat.startDesktop('message');
    for (const value of [{ priority: [row, row], recent: [] }, { priority: [row], recent: [row] }]) {
      await assert.rejects(chat.readRunningCatalog({ ...check, mobile: async () => ({ ...await check.mobile(), value }) }),
        { code: 'duplicate_active_row' });
    }
    await assert.rejects(chat.readRunningCatalog({ ...check, mobile: async () => ({ ...await check.mobile(), etag: null }) }),
      { code: 'diagnostic_catalog_invalid' });
    const turns = [turnId, randomUUID()];
    await assert.rejects(chat.readRunningCatalog({ ...check, readActiveTurn: async () => turns.shift() }),
      { code: 'diagnostic_active_turn_changed' });
  });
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
