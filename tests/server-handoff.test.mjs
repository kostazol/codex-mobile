import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, readdir, rm, symlink, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { createHash, randomUUID } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { prepareLegacyHandoffFixture, validateServerHandoff, observeHandoffOwner } from '../scripts/server-handoff.mjs';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
async function fixture(t) {
  const workspace = await mkdtemp(path.join(tmpdir(), 'codex-handoff-'));
  t.after(() => rm(workspace, { recursive: true, force: true }));
  const state = path.join(workspace, '.local/bff'), directory = path.join(workspace, '.local/legacy-0167-releases', randomUUID());
  await mkdir(state, { recursive: true }); await mkdir(path.join(workspace, 'config')); await mkdir(path.join(directory, 'dist/services/bff'), { recursive: true });
  const config = path.join(workspace, '.local/server.config.json'), codex = path.join(workspace, 'codex.exe');
  await writeFile(codex, 'synthetic executable, never launched'); await writeFile(config, JSON.stringify({ sessionServerPath: codex }));
  await writeFile(path.join(workspace, 'config/push-public.json'), JSON.stringify({ relayOrigin: 'https://relay.example' }));
  const files = [['node.exe', sha('synthetic Node, never launched')], ['dist/services/bff/main.js', sha('synthetic old server, never launched')]];
  await writeFile(path.join(directory, files[0][0]), 'synthetic Node, never launched');
  await writeFile(path.join(directory, files[1][0]), 'synthetic old server, never launched');
  await writeFile(path.join(directory, 'bff.log'), 'private legacy output must not be packaged');
  await writeFile(path.join(workspace, '.local/legacy-0167-restart-plan.json'), JSON.stringify({ schema: 2, port: 8787, state, directory,
    executable: path.join(directory, 'node.exe'), main: path.join(directory, 'dist/services/bff/main.js'), config,
    configSha256: sha(await readFile(config)), codexHome: path.join(workspace, 'profile'), files }));
  const token = 'A'.repeat(43), lease = { pid: 1234, port: 8787, leaseId: randomUUID() };
  await writeFile(path.join(state, 'admin.json'), JSON.stringify({ token, port: 8787 }));
  await writeFile(path.join(state, 'instance.lock'), JSON.stringify(lease));
  await writeFile(path.join(state, 'devices.json'), JSON.stringify({ serverId: 'synthetic-host', accountEpoch: 3, devices: [{ refreshHash: 'synthetic-permanent-key' }] }));
  const request = async (url, options) => {
    assert.equal(url, 'http://127.0.0.1:8787/internal/readiness'); assert.equal(options.headers['x-pc-admin'], token);
    assert.equal(options.redirect, 'error'); return { status: 200, json: async () => ({ ready: true }) };
  };
  const observe = (folder, port) => observeHandoffOwner(folder, port, request);
  const options = { workspace, observe, sourceDigest: async () => 'b'.repeat(64),
    protectHome: home => mkdir(home, { recursive: true }),
    publishBridge: async folder => { await mkdir(folder, { recursive: true }); for (const name of ['CodexMobileBridge.exe', 'CodexMobileBridge.Cli.exe']) await writeFile(path.join(folder, name), 'synthetic Bridge, never launched'); },
    publishServer: async folder => { await mkdir(folder, { recursive: true }); await writeFile(path.join(folder, 'CodexMobile.Server.exe'), 'synthetic C# server, never launched'); } };
  return { workspace, state, directory, options, token, request };
}

test('handoff preparation binds a complete package and keeps production state, preview and startup untouched', async t => {
  const f = await fixture(t), before = await Promise.all(['admin.json', 'instance.lock', 'devices.json'].map(name => readFile(path.join(f.state, name))));
  const result = await prepareLegacyHandoffFixture(f.options); assert.equal(result.prepared, true); assert.equal(result.productionCutover, false); assert.equal(result.readyToApply, false);
  const planBytes = await readFile(result.plan, 'utf8'), plan = JSON.parse(planBytes), settings = JSON.parse(await readFile(path.join(plan.release, 'production.json')));
  assert.equal(settings.preview, false); assert.equal(settings.stateDirectory, f.state); assert.equal(settings.protectedStateDirectory, f.state);
  assert.equal(settings.port, 8787); assert.equal(settings.protectedStateDirectories.length, 3);
  assert.equal(planBytes.includes(f.token), false); assert.equal(planBytes.includes('synthetic-permanent-key'), false);
  assert.equal(plan.files.some(([name]) => name.endsWith('bff.log')), false);
  assert.deepEqual(await readdir(path.join(plan.release, 'runtime')), ['CodexMobile.Server.exe']);
  assert.equal((await validateServerHandoff(result.plan, f.options)).valid, true);
  const after = await Promise.all(['admin.json', 'instance.lock', 'devices.json'].map(name => readFile(path.join(f.state, name)))); assert.deepEqual(after, before);
  assert.deepEqual((await readdir(path.join(f.workspace, '.local'))).sort(), ['bff', 'csharp-handoff', 'legacy-0167-releases', 'legacy-0167-restart-plan.json', 'server.config.json']);
});

test('handoff check refuses changed package, source, configuration and current owner', async t => {
  const f = await fixture(t), result = await prepareLegacyHandoffFixture(f.options), plan = JSON.parse(await readFile(result.plan));
  await assert.rejects(validateServerHandoff(result.plan, { ...f.options, sourceDigest: async () => 'c'.repeat(64) }), /source inputs changed/);
  const config = path.join(f.workspace, '.local/server.config.json'), bytes = await readFile(config);
  await writeFile(config, '{}'); await assert.rejects(validateServerHandoff(result.plan, f.options), /configuration changed/); await writeFile(config, bytes);
  const admin = path.join(f.state, 'admin.json'), original = await readFile(admin);
  await writeFile(admin, JSON.stringify({ port: 8787, pid: 1234, token: 'B'.repeat(43) }));
  await assert.rejects(validateServerHandoff(result.plan, { ...f.options, observe: async () => ({ changed: true }) }), /owner or namespace changed/); await writeFile(admin, original);
  await writeFile(path.join(plan.release, 'app/CodexMobileBridge.exe'), 'changed');
  await assert.rejects(validateServerHandoff(result.plan, f.options), /package changed/);
});

test('handoff refuses stale rollback bytes and traversal entries before sealing a plan', async t => {
  const f = await fixture(t); await writeFile(path.join(f.directory, 'node.exe'), 'changed');
  await assert.rejects(prepareLegacyHandoffFixture(f.options), /rollback runtime changed/);
  const oldFile = path.join(f.workspace, '.local/legacy-0167-restart-plan.json'), old = JSON.parse(await readFile(oldFile)); old.files = [['../node.exe', 'a'.repeat(64)]]; await writeFile(oldFile, JSON.stringify(old));
  await assert.rejects(prepareLegacyHandoffFixture(f.options), /rollback manifest path/);
  assert.equal((await readdir(path.join(f.workspace, '.local/csharp-handoff'))).filter(name => name.endsWith('.json')).length, 0);
});

test('handoff never seals a plan when source or owner changes during package assembly', async t => {
  const f = await fixture(t); let count = 0;
  await assert.rejects(prepareLegacyHandoffFixture({ ...f.options, sourceDigest: async () => (++count === 1 ? 'a' : 'b').repeat(64) }), /Source changed/);
  count = 0; const owner = await f.options.observe(f.state, 8787);
  await assert.rejects(prepareLegacyHandoffFixture({ ...f.options, observe: async () => ++count === 1 ? owner : { ...owner, leaseId: randomUUID() } }), /owner or namespace changed/);
  assert.equal((await readdir(path.join(f.workspace, '.local/csharp-handoff'))).filter(name => name.endsWith('.json')).length, 0);
});

test('handoff rejects a real linked output or production state before creating a package', async t => {
  const f = await fixture(t), outside = path.join(f.workspace, 'outside'); await mkdir(outside);
  const home = path.join(f.workspace, '.local/csharp-handoff'); await symlink(outside, home, process.platform === 'win32' ? 'junction' : 'dir');
  await assert.rejects(prepareLegacyHandoffFixture(f.options), /linked|symbolic/); assert.deepEqual(await readdir(outside), []);
  await rm(home); const state = path.join(f.workspace, '.local/bff'); await rm(state, { recursive: true }); await symlink(outside, state, process.platform === 'win32' ? 'junction' : 'dir');
  await assert.rejects(prepareLegacyHandoffFixture(f.options), /linked|symbolic/); assert.deepEqual(await readdir(outside), []);
});

test('private owner capture refuses cold source, mismatched lease and owner rotation during readiness', async t => {
  const f = await fixture(t);
  await assert.rejects(observeHandoffOwner(f.state, 8787, async () => ({ status: 503, json: async () => ({ ready: false }) })), /must be ready/);
  await assert.rejects(observeHandoffOwner(f.state, 8787, async (...args) => {
    const answer = await f.request(...args); await writeFile(path.join(f.state, 'admin.json'), JSON.stringify({ token: 'B'.repeat(43), port: 8787 })); return answer;
  }), /owner changed/);
  const lease = JSON.parse(await readFile(path.join(f.state, 'instance.lock'))); lease.pid = -1; await writeFile(path.join(f.state, 'instance.lock'), JSON.stringify(lease));
  await assert.rejects(observeHandoffOwner(f.state, 8787, f.request), /live BFF lease/);
});

test('retired Node handoff commands cannot prepare or change an owner', async t => {
  const f = await fixture(t);
  const cli = fileURLToPath(new URL('../scripts/mobile.mjs', import.meta.url));
  const plan = path.join(f.workspace, 'old-plan.json');
  for (const args of [['prepare'], ['check', plan], ['apply', plan, '--confirm', 'old-plan'], ['rollback', plan, '--confirm', 'old-plan']]) {
    const result = spawnSync(process.execPath, [cli, 'server-handoff', ...args], { cwd: f.workspace, encoding: 'utf8', windowsHide: true });
    assert.equal(result.status, 1, result.error?.message);
    assert.match(result.stderr, /Unknown command server-handoff/);
  }
  assert.deepEqual((await readdir(path.join(f.workspace, '.local'))).sort(), ['bff', 'legacy-0167-releases', 'legacy-0167-restart-plan.json', 'server.config.json']);
});

test('malformed private owner records never put credential fragments in the error', async t => {
  const f = await fixture(t); await writeFile(path.join(f.state, 'admin.json'), '{"token":"private-secret-that-must-not-be-logged",');
  await assert.rejects(observeHandoffOwner(f.state, 8787, f.request), error => error.message === 'Invalid private handoff record.');
});
