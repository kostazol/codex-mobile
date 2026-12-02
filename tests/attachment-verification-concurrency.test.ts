import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import { mkdtemp, readFile, rm, rename, writeFile, appendFile } from 'node:fs/promises';
import { syncBuiltinESMExports } from 'node:module';
import { Readable } from 'node:stream';
import { createHash, randomUUID } from 'node:crypto';
import { setImmediate as nextTask } from 'node:timers/promises';
import path from 'node:path';
import os from 'node:os';
import { AttachmentStore, UPLOAD_CHUNK_BYTES } from '#legacy-bff/composer';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';

const sha = (data: Buffer) => createHash('sha256').update(data).digest('hex');
function signal() { let resolve!: () => void; const promise = new Promise<void>(done => { resolve = done; }); return { promise, resolve }; }
async function independently<T>(task: Promise<T>): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try { return await Promise.race([task, new Promise<never>((_, reject) => { timer = setTimeout(() => reject(Error('Unrelated attachment operations waited for the whole-file verifier')), 5000); })]); }
  finally { clearTimeout(timer); }
}

/** Pause after real bytes have been read, before the verifier can finish. */
function pauseVerification(file: string) {
  const entered = signal(), released = signal(), original = fs.createReadStream;
  let count = 0, failure: Error | undefined;
  fs.createReadStream = ((...args: Parameters<typeof fs.createReadStream>) => {
    const stream = original(...args);
    if (args[0] !== file) return stream;
    count++;
    return Readable.from((async function* () {
      for await (const bytes of stream) yield bytes;
      entered.resolve(); await released.promise;
      if (failure) throw failure;
    })()) as unknown as fs.ReadStream;
  }) as typeof fs.createReadStream;
  syncBuiltinESMExports();
  return { entered: entered.promise, release: released.resolve, fail(error: Error) { failure = error; }, get count() { return count; }, restore() { released.resolve(); fs.createReadStream = original; syncBuiltinESMExports(); } };
}

async function fixture(now: () => number = Date.now) {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-verify-'));
  const store = new AttachmentStore(directory, now);
  async function prepare(name: string, data: Buffer) {
    const operationId = randomUUID();
    await store.begin('phone', { operationId, name, mimeType: 'application/octet-stream', size: data.length });
    for (let offset = 0; offset < data.length; offset += UPLOAD_CHUNK_BYTES)
      await store.append('phone', operationId, offset, data.subarray(offset, offset + UPLOAD_CHUNK_BYTES).toString('base64'));
    const raw = JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8'));
    const file = Object.values<any>(raw.transfers).find(value => value.data.name === name).data.path as string;
    return { operationId, file, finish: () => store.complete('phone', operationId, data.length, sha(data)) };
  }
  return { directory, store, prepare, async close() { assert.ok(directory.startsWith(path.join(os.tmpdir(), 'codex-verify-'))); await rm(directory, { recursive: true, force: true }); } };
}

test('whole-file verification cannot block unrelated upload cancellation or attachment resolution', async () => {
  const f = await fixture();
  const large = Buffer.alloc(5 * 1024 * 1024 + 17, 41);
  let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  let unrelated: Promise<void> | undefined;
  try {
    const ready = await f.prepare('ready.bin', Buffer.from('retained exact bytes'));
    const retained = await ready.finish(); await f.store.retain('phone', [retained.id]);
    const slow = await f.prepare('slow.bin', large), cancelled = await f.prepare('cancel.bin', Buffer.from('cancel me'));
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    unrelated = (async () => {
      const [resolved] = await f.store.resolve('phone', [retained.id]);
      assert.equal((await readFile(resolved!.path)).toString(), 'retained exact bytes');
      const small = await f.prepare('independent.bin', Buffer.from('new exact bytes'));
      const attached = await small.finish(); assert.equal(attached.size, 15);
      await f.store.cancel('phone', cancelled.operationId);
      await assert.rejects(readFile(cancelled.file), { code: 'ENOENT' });
    })();
    await independently(unrelated);
    pause.release(); await finishing;
  } finally { pause?.release(); await finishing?.catch(() => {}); await unrelated?.catch(() => {}); pause?.restore(); await f.close(); }
});

test('verification cannot attach a replacement path after hashing the original bytes', async () => {
  const f = await fixture(); let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  try {
    const slow = await f.prepare('replace.bin', Buffer.alloc(1024 * 1024, 11));
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    await rename(slow.file, slow.file + '.original');
    await writeFile(slow.file, Buffer.alloc(1024 * 1024, 12));
    const rejection = assert.rejects(finishing, (error: any) => error.code === 'upload_changed');
    pause.release(); await rejection;
    const raw = JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'));
    assert.equal(Object.keys(raw.entries).length, 0);
  } finally { pause?.release(); await finishing?.catch(() => {}); pause?.restore(); await f.close(); }
});

test('verification cannot commit a file whose length changed after the read reached EOF', async () => {
  const f = await fixture(); let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  try {
    const slow = await f.prepare('grow.bin', Buffer.alloc(1024 * 1024, 21));
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    await appendFile(slow.file, Buffer.from('unexpected bytes'));
    const rejection = assert.rejects(finishing, (error: any) => error.code === 'upload_changed');
    pause.release(); await rejection;
    const raw = JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'));
    assert.equal(Object.keys(raw.entries).length, 0);
  } finally { pause?.release(); await finishing?.catch(() => {}); pause?.restore(); await f.close(); }
});

test('verification rejects same-size in-place changes after the read reached EOF', async () => {
  const f = await fixture(); let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  try {
    const slow = await f.prepare('overwrite.bin', Buffer.alloc(1024 * 1024, 31));
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    await writeFile(slow.file, Buffer.alloc(1024 * 1024, 32));
    const rejection = assert.rejects(finishing, (error: any) => error.code === 'upload_changed');
    pause.release(); await rejection;
    const raw = JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'));
    assert.equal(Object.keys(raw.entries).length, 0);
  } finally { pause?.release(); await finishing?.catch(() => {}); pause?.restore(); await f.close(); }
});

test('same-transfer retries serialize once while another device can use the same operation ID', async () => {
  const f = await fixture(), data = Buffer.alloc(1024 * 1024, 51), pending: Promise<any>[] = [];
  let pause: ReturnType<typeof pauseVerification> | undefined;
  try {
    const slow = await f.prepare('serialized.bin', data);
    pause = pauseVerification(slow.file); const first = slow.finish(); pending.push(first); await pause.entered;
    let duplicateDone = false, appendDone = false;
    const duplicate = slow.finish().then(value => { duplicateDone = true; return value; }); pending.push(duplicate);
    const append = f.store.append('phone', slow.operationId, 0, data.subarray(0, 32).toString('base64')).then(value => { appendDone = true; return value; }); pending.push(append);
    await nextTask(); assert.equal(duplicateDone, false); assert.equal(appendDone, false);
    const foreign = Buffer.from('foreign exact bytes');
    await independently(f.store.begin('second-phone', { operationId: slow.operationId, name: 'foreign.bin', mimeType: 'application/octet-stream', size: foreign.length }));
    await independently(f.store.append('second-phone', slow.operationId, 0, foreign.toString('base64')));
    const other = await independently(f.store.complete('second-phone', slow.operationId, foreign.length, sha(foreign)));
    await assert.rejects(f.store.resolve('phone', [other.id]), (error: any) => error.code === 'attachment_unavailable');
    pause.release(); const accepted = await first;
    assert.equal((await duplicate).id, accepted.id); assert.equal((await append).offset, data.length);
    assert.notEqual(other.id, accepted.id); assert.equal(pause.count, 1);
    const [resolved] = await new AttachmentStore(f.directory).resolve('phone', [accepted.id]);
    assert.deepEqual(await readFile(resolved!.path), data);
  } finally { pause?.release(); await Promise.allSettled(pending); pause?.restore(); await f.close(); }
});

test('a verifier read failure leaves a resumable transfer and releases its coordination', async () => {
  const f = await fixture(); let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  try {
    const slow = await f.prepare('retry.bin', Buffer.alloc(1024 * 1024, 61));
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    pause.fail(Object.assign(Error('Synthetic read failure'), { code: 'EIO' }));
    const rejection = assert.rejects(finishing, { code: 'EIO' }); pause.release(); await rejection; pause.restore();
    const raw = JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8'));
    assert.equal(Object.keys(raw.entries).length, 0); assert.equal(Object.keys(raw.transfers).length, 1);
    const accepted = await independently(slow.finish());
    assert.equal((await new AttachmentStore(f.directory).resolve('phone', [accepted.id]))[0]!.size, 1024 * 1024);
  } finally { pause?.release(); await finishing?.catch(() => {}); pause?.restore(); await f.close(); }
});

test('a queued same-transfer retry runs after a failed verifier without inheriting its error', async () => {
  const f = await fixture(), content = Buffer.alloc(1024 * 1024, 62);
  let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  let retry: Promise<{ value?: any; error?: unknown }> | undefined;
  try {
    const slow = await f.prepare('queued-retry.bin', content);
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    const rejected = assert.rejects(finishing, { code: 'EIO' });
    retry = slow.finish().then(value => ({ value }), error => ({ error }));
    await nextTask();
    pause.fail(Object.assign(Error('Synthetic first verifier failure'), { code: 'EIO' }));
    pause.restore(); await rejected;
    const result = await independently(retry); assert.ifError(result.error);
    assert.equal((await slow.finish()).id, result.value.id);
    const [resolved] = await f.store.resolve('phone', [result.value.id]);
    assert.deepEqual(await readFile(resolved!.path), content);
  } finally { pause?.release(); await finishing?.catch(() => {}); await retry; pause?.restore(); await f.close(); }
});

test('expiry cannot unlink active verification and completion cannot revive an expired transfer', async () => {
  let now = 1000; const f = await fixture(() => now);
  let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<unknown> | undefined;
  try {
    const slow = await f.prepare('expired.bin', Buffer.alloc(1024 * 1024, 71));
    pause = pauseVerification(slow.file); finishing = slow.finish(); await pause.entered;
    now += 86400001;
    await independently(f.store.expire()); assert.equal((await readFile(slow.file)).length, 1024 * 1024);
    const rejection = assert.rejects(finishing, (error: any) => error.code === 'upload_unavailable'); pause.release(); await rejection;
    await f.store.expire(); await assert.rejects(readFile(slow.file), { code: 'ENOENT' });
    assert.equal(Object.keys(JSON.parse(await readFile(path.join(f.directory, 'uploads.json'), 'utf8')).entries).length, 0);
  } finally { pause?.release(); await finishing?.catch(() => {}); pause?.restore(); await f.close(); }
});

test('real HTTP verification leaves unrelated uploads cancellation and attachment-backed sends available', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-http-verify-'));
  const adapter = new MockCodex(true), bff = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic', maintenance: false });
  let pause: ReturnType<typeof pauseVerification> | undefined, finishing: Promise<any> | undefined;
  try {
    const enrollment = await bff.auth.enrollment(), session = await bff.auth.pair(enrollment.secret, 'Synthetic', randomUUID(), bff.identity());
    const origin = await bff.app.listen({ host: '127.0.0.1', port: 0 });
    async function request(route: string, payload?: unknown) {
      const response = await fetch(origin + route, { method: payload === undefined ? 'GET' : 'POST', headers: { authorization: `Bearer ${session.accessToken}`, ...(payload === undefined ? {} : { 'content-type': 'application/json' }) }, ...(payload === undefined ? {} : { body: JSON.stringify(payload) }), signal: AbortSignal.timeout(15000) });
      const body = await response.json() as any; assert.equal(response.status, 200, JSON.stringify(body)); return body;
    }
    async function upload(name: string, content: Buffer, finish = true) {
      const operationId = randomUUID();
      await request('/v1/attachment-transfers', { operationId, name, mimeType: 'application/octet-stream', size: content.length });
      for (let offset = 0; offset < content.length; offset += UPLOAD_CHUNK_BYTES)
        await request(`/v1/attachment-transfers/${operationId}/chunks`, { offset, dataBase64: content.subarray(offset, offset + UPLOAD_CHUNK_BYTES).toString('base64') });
      const complete = () => request(`/v1/attachment-transfers/${operationId}/complete`, { size: content.length, sha256: sha(content) });
      return { operationId, complete, attachment: finish ? await complete() : undefined };
    }
    const readyBytes = Buffer.from('Ready file remains exact'), ready = await upload('http-ready.bin', readyBytes);
    const cancelled = await upload('http-cancel.bin', Buffer.from('cancel'), false);
    const slow = await upload('http-slow.bin', Buffer.alloc(5 * 1024 * 1024 + 17, 81), false);
    const raw = JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8'));
    const file = Object.values<any>(raw.transfers).find(value => value.data.name === 'http-slow.bin').data.path as string;
    const cancelPath = Object.values<any>(raw.transfers).find(value => value.data.name === 'http-cancel.bin').data.path as string;
    pause = pauseVerification(file); finishing = slow.complete(); await pause.entered;
    const sent = await independently(request('/v1/threads/chat-03/messages', { operationId: randomUUID(), text: 'Read the already verified file', model: null, effort: null, pluginIds: [], attachmentIds: [ready.attachment.id], delivery: 'now' }));
    assert.equal(sent.status, 'accepted'); assert.equal(adapter.sent.length, 1);
    assert.deepEqual(await readFile(adapter.sent[0]!.attachments[0]!.path), readyBytes);
    const independent = await independently(upload('http-independent.bin', Buffer.from('Independent exact bytes')));
    assert.equal(independent.attachment.size, 23);
    await independently(request(`/v1/attachment-transfers/${cancelled.operationId}/cancel`, {}));
    await assert.rejects(readFile(cancelPath), { code: 'ENOENT' });
    assert.equal((await request('/v1/threads/chat-03/composer')).fileUpload.maxFileBytes, null);
    pause.release(); const completed = await finishing;
    assert.equal((await slow.complete()).id, completed.id); assert.equal(pause.count, 1);
  } finally {
    pause?.release(); await finishing?.catch(() => {}); pause?.restore(); await bff.app.close();
    assert.ok(directory.startsWith(path.join(os.tmpdir(), 'codex-http-verify-'))); await rm(directory, { recursive: true, force: true });
  }
});
