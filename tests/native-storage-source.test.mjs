import test from 'node:test';
import assert from 'node:assert/strict';
import { access, copyFile, cp, mkdtemp, mkdir, rmdir, rm, readFile } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { StorageRecoverySource } from '../scripts/storage-recovery-source.ts';
import { root } from '../scripts/bootstrap.mjs';
import { prepareLegacyReference } from '../scripts/legacy-reference.mjs';
import { createOwnedScratchTree } from '../scripts/owned-scratch-tree.mjs';

test('the native source peer starts and reads the queue without emitted tooling', async t => {
  const reference = await prepareLegacyReference(root);
  const scratch = await createOwnedScratchTree(path.join(root, '.local'), 'native-source-peer-');
  t.after(() => scratch.dispose());
  const directory = scratch.directory;
  const state = path.join(directory, '.local/ui-bff-peer');
  await mkdir(state, { recursive: true });
  await mkdir(path.join(directory, 'scripts'));
  for (const file of ['package.json', 'scripts/android-source-peer.mjs', 'scripts/storage-recovery-source.ts'])
    await copyFile(path.join(root, file), path.join(directory, file));
  await cp(reference.output, path.join(directory, 'dist/legacy'), { recursive: true });
  await assert.rejects(access(path.join(directory, 'dist/scripts')), { code: 'ENOENT' });

  const env = { ...process.env, CODEX_MOBILE_STATE: state, CODEX_MOBILE_FIXTURE_SIGNED_UPGRADE: '1' };
  function request(method, args) {
    const child = spawnSync(process.execPath, ['scripts/android-source-peer.mjs'], {
      cwd: directory, env, encoding: 'utf8', timeout: 15000, windowsHide: true,
      input: JSON.stringify({ id: 1, method, arguments: args }) + '\n'
    });
    assert.equal(child.status, 0, child.error?.message ?? child.stderr);
    const reply = JSON.parse(child.stdout);
    assert.equal(reply.id, 1);
    assert.ok(reply.result, JSON.stringify(reply.error));
    return reply.result;
  }
  const configuration = request('configuration', {});
  assert.equal(configuration.epoch, 'mock-account-v1');
  assert.equal(configuration.capabilities.messageQueue, true);
  const queue = request('queue', { id: 'chat-01' });
  assert.equal(queue.threadId, 'chat-01');
  assert.equal(queue.source, 'codex');
  assert.deepEqual(queue.items, []);
});

test('native storage fixture reaches the production claim writer and preserves rich input through a repaired fresh intent', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-native-storage-source-'));
  const source = new StorageRecoverySource(true);
  const bff = await createBff({ adapter: source, stateDir: directory, adminToken: 'synthetic-storage-test', maintenance: false });
  try {
    const enrollment = await bff.auth.enrollment();
    const paired = await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic native recovery', operationId: randomUUID() } });
    assert.equal(paired.statusCode, 200);
    const headers = { authorization: `Bearer ${paired.json().accessToken}` };
    const bytes = Buffer.from('Synthetic native storage attachment.\n');
    const upload = await bff.app.inject({ method: 'POST', url: '/v1/attachments', headers, payload: { operationId: randomUUID(), name: 'storage-original.txt', mimeType: 'text/plain', dataBase64: bytes.toString('base64') } });
    assert.equal(upload.statusCode, 200);
    const original = { operationId: randomUUID(), text: 'Synthetic original', model: 'example-fast', effort: 'high', pluginIds: ['example-tools@synthetic'], attachmentIds: [upload.json().id], delivery: 'queue' };
    assert.equal((await bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/messages', headers, payload: original })).statusCode, 200);
    const queue = async () => (await bff.app.inject({ url: '/v1/threads/chat-01/queue', headers })).json();
    const before = await queue();
    const input = { operationId: randomUUID(), expectedRevision: before.revision, action: 'send_now', itemId: before.items[0].id };
    const mutate = payload => bff.app.inject({ method: 'POST', url: '/v1/threads/chat-01/queue', headers, payload });
    const blocker = path.join(directory, 'queue-claims.json.tmp');
    await mkdir(blocker);
    const refused = await mutate(input);
    assert.equal(refused.statusCode, 503);
    assert.equal(refused.json().error, 'queue_storage_unavailable');
    assert.equal(source.sent.length, 0);
    assert.deepEqual((await queue()).items, before.items);
    await rmdir(blocker);
    assert.equal((await mutate(input)).statusCode, 503);
    assert.equal(source.sent.length, 0);
    assert.equal((await mutate({ ...input, operationId: randomUUID() })).statusCode, 200);
    assert.equal(source.sent.length, 1);
    assert.deepEqual(source.sent[0].input, original);
    assert.deepEqual(await readFile(source.sent[0].attachments[0].path), bytes);
    const historyResponse = await bff.app.inject({ url: '/v1/threads/chat-01/turns', headers });
    assert.equal(historyResponse.statusCode, 200);
    const history = historyResponse.json();
    const delivered = history.turns.flatMap(turn => turn.messages).filter(message => message.role === 'user' && message.text === original.text);
    assert.equal(delivered.length, 1);
    assert.equal(delivered[0].attachments[0].name, 'storage-original.txt');
    assert.equal((await queue()).items.length, 0);
    const rows = Object.values(JSON.parse(await readFile(path.join(directory, 'operations.json'), 'utf8')).rows);
    assert.equal(rows.filter(row => row.failure?.code === 'queue_storage_unavailable').length, 1);
  } finally { await bff.app.close(); await rm(directory, { recursive: true }); }
});
