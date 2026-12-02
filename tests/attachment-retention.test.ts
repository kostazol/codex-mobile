import test from 'node:test';
import assert from 'node:assert/strict';
import { access, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { AttachmentStore } from '#legacy-bff/composer';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
async function fixture(work: (f: Awaited<ReturnType<typeof setup>>) => Promise<void>) {
  const f = await setup(); try { await work(f); } finally { await f.bff.app.close(); assert.ok(f.directory.startsWith(path.join(os.tmpdir(), 'codex-retention-'))); await rm(f.directory, { recursive: true, force: true }); }
}
async function setup() {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-retention-')); let now = 1000;
  const adapter = new MockCodex(false), bff = await createBff({ adapter, stateDir: directory, adminToken: 'test', now: () => now, maintenance: false });
  const enrollment = await bff.auth.enrollment(), session = await bff.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), bff.identity());
  const headers = { authorization: `Bearer ${session.accessToken}` }, scope = `${bff.identity().accountEpoch}:${session.deviceId}`;
  const upload = await bff.app.inject({ method: 'POST', url: '/v1/attachments', headers, payload: { operationId: randomUUID(), name: 'synthetic.txt', mimeType: 'text/plain', dataBase64: Buffer.from('Synthetic historical file').toString('base64') } });
  assert.equal(upload.statusCode, 200); const id = upload.json().id;
  const raw = JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')), file = Object.values<any>(raw.entries)[0].data.path;
  const message = { operationId: randomUUID(), text: 'Inspect attached file', model: null, effort: null, pluginIds: [], attachmentIds: [id] };
  return { directory, adapter, bff, headers, scope, file, id, message, async expire() { now += 86400001; const store = new AttachmentStore(directory, () => now); await store.expire(); return store; } };
}
test('accepted and uncertain direct sends retain historical files; refused and unsubmitted drafts still expire', async () => {
  for (const outcome of ['accepted', 'uncertain', 'refused', 'draft']) await fixture(async f => {
    if (outcome === 'uncertain') f.adapter.send = async () => { throw new HttpError(504, 'command_outcome_unknown', 'Synthetic lost acknowledgement'); };
    if (outcome === 'refused') f.adapter.send = async () => { throw new HttpError(409, 'command_rejected', 'Synthetic confirmed refusal'); };
    if (outcome !== 'draft') await f.bff.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload: f.message });
    const store = await f.expire();
    if (outcome === 'accepted' || outcome === 'uncertain') { await access(f.file); await assert.rejects(store.resolve('other-device', [f.id])); }
    else await assert.rejects(access(f.file));
  });
});
test('automatic queue dispatch and explicit queued Send now retain only delivered attachments', async () => {
  for (const immediate of [false, true]) await fixture(async f => {
    const ready = f.adapter.queueReady.bind(f.adapter);
    f.adapter.queueReady = async () => false; // This scenario specifically exercises waiting rows.
    await f.bff.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers: f.headers, payload: { ...f.message, delivery: 'queue' } });
    f.adapter.queueReady = ready;
    if (immediate) {
      const page = await f.bff.queue.page(f.scope, 'chat-03');
      const result = await f.bff.app.inject({ method: 'POST', url: '/v1/threads/chat-03/queue', headers: f.headers, payload: { operationId: randomUUID(), expectedRevision: page.revision, itemId: f.message.operationId, action: 'send_now' } }); assert.equal(result.statusCode, 200);
    } else await f.bff.queue.tick();
    assert.equal(f.adapter.sent.length, 1); await f.expire(); await access(f.file);
  });
});

test('legacy migration grants one persisted grace window and proven source paths retain only their own account entries', () => fixture(async f => {
  const file = path.join(f.directory, 'uploads.json'), old = JSON.parse(await readFile(file, 'utf8')); delete old.retentionVersion; await writeFile(file, JSON.stringify(old));
  let now = 86401001; let store = new AttachmentStore(f.directory, () => now);
  await store.expire(); await access(f.file);
  const migrated = JSON.parse(await readFile(file, 'utf8')), deadline = Object.values<any>(migrated.entries)[0].migrationGraceUntil;
  await store.retainObserved('different-account', [f.file]); assert.notEqual(Object.values<any>(JSON.parse(await readFile(file, 'utf8')).entries)[0].retained, true);
  now += 12000; store = new AttachmentStore(f.directory, () => now); await store.expire();
  assert.equal(Object.values<any>(JSON.parse(await readFile(file, 'utf8')).entries)[0].migrationGraceUntil, deadline);
  await store.retainObserved(f.bff.identity().accountEpoch, [f.file]); now = deadline + 1;
  store = new AttachmentStore(f.directory, () => now); await store.expire(); await access(f.file);
  await assert.rejects(store.resolve('another-device', [f.id]));
}));

test('unproven legacy drafts expire when the original migration grace ends, including after restart', () => fixture(async f => {
  const file = path.join(f.directory, 'uploads.json'), old = JSON.parse(await readFile(file, 'utf8')); delete old.retentionVersion; await writeFile(file, JSON.stringify(old));
  let now = 86401001, store = new AttachmentStore(f.directory, () => now); await store.expire(); await access(f.file);
  now += 86400001; store = new AttachmentStore(f.directory, () => now); await store.expire(); await assert.rejects(access(f.file));
}));
