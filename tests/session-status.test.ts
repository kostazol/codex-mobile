import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { StatusFrames } from '#legacy-bff/codex/stream';
import { patchStatus } from '#legacy-bff/codex/ipc';
import { MockCodex } from '#legacy-bff/mock';
import { createBff } from '#legacy-bff/server';
import { projectContext, projectLimits } from '#legacy-bff/codex/usage';
import { RealCodex } from '#legacy-bff/codex/adapter';
import { Ajv } from 'ajv';
import { sessionStatusSchema } from '../contracts/schemas.js';

test('Desktop context observation preserves only current-window counters through snapshots and patches', async () => {
  const output: any[] = [], frames = new StatusFrames(value => output.push(value));
  const original = { type: 'broadcast', method: 'thread-stream-state-changed', version: 11, params: { hostId: 'local', conversationId: 'chat', change: { type: 'snapshot', revision: 1, conversationState: { latestTokenUsageInfo: { modelContextWindow: 200000, last: { totalTokens: 50000, secret: 'private-body' }, total: { totalTokens: 9999999 }, transcript: 'private-body' } } } } };
  const body = Buffer.from(JSON.stringify(original)), header = Buffer.alloc(4); header.writeUInt32LE(body.length); await frames.feed(Buffer.concat([header, body]));
  const projected = output[0].params.change.conversationState;
  assert.equal(projected.latestTokenUsageInfo?.last?.totalTokens, 50000);
  assert.ok(!JSON.stringify(projected).includes('private-body')); assert.equal(projected.latestTokenUsageInfo.total, undefined);
  const patchFrame = { ...original, params: { ...original.params, change: { type: 'patches', revision: 2, baseRevision: 1, patches: [{ op: 'replace', path: ['latestTokenUsageInfo', 'last'], value: { totalTokens: 60000, secret: 'private-body' } }] } } };
  const patchBytes = Buffer.from(JSON.stringify(patchFrame)), patchHeader = Buffer.alloc(4); patchHeader.writeUInt32LE(patchBytes.length); await frames.feed(Buffer.concat([patchHeader, patchBytes]));
  const streamed = patchStatus(projected, output[1].params.change.patches); assert.equal(streamed.latestTokenUsageInfo.last.totalTokens, 60000); assert.ok(!JSON.stringify(streamed).includes('private-body'));
  const changed = patchStatus(projected, [{ op: 'replace', path: ['latestTokenUsageInfo', 'last'], value: { totalTokens: 60000, secret: 'private-body' } }]);
  assert.equal(changed.latestTokenUsageInfo.last.totalTokens, 60000); assert.ok(!JSON.stringify(changed).includes('private-body'));
});

test('status is an authenticated read and opening it never sends, resumes or changes a conversation', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-status-'));
  const adapter = new MockCodex(false), bff = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enrollment = await bff.auth.enrollment(), session = await bff.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), bff.identity());
    const url = '/v1/threads/chat-03/status';
    assert.equal((await bff.app.inject({ method: 'GET', url })).statusCode, 401);
    const reply = await bff.app.inject({ method: 'GET', url, headers: { authorization: `Bearer ${session.accessToken}` } });
    assert.equal(reply.statusCode, 200); assert.equal(reply.json().threadId, 'chat-03'); assert.equal(adapter.sent.length, 0);
    assert.equal(reply.json().context.usedPercent, 25); assert.equal(reply.json().limits[0].primary.remainingPercent, 63);
    const validator = new Ajv({ strict: false }); assert.equal(validator.validate(sessionStatusSchema, reply.json()), true, JSON.stringify(validator.errors));
    assert.equal(reply.headers['cache-control'], 'no-store');
  } finally { await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.join(os.tmpdir(), 'codex-status-'))); await rm(directory, { recursive: true, force: true }); }
});

test('context uses the latest model measurement, tracks compaction and never guesses an absent window', () => {
  const value = { modelContextWindow: 200000, last: { totalTokens: 50000 }, total: { totalTokens: 9000000 } };
  assert.equal(projectContext(value).usedPercent, 25); assert.equal(projectContext(value).remainingTokens, 150000);
  assert.equal(projectContext({ ...value, last: { totalTokens: 10000 } }).usedPercent, 5);
  assert.equal(projectContext({ ...value, last: { totalTokens: 300000 } }).usedPercent, 100);
  assert.equal(projectContext(null).usedPercent, null);
  assert.equal(projectContext({ last: { totalTokens: 12 } }).contextWindow, null);
  assert.equal(projectContext({ ...value, last: { totalTokens: -1 } }).usedPercent, null);
});

test('account limits preserve all reported periods, reset units and exhaustion without inventing recovery', () => {
  const response = projectLimits({ rateLimitsByLimitId: {
    extra: { primary: { usedPercent: 10 }, secondary: null },
    codex: { primary: { usedPercent: 37, windowDurationMins: 300, resetsAt: 1800000000 }, secondary: { usedPercent: 110, windowDurationMins: 10080, resetsAt: 1 } },
  } });
  assert.equal(response.limits[0]!.primary!.remainingPercent, 63);
  assert.equal(response.limits[0]!.primary!.resetsAt, 1800000000000);
  assert.equal(response.limits[0]!.secondary!.remainingPercent, 0); // A passed reset time alone is not recovery.
  assert.equal(response.limits[1]!.secondary, null);
  assert.deepEqual(projectLimits({ rateLimits: { primary: { usedPercent: -1 } } }).limits, []);
  assert.ok(projectLimits(null).limitsUnavailableReason);
});

test('unavailable or mismatched account quota preserves independent context and never acquires a writer', async () => {
  const adapter = new RealCodex('unused'); (adapter as any).ready = Promise.resolve(); (adapter as any).usageAccountId = 'current';
  (adapter as any).status.tokenUsage = async () => ({ modelContextWindow: 200000, last: { totalTokens: 50000 } });
  const methods: string[] = [];
  adapter.rpc.request = async method => { methods.push(method); if (method === 'thread/read') return { thread: { id: 'chat' } }; return { accountId: 'different', rateLimits: { primary: { usedPercent: 0 } } }; };
  const page = await adapter.sessionStatus('chat'); assert.equal(page.context.usedPercent, 25); assert.deepEqual(page.limits, []); assert.ok(page.limitsUnavailableReason);
  assert.deepEqual(methods.sort(), ['account/rateLimits/read', 'thread/read']);
  adapter.rpc.request = async method => method === 'thread/read' ? { thread: { id: 'chat' } } : null;
  const unavailable = await adapter.sessionStatus('chat'); assert.equal(unavailable.context.usedPercent, 25); assert.deepEqual(unavailable.limits, []); assert.ok(unavailable.limitsUnavailableReason);
  await adapter.close();
});
