import assert from 'node:assert/strict';
import { readFile, readdir, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { createOwnedScratchTree } from '../scripts/owned-scratch-tree.mjs';
import { publishPushClientConfig, pushClientDescriptor } from '../scripts/push-client-config.mjs';

const publicConfig = {
  relayOrigin: 'https://push.example.test/',
  firebaseApplicationId: '1:123456:android:abcd',
  firebaseApiKey: 'fixture_key_for_tests_only',
  firebaseProjectId: 'fixture-project',
  firebaseSenderId: '123456'
};
const descriptor = pushClientDescriptor(publicConfig);

async function fixture(t) {
  const tree = await createOwnedScratchTree(tmpdir(), 'codex-push-client-test-');
  t.after(() => tree.dispose());
  return tree.directory;
}

test('operator Push client input accepts only public Firebase fields bound to its sender and relay', () => {
  assert.deepEqual(descriptor, { schema: 1, ...publicConfig, relayOrigin: 'https://push.example.test' });
  assert.throws(() => pushClientDescriptor({ ...publicConfig, firebaseSenderId: '654321' }), /Invalid public Firebase/);
  assert.throws(() => pushClientDescriptor({ ...publicConfig, relayOrigin: 'https://push.example.test/private' }), /HTTPS Push relay origin/);
  assert.throws(() => pushClientDescriptor({ ...publicConfig, privateKey: 'not-client-configuration' }), /only the five public/);
});

test('operator Push staging preserves other state and is idempotent across Bridge startup', async t => {
  const state = await fixture(t);
  const clients = path.join(state, 'push-client.json');
  const device = path.join(state, 'devices.json');
  await writeFile(device, 'fixture permanent pairing file');
  const initial = async () => ({ hostInstance: 'fixture-host', restartRequired: true });
  const activated = async () => ({ hostInstance: 'fixture-host', restartRequired: false });
  assert.deepEqual(await publishPushClientConfig(state, descriptor, initial),
    { configured: true, changed: true, restartRequired: true });
  assert.deepEqual(JSON.parse(await readFile(clients, 'utf8')), descriptor);
  assert.deepEqual(await publishPushClientConfig(state, descriptor, activated),
    { configured: true, changed: false, restartRequired: false });
  assert.equal(await readFile(device, 'utf8'), 'fixture permanent pairing file');
  assert.deepEqual((await readdir(state)).sort(), ['devices.json', 'push-client.json']);
});

test('operator Push staging refuses a changed owner or another relay without modifying saved state', async t => {
  const state = await fixture(t);
  let observations = 0;
  await assert.rejects(publishPushClientConfig(state, descriptor,
    async () => ({ hostInstance: ++observations, restartRequired: true })), /owner or Push client configuration changed/);
  assert.deepEqual(await readdir(state), []);
  const pin = path.join(state, 'push-v1.json');
  const pinnedState = JSON.stringify({ relay: 'https://other.example.test', devices: {} });
  await writeFile(pin, pinnedState);
  await assert.rejects(publishPushClientConfig(state, descriptor,
    async () => ({ hostInstance: 'fixture-host', restartRequired: false })), /pinned to a different relay/);
  assert.equal(await readFile(pin, 'utf8'), pinnedState);
  assert.deepEqual(await readdir(state), ['push-v1.json']);
});
