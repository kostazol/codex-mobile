import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { createHash, randomUUID } from 'node:crypto';
import { AttachmentStore } from '#legacy-bff/composer';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { Ajv } from 'ajv';
import { attachmentSchema, composerSchema } from '../contracts/schemas.js';

test('sent attachment history does not exhaust new uploads after 32 files or a backend restart', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-upload-'));
  try {
    let store = new AttachmentStore(directory);
    for (let index = 0; index < 260; index++) {
      const item = await store.upload('device', { operationId: randomUUID(), name: 'synthetic.txt', mimeType: 'text/plain', dataBase64: Buffer.from('history').toString('base64') });
      await store.retain('device', [item.id]);
      if (index === 256) store = new AttachmentStore(directory);
    }
    assert.equal(Object.keys(JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')).entries).length, 260);
    for (let index = 0; index < 17; index++) {
      const item = await store.upload('second-device', { operationId: randomUUID(), name: 'history.bin', mimeType: 'application/octet-stream', dataBase64: Buffer.alloc(2 * 1024 * 1024, 1).toString('base64') });
      await store.retain('second-device', [item.id]);
    }
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('unfinished transfers survive restart, stay private and expire without consuming future upload slots', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-upload-')); let now = 1000;
  try {
    let store = new AttachmentStore(directory, () => now); const operationId = randomUUID();
    const input = { operationId, name: 'picked.txt', mimeType: 'text/plain', size: null };
    await store.begin('phone', input); await store.append('phone', operationId, 0, Buffer.from('picked data').toString('base64'));
    store = new AttachmentStore(directory, () => now);
    assert.equal((await store.begin('phone', input)).offset, 11);
    await assert.rejects(store.complete('another-phone', operationId, 11, createHash('sha256').update('picked data').digest('hex')));
    for (let index = 0; index < 12; index++) await store.begin('phone', { ...input, operationId: randomUUID() });
    await store.cancel('phone', operationId); await store.cancel('phone', operationId);
    assert.equal((await store.begin('phone', input)).offset, 0);
    now += 86400001; await store.expire();
    assert.deepEqual(JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8')).transfers, {});
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('retry cannot acknowledge an upload completion whose metadata failed to persist', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-upload-'));
  try {
    const store = new AttachmentStore(directory), operationId = randomUUID(), content = Buffer.from('Synthetic durable upload');
    const metadata = { operationId, name: 'durable.txt', mimeType: 'text/plain', size: content.length };
    await store.begin('phone', metadata); await store.append('phone', operationId, 0, content.toString('base64'));
    const save = (store as any).save.bind(store); let fail = true;
    (store as any).save = async () => { if (fail) throw Object.assign(Error('Synthetic disk full'), { code: 'ENOSPC' }); return save(); };
    const digest = createHash('sha256').update(content).digest('hex');
    await assert.rejects(store.complete('phone', operationId, content.length, digest));
    await assert.rejects(store.complete('phone', operationId, content.length, digest));
    fail = false; const file = await store.complete('phone', operationId, content.length, digest);
    assert.equal((await new AttachmentStore(directory).resolve('phone', [file.id]))[0]!.size, content.length);
  } finally { await rm(directory, { recursive: true, force: true }); }
});

test('large file transfer resumes, rejects conflicting retries and verifies exact bytes before use', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-upload-'));
  const adapter = new MockCodex(false), bff = await createBff({ adapter, stateDir: directory, adminToken: 'test', maintenance: false });
  try {
    const enroll = await bff.auth.enrollment(), session = await bff.auth.pair(enroll.secret, 'Synthetic', randomUUID(), bff.identity());
    const headers = { authorization: `Bearer ${session.accessToken}` }, operationId = randomUUID();
    const data = Buffer.alloc(5 * 1024 * 1024 + 17, 43), sha256 = createHash('sha256').update(data).digest('hex');
    const start = () => bff.app.inject({ method: 'POST', url: '/v1/attachment-transfers', headers, payload: { operationId, name: 'large.bin', mimeType: 'application/octet-stream', size: data.length } });
    const composer = await bff.app.inject({ method: 'GET', url: '/v1/threads/chat-03/composer', headers });
    const validator = new Ajv({ strict: false }); assert.equal(validator.validate(composerSchema, composer.json()), true, JSON.stringify(validator.errors));
    assert.equal(composer.json().fileUpload.maxFileBytes, null);
    const started = await start(); assert.equal(started.statusCode, 200); assert.equal(started.json().offset, 0);
    const chunk = (offset: number, content: Buffer) => bff.app.inject({ method: 'POST', url: `/v1/attachment-transfers/${operationId}/chunks`, headers, payload: { offset, dataBase64: content.toString('base64') } });
    const first = data.subarray(0, 512 * 1024); assert.equal((await chunk(0, first)).statusCode, 200);
    assert.equal((await chunk(0, first)).json().offset, first.length);
    assert.equal((await chunk(0, Buffer.alloc(first.length, 44))).statusCode, 409);
    assert.equal((await start()).json().offset, first.length);
    for (let offset = first.length; offset < data.length; offset += first.length) assert.equal((await chunk(offset, data.subarray(offset, offset + first.length))).statusCode, 200);
    const complete = (hash = sha256) => bff.app.inject({ method: 'POST', url: `/v1/attachment-transfers/${operationId}/complete`, headers, payload: { size: data.length, sha256: hash } });
    assert.equal((await complete('0'.repeat(64))).statusCode, 409);
    const finished = await complete(); assert.equal(finished.statusCode, 200); assert.equal(finished.json().size, data.length); assert.equal(validator.validate(attachmentSchema, finished.json()), true, JSON.stringify(validator.errors));
    assert.equal((await chunk(0, first)).json().offset, data.length);
    assert.equal((await complete()).json().id, finished.json().id);
    const scope = `${bff.identity().accountEpoch}:${session.deviceId}`;
    const [resolved] = await new AttachmentStore(directory).resolve(scope, [finished.json().id]);
    assert.deepEqual(await readFile(resolved!.path), data);
    assert.equal((await bff.app.inject({ method: 'POST', url: `/v1/attachment-transfers/${operationId}/complete`, payload: { size: data.length, sha256 } })).statusCode, 401);
    const send = await bff.app.inject({ method: 'POST', url: '/v1/threads/chat-03/messages', headers, payload: { operationId: randomUUID(), text: 'Read the complete attachment', model: null, effort: null, pluginIds: [], attachmentIds: [finished.json().id] } });
    assert.equal(send.statusCode, 200);
  } finally { await bff.app.close(); await rm(directory, { recursive: true, force: true }); }
});
