import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rmdir, rm, readFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { BranchJournal } from '../dist/legacy/services/bff/branch.js';
import { HttpError, revision } from '../dist/legacy/services/bff/domain.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';

async function fixture(stage) {
  const prefix = path.join(os.tmpdir(), 'codex-branch-storage-review-'), directory = await mkdtemp(prefix);
  const journal = new BranchJournal(directory), request = { operationId: randomUUID(), turnId: 'synthetic-turn', messageId: 'synthetic-answer' };
  const blocker = path.join(directory, 'branches.json.tmp');
  const thread = { id: 'synthetic-branch', title: 'Synthetic branch', updatedAt: 1, phase: 'idle', queued: false, project: null };
  let forks = 0, fault = stage;
  const work = async (hooks, known) => {
    if (!known) {
      if (fault === 'dispatch') await mkdir(blocker, { recursive: true });
      await hooks.dispatch(); forks++;
      if (fault === 'checkpoint') await mkdir(blocker, { recursive: true });
      await hooks.created(thread);
    }
    if (fault === 'completion') await mkdir(blocker, { recursive: true });
    return known ?? thread;
  };
  return { journal, directory, blocker, request, get forks() { return forks; },
    run: () => journal.execute('synthetic-scope', 'synthetic-source', 'synthetic-parent', request, work),
    async recover() { fault = null; await rmdir(blocker); },
    replay: () => new BranchJournal(directory).execute('synthetic-scope', 'synthetic-source', 'synthetic-parent', request, work),
    async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('a failed definitive branch refusal retries storage instead of rerunning validation or caching an unsaved refusal', async () => {
  const f = await fixture(null); let calls = 0;
  const refused = () => f.journal.execute('synthetic-scope', 'synthetic-source', 'synthetic-parent', f.request, async () => {
    calls++; await mkdir(f.blocker, { recursive: true }); throw new HttpError(409, 'session_in_use', 'Synthetic refusal');
  });
  try {
    await assert.rejects(refused(), { code: 'branch_storage_unavailable' });
    await assert.rejects(refused(), { code: 'branch_storage_unavailable' }); assert.equal(calls, 1);
    await f.recover(); await assert.rejects(refused(), { code: 'session_in_use' }); assert.equal(calls, 1);
    await assert.rejects(f.replay(), { code: 'session_in_use' }); assert.equal(f.forks, 0);
  } finally { await f.close(); }
});

test('an unrelated branch commit cannot leak a pending destination into the durable journal', async () => {
  const f = await fixture('checkpoint');
  try {
    await assert.rejects(f.run(), { code: 'branch_storage_unavailable' }); assert.equal(f.forks, 1); await f.recover();
    const other = { ...f.request, operationId: randomUUID() };
    const otherThread = { id: 'independent-branch', title: 'Independent synthetic branch', updatedAt: 1, phase: 'idle', queued: false, project: null };
    await f.journal.execute('synthetic-scope', 'synthetic-source', 'synthetic-parent', other, async hooks => {
      await hooks.dispatch(); await hooks.created(otherThread); return otherThread;
    });
    const rows = JSON.parse(await readFile(path.join(f.directory, 'branches.json'), 'utf8')).rows;
    const row = rows[revision({ scope: 'synthetic-scope', operationId: f.request.operationId })];
    assert.equal(row.dispatched, true); assert.equal(row.result.thread, undefined); assert.equal(row.result.status, 'uncertain');
    assert.equal((await f.run()).status, 'accepted'); assert.equal(f.forks, 1);
  } finally { await f.close(); }
});

test('restart after an unsaved branch completion reuses its durable destination without another fork', async () => {
  const f = await fixture('completion');
  try {
    await assert.rejects(f.run(), { code: 'branch_storage_unavailable' }); assert.equal(f.forks, 1); await f.recover();
    // Use only a new instance from here, just as after process replacement.
    const result = await f.replay(); assert.equal(result.status, 'accepted'); assert.equal(result.thread.id, 'synthetic-branch'); assert.equal(f.forks, 1);
  } finally { await f.close(); }
});

for (const failedWrite of [2, 3]) {
  test(`restart after ambiguous branch write ${failedWrite} never duplicates creation`, async () => {
    const prefix = path.join(os.tmpdir(), 'codex-branch-ambiguous-review-'), directory = await mkdtemp(prefix);
    let writes = 0, forks = 0;
    const request = { operationId: randomUUID(), turnId: 'synthetic-turn', messageId: 'synthetic-answer' };
    const thread = { id: 'known-branch', title: 'Known synthetic branch', updatedAt: 1, phase: 'idle', queued: false, project: null };
    const work = async (hooks, known) => {
      if (!known) { await hooks.dispatch(); forks++; await hooks.created(thread); }
      return known ?? thread;
    };
    try {
      const first = new BranchJournal(directory, async (file, text) => {
        await writePrivateFile(file, text);
        if (++writes === failedWrite) throw Object.assign(new Error('Synthetic branch write acknowledgement loss'), { code: 'EIO' });
      });
      await assert.rejects(first.execute('synthetic-scope', 'synthetic-source', 'synthetic-parent', request, work), { code: 'branch_storage_unavailable' });
      const result = await new BranchJournal(directory).execute('synthetic-scope', 'synthetic-source', 'synthetic-parent', request, work);
      assert.equal(result.status, failedWrite === 2 ? 'uncertain' : 'accepted'); assert.equal(forks, failedWrite === 2 ? 0 : 1);
      if (failedWrite === 3) assert.equal(result.thread.id, thread.id);
    } finally { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
  });
}

test('failed branch reservation cannot become a phantom dispatched fork on its exact retry', async () => {
  const f = await fixture(null);
  try {
    await mkdir(f.blocker); await assert.rejects(f.run()); await assert.rejects(f.run());
    assert.equal(f.forks, 0); await f.recover();
    assert.equal((await f.run()).status, 'accepted'); assert.equal(f.forks, 1);
    assert.equal((await f.replay()).status, 'accepted'); assert.equal(f.forks, 1);
  } finally { await f.close(); }
});

for (const stage of ['dispatch', 'checkpoint', 'completion']) {
  test(`failed branch ${stage} persistence never acknowledges a volatile result and recovery cannot duplicate creation`, async () => {
    const f = await fixture(stage);
    try {
      await assert.rejects(f.run()); await assert.rejects(f.run());
      assert.equal(f.forks, stage === 'dispatch' ? 0 : 1);
      await f.recover(); const result = await f.run();
      assert.equal(result.status, 'accepted'); assert.equal(result.thread.id, 'synthetic-branch'); assert.equal(f.forks, 1);
      assert.equal((await f.replay()).thread.id, result.thread.id); assert.equal(f.forks, 1);
    } finally { await f.close(); }
  });
}
