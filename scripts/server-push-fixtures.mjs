import assert from 'node:assert/strict';
import { generateKeyPairSync, randomUUID, randomBytes, createDecipheriv } from 'node:crypto';
import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { DatabaseSync } from 'node:sqlite';
import path from 'node:path';
import { root } from './bootstrap.mjs';
import { relayFreezePlan, relayCaptureSql, relayCaptureFromResults, prepareRelayState } from './server-relay-state.mjs';
import { assertLegacyPushHttpResponse, legacyFixtureErrorDiagnostic } from './server-fixtures.mjs';

// All signing credentials here are newly generated, synthetic and confined to
// the private compatibility corpus. No Firebase account or network is used.
export async function writeLegacyPushFixtures(directory) {
  const { signedEnvelope, publicIdentity, verifyEnvelope, digest } = await import('../dist/services/push-relay/protocol.js');
  const { PushRelay } = await import('../dist/services/push-relay/relay.js');
  const { FcmTransport, FcmFailure } = await import('../dist/services/push-relay/fcm.js');
  const keys = generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  const now = 1800000000000, host = publicIdentity(keys.publicKey), key = keys.privateKey.export({ format: 'pem', type: 'pkcs8' });
  const protocol = [];
  const record = async raw => protocol.push({ raw, host: await verifyEnvelope(JSON.parse(raw), now) });
  for (const raw of ['null', '[]', '{"bindingId":"' + 'a'.repeat(64) + '"}', '{"2":1,"01":2,"1":3,"2":4,"s":"\\ud800","n":9007199254740993}', '{"\\ud800":"\\udfff","v":1e-7,"z":-0}', '['.repeat(300) + '0' + ']'.repeat(300)]) {
    const payload = JSON.parse(raw), envelope = signedEnvelope(keys.privateKey, 'status', payload, now);
    await record(JSON.stringify(envelope).replace('"payload":' + JSON.stringify(payload), '"payload":' + raw));
  }
  const valid = signedEnvelope(keys.privateKey, 'status', { bindingId: 'a'.repeat(64) }, now);
  const variants = [v => v.v = 2, v => v.extra = true, v => delete v.payload, v => v.publicKey.extra = true,
    v => v.issuedAt = now - 120001, v => v.issuedAt += .5, v => v.issuedAt = String(now), v => v.requestId = 'tiny',
    v => v.action = 'arbitrary', v => v.signature = 'a'.repeat(86), v => v.payload.bindingId = 'b'.repeat(64),
    v => v.publicKey.x = '!'.repeat(43), v => v.publicKey.crv = 'P-384'];
  for (const edit of variants) { const copy = structuredClone(valid); edit(copy); await record(JSON.stringify(copy)); }
  await record(JSON.stringify(valid).replace('"v":1', '"v":0,"v":1'));
  assert.equal(protocol.filter(row => row.host === host).length, 7);
  const schema = await readFile(path.join(root, 'services/push-relay/migrations/0001.sql'), 'utf8');
  const transferSource = new DatabaseSync(':memory:');
  try {
    transferSource.exec(schema);
    transferSource.exec("INSERT INTO bindings VALUES ('binding','host','synthetic-token',1800000000000); INSERT INTO challenges VALUES ('challenge','host','synthetic-next-token','proof',1800000060000); INSERT INTO requests VALUES ('request',1800000060000); INSERT INTO deliveries VALUES ('accepted','digest-a','accepted',1800000060000),('unknown','digest-u','uncertain',1800000060000),('future','digest-f','future-outcome',1800000060000); INSERT INTO limits VALUES ('limit',9007199254740993,9223372036854775807)");
    const fence = relayFreezePlan(); transferSource.exec(fence.installSql);
    const capture = relayCaptureFromResults(relayCaptureSql().split(';\n').map(sql => ({ success: true, results: transferSource.prepare(sql).all() })));
    await prepareRelayState(path.join(directory, 'relay-transfer'), capture, { fenceId: fence.id });
  } finally { transferSource.close(); }
  const scenarios = [];
  for (const name of ['lifecycle', 'replay-expiry', 'outcomes', 'flood', 'proof-replacement']) {
    const home = path.join(directory, 'legacy-relay-' + name); await mkdir(home, { recursive: true, mode: 0o700 });
    const db = new DatabaseSync(path.join(home, 'push-relay.sqlite')); db.exec(schema);
    const database = { prepare(sql) { return { bind(...args) { return { async first() { return db.prepare(sql).get(...args) ?? null; }, async run() { db.prepare(sql).run(...args); } }; } }; } };
    let time = now, outcome = 'accepted', proof, oldProof;
    const deliveries = [], steps = [];
    const relay = new PushRelay(database, { async send(token, data) { deliveries.push({ token, data }); if (outcome === 'unknown') throw Error('Synthetic lost FCM acknowledgement'); return outcome; } }, () => time);
    const bindingId = (device = 'phone') => digest(`${host}:${device}`);
    async function call(action, payload, options = {}) {
      time += options.advance ?? 0; outcome = options.outcome ?? 'accepted';
      const input = { ...payload };
      if (input.challenge === '$challenge') input.challenge = proof;
      if (input.challenge === '$oldChallenge') input.challenge = oldProof;
      const envelope = signedEnvelope(keys.privateKey, action, input, time, options.requestId ?? randomUUID());
      const before = deliveries.length;
      const response = await relay.handle(new Request('https://synthetic.invalid/v1/push', { method: 'POST', body: JSON.stringify(envelope) }), 'synthetic-peer');
      const body = await response.json();
      if (action === 'register' && response.status === 202) { oldProof = proof; proof = deliveries.at(-1).data.challenge; }
      const sent = deliveries.slice(before).map(row => ({ token: row.token, data: { ...row.data, ...(row.data.challenge ? { challenge: '$challenge' } : {}) } }));
      steps.push({ action, payload, requestId: envelope.requestId, ...options, expected: { status: response.status, body, sent } });
      return response.status;
    }
    const id = bindingId();
    if (name === 'lifecycle') {
      await call('register', { deviceId: 'phone', token: 'a'.repeat(100) });
      assert.equal(await call('send', { bindingId: id, eventId: 'event', sealed: 'A'.repeat(64) }), 403);
      await call('confirm', { bindingId: id, challenge: 'wrong' }); await call('confirm', { bindingId: id, challenge: '$challenge' });
      await call('send', { bindingId: id, eventId: 'event', sealed: 'A'.repeat(64), title: 'never-forward' });
      await call('send', { bindingId: id, eventId: 'event', sealed: 'A'.repeat(64) });
      await call('send', { bindingId: id, eventId: 'event', sealed: 'A'.repeat(64) });
      await call('send', { bindingId: id, eventId: 'event', sealed: 'B'.repeat(64) });
      await call('register', { deviceId: 'phone', token: 'b'.repeat(100) }); await call('confirm', { bindingId: id, challenge: '$challenge' });
      await call('send', { bindingId: id, eventId: 'rotated', sealed: 'A'.repeat(64) }); await call('status', { bindingId: id });
      await call('revoke', { bindingId: id }); await call('status', { bindingId: id });
    } else if (name === 'replay-expiry') {
      const requestId = randomUUID(); await call('register', { deviceId: 'phone', token: 'a'.repeat(100) }, { requestId });
      await call('register', { deviceId: 'phone', token: 'a'.repeat(100) }, { requestId });
      await call('confirm', { bindingId: id, challenge: '$challenge' }, { advance: 660000 });
    } else if (name === 'flood') {
      for (let i = 0; i < 4; i++) await call('register', { deviceId: 'phone', token: 'a'.repeat(100) });
    } else if (name === 'proof-replacement') {
      await call('register', { deviceId: 'phone', token: 'a'.repeat(100) }); await call('register', { deviceId: 'phone', token: 'b'.repeat(100) });
      await call('confirm', { bindingId: id, challenge: '$oldChallenge' }); await call('confirm', { bindingId: id, challenge: '$challenge' });
    } else {
      await call('register', { deviceId: 'phone', token: 'a'.repeat(100) }); await call('confirm', { bindingId: id, challenge: '$challenge' });
      await call('send', { bindingId: id, eventId: 'unknown', sealed: 'A'.repeat(64) }, { outcome: 'unknown' });
      await call('send', { bindingId: id, eventId: 'unknown', sealed: 'A'.repeat(64) });
      await call('send', { bindingId: id, eventId: 'retry', sealed: 'A'.repeat(64) }, { outcome: 'retry' });
      await call('send', { bindingId: id, eventId: 'retry', sealed: 'A'.repeat(64) });
      await call('send', { bindingId: id, eventId: 'invalid', sealed: 'A'.repeat(64) }, { outcome: 'invalid' });
      await call('status', { bindingId: id });
    }
    db.close(); scenarios.push({ name, steps });
  }
  const rsa = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const account = { project_id: 'synthetic-project', client_email: 'push@synthetic-project.iam.gserviceaccount.com', private_key: rsa.privateKey.export({ format: 'pem', type: 'pkcs8' }) };
  let nested = {}; for (let i = 0; i < 80; i++) nested = { value: nested };
  const fcm = [];
  for (const [name, replies] of [
    ['accepted', [{ access_token: 'synthetic-access', expires_in: 3600 }, { name: 'synthetic-message' }]],
    ['deep-auth', [{ access_token: 'synthetic-access', expires_in: 3600, extra: nested }, { name: 'synthetic-message' }]],
    ['deep-delivery', [{ access_token: 'synthetic-access', expires_in: 3600 }, { name: 'synthetic-message', extra: nested }]],
    ['authorization-redirect', [{ status: 307, raw: 'MUST_NOT_PARSE' }]],
    ['delivery-redirect', [{ access_token: 'synthetic-access', expires_in: 3600 }, { status: 307, raw: 'MUST_NOT_PARSE' }]],
    ['authorization-refused', [{ status: 401, error: 'synthetic' }]],
    ['explicit-retry', [{ access_token: 'synthetic-access', expires_in: 3600 }, { status: 503, error: {} }]],
    ['invalid-token', [{ access_token: 'synthetic-access', expires_in: 3600 }, { status: 404, error: { details: [{ '@type': 'type.googleapis.com/google.firebase.fcm.v1.FcmError', errorCode: 'UNREGISTERED' }] } }]],
    ['generic-not-invalid', [{ access_token: 'synthetic-access', expires_in: 3600 }, { status: 404, error: { details: [{ '@type': 'other', errorCode: 'UNREGISTERED' }] } }]],
    ['oversized', [{ access_token: 'synthetic-access', expires_in: 3600 }, { raw: 'a'.repeat(16385) }]],
    ['malformed', [{ raw: 'not-json' }]],
  ]) {
    let calls = 0;
    const sender = new FcmTransport(JSON.stringify(account), async () => { const { status = 200, raw, ...body } = replies[calls++]; return new Response(raw ?? JSON.stringify(body), { status }); }, () => now);
    let expected; try { expected = { result: await sender.send('synthetic-phone-token', { kind: 'event', sealed: 'opaque' }) }; }
    catch (error) { expected = error instanceof FcmFailure ? { error: { stage: error.stage, status: error.status } } : { error: 'bounded_failure' }; }
    fcm.push({ name, replies: replies.map(({ status = 200, raw, ...body }) => ({ status, raw: raw ?? JSON.stringify(body) })), expected, calls });
  }
  await writeFile(path.join(directory, 'push-cases.json'), JSON.stringify({ now, key, host, protocol, scenarios, account, fcm }));
  return { protocol: protocol.length, scenarios: scenarios.length, fcm: fcm.length };
}

export async function verifyCSharpPushFixtures(directory) {
  const { verifyEnvelope } = await import('../dist/services/push-relay/protocol.js');
  const { PushRelay } = await import('../dist/services/push-relay/relay.js');
  const file = JSON.parse(await readFile(path.join(directory, 'csharp-push.json'), 'utf8'));
  for (const row of file.envelopes) assert.equal(await verifyEnvelope(row, file.now), file.host);
  const db = new DatabaseSync(path.join(directory, 'csharp-relay-state', 'push-relay.sqlite')); let dispatched = 0;
  try {
    const store = { prepare(sql) { return { bind(...args) { return { async first() { return db.prepare(sql).get(...args) ?? null; }, async run() { db.prepare(sql).run(...args); } }; } }; } };
    const relay = new PushRelay(store, { async send() { dispatched++; return 'accepted'; } }, () => file.now);
    const { createPrivateKey } = await import('node:crypto'); const { signedEnvelope } = await import('../dist/services/push-relay/protocol.js');
    for (const [action, payload, expected] of [['status', { bindingId: file.bindingId }, { active: true }], ['send', { bindingId: file.bindingId, eventId: 'uncertain', sealed: 'A'.repeat(64) }, { delivery: 'uncertain' }]]) {
      const body = signedEnvelope(createPrivateKey(file.key), action, payload, file.now);
      const response = await relay.handle(new Request('https://synthetic.invalid/v1/push', { method: 'POST', body: JSON.stringify(body) }), 'synthetic-reverse-peer');
      assert.deepEqual(await response.json(), expected);
    }
    assert.equal(dispatched, 0); return { signatures: file.envelopes.length, restoredBindings: 1, uncertainReceipts: 1, dispatched };
  } finally { db.close(); }
}

function unseal(key, bindingId, eventId, sealed) {
  const bytes = Buffer.from(sealed, 'base64url'), cipher = createDecipheriv('aes-256-gcm', Buffer.from(key, 'base64url'), bytes.subarray(0, 12));
  cipher.setAAD(Buffer.from(`codex-mobile-push-v1:${bindingId}:${eventId}`)); cipher.setAuthTag(bytes.subarray(-16));
  return JSON.parse(Buffer.concat([cipher.update(bytes.subarray(12, -16)), cipher.final()]).toString());
}

export async function writeLegacyPushBridgeFixtures(directory) {
  const { PushBridge, sealPush } = await import('../dist/legacy/services/bff/push.js');
  const { verifyEnvelope } = await import('../dist/services/push-relay/protocol.js');
  const key = randomBytes(32).toString('base64url'), secondKey = randomBytes(32).toString('base64url'), now = 1800000000000;
  const seal = [];
  for (const title of [null, '', '  Project\nname \u202e hidden\u2066 test\0 ', 'Русский чат ' + '🌍'.repeat(100), '\ufeffa\u0085b\u00a0c\ufeff', 'x\ud800y', ' '.repeat(400), 'x'.repeat(239) + '😀']) {
    const event = { kind: 'input', threadId: 'synthetic-chat', eventId: 'synthetic-event', threadTitle: title }, sealed = sealPush(key, 'a'.repeat(64), event, 'synthetic-server', now);
    seal.push({ event, sealed, plain: unseal(key, 'a'.repeat(64), event.eventId, sealed) });
  }
  const scenarios = [];
  for (const name of ['enrollment-restart', 'retry-dedupe-source', 'stale-proof-key-change', 'uncertain-invalid', 'revocation']) {
    const home = path.join(directory, 'legacy-push-bridge-' + name); await mkdir(home, { recursive: true, mode: 0o700 });
    let time = now, authorized = true, response = { status: 200, data: { active: true, delivery: 'accepted' } }, bridge;
    const calls = [], steps = [];
    const decode = (binding, id, ciphertext) => { try { return unseal(key, binding, id, ciphertext); } catch { return unseal(secondKey, binding, id, ciphertext); } };
    const http = async (_url, init) => {
      const value = JSON.parse(init.body); assert.equal(await verifyEnvelope(value, time), (await bridge.status('phone')).hostId);
      const payload = structuredClone(value.payload); if (payload.sealed) payload.sealed = decode(payload.bindingId, payload.eventId, payload.sealed);
      calls.push({ action: value.action, payload }); return Response.json(response.data, { status: response.status });
    };
    const open = () => new PushBridge(home, 'https://synthetic-relay.invalid', 'synthetic-server', () => authorized, http, () => time);
    bridge = open(); await bridge.initialize(); const status = await bridge.status('phone');
    const initial = JSON.parse(await readFile(path.join(home, 'push-v1.json'), 'utf8')); initial.future = { text: '\ud800', '01': 2, '1': 1 };
    await writeFile(path.join(home, 'push-v1.json'), JSON.stringify(initial)); bridge = open(); await bridge.initialize();
    async function step(action, input = {}, options = {}) {
      time += options.advance ?? 0; response = options.response ?? { status: 200, data: { active: true, delivery: 'accepted' } };
      const before = calls.length; let result;
      try {
        let value;
        if (action === 'register') value = await bridge.register('phone', input.token, input.key);
        else if (action === 'confirm') value = await bridge.confirm('phone', input.bindingId ?? status.bindingId, input.challenge);
        else if (action === 'enqueue') await bridge.enqueue(input);
        else if (action === 'tick') await bridge.tick(options.source === undefined ? undefined : async () => options.source);
        else if (action === 'disable') await bridge.disable('phone');
        else if (action === 'clear') await bridge.clearSource();
        else if (action === 'authorized') authorized = input.value;
        else if (action === 'restart') { bridge = open(); await bridge.initialize(); }
        else if (action === 'test') value = await bridge.test('phone');
        result = { result: value ?? null };
      } catch (error) { if (!('status' in error)) throw error; result = { error: { status: error.status, code: error.code, message: error.message, retryable: error.retryable } }; }
      const state = JSON.parse(await readFile(path.join(home, 'push-v1.json'), 'utf8'));
      for (const row of state.outbox) row.sealed = decode(row.bindingId, row.eventId, row.sealed);
      steps.push({ action, input, ...options, expected: { ...result, status: await bridge.status('phone'), targets: bridge.hasTargets(), state, calls: calls.slice(before) } });
    }
    const registration = { token: 'a'.repeat(100), key }, confirmation = { challenge: 'a'.repeat(43) };
    if (name === 'enrollment-restart') {
      await step('test'); await step('register', registration); await step('register', registration); await step('restart'); await step('register', registration);
      await step('register', registration, { advance: 600001, response: { status: 503, data: { error: 'delivery_retry' } } }); await step('register', registration); await step('confirm', confirmation);
    } else if (name === 'stale-proof-key-change') {
      await step('register', registration); await step('register', { ...registration, key: secondKey });
      await step('confirm', confirmation, { response: { status: 403, data: { error: 'challenge_invalid' } } }); await step('confirm', confirmation); await step('confirm', confirmation);
      await step('confirm', { ...confirmation, bindingId: 'b'.repeat(64) });
    } else {
      await step('register', registration); await step('confirm', confirmation);
      const event = { kind: 'completed', threadId: 'synthetic-chat', eventId: 'stable-event', threadTitle: 'Original chat\n title 🌍' };
      await step('enqueue', event);
      if (name === 'retry-dedupe-source') {
        await step('restart'); await step('enqueue', { ...event, threadTitle: 'Later rename' });
        await step('tick', {}, { response: { status: 503, data: { error: 'delivery_retry' } } }); await step('tick');
        await step('tick', {}, { advance: 10001 }); await step('enqueue', event);
        await step('enqueue', { ...event, eventId: 'source-old' }); await step('clear'); await step('tick');
        await step('enqueue', { ...event, eventId: 'fresh' }); await step('tick', {}, { source: false }); await step('clear');
      } else if (name === 'uncertain-invalid') {
        await step('tick', {}, { response: { status: 202, data: { delivery: 'uncertain' } } });
        await step('enqueue', { ...event, eventId: 'invalid-event' }); await step('tick', {}, { response: { status: 410, data: { error: 'token_invalid' } } }); await step('tick');
      } else {
        await step('authorized', { value: false }); await step('tick'); await step('enqueue', { ...event, eventId: 'revoked' });
        await step('authorized', { value: true }); await step('disable', {}, { response: { status: 503, data: { error: 'synthetic' } } });
        await step('register', registration);
      }
    }
    scenarios.push({ name, initial, steps });
  }
  await writeFile(path.join(directory, 'push-bridge-cases.json'), JSON.stringify({ now, key, secondKey, seal, scenarios }));
  await writeLegacyPushHttpFixtures(directory, key);
  return { seal: seal.length, scenarios: scenarios.length };
}

async function writeLegacyPushHttpFixtures(directory, key) {
  const { createBff } = await import('../dist/legacy/services/bff/server.js'); const { MockCodex } = await import('../dist/legacy/services/bff/mock.js');
  const scenarios = [];
  for (const configured of [true, false]) {
    const home = path.join(directory, 'push-http-' + randomUUID()); await mkdir(home, { recursive: true, mode: 0o700 }); let now = 1800000000000;
    const calls = []; const source = new MockCodex();
    const bff = await createBff({ adapter: source, stateDir: home, adminToken: 'synthetic-local-admin', maintenance: false, now: () => now,
      ...(configured ? { pushRelay: 'https://synthetic-relay.invalid', pushFetch: async (_url, init) => { calls.push(JSON.parse(init.body).action); return Response.json({ active: true, delivery: 'accepted' }); } } : {}) });
    let requestErrors = [];
    bff.app.addHook('onError', async (_request, _reply, error) => {
      if (requestErrors.length < 8) requestErrors.push(legacyFixtureErrorDiagnostic(error));
    });
    const sessions = []; for (let i = 0; i < 2; i++) { const e = await bff.auth.enrollment(); sessions.push(await bff.auth.pair(e.secret, 'Synthetic ' + i, randomUUID(), bff.identity())); }
    const auth = await readFile(path.join(home, 'devices.json'), 'utf8'), initial = configured ? await readFile(path.join(home, 'push-v1.json'), 'utf8') : null;
    const current = await bff.app.inject({ url: '/v1/push', headers: { authorization: 'Bearer ' + sessions[0].accessToken } });
    try { assertLegacyPushHttpResponse(configured, -1, { route: '' }, current.statusCode, current.json(), requestErrors); }
    catch (error) { await bff.app.close(); throw error; }
    const status = configured ? current.json() : null;
    const registration = { token: 'a'.repeat(100), key };
    const actions = [
      ...['', '/register', '/confirm', '/disable', '/test'].map(route => ({ method: route ? 'POST' : 'GET', route, device: null, body: {} })),
      { route: '', method: 'GET' }, { route: '/test', body: {} },
      { route: '/register', body: { ...registration, extra: true } }, { route: '/register', body: {} }, { route: '/register', body: [] },
      { route: '/register', body: { token: 'bad token', key } }, { route: '/register', body: { token: 'x'.repeat(31), key } },
      { route: '/register', body: { token: 'a'.repeat(100), key: ['a'.repeat(43)] } },
      { route: '/disable', body: { extra: true } }, { route: '/register', body: registration },
      { route: '/confirm', device: 1, body: { bindingId: status?.bindingId ?? 'a'.repeat(64), challenge: 'a'.repeat(43) } },
      { route: '/confirm', body: { bindingId: status?.bindingId ?? 'a'.repeat(64), challenge: 'a'.repeat(43) } },
      { route: '', method: 'GET' }, { route: '/test', body: {} }, { route: '/disable', body: {} }, { route: '', method: 'GET' },
      { route: '/test', body: {}, advance: 60001 },
      { route: '/register', body: registration, contentType: 'text/plain' },
      ...['/register', '/confirm', '/test', '/disable'].map(route => ({ route, body: [{}] })),
      ...[8192, 8193].map(bytes => ({ route: '/register', body: registration, bytes, advance: 60001 })),
      ...[8192, 8193].map(bytes => ({ route: '/confirm', body: { bindingId: status?.bindingId ?? 'a'.repeat(64), challenge: 'a'.repeat(43) }, bytes })),
      ...[8192, 8193].map(bytes => ({ route: '/test', body: {}, bytes })),
      ...[8192, 8193].map(bytes => ({ route: '/disable', body: {}, bytes })),
    ];
    const steps = [];
    try {
      for (const action of actions) {
        requestErrors = [];
        now += action.advance ?? 0; const method = action.method ?? 'POST', headers = {};
        if (action.device !== null) headers.authorization = 'Bearer ' + sessions[action.device ?? 0].accessToken;
        if (method === 'POST') headers['content-type'] = action.contentType ?? 'application/json';
        const response = await bff.app.inject({ method, url: '/v1/push' + action.route, headers, ...(method === 'POST' ? { payload: JSON.stringify(action.body).padEnd(action.bytes ?? 0, ' ') } : {}) });
        const responseBody = response.json();
        assertLegacyPushHttpResponse(configured, steps.length, action, response.statusCode, responseBody, requestErrors);
        steps.push({ action, status: response.statusCode, body: responseBody });
      }
    } finally { await bff.app.close(); }
    await writeFile(path.join(home, 'devices.json'), auth); if (initial) await writeFile(path.join(home, 'push-v1.json'), initial);
    scenarios.push({ configured, home, sessions, steps, calls });
  }
  await writeFile(path.join(directory, 'push-http-cases.json'), JSON.stringify(scenarios));
}

export async function verifyCSharpPushBridgeFixtures(directory) {
  const { PushBridge } = await import('../dist/legacy/services/bff/push.js'); const { verifyEnvelope } = await import('../dist/services/push-relay/protocol.js');
  const row = JSON.parse(await readFile(path.join(directory, 'csharp-push-bridge.json'), 'utf8')); let sends = 0;
  const bridge = new PushBridge(path.join(directory, 'csharp-push-bridge-state'), 'https://synthetic-relay.invalid', 'synthetic-server', () => true, async (_url, init) => {
    const body = JSON.parse(init.body); assert.equal(await verifyEnvelope(body, row.now), row.hostId);
    if (body.action === 'send') { sends++; assert.deepEqual(unseal(row.key, row.bindingId, body.payload.eventId, body.payload.sealed), row.plain); }
    return Response.json({ delivery: 'accepted' });
  }, () => row.now);
  await bridge.initialize(); assert.equal((await bridge.status('phone')).hostId, row.hostId);
  await bridge.enqueue({ kind: 'completed', threadId: 'synthetic-chat', eventId: row.plain.eventId, threadTitle: 'Should not replace observation' });
  await bridge.tick(); await bridge.tick(); assert.equal(sends, 1);
  return { permanentSigningIdentity: true, ciphertext: 1, retainedEventTime: true, sends, duplicateSends: 0 };
}

export async function writeLegacyPushObserverFixtures(directory) {
  const { PushObserver, pushTransition } = await import('../dist/legacy/services/bff/push-observer.js');
  const { setImmediate } = await import('node:timers/promises');
  const state = (turn, status, runtime = status === 'inProgress' ? 'active' : 'idle', requests = []) => ({ resumeState: 'resumed', requests, threadRuntimeStatus: { type: runtime }, turns: [{ turnId: turn, status }] });
  const transitions = [];
  const transition = (previous, current, queued = false) => { const result = pushTransition('chat', queued, previous, current); transitions.push({ previous: previous ?? null, current: current ?? null, queued, result: result?.kind === 'input' ? { ...result, eventId: '$input' } : result }); };
  transition(undefined, state('one', 'completed')); transition(state('one', 'inProgress'), state('one', 'completed'));
  transition(state('one', 'inProgress'), state('two', 'completed')); transition(state('one', 'inProgress'), state('one', 'failed'));
  transition(state('one', 'inProgress'), state('one', 'interrupted')); transition(state('one', 'inProgress'), state('one', 'completed'), true);
  transition(state('one', 'inProgress'), state('one', 'inProgress', 'active', [{}]));
  transition(state('one', 'inProgress'), { ...state('one', 'completed'), resumeState: 'not-resumed' });
  transition({ resumeState: 'resumed', turnHistory: { history: { entitiesByKey: { p: { turnId: 'older', status: 'inProgress' } } } } }, { resumeState: 'resumed', turnHistory: { history: { entitiesByKey: { p: { turnId: 'older', status: 'completed' } } } } });
  transition(state('one', 'inProgress'), { ...state('one', 'completed'), turns: [...state('one', 'completed').turns, { turnId: 'two', status: 'inProgress' }] });
  const scenarios = [];
  for (const name of ['drained', 'queued', 'legacy-queued', 'legacy-invalid', 'legacy-null', 'truncated', 'wrong-thread', 'read-failure', 'next-turn', 'source-change', 'disconnect', 'no-targets', 'runtime-idle', 'questions', 'mcp', 'question-failure', 'subscription-lost']) {
    let now = 1000, epoch = 'source', targets = true, queueKind = 'empty', questionIds = [], failQuestions = false, reads = 0, currentState, valid = true;
    const thread = { id: 'chat', title: 'Synthetic project', phase: 'running', queued: false, updatedAt: 1, project: null };
    const events = [], steps = [];
    const empty = () => ({ schemaVersion: 1, threadId: thread.id, source: 'codex', items: [], truncated: false, revision: 'queue', observedAt: now });
    const queue = () => { const page = empty(); if (queueKind === 'queued') page.items = [{}]; if (queueKind === 'legacy-queued') page.legacyItems = [{}]; if (queueKind === 'legacy-invalid') page.legacyItems = {}; if (queueKind === 'legacy-null') page.legacyItems = null; if (queueKind === 'truncated') page.truncated = true; if (queueKind === 'wrong-thread') page.threadId = 'wrong'; return page; };
    const adapter = { identity: async () => epoch, list: async () => ({ priority: [thread], recent: [], nextCursor: null }),
      questions: async () => { if (failQuestions) throw Error('Synthetic question outage'); return { questions: questionIds.map(id => ({ id, answer: null })) }; },
      readSharedQueue: async () => { reads++; if (queueKind === 'read-failure') throw Error('Synthetic queue outage'); return queue(); } };
    const observer = new PushObserver(adapter, { hasTargets: () => targets, enqueue: async (event, _only, admit) => { if (!admit || await admit() !== false) events.push(event); }, clearSource: async () => {}, tick: async () => {} }, () => now);
    const status = observer.status;
    status.connect = async () => { status.available = true; }; status.track = () => {}; status.refreshPushSubscriptions = () => {}; status.observed = () => failQuestions ? [{ ...thread, id: 'unavailable', phase: 'waiting' }] : [thread];
    status.isCurrentPushState = (_id, value) => status.available && valid && value === currentState && thread.phase === 'idle';
    const normalize = event => ({ kind: event.kind, threadId: event.threadId, eventId: event.kind === 'input' && /^[a-f0-9-]{36}$/.test(event.eventId) ? '$input' : event.eventId, threadTitle: event.threadTitle });
    async function step(action, input = {}) {
      if (action === 'tick') { now += input.advance ?? 0; await observer.tick(); }
      else if (action === 'emit') { const before = currentState; currentState = input.state; thread.phase = currentState.requests?.length ? 'waiting' : currentState.threadRuntimeStatus?.type === 'active' ? 'running' : 'idle'; status.onPushState(thread, before, currentState); }
      else if (action === 'queue') queueKind = input.kind;
      else if (action === 'source') epoch = input.epoch;
      else if (action === 'targets') targets = input.value;
      else if (action === 'disconnect') status.available = false;
      else if (action === 'questions') questionIds = input.ids;
      else if (action === 'question-failure') failQuestions = true;
      else if (action === 'lost') valid = false;
      await setImmediate(); steps.push({ action, input, expected: { events: events.map(normalize), reads } });
    }
    try {
      await step('tick');
      if (name === 'questions') { await step('questions', { ids: ['ordinary-question'] }); await step('tick'); await step('tick'); }
      else if (name === 'mcp') { await step('questions', { ids: ['mcp-confirmation:synthetic'] }); await step('emit', { state: state('one', 'inProgress') }); await step('emit', { state: state('one', 'inProgress', 'active', [{}]) }); await step('tick'); }
      else {
        await step('emit', { state: state('one', 'inProgress') }); await step('emit', { state: state('one', 'completed', name === 'runtime-idle' ? 'active' : 'idle') });
        if (['queued', 'legacy-queued', 'legacy-invalid', 'legacy-null', 'truncated', 'wrong-thread', 'read-failure'].includes(name)) await step('queue', { kind: name });
        if (name === 'next-turn') await step('emit', { state: state('two', 'inProgress') });
        if (name === 'source-change') await step('source', { epoch: 'other' });
        if (name === 'disconnect') await step('disconnect');
        if (name === 'no-targets') await step('targets', { value: false });
        if (name === 'subscription-lost') await step('lost');
        if (name === 'question-failure') await step('question-failure');
        await step('tick', { advance: 5001 });
        if (name === 'runtime-idle') { await step('emit', { state: state('one', 'completed') }); await step('tick'); }
        if (['legacy-invalid', 'legacy-null', 'truncated', 'wrong-thread', 'read-failure'].includes(name)) { await step('queue', { kind: 'empty' }); await step('tick', { advance: 5001 }); }
        await step('tick', { advance: 5001 });
      }
    } finally { await observer.close(); }
    scenarios.push({ name, steps });
  }
  assert.equal(scenarios.find(row => row.name === 'legacy-queued').steps.at(-1).expected.events.length, 0);
  await writeFile(path.join(directory, 'push-observer-cases.json'), JSON.stringify({ transitions, scenarios }));
  return { transitions: transitions.length, scenarios: scenarios.length };
}
