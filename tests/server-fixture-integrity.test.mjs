import assert from 'node:assert/strict';
import path from 'node:path';
import test from 'node:test';
import * as fixtures from '../scripts/server-fixtures.mjs';
import { observeLegacyQueueStorage } from '../scripts/server-core-queue-fixtures.mjs';

test('legacy queue collection requires a witnessed temporary-file rename to retry after a masked settlement', async () => {
  const home = path.resolve('synthetic-core-queue');
  const file = path.join(home, 'mobile-queue.json');
  const rename = { code: 'EPERM', syscall: 'rename', path: file + '.tmp', dest: file };
  const scenario = 'saved-send_saved_now-known';
  for (const [fields, retryable] of [
    [rename, true],
    [{ ...rename, dest: path.join(home, 'operations.json') }, false],
    [{ ...rename, code: 'ENOSPC' }, false],
    [{ ...rename, syscall: 'write' }, false],
  ]) {
    const failure = Object.assign(Error('Synthetic atomic replacement refusal.'), fields);
    const queue = { async commit() { throw failure; } };
    const verify = observeLegacyQueueStorage(queue, home);
    await assert.rejects(queue.commit({ rows: [] }), error => error === failure);
    // SharedQueue can mask the failure as a 504 after the callback ran. The
    // collector still verifies the original storage outcome before using it.
    assert.throws(() => verify(scenario, 1), error =>
      (error instanceof fixtures.LegacyFixtureGenerationError) === retryable &&
      error.diagnostic.scenario === scenario && error.diagnostic.index === 1 &&
      error.diagnostic.storageError.path === 'mobile-queue.json.tmp');
  }
  const outcome = Object.assign(Error('Synthetic delivery refusal.'), { status: 504, code: 'command_outcome_unknown' });
  const queue = { async commit() { throw outcome; } };
  const verify = observeLegacyQueueStorage(queue, home);
  await assert.rejects(queue.commit({ rows: [] }), error => error === outcome);
  assert.doesNotThrow(() => verify(scenario, 1));
});

test('only scripted journal refusals become expected corpus failures', () => {
  const refusal = { status: 422, code: 'command_rejected', message: 'Synthetic confirmed refusal.' };
  assert.doesNotThrow(() => fixtures.assertLegacyJournalFailure('commands', 41, refusal));
  assert.doesNotThrow(() => fixtures.assertLegacyJournalFailure('branches', 47,
    { status: 409, code: 'branch_unavailable', message: 'Synthetic pre-dispatch branch refusal.' }));
  assert.throws(() => fixtures.assertLegacyJournalFailure('commands', 37 * 41, refusal));
  assert.throws(() => fixtures.assertLegacyJournalFailure('branches', 18,
    { status: 409, code: 'branch_unavailable', message: 'Synthetic pre-dispatch branch refusal.' }));
  assert.throws(() => fixtures.assertLegacyJournalFailure('branches', 18,
    { status: 503, code: 'branch_storage_unavailable', message: 'Storage failed.' }), fixtures.LegacyFixtureGenerationError);
});

test('unexpected Push HTTP failures reject generation while unconfigured 501 remains a vector', () => {
  assert.doesNotThrow(() => fixtures.assertLegacyPushHttpResponse(false, 5, {}, 501, { error: 'push_unconfigured' }));
  for (const status of [500, 503, 507]) {
    assert.throws(() => fixtures.assertLegacyPushHttpResponse(true, 29, { route: '/confirm', bytes: 8192 }, status,
      { error: 'internal_error' }, [{ code: 'EPERM', syscall: 'rename' }]), error =>
      error instanceof fixtures.LegacyFixtureGenerationError && error.diagnostic.status === status &&
      error.diagnostic.errors[0].code === 'EPERM');
  }
  assert.throws(() => fixtures.assertLegacyPushHttpResponse(true, 5, {}, 501, { error: 'push_unconfigured' }),
    error => !(error instanceof fixtures.LegacyFixtureGenerationError));
});

test('fresh generation retains the failed corpus unchanged and returns only a complete replacement', async () => {
  const corpora = new Map(), retained = [], attempts = [];
  const result = await fixtures.retryLegacyFixtureGeneration({
    createDirectory: async () => { const id = 'corpus-' + corpora.size; corpora.set(id, { rows: [] }); return id; },
    generate: async directory => {
      attempts.push(directory); const corpus = corpora.get(directory);
      corpus.rows.push({ marker: directory, result: 'original' });
      if (attempts.length === 1) throw new fixtures.LegacyFixtureGenerationError('Synthetic write failed.', { code: 'EPERM' });
      corpus.complete = true;
    },
    retainFailure: async (directory, report) => retained.push({ directory, report, snapshot: structuredClone(corpora.get(directory)) }),
    onRetry: () => {},
  });
  assert.equal(result, 'corpus-1');
  assert.deepEqual(attempts, ['corpus-0', 'corpus-1']);
  assert.equal(retained.length, 1);
  assert.equal(retained[0].report.attempt, 1);
  assert.equal(retained[0].report.maximumAttempts, 3);
  assert.equal(retained[0].report.retryable, true);
  assert.equal(retained[0].report.diagnostic.code, 'EPERM');
  assert.deepEqual(corpora.get('corpus-0'), retained[0].snapshot);
  assert.equal(corpora.get(result).complete, true);
});

test('three classified failures retain all fresh corpora and never return a partial corpus', async () => {
  let created = 0; const retained = [], retried = [];
  await assert.rejects(fixtures.retryLegacyFixtureGeneration({
    createDirectory: async () => 'corpus-' + ++created,
    generate: async () => { throw new fixtures.LegacyFixtureGenerationError('Synthetic storage refusal.', { code: 'EBUSY' }); },
    retainFailure: async (directory, report) => retained.push({ directory, report }),
    onRetry: report => retried.push(report),
  }), /after 3 attempts/);
  assert.equal(created, 3);
  assert.deepEqual(retained.map(row => row.directory), ['corpus-1', 'corpus-2', 'corpus-3']);
  assert.equal(retried.length, 2);
  assert.deepEqual(retained.map(row => row.report.attempt), [1, 2, 3]);
});

test('a pinned oracle authorization write failure restarts collection in a fresh corpus', async () => {
  let created = 0;
  const retained = [];
  const result = await fixtures.retryLegacyFixtureGeneration({
    createDirectory: async () => 'corpus-' + ++created,
    generate: async directory => {
      if (directory === 'corpus-1') {
        throw Object.assign(Error('Synthetic authorization write failure.'), {
          status: 503, code: 'auth_storage_unavailable',
        });
      }
    },
    retainFailure: async (directory, report) => retained.push({ directory, report }),
  });
  assert.equal(result, 'corpus-2');
  assert.equal(retained.length, 1);
  assert.equal(retained[0].directory, 'corpus-1');
  assert.equal(retained[0].report.error.code, 'auth_storage_unavailable');
  assert.equal(retained[0].report.retryable, true);
});

test('unclassified generation failures are retained and fail immediately without retry', async () => {
  let created = 0; const retained = []; const original = Error('Synthetic contract assertion failed.');
  await assert.rejects(fixtures.retryLegacyFixtureGeneration({
    createDirectory: async () => 'corpus-' + ++created,
    generate: async () => { throw original; },
    retainFailure: async (directory, report) => retained.push({ directory, report }),
    onRetry: () => assert.fail('Unexpected retry.'),
  }), error => error === original);
  assert.equal(created, 1);
  assert.equal(retained.length, 1);
  assert.equal(retained[0].report.retryable, false);
});

test('failure to retain diagnostics stops generation before another attempt', async () => {
  let created = 0; const retentionError = Error('Synthetic diagnostic write failed.');
  await assert.rejects(fixtures.retryLegacyFixtureGeneration({
    createDirectory: async () => 'corpus-' + ++created,
    generate: async () => { throw new fixtures.LegacyFixtureGenerationError('Synthetic storage refusal.', { code: 'EBUSY' }); },
    retainFailure: async () => { throw retentionError; },
    onRetry: () => assert.fail('Unexpected retry without retained diagnostics.'),
  }), error => error === retentionError);
  assert.equal(created, 1);
});

test('raw error diagnostics retain bounded OS cause without payloads or full paths', () => {
  const diagnostic = fixtures.legacyFixtureErrorDiagnostic(Object.assign(Error('Synthetic failure.'), {
    code: 'EPERM', syscall: 'rename', path: 'C:\\synthetic\\branches.json.tmp', dest: 'C:\\synthetic\\branches.json',
    payload: 'must not be retained',
  }));
  assert.deepEqual(diagnostic, { name: 'Error', message: 'Synthetic failure.', code: 'EPERM', syscall: 'rename',
    path: 'branches.json.tmp', dest: 'branches.json' });
  assert.equal(fixtures.legacyFixtureErrorDiagnostic(Error('x'.repeat(1000))).message.length, 512);
});
