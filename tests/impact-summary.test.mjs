import assert from 'node:assert/strict';
import test from 'node:test';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { fixture, put } from './impact-fixture.mjs';
import { summarizeExecution, summaryCommand } from '../scripts/impact-summary.mjs';
import { hash } from '../scripts/impact-util.mjs';

const now = Date.parse('2026-03-10T12:00:00Z');
const attempt = '0afd5ba4-b311-4774-913a-f21b10d33e57';
const plan = { id: hash('plan'), sourceSha256: hash('source'), producer: 'a'.repeat(40) };
const running = { schema: 2, attempt, planId: plan.id, state: 'running', passed: false };
const actions = [{ stage: 'specs', state: 'reused' }, { stage: 'security', state: 'executed' }];
const complete = {
  ...running, plan, state: 'complete', passed: true, functionalPassed: true,
  options: { ci: false, functionalOnly: false }, actions, pendingManual: [],
};
const bytes = value => Buffer.from(JSON.stringify(value));

function admission(executionBytes) {
  return {
    schema: 1, kind: 'impact-admission', passed: true, executionSchema: 2,
    executionSha256: hash(executionBytes), planId: plan.id,
    producer: plan.producer, sourceSha256: plan.sourceSha256,
    security: { validUntil: new Date(now + 1000).toISOString() },
  };
}

test('a fresh admission summarizes stage counts without including test records', () => {
  const records = Array.from({ length: 1000 }, (_, i) => ({ id: 'private-test-' + i, status: 'passed' }));
  const execution = bytes({ ...complete, proofs: [{ stage: 'specs', collection: { records } }] });
  const result = summarizeExecution(execution, { ...admission(execution), collection: { records } }, now);
  assert.equal(result.status, 'passed');
  assert.equal(result.executed, 1);
  assert.equal(result.reused, 1);
  assert.deepEqual(result.pending, []);
  assert.doesNotMatch(JSON.stringify(result), /private-test/);
  assert.ok(bytes(result).length < 1024);
});

test('a completed run requires admission for the exact bytes, plan, source and producer', () => {
  const execution = bytes(complete);
  const approved = admission(execution);
  assert.equal(summarizeExecution(execution, null, now).status, 'incomplete');
  assert.equal(summarizeExecution(Buffer.concat([execution, Buffer.from('\n')]), approved, now).status, 'incomplete');
  for (const [field, value] of Object.entries({
    schema: 2, kind: 'other', executionSchema: 1, passed: 1, planId: hash('other plan'),
    producer: 'b'.repeat(40), sourceSha256: hash('other source'),
  })) {
    assert.notEqual(summarizeExecution(execution, { ...approved, [field]: value }, now).status, 'passed', field);
  }
  assert.equal(summarizeExecution(execution, approved, now + 1000).status, 'expired');
  assert.notEqual(summarizeExecution(execution, { ...approved, security: { validUntil: 'invalid' } }, now).status, 'passed');
});

test('even a matching admission cannot promote an ineligible execution', () => {
  for (const override of [
    { schema: 1 }, { state: 'incomplete' }, { passed: 1 }, { functionalPassed: 1 },
    { pendingManual: ['live-fcm'] }, { options: { functionalOnly: true } }, { options: { offline: true } },
  ]) {
    const execution = bytes({ ...complete, ...override });
    assert.notEqual(summarizeExecution(execution, admission(execution), now).status, 'passed', JSON.stringify(override));
  }
});

test('running, manual and intentionally deferred checks retain their distinct statuses', () => {
  assert.equal(summarizeExecution(bytes(running), null, now).status, 'running');
  const partial = { ...complete, passed: false, state: 'incomplete', pendingManual: ['live-fcm'] };
  assert.equal(summarizeExecution(bytes(partial), null, now).status, 'incomplete');
  for (const offline of [false, true]) {
    const pendingManual = offline ? ['live-fcm', 'security'] : ['security'];
    const execution = bytes({
      ...partial, options: { functionalOnly: true, offline }, pendingManual, actions: [actions[0]],
    });
    const result = summarizeExecution(execution, null, now);
    assert.equal(result.status, 'functional');
    assert.deepEqual(result.pending, pendingManual);
    assert.equal(result.executed, 0);
    assert.equal(result.reused, 1);
  }
});

test('failed attempts list each safe stage once and omit errors, paths and logs', () => {
  const error = 'private-input\n' + 'raw log'.repeat(5000);
  const failed = { ...running, state: 'failed', stage: 'node-csharp', error, rawFailure: { file: 'private-input.log' } };
  const batchFailures = [{ stage: failed.stage, error }, { stage: 'jvm-lint', error }, { stage: '../private-input' }];
  const result = summarizeExecution(bytes({ ...failed, batchFailures }), null, now);
  assert.equal(result.status, 'failed');
  assert.equal(result.attempt, attempt);
  assert.deepEqual(result.failedStages, ['node-csharp', 'jvm-lint']);
  assert.doesNotMatch(JSON.stringify(result), /private-input|raw log/);
  assert.ok(bytes(result).length < 1024);
});

test('a quiet worker failing before a new attempt cannot return the last green receipt', () => fixture(async root => {
  const dir = '.local/impact-validation';
  await put(root, dir + '/execution.json', bytes(complete));
  await put(root, dir + '/admission.json', bytes(admission(bytes(complete))));
  const { report, exitCode } = await summaryCommand(root, 'run', { base: 'refs/heads/nonexistent', modules: [] });
  assert.equal(exitCode, 1);
  assert.equal(report.status, 'failed');
  assert.equal(report.attempt, undefined);
  assert.match(report.log, /^\.local\/impact-validation\/runner-[0-9a-f-]+\.log$/);
  assert.match(await readFile(path.join(root, report.log), 'utf8'), /Git inspection failed/);
  assert.deepEqual(await readFile(path.join(root, dir, 'execution.json')), bytes(complete));
}));

test('a compact plan retains the complete selection and status reports only real failure logs', () => fixture(async root => {
  await put(root, 'docs/change.md', 'test');
  const { report } = await summaryCommand(root, 'plan', { modules: [] });
  const plan = JSON.parse(await readFile(path.join(root, report.details), 'utf8'));
  assert.ok(plan.changed.includes('docs/change.md'));
  assert.equal(report.changed, plan.changed.length);
  assert.deepEqual(report.modules, plan.modules);
  assert.equal(report.inputs, undefined);
  const dir = '.local/impact-validation';
  await put(root, dir + '/execution.json', bytes(running));
  const status = async () => (await summaryCommand(root, 'status', {})).report;
  assert.equal((await status()).status, 'interrupted');
  await put(root, dir + '/execution.json', bytes({ ...running, state: 'failed', stage: 'server',
    batchFailures: [{ stage: 'jvm-lint' }, { stage: 'server' }] }));
  const log = dir + '/runs/' + attempt + '/server.log';
  await put(root, log, 'private log');
  const failure = await status();
  assert.deepEqual(failure.failedStages, ['server', 'jvm-lint']);
  assert.deepEqual(failure.logs, [log]);
  assert.doesNotMatch(JSON.stringify(failure), /private log/);
}));
