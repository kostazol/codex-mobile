import assert from 'node:assert/strict';
import { mkdtemp, rm, unlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { MockCodex } from '../dist/legacy/services/bff/mock.js';
import { createBff } from '../dist/legacy/services/bff/server.js';

test('PC readiness separates source and storage health and redacts background failures', async () => {
  const directory = await mkdtemp(join(tmpdir(), 'codex-readiness-'));
  const adapter = new MockCodex();
  const sample = 'synthetic-private-error-detail';
  let sourceAvailable = true;
  adapter.identity = async () => {
    if (!sourceAvailable) throw Error(sample);
    return adapter.epoch;
  };
  adapter.list = async () => { throw Error(sample); };
  const { app } = await createBff({ adapter, stateDir: directory, adminToken: 'synthetic-admin' });
  const probe = () => app.inject({ url: '/internal/readiness', headers: { 'x-pc-admin': 'synthetic-admin' } });
  try {
    assert.equal((await app.inject({ url: '/internal/readiness' })).statusCode, 401);
    assert.equal((await app.inject({ url: '/internal/readiness', remoteAddress: '192.0.2.1', headers: { 'x-pc-admin': 'synthetic-admin' } })).statusCode, 401);
    let response = await probe();
    assert.equal(response.statusCode, 200);
    assert.deepEqual(response.json(), {
      apiVersion: 1, ready: true, source: 'ready', storage: 'ready', storageScope: 'metadata-indexes',
      backgroundFailures: { seed: 1, identity: 0, queue: 0, cache: 0, storage: 0, push: 0 },
    });
    sourceAvailable = false;
    response = await probe();
    assert.equal(response.statusCode, 503);
    assert.equal(response.json().source, 'unavailable');
    assert.equal(response.json().storage, 'ready');
    assert.ok(!response.body.includes(sample));
    const live = await app.inject({ url: '/healthz' });
    assert.equal(live.statusCode, 200);
    assert.deepEqual(live.json(), { ok: true, apiVersion: 1 });
    sourceAvailable = true;
    adapter.epoch = 'synthetic-replacement-source';
    response = await probe();
    assert.equal(response.statusCode, 503);
    assert.equal(response.json().source, 'changed');
    assert.ok(!response.body.includes(adapter.epoch));
    adapter.epoch = 'mock-account-v1';
    const journal = join(directory, 'operations.json');
    await writeFile(journal, sample);
    response = await probe();
    assert.equal(response.statusCode, 503);
    assert.equal(response.json().source, 'ready');
    assert.equal(response.json().storage, 'unavailable');
    assert.ok(!response.body.includes(sample));
    await unlink(journal);
    assert.equal((await probe()).statusCode, 200);
  } finally {
    await app.close();
    await rm(directory, { recursive: true, force: true });
  }
});
