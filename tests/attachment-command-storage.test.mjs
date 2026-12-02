import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rmdir, rm, readFile } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { AttachmentStore, CommandJournal } from '../dist/legacy/services/bff/composer.js';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { HttpError } from '../dist/legacy/services/bff/domain.js';

async function fixture(shared = false) {
  const prefix = path.join(os.tmpdir(), 'codex-attachment-command-storage-'), directory = await mkdtemp(prefix);
  const adapter = new MockCodex(shared), bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-storage-test', now: () => 1000, maintenance: false });
  const enrollment = await bff.auth.enrollment();
  const paired = await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic file recovery', operationId: randomUUID() } });
  assert.equal(paired.statusCode, 200);
  const session = paired.json(), headers = { authorization: `Bearer ${session.accessToken}` };
  const content = Buffer.from('Synthetic original retained bytes.\n');
  const uploaded = await bff.app.inject({ method: 'POST', url: '/v1/attachments', headers, payload: { operationId: randomUUID(), name: 'original.txt', mimeType: 'text/plain', dataBase64: content.toString('base64') } });
  assert.equal(uploaded.statusCode, 200);
  const attachment = uploaded.json();
  const row = Object.values(JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')).entries)[0];
  return { adapter, bff, headers, attachment, content, directory, file: row.data.path,
    scope: `${bff.identity().accountEpoch}:${session.deviceId}`, blocker: path.join(directory, 'uploads.json.tmp'),
    message: { operationId: randomUUID(), text: 'Synthetic storage command', model: 'example-fast', effort: 'high', pluginIds: ['example-tools@synthetic'], attachmentIds: [attachment.id], delivery: shared ? 'queue' : 'now' },
    send(body, id = 'chat-03') { return bff.app.inject({ method: 'POST', url: `/v1/threads/${id}/messages`, headers, payload: body }); },
    async close() { await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('attachment reservation failure before owner dispatch is an actionable durable refusal without sending', async () => {
  const f = await fixture();
  try {
    await mkdir(f.blocker);
    const first = await f.send(f.message);
    assert.equal(first.statusCode, 503);
    assert.equal(first.json().error, 'attachment_admission_failed');
    assert.equal(f.adapter.sent.length, 0);
    await rmdir(f.blocker);
    assert.equal((await f.send(f.message)).json().error, 'attachment_admission_failed');
    assert.equal(f.adapter.sent.length, 0);
    const fresh = await f.send({ ...f.message, operationId: randomUUID() });
    assert.equal(fresh.statusCode, 200); assert.equal(fresh.json().status, 'accepted');
    assert.equal(f.adapter.sent.length, 1);
    assert.deepEqual(await readFile(f.file), f.content);
  } finally { await f.close(); }
});

for (const mode of ['direct', 'shared-busy', 'shared-idle']) {
  test(`post-owner attachment storage failure stays unknown and preserves the original without replay (${mode})`, async () => {
    const f = await fixture(mode !== 'direct'), thread = mode === 'shared-busy' ? 'chat-01' : 'chat-03';
    let ownerCalls = 0;
    try {
      if (mode === 'direct') {
        const send = f.adapter.send.bind(f.adapter);
        f.adapter.send = async (...args) => { ownerCalls++; const result = await send(...args); await mkdir(f.blocker); return result; };
      } else {
        const enqueue = f.adapter.enqueueShared.bind(f.adapter);
        f.adapter.enqueueShared = async (...args) => { ownerCalls++; const result = await enqueue(...args); await mkdir(f.blocker); return result; };
      }
      const first = await f.send(f.message, thread);
      assert.equal(first.statusCode, 200);
      assert.equal(first.json().status, 'uncertain');
      assert.equal(ownerCalls, 1);
      await rmdir(f.blocker);
      const repeated = await f.send(f.message, thread);
      assert.equal(repeated.json().status, 'uncertain'); assert.equal(ownerCalls, 1);
      const journal = new CommandJournal(f.directory);
      try {
        const reopened = await journal.execute(f.scope, f.message.operationId, { thread, kind: 'message', ...f.message }, mode === 'direct' ? 'send' : 'queue', async () => { throw Error('An unknown owner outcome cannot replay after reopen'); });
        assert.equal(reopened.status, 'uncertain');
      } finally { await journal.close(); }
      const store = new AttachmentStore(f.directory, () => 86402000);
      await store.expire();
      assert.deepEqual(await readFile(f.file), f.content);
      assert.equal((await store.resolve(f.scope, [f.attachment.id]))[0].path, f.file);
      if (mode === 'shared-busy') assert.equal((await f.adapter.readSharedQueue(thread)).items.length, 1);
    } finally { await f.close(); }
  });
}

test('a confirmed owner refusal remains known if attachment-pin cleanup also fails', async () => {
  const f = await fixture(); let attempts = 0;
  try {
    f.adapter.send = async () => { attempts++; await mkdir(f.blocker); throw new HttpError(409, 'command_rejected', 'Synthetic confirmed refusal before delivery'); };
    const first = await f.send(f.message);
    assert.equal(first.statusCode, 409); assert.equal(first.json().error, 'command_rejected');
    assert.equal(f.adapter.sent.length, 0); assert.equal(attempts, 1);
    await rmdir(f.blocker);
    const repeated = await f.send(f.message);
    assert.equal(repeated.statusCode, 409); assert.equal(repeated.json().error, 'command_rejected');
    assert.equal(attempts, 1); assert.deepEqual(await readFile(f.file), f.content);
  } finally { await f.close(); }
});
