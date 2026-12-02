import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, cp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { BranchJournal } from '../dist/legacy/services/bff/branch.js';
import { JournalArchive } from '../dist/legacy/services/bff/journal-archive.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';
import { revision } from '../dist/legacy/services/bff/domain.js';

const scope = 'synthetic-protected-scope', epoch = 'synthetic-epoch', sourceId = 'synthetic-parent';
const payload = id => ({ text: `Synthetic ${id}` });
const request = id => ({ operationId: id, turnId: 'synthetic-turn', messageId: 'synthetic-message' });
const thread = id => ({ id: `destination-${id}`, title: 'Synthetic fork', updatedAt: 1, phase: 'idle', queued: false, project: null });
const key = operationId => revision({ scope, operationId });
async function saturated(kind) {
  const prefix = path.join(os.tmpdir(), 'codex-active-archive-'), directory = await mkdtemp(prefix), data = path.join(directory, 'original');
  await mkdir(data);
  const archive = new JournalArchive(data, kind), heldTasks = [], additional = [];
  let release; const held = new Promise(resolve => { release = resolve; });
  const f = { refuse: false, refuseCompletions: false, newCalls: 0, data, directory, archive, heldTasks, release: () => release() };
  const writer = async (file, bytes) => {
    const completion = f.refuseCompletions && Object.values(JSON.parse(bytes).rows).some(row => row.result.operationId.startsWith('held-') && row.result.status === 'accepted');
    if (f.refuse || completion) throw Object.assign(Error('Synthetic pre-replacement refusal'), { code: 'ENOSPC' });
    await writePrivateFile(file, bytes);
  };
  const journal = kind === 'operations' ? new CommandJournal(data, writer, archive) : new BranchJournal(data, writer, archive);
  f.journal = journal;
  f.run = id => kind === 'operations'
    ? journal.execute(scope, id, payload(id), 'send', async () => { f.newCalls++; return 'send'; })
    : journal.execute(scope, epoch, sourceId, request(id), async hooks => { f.newCalls++; await hooks.dispatch(); await hooks.created(thread(id)); return thread(id); });
  f.reopened = async () => {
    const restored = path.join(directory, 'restored'); await cp(data, restored, { recursive: true });
    const value = kind === 'operations' ? new CommandJournal(restored) : new BranchJournal(restored); additional.push(value); return value;
  };
  f.close = async () => {
    f.refuse = false; f.refuseCompletions = false; release(); await Promise.allSettled(heldTasks);
    for (const value of additional) await value.close(); await journal.close();
    assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true });
  };
  try {
    await f.run('seed'); f.newCalls = 0;
    for (let index = 0; index < 256; index++) {
      const id = `held-${index}`; let started;
      const ready = new Promise(resolve => { started = resolve; });
      const task = kind === 'operations'
        ? journal.execute(scope, id, payload(id), 'send', async () => { started(); await held; return 'send'; })
        : journal.execute(scope, epoch, sourceId, request(id), async hooks => { await hooks.dispatch(); started(); await held; await hooks.created(thread(id)); return thread(id); });
      // Attach a rejection observer before awaiting admission; retain the original
      // promise for exact outcome assertions and cleanup.
      task.catch(() => {}); heldTasks.push(task);
      await Promise.race([ready, task.then(() => { throw Error('Held work completed before release'); })]);
    }
    const hot = JSON.parse(await readFile(path.join(data, `${kind}.json`), 'utf8'));
    assert.equal(hot.schema, 2); assert.equal(Object.keys(hot.rows).length, 256);
    assert.equal((await archive.get(key('seed'))).result.status, 'accepted');
    return f;
  } catch (error) { await f.close(); throw error; }
}

test('active command saturation cannot archive a refused new reservation or strand its exact retry', async () => {
  const f = await saturated('operations');
  try {
    const before = await readFile(path.join(f.data, 'operations.json'));
    f.refuse = true;
    await assert.rejects(f.run('new'), { code: 'operation_storage_unavailable' });
    assert.equal(f.newCalls, 0); assert.deepEqual(await readFile(path.join(f.data, 'operations.json')), before);
    assert.equal(await f.archive.get(key('new')), undefined, 'A refused admission must not publish a cold unknown tombstone');
    f.refuse = false;
    assert.equal((await f.run('new')).status, 'accepted'); assert.equal(f.newCalls, 1);
    assert.equal((await f.run('new')).status, 'accepted'); assert.equal(f.newCalls, 1);
    f.release(); await Promise.all(f.heldTasks);
    assert.ok(Object.keys(JSON.parse(await readFile(path.join(f.data, 'operations.json'), 'utf8')).rows).length <= 256);
  } finally { await f.close(); }
});

test('reopening after refused saturated admission cannot invent unknown delivery or replay older held work', async () => {
  const f = await saturated('operations');
  try {
    f.refuse = true; await assert.rejects(f.run('new'), { code: 'operation_storage_unavailable' }); f.refuse = false;
    const reopened = await f.reopened(); let sends = 0;
    const result = await reopened.execute(scope, 'new', payload('new'), 'send', async () => { sends++; return 'send'; });
    assert.equal(result.status, 'accepted'); assert.equal(sends, 1);
    assert.equal((await reopened.execute(scope, 'held-0', payload('held-0'), 'send', async () => { throw Error('Unknown held work cannot replay'); })).status, 'uncertain');
    assert.equal((await reopened.execute(scope, 'new', payload('new'), 'send', async () => { throw Error('Known accepted work cannot replay'); })).status, 'accepted');
    await assert.rejects(reopened.execute(scope, 'new', payload('different'), 'send', async () => { throw Error('Mismatched payload cannot dispatch'); }), { code: 'operation_conflict' });
  } finally { await f.close(); }
});

test('pending storage-only settlements cannot expose a newly refused reservation through cold archival', async () => {
  const f = await saturated('operations');
  try {
    f.refuseCompletions = true; f.release();
    const outcomes = await Promise.allSettled(f.heldTasks);
    assert.equal(outcomes.length, 256); assert.ok(outcomes.every(row => row.status === 'rejected' && row.reason.code === 'operation_storage_unavailable'));
    f.refuseCompletions = false; f.refuse = true;
    await assert.rejects(f.run('new'), { code: 'operation_storage_unavailable' });
    assert.equal(await f.archive.get(key('new')), undefined);
    f.refuse = false;
    assert.equal((await f.run('new')).status, 'accepted'); assert.equal(f.newCalls, 1);
    for (let index = 0; index < 256; index++) {
      const id = `held-${index}`;
      assert.equal((await f.journal.execute(scope, id, payload(id), 'send', async () => { throw Error('Known storage-only outcome cannot dispatch again'); })).status, 'accepted');
    }
    assert.ok(Object.keys(JSON.parse(await readFile(path.join(f.data, 'operations.json'), 'utf8')).rows).length <= 256);
  } finally { await f.close(); }
});

test('active branch saturation retains a newly admitted fork through dispatch and checkpoint', async () => {
  const f = await saturated('branches');
  try {
    const result = await f.run('new');
    assert.equal(result.status, 'accepted'); assert.deepEqual(result.thread, thread('new')); assert.equal(f.newCalls, 1);
    assert.equal((await f.run('new')).status, 'accepted'); assert.equal(f.newCalls, 1);
    f.release(); await Promise.all(f.heldTasks);
    assert.ok(Object.keys(JSON.parse(await readFile(path.join(f.data, 'branches.json'), 'utf8')).rows).length <= 256);
    const reopened = await f.reopened();
    assert.equal((await reopened.execute(scope, epoch, sourceId, request('new'), async () => { throw Error('Accepted fork cannot be recreated'); })).thread.id, thread('new').id);
  } finally { await f.close(); }
});

test('failed saturated branch reservation remains absent from the archive and retries creation exactly once', async () => {
  const f = await saturated('branches');
  try {
    const before = await readFile(path.join(f.data, 'branches.json'));
    f.refuse = true; await assert.rejects(f.run('new'), { code: 'branch_storage_unavailable' });
    assert.equal(f.newCalls, 0); assert.deepEqual(await readFile(path.join(f.data, 'branches.json')), before);
    assert.equal(await f.archive.get(key('new')), undefined);
    f.refuse = false;
    assert.equal((await f.run('new')).status, 'accepted'); assert.equal(f.newCalls, 1);
    assert.equal((await f.run('new')).status, 'accepted'); assert.equal(f.newCalls, 1);
  } finally { await f.close(); }
});
