import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import type { Session } from '../contracts/types.js';

async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-login-isolation-'), directory = await mkdtemp(prefix);
  let now = Date.now(), identityReads = 0;
  const adapter = new MockCodex(), read = adapter.identity.bind(adapter);
  adapter.identity = async () => { identityReads++; return read(); };
  const backend = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin', maintenance: false, now: () => now });
  const pair = async () => {
    const enrollment = await backend.auth.enrollment(), payload = { secret: enrollment.secret, deviceName: 'Synthetic phone', operationId: randomUUID() };
    const reply = await backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload });
    assert.equal(reply.statusCode, 200); return { payload, session: reply.json<Session>() };
  };
  return { backend, pair, get identityReads() { return identityReads; }, advance() { now += 60_001; },
    refresh(session: Session) { return backend.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload: { refreshToken: session.refreshToken, operationId: randomUUID() } }); },
    invalid(headers = {}, remoteAddress = '127.0.0.1') { return backend.app.inject({ method: 'POST', url: '/v1/auth/refresh', headers, remoteAddress, payload: { refreshToken: 'synthetic-invalid-refresh-token', operationId: randomUUID() } }); },
    async close() { await backend.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); },
  };
}

test('anonymous proxy login failures cannot consume valid pairing or either phone refresh budget', async () => {
  const f = await fixture();
  try {
    const a = (await f.pair()).session, b = (await f.pair()).session, initialReads = f.identityReads;
    for (let i = 0; i < 24; i++) {
      const reply = await f.invalid({ 'x-forwarded-for': `198.51.100.${i + 1}` });
      assert.equal(reply.statusCode, i < 10 ? 401 : 429);
    }
    assert.equal(f.identityReads, initialReads, 'Unknown credentials must not invoke native account reads');
    assert.equal((await f.refresh(a)).statusCode, 200); assert.equal((await f.refresh(b)).statusCode, 200);
    assert.ok((await f.pair()).session.deviceId);
    assert.equal((await f.refresh(a)).json<Session>().refreshToken, a.refreshToken);
  } finally { await f.close(); }
});

test('valid login throttling is per device and recovers without rotating permanent phone credentials', async () => {
  const f = await fixture();
  try {
    const a = (await f.pair()).session, b = (await f.pair()).session;
    for (let i = 0; i < 10; i++) assert.equal((await f.refresh(a)).statusCode, 200);
    const limited = await f.refresh(a); assert.equal(limited.statusCode, 429); assert.equal(limited.json().retryable, true);
    assert.equal((await f.refresh(b)).statusCode, 200);
    assert.ok((await f.pair()).session.deviceId);
    f.advance(); const recovered = await f.refresh(a);
    assert.equal(recovered.statusCode, 200); assert.equal(recovered.json<Session>().refreshToken, a.refreshToken);
    assert.equal(recovered.json<Session>().deviceId, a.deviceId);
  } finally { await f.close(); }
});

test('forwarded headers neither evade anonymous throttling nor grant PC administration', async () => {
  const f = await fixture();
  try {
    for (let i = 0; i < 11; i++) {
      const reply = await f.invalid({ 'x-forwarded-for': `198.51.100.${i + 1}`, 'x-real-ip': `192.0.2.${i + 1}` }, '203.0.113.9');
      assert.equal(reply.statusCode, i < 10 ? 401 : 429);
    }
    assert.equal((await f.invalid({}, '203.0.113.10')).statusCode, 401);
    const denied = await f.backend.app.inject({ method: 'POST', url: '/internal/pair', remoteAddress: '203.0.113.9', headers: { 'x-forwarded-for': '127.0.0.1', 'x-real-ip': '127.0.0.1', 'x-pc-admin': 'synthetic-admin' } });
    assert.equal(denied.statusCode, 401);
    const allowed = await f.backend.app.inject({ method: 'POST', url: '/internal/pair', headers: { 'x-pc-admin': 'synthetic-admin' } });
    assert.equal(allowed.statusCode, 200);
  } finally { await f.close(); }
});

test('exact pairing acknowledgements and explicit revocation remain available during anonymous throttling', async () => {
  const f = await fixture();
  try {
    const { payload, session } = await f.pair();
    for (let i = 0; i < 12; i++) await f.invalid();
    const retry = await f.backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload });
    assert.equal(retry.statusCode, 200); assert.deepEqual(retry.json(), session);
    const used = await f.backend.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { ...payload, operationId: randomUUID() } });
    assert.notEqual(used.statusCode, 200);
    await f.backend.auth.revoke(session.deviceId);
    const revoked = await f.refresh(session); assert.equal(revoked.statusCode, 401); assert.equal(revoked.json().error, 'device_revoked');
  } finally { await f.close(); }
});

test('real shared HTTP proxy preserves both phone refreshes while rejecting anonymous login floods', async () => {
  const f = await fixture();
  const address = await f.backend.app.listen({ host: '127.0.0.1', port: 0 });
  const proxy = http.createServer((request, response) => {
    const upstream = http.request(address + request.url, { method: request.method, headers: { 'content-type': 'application/json', 'x-forwarded-for': String(request.headers['x-synthetic-client'] || '198.51.100.1') } }, reply => {
      response.writeHead(reply.statusCode!, { 'content-type': 'application/json' }); reply.pipe(response);
    });
    upstream.on('error', () => { response.writeHead(502); response.end(); }); request.pipe(upstream);
  });
  try {
    await new Promise<void>(resolve => proxy.listen(0, '127.0.0.1', resolve));
    const origin = `http://127.0.0.1:${(proxy.address() as AddressInfo).port}`;
    async function post(route: string, payload: object, client = '198.51.100.1') {
      const result = await fetch(origin + route, { method: 'POST', headers: { 'content-type': 'application/json', 'x-synthetic-client': client }, body: JSON.stringify(payload) });
      return { status: result.status, body: await result.json() as any };
    }
    const phones: Session[] = [];
    for (let i = 0; i < 2; i++) {
      const enrollment = await f.backend.auth.enrollment();
      const paired = await post('/v1/auth/pair', { secret: enrollment.secret, deviceName: `Synthetic phone ${i}`, operationId: randomUUID() }, `198.51.100.${i + 2}`);
      assert.equal(paired.status, 200); phones.push(paired.body);
    }
    for (let i = 0; i < 12; i++) {
      const reply = await post('/v1/auth/refresh', { refreshToken: 'synthetic-invalid-refresh-token', operationId: randomUUID() }, `192.0.2.${i + 1}`);
      assert.equal(reply.status, i < 10 ? 401 : 429);
    }
    for (const phone of phones) {
      const refreshed = await post('/v1/auth/refresh', { refreshToken: phone.refreshToken, operationId: randomUUID() });
      assert.equal(refreshed.status, 200); assert.equal(refreshed.body.deviceId, phone.deviceId);
      assert.equal(refreshed.body.refreshToken, phone.refreshToken);
    }
  } finally {
    proxy.closeAllConnections(); await new Promise<void>(resolve => proxy.close(() => resolve())); await f.close();
  }
});
