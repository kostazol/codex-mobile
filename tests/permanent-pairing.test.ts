import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, readFile, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { MockCodex } from '#legacy-bff/mock';
import { LIMITS, type Session } from '../contracts/types.js';

async function fixture() {
  const prefix = path.join(tmpdir(), 'mobile-permanent-pair-'), directory = await mkdtemp(prefix);
  let now = 100000;
  const start = () => createBff({ adapter: new MockCodex(), stateDir: directory, adminToken: 'synthetic', maintenance: false, now: () => now });
  let bff = await start();
  return {
    get bff() { return bff; }, directory,
    advance: (ms: number) => { now += ms; },
    restart: async (edit?: (data: any) => void) => {
      await bff.app.close();
      if (edit) { const file = path.join(directory, 'devices.json'); const data = JSON.parse(await readFile(file, 'utf8')); edit(data); await writeFile(file, JSON.stringify(data)); }
      bff = await start();
    },
    pair: async () => {
      const { secret } = await bff.auth.enrollment();
      const r = await bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload: { secret, deviceName: 'Synthetic permanent device', operationId: randomUUID() } });
      assert.equal(r.statusCode, 200); return r.json<Session>();
    },
    refresh: (s: Session, operationId = randomUUID()) => bff.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload: { refreshToken: s.refreshToken, operationId } }),
    identity: (s: Session) => bff.app.inject({ url: '/v1/session', headers: { authorization: `Bearer ${s.accessToken}` } }),
    close: async () => { await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); },
  };
}

test('legacy expired device credentials survive years offline and restart without reviving revoked devices', async () => {
  const f = await fixture(); try {
    const s = await f.pair(), revoked = await f.pair(); await f.bff.auth.revoke(revoked.deviceId);
    const original = JSON.parse(await readFile(path.join(f.directory, 'devices.json'), 'utf8'));
    f.advance(10 * 365 * 86400000);
    await f.restart(data => { for (const d of data.devices) d.refreshExpiresAt = 100001; });
    assert.equal((await f.identity(s)).statusCode, 401, 'Short access tokens still expire');
    const reply = await f.refresh(s); assert.equal(reply.statusCode, 200, 'Pairing itself must not expire');
    const next = reply.json<Session>(); assert.equal(next.deviceId, s.deviceId); assert.equal(next.refreshToken, s.refreshToken);
    assert.equal((await f.identity(next)).statusCode, 200);
    const stored = JSON.parse(await readFile(path.join(f.directory, 'devices.json'), 'utf8'));
    assert.equal(stored.serverId, original.serverId); assert.equal(stored.accountEpoch, original.accountEpoch);
    assert.deepEqual(stored.devices.map((d: any) => [d.id, d.refreshHash, d.revoked]), original.devices.map((d: any) => [d.id, d.refreshHash, d.revoked]));
    assert.equal((await f.refresh(revoked)).statusCode, 401);
  } finally { await f.close(); }
});

test('lost refresh acknowledgements recover with the phone key after cache expiry and BFF restart', async () => {
  const f = await fixture(); try {
    const s = await f.pair(), op = randomUUID();
    assert.equal((await f.refresh(s, op)).statusCode, 200); // Simulate losing this response.
    f.advance(LIMITS.accessMs + 1); await f.restart();
    const recovered = await f.refresh(s, op); assert.equal(recovered.statusCode, 200);
    const next = recovered.json<Session>(); assert.equal(next.refreshToken, s.refreshToken);
    assert.equal((await f.identity(next)).statusCode, 200);
    const newer = (await f.refresh(s)).json<Session>();
    const repeated = await f.refresh(s, op); assert.equal(repeated.statusCode, 200);
    assert.equal((await f.identity(repeated.json<Session>())).statusCode, 200, 'An exact retry cannot return an access token superseded by another refresh');
    const stored = await readFile(path.join(f.directory, 'devices.json'), 'utf8');
    for (const key of [s.refreshToken, next.accessToken, newer.accessToken]) assert.ok(!stored.includes(key));
    await f.bff.auth.revoke(s.deviceId);
    const denied = await f.refresh(s); assert.equal(denied.statusCode, 401); assert.equal(denied.json().error, 'device_revoked');
    assert.equal((await f.identity(repeated.json<Session>())).json().error, 'device_revoked');
    assert.equal((await f.refresh({ ...s, refreshToken: 'x'.repeat(43) })).statusCode, 401);
  } finally { await f.close(); }
});
