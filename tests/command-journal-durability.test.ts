import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdir, mkdtemp, readFile, rm, rmdir } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { CommandJournal } from '#legacy-bff/composer';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
import { writePrivateFile } from '#legacy-bff/private-file';
import type { MessageRequest, Session } from '../contracts/types.js';

const message = (): MessageRequest => ({ operationId: randomUUID(), text: 'Synthetic durable message', model: 'example-fast', effort: 'high', pluginIds: [], attachmentIds: [] });
async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-journal-durability-'), directory = await mkdtemp(prefix);
  let adapter = new MockCodex(), backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-review', maintenance: false });
  const enrollment = await backend.auth.enrollment();
  const session = await backend.auth.pair(enrollment.secret, 'Synthetic journal test', randomUUID(), backend.identity()) as Session;
  const headers = { authorization: `Bearer ${session.accessToken}` }, blocker = path.join(directory, 'operations.json.tmp');
  return { directory, blocker, get adapter() { return adapter; }, get backend() { return backend; },
    send(input: MessageRequest) { return backend.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload: input }); },
    async restart() { await backend.app.close(); adapter = new MockCodex(); backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-review', maintenance: false }); },
    async close() { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); },
  };
}
function storageFailure(response: { statusCode: number; json(): any }) {
  assert.equal(response.statusCode, 503);
  assert.equal(response.json().error, 'operation_storage_unavailable');
  assert.equal(response.json().retryable, true);
}

test('failed command reservation retries the same operation after storage recovery without phantom delivery', async () => {
  const f = await fixture();
  try {
    const input = message(); await mkdir(f.blocker);
    storageFailure(await f.send(input)); storageFailure(await f.send(input));
    assert.equal(f.adapter.sent.length, 0);
    await rmdir(f.blocker);
    const replies = await Promise.all([f.send(input), f.send(input)]);
    assert.ok(replies.every(r => r.statusCode === 200 && r.json().status === 'accepted'));
    assert.equal(f.adapter.sent.length, 1);
    await f.restart();
    assert.equal((await f.send(input)).json().status, 'accepted'); assert.equal(f.adapter.sent.length, 0);
    assert.equal((await f.send({ ...input, text: 'Changed synthetic payload' })).statusCode, 409);
  } finally { await f.close(); }
});

test('failed command completion never acknowledges unsaved success and retries persistence without redispatch', async () => {
  const f = await fixture();
  try {
    const input = message(), original = f.adapter.send.bind(f.adapter);
    f.adapter.send = async (...args) => { const result = await original(...args); await mkdir(f.blocker); return result; };
    const responses = await Promise.all([f.send(input), f.send(input)]);
    responses.forEach(storageFailure);
    storageFailure(await f.send(input)); assert.equal(f.adapter.sent.length, 1);
    const disk = JSON.parse(await readFile(path.join(f.directory, 'operations.json'), 'utf8'));
    assert.equal(Object.values(disk.rows).length, 1);
    assert.equal((Object.values(disk.rows)[0] as any).result.status, 'uncertain');
    await rmdir(f.blocker);
    assert.equal((await f.send(input)).json().status, 'accepted'); assert.equal(f.adapter.sent.length, 1);
    await f.restart();
    assert.equal((await f.send(input)).json().status, 'accepted'); assert.equal(f.adapter.sent.length, 0);
  } finally { await f.close(); }
});

test('restart after an unsaved completion remains uncertain and cannot repeat the owner action', async () => {
  const f = await fixture();
  try {
    const input = message(), original = f.adapter.send.bind(f.adapter);
    f.adapter.send = async (...args) => { const result = await original(...args); await mkdir(f.blocker); return result; };
    storageFailure(await f.send(input)); assert.equal(f.adapter.sent.length, 1);
    await f.restart(); await rmdir(f.blocker);
    const reply = await f.send(input);
    assert.equal(reply.statusCode, 200); assert.equal(reply.json().status, 'uncertain'); assert.equal(f.adapter.sent.length, 0);
    assert.equal((await f.send({ ...input, effort: 'xhigh' })).statusCode, 409);
  } finally { await f.close(); }
});

test('confirmed refusal is not exposed until its journal entry is durable and never reexecutes on retry', async () => {
  const f = await fixture(); let calls = 0;
  try {
    const input = message();
    f.adapter.send = async () => { calls++; await mkdir(f.blocker); throw new HttpError(422, 'command_rejected', 'Synthetic confirmed owner refusal.'); };
    storageFailure(await f.send(input)); storageFailure(await f.send(input)); assert.equal(calls, 1);
    await rmdir(f.blocker);
    const reply = await f.send(input); assert.equal(reply.statusCode, 422); assert.equal(reply.json().error, 'command_rejected'); assert.equal(calls, 1);
    await f.restart(); assert.equal((await f.send(input)).statusCode, 422); assert.equal(f.adapter.sent.length, 0);
  } finally { await f.close(); }
});

test('queue reconciliation cannot publish accepted before persistence succeeds', async () => {
  const f = await fixture(); let calls = 0;
  try {
    const input = message(), journal = new CommandJournal(f.directory);
    const work = async () => { calls++; throw new HttpError(504, 'command_outcome_unknown', 'Synthetic unknown queue acknowledgement.'); };
    assert.equal((await journal.execute('synthetic-device', input.operationId, input, 'queue', work)).status, 'uncertain');
    await mkdir(f.blocker);
    await assert.rejects(journal.reconcileQueue('synthetic-device', input.operationId, input), (e: any) => e.code === 'operation_storage_unavailable');
    await assert.rejects(journal.execute('synthetic-device', input.operationId, input, 'queue', work), (e: any) => e.code === 'operation_storage_unavailable');
    assert.equal(calls, 1);
    await rmdir(f.blocker);
    assert.equal((await journal.execute('synthetic-device', input.operationId, input, 'queue', work)).status, 'accepted');
    const reopened = new CommandJournal(f.directory);
    assert.equal((await reopened.execute('synthetic-device', input.operationId, input, 'queue', work)).status, 'accepted'); assert.equal(calls, 1);
    await assert.rejects(reopened.execute('other-device', input.operationId, input, 'queue', async () => { throw new HttpError(422, 'command_rejected', 'Other device has no receipt.'); }), (e: any) => e.code === 'command_rejected');
  } finally { await f.close(); }
});

test('disk-full and ambiguous replacement faults retain exact receipts without repeating work', async () => {
  for (const point of ['reservation', 'completion', 'replacement'] as const) {
    const f = await fixture(); let dispatches = 0, writes = 0, failing = true;
    try {
      const input = message(), work = async () => { dispatches++; return 'send' as const; };
      const journal = new CommandJournal(f.directory, async (file, text) => {
        writes++;
        const fault = failing && (point === 'reservation' || writes >= 2);
        if (fault && point !== 'replacement') throw Object.assign(new Error('Synthetic disk full.'), { code: 'ENOSPC' });
        await writePrivateFile(file, text);
        if (fault) throw Object.assign(new Error('Synthetic replacement durability failure.'), { code: 'EIO' });
      });
      await assert.rejects(journal.execute('device', input.operationId, input, 'send', work), (e: any) => e.code === 'operation_storage_unavailable' && e.retryable);
      assert.equal(dispatches, point === 'reservation' ? 0 : 1);
      failing = false;
      const replies = await Promise.all([journal.execute('device', input.operationId, input, 'send', work), journal.execute('device', input.operationId, input, 'send', work)]);
      assert.ok(replies.every(reply => reply.status === 'accepted')); assert.equal(dispatches, 1);
      const reopened = new CommandJournal(f.directory);
      assert.equal((await reopened.execute('device', input.operationId, input, 'send', work)).status, 'accepted'); assert.equal(dispatches, 1);
    } finally { await f.close(); }
  }
});
