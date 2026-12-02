import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Ajv } from 'ajv';
import { timelinePageSchema } from '../contracts/schemas.js';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';

test('ordered timeline is authenticated, conditional, paged and account guarded without command side effects', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'mobile-timeline-'));
  const adapter = new MockCodex(), backend = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  let reads = 0; const original = adapter.events.bind(adapter);
  adapter.events = async (...args) => { reads++; return original(...args); };
  try {
    const url = '/v1/threads/chat-01/turns/chat-01-turn-35/events';
    assert.equal((await backend.app.inject(url)).statusCode, 401); assert.equal(reads, 0);
    const enrollment = await backend.auth.enrollment(), session = await backend.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), backend.identity());
    assert.equal(session.capabilities.timeline, true);
    const headers = { authorization: `Bearer ${session.accessToken}` };
    const response = await backend.app.inject({ url, headers }); assert.equal(response.statusCode, 200);
    const page = response.json(); assert.equal(new Ajv().validate(timelinePageSchema, page), true);
    const ids = page.events.map((event: any) => event.id);
    assert.ok(ids.indexOf('chat-01-timeline-before') < ids.indexOf('agent-design-started'));
    assert.ok(ids.indexOf('agent-design-started') < ids.indexOf('chat-01-timeline-after'));
    assert.equal(page.events.at(-1).message.text, 'Result 35: the example change is ready for review.');
    assert.ok(page.olderCursor); assert.equal(page.truncated, false);
    assert.equal((await backend.app.inject({ url, headers: { ...headers, 'if-none-match': response.headers.etag! } })).statusCode, 304);
    const earlier = await backend.app.inject({ url: `${url}?cursor=${encodeURIComponent(page.olderCursor)}`, headers });
    assert.equal(earlier.statusCode, 200); assert.equal(earlier.json().olderCursor, null);
    assert.ok(earlier.json().events.some((event: any) => event.id === 'chat-01-older-terminal'));
    const detail = await backend.app.inject({ url: '/v1/threads/chat-01/activity/detail?turnId=chat-01-turn-35&itemId=chat-01-older-terminal', headers });
    assert.equal(detail.json().output, 'Older synthetic command completed.');
    assert.equal((await backend.app.inject({ url: `/v1/threads/chat-01/turns/chat-01-turn-34/events?cursor=${encodeURIComponent(page.olderCursor)}`, headers })).statusCode, 400);
    assert.equal(adapter.sent.length, 0); assert.equal(adapter.stopped.length, 0);
    adapter.events = async (...args) => { const result = await original(...args); adapter.epoch = 'changed'; return result; };
    assert.equal((await backend.app.inject({ url, headers: { ...headers, 'if-none-match': response.headers.etag! } })).statusCode, 409);
  } finally { await backend.app.close(); assert.ok(directory.startsWith(path.join(os.tmpdir(), 'mobile-timeline-'))); await rm(directory, { recursive: true }); }
});
