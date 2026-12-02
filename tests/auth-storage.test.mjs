import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, rmdir, rm, readFile, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { Auth } from '../dist/legacy/services/bff/auth.js';
import { createBff } from '../dist/legacy/services/bff/server.js';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { writePrivateFile } from '../dist/legacy/services/bff/private-file.js';

async function fixture() {
  const prefix = path.join(os.tmpdir(), 'codex-auth-storage-review-'), directory = await mkdtemp(prefix);
  const auth = new Auth(directory); await auth.initialize('synthetic-source');
  return { auth, directory, blocker: path.join(directory, 'devices.json.tmp'), identity: { ...auth.identity, capabilities: {} },
    async reopen() { const next = new Auth(directory); await next.initialize('synthetic-source'); return next; },
    async close() { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); } };
}

test('malformed authorization state refuses startup and preserves the original file', async () => {
  const f = await fixture();
  try {
    const file = path.join(f.directory, 'devices.json');
    const prior = JSON.parse(await readFile(file, 'utf8'));
    const malformed = JSON.stringify({ ...prior, devices: [{ id: randomUUID(), name: 'Incomplete device' }] });
    await writeFile(file, malformed);
    await assert.rejects(f.reopen(), /Invalid authentication state/);
    assert.equal(await readFile(file, 'utf8'), malformed);
    await writeFile(file, JSON.stringify(prior));
    const restored = await f.reopen();
    assert.throws(() => restored.authorize(undefined), { status: 401, code: 'unauthorized' });
  } finally { await f.close(); }
});

test('failed pairing cannot return an unsaved cached credential on an exact retry', async () => {
  const f = await fixture();
  try {
    const enrollment = await f.auth.enrollment(), operationId = randomUUID();
    await mkdir(f.blocker);
    const pair = () => f.auth.pair(enrollment.secret, 'Synthetic storage test', operationId, f.identity);
    await assert.rejects(pair(), { status: 503, code: 'auth_storage_unavailable', retryable: true });
    await assert.rejects(pair(), { status: 503, code: 'auth_storage_unavailable', retryable: true });
    await rmdir(f.blocker);
    const result = await pair(), reopened = await f.reopen();
    assert.equal(reopened.authorize(result.accessToken), result.deviceId);
    assert.equal((await reopened.refresh(result.refreshToken, randomUUID(), f.identity)).deviceId, result.deviceId);
  } finally { await f.close(); }
});

test('failed token refresh cannot return an unsaved cached credential on an exact retry', async () => {
  const f = await fixture();
  try {
    const enrollment = await f.auth.enrollment();
    const original = await f.auth.pair(enrollment.secret, 'Synthetic storage test', randomUUID(), f.identity);
    const operationId = randomUUID();
    await mkdir(f.blocker);
    const refresh = () => f.auth.refresh(original.refreshToken, operationId, f.identity);
    await assert.rejects(refresh(), { status: 503, code: 'auth_storage_unavailable', retryable: true });
    await assert.rejects(refresh(), { status: 503, code: 'auth_storage_unavailable', retryable: true });
    assert.equal(f.auth.authorize(original.accessToken), original.deviceId);
    await rmdir(f.blocker);
    const result = await refresh(), reopened = await f.reopen();
    assert.equal(result.refreshToken, original.refreshToken);
    assert.equal(reopened.authorize(result.accessToken), original.deviceId);
  } finally { await f.close(); }
});

test('another enrollment cannot persist a phantom device from a failed pairing', async () => {
  const f = await fixture();
  try {
    const first = await f.auth.enrollment(), second = await f.auth.enrollment();
    await mkdir(f.blocker);
    await assert.rejects(f.auth.pair(first.secret, 'Unacknowledged phone', randomUUID(), f.identity));
    assert.equal(f.auth.devices().length, 0);
    await rmdir(f.blocker);
    const paired = await f.auth.pair(second.secret, 'Independent phone', randomUUID(), f.identity);
    const disk = JSON.parse(await readFile(path.join(f.directory, 'devices.json'), 'utf8'));
    assert.equal(disk.devices.length, 1); assert.equal(disk.devices[0].id, paired.deviceId);
    const recovered = await f.auth.pair(first.secret, 'Recovered phone', randomUUID(), f.identity);
    assert.notEqual(recovered.deviceId, paired.deviceId);
    assert.equal((await f.reopen()).devices().length, 2);
  } finally { await f.close(); }
});

test('failed source epoch persistence cannot become a no-op successful retry', async () => {
  const f = await fixture();
  try {
    await mkdir(f.blocker);
    await assert.rejects(f.auth.setSourceEpoch('synthetic-next-source'), { code: 'auth_storage_unavailable' });
    assert.equal(f.auth.sourceEpoch, 'synthetic-source');
    await assert.rejects(f.auth.setSourceEpoch('synthetic-next-source'), { code: 'auth_storage_unavailable' });
    await rmdir(f.blocker);
    await f.auth.setSourceEpoch('synthetic-next-source');
    assert.equal((await f.reopen()).sourceEpoch, 'synthetic-next-source');
  } finally { await f.close(); }
});

test('failed revocation denies access refresh and cached issuance until its durable retry completes', async () => {
  const f = await fixture();
  try {
    const enrollment = await f.auth.enrollment(), operationId = randomUUID();
    const paired = await f.auth.pair(enrollment.secret, 'Synthetic revoked phone', operationId, f.identity);
    await mkdir(f.blocker);
    await assert.rejects(f.auth.revoke(paired.deviceId), { code: 'auth_storage_unavailable' });
    assert.throws(() => f.auth.authorize(paired.accessToken), { code: 'device_revoked' });
    await assert.rejects(f.auth.refresh(paired.refreshToken, randomUUID(), f.identity), { code: 'device_revoked' });
    assert.throws(() => f.auth.admitLogin('127.0.0.1', { kind: 'refresh', refreshToken: paired.refreshToken, operationId: randomUUID() }), { code: 'device_revoked' });
    await assert.rejects(f.auth.pair(enrollment.secret, 'Synthetic revoked phone', operationId, f.identity), { code: 'enrollment_invalid' });
    await rmdir(f.blocker); await f.auth.revoke(paired.deviceId);
    const reopened = await f.reopen();
    assert.throws(() => reopened.authorize(paired.accessToken), { code: 'device_revoked' });
    await assert.rejects(reopened.refresh(paired.refreshToken, randomUUID(), f.identity), { code: 'device_revoked' });
  } finally { await f.close(); }
});

test('HTTP pairing and refresh report retryable storage errors and only acknowledge reopenable credentials', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-auth-http-storage-review-'), directory = await mkdtemp(prefix);
  let bff = await createBff({ adapter: new MockCodex(), stateDir: directory, adminToken: 'synthetic-review', maintenance: false });
  const blocker = path.join(directory, 'devices.json.tmp');
  const checkFailure = reply => {
    assert.equal(reply.statusCode, 503); assert.equal(reply.json().error, 'auth_storage_unavailable'); assert.equal(reply.json().retryable, true);
  };
  try {
    const enrollment = await bff.auth.enrollment(), payload = { secret: enrollment.secret, deviceName: 'Synthetic storage phone', operationId: randomUUID() };
    const pair = () => bff.app.inject({ method: 'POST', url: '/v1/auth/pair', payload });
    await mkdir(blocker); checkFailure(await pair()); checkFailure(await pair());
    await rmdir(blocker);
    const paired = await pair(); assert.equal(paired.statusCode, 200); const session = paired.json();
    const refreshPayload = { refreshToken: session.refreshToken, operationId: randomUUID() };
    const refresh = () => bff.app.inject({ method: 'POST', url: '/v1/auth/refresh', payload: refreshPayload });
    await mkdir(blocker); checkFailure(await refresh()); checkFailure(await refresh());
    assert.equal((await bff.app.inject({ url: '/v1/session', headers: { authorization: `Bearer ${session.accessToken}` } })).statusCode, 200);
    await rmdir(blocker); const refreshed = await refresh(); assert.equal(refreshed.statusCode, 200);
    const next = refreshed.json(); assert.equal(next.refreshToken, session.refreshToken);
    await bff.app.close(); bff = await createBff({ adapter: new MockCodex(), stateDir: directory, adminToken: 'synthetic-review', maintenance: false });
    assert.equal((await bff.app.inject({ url: '/v1/session', headers: { authorization: `Bearer ${next.accessToken}` } })).statusCode, 200);
  } finally {
    await bff.app.close(); assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true });
  }
});

test('an ambiguous refreshed-token replacement keeps permanent pairing recoverable after reopen', async () => {
  const prefix = path.join(os.tmpdir(), 'codex-auth-ambiguous-review-'), directory = await mkdtemp(prefix);
  let failAfterReplacement = false;
  try {
    const auth = new Auth(directory, Date.now, async (file, text) => {
      await writePrivateFile(file, text);
      if (failAfterReplacement) throw Object.assign(new Error('Synthetic replacement acknowledgement loss'), { code: 'EIO' });
    });
    await auth.initialize('synthetic-source');
    const identity = { ...auth.identity, capabilities: {} }, enrollment = await auth.enrollment();
    const original = await auth.pair(enrollment.secret, 'Synthetic permanent phone', randomUUID(), identity);
    failAfterReplacement = true;
    const operationId = randomUUID();
    await assert.rejects(auth.refresh(original.refreshToken, operationId, identity), { code: 'auth_storage_unavailable' });
    await assert.rejects(auth.refresh(original.refreshToken, operationId, identity), { code: 'auth_storage_unavailable' });
    assert.equal(auth.authorize(original.accessToken), original.deviceId);
    // Stop using the first instance before reopening: production has one owner.
    const reopened = new Auth(directory); await reopened.initialize('synthetic-source');
    const recovered = await reopened.refresh(original.refreshToken, randomUUID(), identity);
    assert.equal(recovered.deviceId, original.deviceId); assert.equal(recovered.refreshToken, original.refreshToken);
    assert.equal(reopened.authorize(recovered.accessToken), original.deviceId);
  } finally { assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true }); }
});
