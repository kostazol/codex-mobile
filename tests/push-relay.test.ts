import test from 'node:test';
import assert from 'node:assert/strict';
import { DatabaseSync } from 'node:sqlite';
import { generateKeyPairSync, randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { PushRelay, type RelayDatabase, type PushTransport } from '../services/push-relay/relay.js';
import { FcmTransport } from '../services/push-relay/fcm.js';
import { signedEnvelope, publicIdentity } from '../services/push-relay/protocol.js';

function setup(transport?: PushTransport) {
  const db = new DatabaseSync(':memory:');
  db.exec(readFileSync(new URL('../../services/push-relay/migrations/0001.sql', import.meta.url), 'utf8'));
  let receiptBarrier: (() => Promise<void>) | undefined;
  const database: RelayDatabase = { prepare(sql) { return { bind(...args) { const query = db.prepare(sql); return {
    async first<T>() { const row = (query.get(...args as any[]) ?? null) as T | null; if (sql === 'SELECT digest,state FROM deliveries WHERE id=?') await receiptBarrier?.(); return row; },
    async run() { query.run(...args as any[]); },
  }; } }; } };
  let now = 1_800_000_000_000;
  const delivered: { token: string; data: Record<string, string> }[] = [];
  let outcome: 'accepted' | 'invalid' | 'retry' | 'unknown' = 'accepted';
  const relay = new PushRelay(database, { async send(token, data) { delivered.push({ token, data }); if (transport && data.kind === 'event') return transport.send(token, data); if (outcome === 'unknown') throw Error('Synthetic connection loss'); return outcome; } }, () => now);
  const keys = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  async function call(action: string, payload: unknown, key = keys.privateKey, requestId = randomUUID()) {
    const body = signedEnvelope(key, action, payload, now, requestId);
    return relay.handle(new Request('https://push.example/v1/push', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) }), 'test-peer');
  }
  async function enroll() {
    const start = await call('register', { deviceId: 'phone-1', token: 'a'.repeat(100) });
    assert.equal(start.status, 202);
    const { bindingId } = await start.json() as any;
    const challenge = delivered.at(-1)!.data;
    assert.equal(challenge.kind, 'enrollment');
    assert.equal(challenge.hostId, publicIdentity(keys.publicKey));
    assert.equal((await call('confirm', { bindingId, challenge: challenge.challenge })).status, 200);
    return bindingId as string;
  }
  return { relay, call, enroll, delivered, keys, outcome: (value: typeof outcome) => { outcome = value; }, advance: (ms: number) => { now += ms; }, concurrentReceipts: () => {
    let reads = 0, release!: () => void; const waiting = new Promise<void>(resolve => { release = resolve; });
    receiptBarrier = async () => { if (++reads === 2) release(); await waiting; };
  } };
}

test('relay requires delivered challenge before sending and never forwards arbitrary notification text', async () => {
  const s = setup();
  const response = await s.call('register', { deviceId: 'phone-1', token: 'a'.repeat(100) });
  const { bindingId } = await response.json() as any;
  assert.equal((await s.call('send', { bindingId, eventId: randomUUID(), sealed: 'A'.repeat(64) })).status, 403);
  assert.equal((await s.call('confirm', { bindingId, challenge: 'wrong' })).status, 403);
  assert.equal(s.delivered.length, 1);
  assert.equal((await s.call('send', { bindingId, eventId: randomUUID(), sealed: 'A'.repeat(64), title: 'spam' })).status, 400);
});

test('a confirmed binding is host-scoped, idempotent, revocable and supports token rotation', async () => {
  const s = setup(), bindingId = await s.enroll(), eventId = randomUUID();
  const other = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  assert.equal((await s.call('send', { bindingId, eventId, sealed: 'A'.repeat(64) }, other.privateKey)).status, 403);
  assert.equal((await s.call('send', { bindingId, eventId, sealed: 'A'.repeat(64) })).status, 200);
  assert.equal((await s.call('send', { bindingId, eventId, sealed: 'A'.repeat(64) })).status, 200);
  assert.equal(s.delivered.filter(x => x.data.kind === 'event').length, 1);
  assert.equal((await s.call('send', { bindingId, eventId, sealed: 'B'.repeat(64) })).status, 409);
  await s.call('register', { deviceId: 'phone-1', token: 'b'.repeat(100) });
  const pending = s.delivered.at(-1)!.data;
  assert.equal((await s.call('confirm', { bindingId, challenge: pending.challenge })).status, 200);
  await s.call('send', { bindingId, eventId: randomUUID(), sealed: 'A'.repeat(64) });
  assert.equal(s.delivered.at(-1)!.token, 'b'.repeat(100));
  await s.call('revoke', { bindingId });
  assert.equal((await s.call('send', { bindingId, eventId: randomUUID(), sealed: 'A'.repeat(64) })).status, 403);
});

test('signature tampering, stale requests, replay and expired enrollment fail closed', async () => {
  const s = setup();
  const envelope = signedEnvelope(s.keys.privateKey, 'register', { deviceId: 'phone-1', token: 'a'.repeat(100) }, 1_800_000_000_000);
  envelope.payload = { deviceId: 'phone-1', token: 'b'.repeat(100) };
  const req = () => new Request('https://push.example/v1/push', { method: 'POST', body: JSON.stringify(envelope) });
  assert.equal((await s.relay.handle(req(), 'test-peer')).status, 401);
  const op = randomUUID();
  const first = await s.call('register', { deviceId: 'phone-1', token: 'a'.repeat(100) }, s.keys.privateKey, op);
  const { bindingId } = await first.json() as any;
  assert.equal((await s.call('register', { deviceId: 'phone-1', token: 'a'.repeat(100) }, s.keys.privateKey, op)).status, 409);
  s.advance(11 * 60_000);
  assert.equal((await s.call('confirm', { bindingId, challenge: s.delivered[0]!.data.challenge })).status, 403);
  assert.equal((await s.relay.handle(req(), 'test-peer')).status, 401);
});

test('registration flooding is bounded before repeated FCM calls', async () => {
  const s = setup();
  for (let i = 0; i < 3; i++) assert.equal((await s.call('register', { deviceId: 'phone-1', token: 'a'.repeat(100) })).status, 202);
  assert.equal((await s.call('register', { deviceId: 'phone-1', token: 'a'.repeat(100) })).status, 429);
  assert.equal(s.delivered.length, 3);
});

test('unknown FCM outcomes are never resent; explicit rejection permits retry and UNREGISTERED removes binding', async () => {
  const s = setup(), bindingId = await s.enroll();
  const payload = { bindingId, eventId: randomUUID(), sealed: 'a'.repeat(64) };
  s.outcome('unknown'); assert.equal((await s.call('send', payload)).status, 503);
  s.outcome('accepted'); const repeated = await s.call('send', payload);
  assert.deepEqual(await repeated.json(), { delivery: 'uncertain' });
  assert.equal(s.delivered.filter(x => x.data.kind === 'event').length, 1);
  payload.eventId = randomUUID(); s.outcome('retry'); assert.equal((await s.call('send', payload)).status, 503);
  s.outcome('accepted'); assert.equal((await s.call('send', payload)).status, 200);
  assert.equal(s.delivered.filter(x => x.data.kind === 'event').length, 3);
  payload.eventId = randomUUID(); s.outcome('invalid'); assert.equal((await s.call('send', payload)).status, 410);
  assert.deepEqual(await (await s.call('status', { bindingId })).json(), { active: false });
});

test('concurrent conflicting ciphertext cannot share an accepted event receipt', async () => {
  const s = setup(), bindingId = await s.enroll(), eventId = randomUUID();
  s.concurrentReceipts();
  const responses = await Promise.all(['a', 'b'].map(value => s.call('send', { bindingId, eventId, sealed: value.repeat(64) })));
  assert.deepEqual(responses.map(row => row.status).sort(), [200, 409]);
  assert.equal(s.delivered.filter(x => x.data.kind === 'event').length, 1);
});

for (const failure of ['oauth-unavailable', 'oauth-network', 'oauth-malformed', 'rejected-malformed', 'rejected-config'] as const) {
  test(`relay retries the same event after known non-delivery: ${failure}`, async () => {
    const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
    let failed = false, deliveries = 0;
    const sender = new FcmTransport(JSON.stringify({ project_id: 'test-project', client_email: 'push@test-project.iam.gserviceaccount.com', private_key: keys.privateKey.export({ format: 'pem', type: 'pkcs8' }) }), (async url => {
      if (String(url).includes('oauth2')) {
        if (!failed && failure.startsWith('oauth-')) {
          failed = true;
          if (failure === 'oauth-network') throw new TypeError('Synthetic private authorization connection loss');
          return failure === 'oauth-malformed' ? new Response('not JSON') : Response.json({ error: 'unavailable' }, { status: 503 });
        }
        return Response.json({ access_token: 'synthetic', expires_in: 3600 });
      }
      deliveries++;
      if (!failed) {
        failed = true;
        return failure === 'rejected-malformed' ? new Response('not JSON', { status: 503 }) : Response.json({ error: 'forbidden' }, { status: 403 });
      }
      return Response.json({ name: 'synthetic-message' });
    }) as typeof fetch);
    const s = setup(sender), bindingId = await s.enroll();
    const payload = { bindingId, eventId: randomUUID(), sealed: 'a'.repeat(64) };
    assert.equal((await s.call('send', payload)).status, 503);
    assert.equal((await s.call('send', payload)).status, 200);
    assert.equal(deliveries, failure.startsWith('oauth-') ? 1 : 2);
    assert.deepEqual(await (await s.call('send', payload)).json(), { delivery: 'accepted' });
    assert.equal(deliveries, failure.startsWith('oauth-') ? 1 : 2);
  });
}

test('a malformed successful FCM response remains uncertain and is never dispatched again', async () => {
  const keys = generateKeyPairSync('rsa', { modulusLength: 2048 });
  let deliveries = 0;
  const sender = new FcmTransport(JSON.stringify({ project_id: 'test-project', client_email: 'push@test-project.iam.gserviceaccount.com', private_key: keys.privateKey.export({ format: 'pem', type: 'pkcs8' }) }), (async url => {
    if (String(url).includes('oauth2')) return Response.json({ access_token: 'synthetic', expires_in: 3600 });
    deliveries++; return new Response('not JSON');
  }) as typeof fetch);
  const s = setup(sender), bindingId = await s.enroll();
  const payload = { bindingId, eventId: randomUUID(), sealed: 'a'.repeat(64) };
  assert.equal((await s.call('send', payload)).status, 503);
  assert.deepEqual(await (await s.call('send', payload)).json(), { delivery: 'uncertain' });
  assert.equal(deliveries, 1);
});

test('an explicitly unregistered token can renew and deliver the same rejected event once', async () => {
  const s = setup(), bindingId = await s.enroll();
  const payload = { bindingId, eventId: randomUUID(), sealed: 'a'.repeat(64) };
  s.outcome('invalid'); assert.equal((await s.call('send', payload)).status, 410);
  s.outcome('accepted');
  assert.equal((await s.call('register', { deviceId: 'phone-1', token: 'b'.repeat(100) })).status, 202);
  assert.equal((await s.call('confirm', { bindingId, challenge: s.delivered.at(-1)!.data.challenge })).status, 200);
  assert.equal((await s.call('send', payload)).status, 200);
  assert.deepEqual(await (await s.call('send', payload)).json(), { delivery: 'accepted' });
  assert.equal(s.delivered.filter(row => row.data.kind === 'event').length, 2);
  assert.equal(s.delivered.at(-1)!.token, 'b'.repeat(100));
});
