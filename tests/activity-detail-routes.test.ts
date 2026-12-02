import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { activityDetailSchema } from '../contracts/schemas.js';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { RealCodex } from '#legacy-bff/codex/adapter';

test('activity detail is authenticated, explicit, bounded and account revalidated including 304', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-detail-'));
  const adapter = new MockCodex(), bff = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  let detailReads = 0; const original = adapter.activityDetail.bind(adapter);
  adapter.activityDetail = async (...args) => { detailReads++; return original(...args); };
  try {
    const url = '/v1/threads/chat-03/activity/detail?turnId=chat-03-turn-35&itemId=chat-03-terminal';
    assert.equal((await bff.app.inject(url)).statusCode, 401); assert.equal(detailReads, 0);
    const enrollment = await bff.auth.enrollment(), session = await bff.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), bff.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` };
    await bff.app.inject({ url: '/v1/threads/chat-03/activity', headers }); assert.equal(detailReads, 0);
    const result = await bff.app.inject({ url, headers }); assert.equal(result.statusCode, 200); assert.equal(detailReads, 1);
    assert.equal(new Ajv().validate(activityDetailSchema, result.json()), true);
    assert.equal(result.json().output, 'Synthetic files: README.md\nChecks passed.');
    assert.equal((await bff.app.inject({ url: url.replace('chat-03-terminal', 'unknown'), headers })).json().available, false);
    assert.equal((await bff.app.inject({ url: '/v1/threads/chat-03/activity/detail?itemId=missing-turn', headers })).statusCode, 400);
    assert.equal((await bff.app.inject({ url, headers: { ...headers, 'if-none-match': result.headers.etag! } })).statusCode, 304);
    adapter.activityDetail = async (...args) => { const value = await original(...args); adapter.epoch = 'other-account'; return value; };
    assert.equal((await bff.app.inject({ url, headers: { ...headers, 'if-none-match': result.headers.etag! } })).statusCode, 409);
  } finally { await bff.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-detail-'))); await rm(directory, { recursive: true }); }
});

test('native detail reads only the exact explicit turn item without resuming or crawling history', async () => {
  const adapter = new RealCodex('unused'), reads: any[] = [];
  adapter.rpc.start = async () => {}; adapter.status.connect = async () => {};
  adapter.rpc.request = async (method, params: any) => { reads.push({ method, params }); return { data: params.itemIds?.[0] === 'missing' ? [] : [{ turnId: 'turn', item: { id: 'tool', type: 'commandExecution', command: 'synthetic-test', aggregatedOutput: 'done', exitCode: 0, status: 'completed' } }] }; };
  try {
    const result = await adapter.activityDetail('thread', 'turn', 'tool'); assert.equal(result.available, true); assert.equal(result.output, 'done');
    assert.deepEqual(reads, [{ method: 'thread/items/read', params: { threadId: 'thread', turnId: 'turn', itemIds: ['tool'] } }]);
    assert.equal((await adapter.activityDetail('thread', 'turn', 'missing')).available, false);
  } finally { await adapter.close(); }
});
