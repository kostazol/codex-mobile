import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readdir, readFile, rm } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { HttpError } from '#legacy-bff/domain';
import { DictationCache, DICTATION } from '#legacy-bff/dictation';

export function wave(milliseconds = 250): Buffer {
  const length = milliseconds * 32, data = Buffer.alloc(length + 44);
  data.write('RIFF'); data.writeUInt32LE(data.length - 8, 4); data.write('WAVEfmt ', 8); data.writeUInt32LE(16, 16);
  data.writeUInt16LE(1, 20); data.writeUInt16LE(1, 22); data.writeUInt32LE(16000, 24); data.writeUInt32LE(32000, 28);
  data.writeUInt16LE(2, 32); data.writeUInt16LE(16, 34); data.write('data', 36); data.writeUInt32LE(length, 40);
  return data;
}
async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-mobile-dictation-'), directory = await mkdtemp(prefix);
  const adapter = new MockCodex(); let calls = 0, clock = Date.now();
  let handler = async (_audio: Buffer, _language: string | undefined, _signal: AbortSignal) => 'Synthetic dictated sentence.';
  Object.assign(adapter.capabilities, { dictation: true });
  Object.assign(adapter, { transcribe: async (audio: Buffer, language: string | undefined, signal: AbortSignal) => { calls++; return handler(audio, language, signal); } });
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'pc-test', maintenance: false, now: () => clock });
  async function pair() { const enrollment = await backend.auth.enrollment(); return (await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret: enrollment.secret, deviceName: 'Synthetic recorder', operationId: randomUUID() } })).json(); }
  const session = await pair(), headers = { authorization: `Bearer ${session.accessToken}` };
  const send = (payload: unknown, customHeaders = headers) => backend.app.inject({ method: 'POST', url: '/v1/dictation', headers: customHeaders, payload: payload as object });
  return { adapter, backend, headers, session, send, pair, get calls() { return calls; }, setHandler(value: typeof handler) { handler = value; }, advance(ms: number) { clock += ms; },
    async files() { return Promise.all((await readdir(directory)).filter(f => f.endsWith('.json')).map(f => readFile(path.join(directory, f), 'utf8'))); },
    async close() { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); },
  };
}
const payload = (audio = wave()) => ({ operationId: randomUUID(), audioBase64: audio.toString('base64') });

test('recorded dictation is authenticated, additive and leaves no recording or transcript on disk', async () => {
  const f = await fixture(); try {
    assert.equal((await f.send(payload(), {} as typeof f.headers)).statusCode, 401);
    const request = payload();
    const response = await f.send(request); assert.equal(response.statusCode, 200);
    assert.deepEqual(response.json(), { operationId: request.operationId, text: 'Synthetic dictated sentence.' });
    const session = (await f.backend.app.inject({ url: '/v1/session', headers: f.headers })).json();
    assert.equal(session.capabilities.dictation, true); assert.equal(session.capabilities.voice, false);
    assert.equal(f.calls, 1);
    const stored = (await f.files()).join(''); assert.ok(!stored.includes(request.audioBase64)); assert.ok(!stored.includes('Synthetic dictated sentence.'));
  } finally { await f.close(); }
});

test('same dictation operation reuses a transcript and refuses altered audio or language', async () => {
  const f = await fixture(); try {
    const request = payload(); assert.equal((await f.send(request)).statusCode, 200);
    assert.equal((await f.send(request)).statusCode, 200); assert.equal(f.calls, 1);
    const altered = wave(); altered[44] = 1;
    assert.equal((await f.send({ ...request, audioBase64: altered.toString('base64') })).statusCode, 409);
    assert.equal((await f.send({ ...request, language: 'en' })).statusCode, 409); assert.equal(f.calls, 1);
  } finally { await f.close(); }
});

test('dictation validates base64, exact WAV format and duration before transcription', async () => {
  const f = await fixture(); try {
    const stereo = wave(); stereo.writeUInt16LE(2, 22);
    for (const audio of [Buffer.from('not audio'), stereo, wave(100), Buffer.concat([wave(), Buffer.of(1)])]) {
      assert.equal((await f.send(payload(audio))).statusCode, 400);
    }
    assert.equal((await f.send({ ...payload(), audioBase64: '!'.repeat(2_500_000) })).statusCode, 400);
    assert.equal((await f.send({ ...payload(), language: 'en\r\nX-Injected: yes' })).statusCode, 400);
    assert.equal(f.calls, 0);
  } finally { await f.close(); }
});

test('real near-limit sixty-second recording fits while longer recordings fail before dispatch', async () => {
  const f = await fixture(); try {
    const maximum = wave(60000);
    f.setHandler(async audio => { assert.equal(audio.length, 1_920_044); return 'A bounded recording.'; });
    assert.equal((await f.send(payload(maximum))).statusCode, 200);
    assert.equal((await f.send(payload(wave(60001)))).statusCode, 400); assert.equal(f.calls, 1);
  } finally { await f.close(); }
});

test('explicit retry keeps the operation payload and no automatic upstream retry occurs', async () => {
  const f = await fixture(); try {
    const request = payload(); f.setHandler(async () => { throw new HttpError(502, 'dictation_failed', 'Transcription could not finish.', true); });
    assert.equal((await f.send(request)).statusCode, 502); assert.equal(f.calls, 1);
    f.setHandler(async () => 'Explicitly retried.');
    assert.equal((await f.send(request)).json().text, 'Explicitly retried.'); assert.equal(f.calls, 2);
    assert.equal((await f.send(request)).json().text, 'Explicitly retried.'); assert.equal(f.calls, 2);
  } finally { await f.close(); }
});

test('encoded dictation result stays within 64 KiB even when JSON escaping expands text', async () => {
  const f = await fixture(); try {
    f.setHandler(async () => '\0'.repeat(16_384));
    const response = await f.send(payload());
    assert.equal(response.statusCode, 502); assert.equal(response.json().error, 'dictation_response_invalid');
    assert.ok(Buffer.byteLength(response.body) <= 65_536);
    f.setHandler(async () => 'x'.repeat(16_384));
    const valid = await f.send(payload()); assert.equal(valid.statusCode, 200); assert.equal(valid.json().text.length, 16_384);
  } finally { await f.close(); }
});

test('concurrent dictation coalesces, isolates devices and rejects late revoked/account text', async () => {
  const f = await fixture(); try {
    let release!: () => void, started!: () => void;
    const waiting = new Promise<void>(resolve => { started = resolve; });
    f.setHandler(async () => { started(); await new Promise<void>(resolve => { release = resolve; }); return 'Must not leak.'; });
    const request = payload(), pending = f.send(request); await waiting;
    const duplicate = f.send(request);
    assert.equal((await f.send(payload())).statusCode, 429);
    const revoked = await f.backend.app.inject({ method: 'POST', url: '/internal/revoke', headers: { 'x-pc-admin': 'pc-test' }, payload: { deviceId: f.session.deviceId } });
    assert.equal(revoked.statusCode, 200); release();
    const results = await Promise.all([pending, duplicate]);
    assert.ok(results.every(result => [401, 499].includes(result.statusCode)));
    assert.ok(results.every(result => !result.body.includes('Must not leak.'))); assert.equal(f.calls, 1);
  } finally { await f.close(); }
  const changed = await fixture(); try {
    changed.setHandler(async () => { changed.adapter.epoch = 'new-synthetic-account'; return 'Wrong account text.'; });
    const response = await changed.send(payload()); assert.ok([409, 499].includes(response.statusCode)); assert.ok(!response.body.includes('Wrong account text.'));
  } finally { await changed.close(); }
});

test('volatile dictation receipts bound concurrency, retention and duplicate disconnect cancellation', async () => {
  let clock = 0, calls = 0, release!: (value: string) => void, providerSignal!: AbortSignal;
  const cache = new DictationCache(() => clock), request = payload(), first = new AbortController(), second = new AbortController();
  const work = async (_audio: Buffer, signal: AbortSignal) => { calls++; providerSignal = signal; return new Promise<string>(resolve => { release = resolve; }); };
  const one = cache.execute('device-a', request, first.signal, work);
  const two = cache.execute('device-a', request, second.signal, work);
  await Promise.resolve();
  first.abort(); await assert.rejects(one, (error: any) => error.code === 'dictation_cancelled');
  assert.equal(providerSignal.aborted, false); release('Shared result.'); assert.equal((await two).text, 'Shared result.'); assert.equal(calls, 1);
  const fresh = new AbortController();
  assert.equal((await cache.execute('device-a', request, fresh.signal, work)).text, 'Shared result.'); assert.equal(calls, 1);
  clock += DICTATION.ttlMs + 1;
  assert.equal((await cache.execute('device-a', request, fresh.signal, async () => { calls++; return 'After expiry.'; })).text, 'After expiry.'); assert.equal(calls, 2);
  const cancelled = new AbortController();
  const last = cache.execute('device-a', payload(), cancelled.signal, async (_audio, signal) => { providerSignal = signal; return new Promise<string>((_resolve, reject) => signal.addEventListener('abort', () => reject(signal.reason), { once: true })); });
  await Promise.resolve(); cancelled.abort(); await assert.rejects(last); assert.equal(providerSignal.aborted, true);
  // Drain the aborted provider before checking the global gate.
  await new Promise(resolve => setImmediate(resolve));
  const holds: Array<() => void> = [];
  const held = (_audio: Buffer, _signal: AbortSignal) => new Promise<string>(resolve => holds.push(() => resolve('Bounded.')));
  const a = cache.execute('a', payload(), fresh.signal, held), b = cache.execute('b', payload(), fresh.signal, held);
  await assert.rejects(cache.execute('c', payload(), fresh.signal, held), (error: any) => error.code === 'dictation_busy');
  await Promise.resolve(); holds.forEach(resolve => resolve()); await Promise.all([a, b]);
  const bounded = new DictationCache(() => clock);
  for (let i = 0; i < DICTATION.entries; i++) await bounded.execute('a', payload(), fresh.signal, async () => 'Small.');
  await assert.rejects(bounded.execute('a', payload(), fresh.signal, async () => 'Overflow.'), (error: any) => error.code === 'dictation_busy');
  bounded.clear(); assert.equal((await bounded.execute('a', payload(), fresh.signal, async () => 'Cleared.')).text, 'Cleared.');
});

test('a real HTTP disconnect cancels the provider and preserves explicit same-recording retry', async () => {
  const f = await fixture(); try {
    const address = await f.backend.app.listen({ port: 0, host: '127.0.0.1' });
    let started!: () => void, cancelled!: () => void;
    const ready = new Promise<void>(resolve => { started = resolve; }), stopped = new Promise<void>(resolve => { cancelled = resolve; });
    f.setHandler(async (_audio, _language, signal) => {
      started();
      return new Promise<string>((_resolve, reject) => signal.addEventListener('abort', () => { cancelled(); reject(signal.reason); }, { once: true }));
    });
    const controller = new AbortController(), request = payload();
    const response = fetch(`${address}/v1/dictation`, { method: 'POST', headers: { ...f.headers, 'content-type': 'application/json' }, body: JSON.stringify(request), signal: controller.signal });
    await ready; controller.abort(); await assert.rejects(response);
    await Promise.race([stopped, new Promise((_resolve, reject) => { const timer = setTimeout(() => reject(new Error('Disconnected transcription did not cancel')), 2000); timer.unref(); })]);
    await new Promise(resolve => setImmediate(resolve));
    f.setHandler(async () => 'Explicit network retry.');
    assert.equal((await f.send(request)).json().text, 'Explicit network retry.'); assert.equal(f.calls, 2);
  } finally { await f.close(); }
});
