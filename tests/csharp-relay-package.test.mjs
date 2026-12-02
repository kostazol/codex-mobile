import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { mkdtemp, readFile, readdir, rm, mkdir, writeFile } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { tmpdir } from 'node:os';
import { prepareRelayRelease, relayDeploymentFiles } from '../scripts/server-relay-package.mjs';
import { stageServerRuntime } from '../scripts/server-package.mjs';
import { digest } from '../scripts/bootstrap.mjs';

test('portable relay release contains a self-contained Linux x64 C# runtime with exact file hashes and no private deployment state', { timeout: 180000 }, async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'codex-relay-package-'));
  try {
    const result = await prepareRelayRelease(home);
    const manifestFile = path.join(result.directory, 'manifest.json');
    assert.equal(await digest(manifestFile), result.manifestSha256);
    const manifest = JSON.parse(await readFile(manifestFile, 'utf8'));
    assert.equal(manifest.target, 'linux-x64'); assert.equal(manifest.selfContained, true);
    assert.equal(manifest.mode, '--push-relay'); assert.equal(manifest.deploymentApproved, false);
    assert.match(manifest.sourceInputs, /^[a-f0-9]{64}$/);
    const binary = await readFile(path.join(result.directory, 'runtime/CodexMobile.Server'));
    assert.deepEqual([...binary.subarray(0, 5)], [127, 69, 76, 70, 2]); // ELF64, not the build host's PE apphost.
    assert.equal(binary.readUInt16LE(18), 62); // x86-64.
    const runtime = JSON.parse(await readFile(path.join(result.directory, 'runtime/CodexMobile.Server.runtimeconfig.json'), 'utf8'));
    assert.equal(runtime.runtimeOptions.framework, undefined);
    assert.ok(runtime.runtimeOptions.includedFrameworks.some(item => item.name === 'Microsoft.AspNetCore.App'));
    const policy = JSON.parse(await readFile(new URL('../scripts/desktop-tools.lock.json', import.meta.url), 'utf8'));
    assert.ok(runtime.runtimeOptions.includedFrameworks.every(item => item.version === policy.runtimeVersion), 'Every bundled framework must use the pinned serviced runtime');
    const components = JSON.parse(await readFile(path.join(result.directory, 'runtime/runtime-components.json'), 'utf8'));
    assert.equal(components.sdkVersion, policy.version); assert.equal(components.runtimeVersion, policy.runtimeVersion); assert.equal(components.target, 'linux-x64');
    assert.deepEqual(components.components, ['Microsoft.NETCore.App', 'Microsoft.AspNetCore.App']);
    const names = await readdir(path.join(result.directory, 'runtime'));
    for (const name of ['libcoreclr.so', 'libhostfxr.so', 'libhostpolicy.so', 'libe_sqlite3.so', 'CodexMobile.Core.dll', 'CodexMobile.Infrastructure.dll']) assert.ok(names.includes(name), name);
    assert.ok(!manifest.files.some(row => /(?:^|\/)(?:node(?:\.exe)?|node_modules|package(?:-lock)?\.json|firebase\.json|devices\.json|push-relay\.sqlite|gcp-target\.json)$/.test(row.path)));
    for (const row of manifest.files) assert.equal(await digest(path.join(result.directory, row.path)), row.sha256, row.path);
    assert.match(await readFile(path.join(result.directory, 'relay.env.example'), 'utf8'), /^Relay__Enabled=false$/m);
    assert.equal(await readFile(path.join(result.directory, 'nginx.conf.example'), 'utf8'), await readFile(new URL('../deploy/push-relay/nginx.conf.example', import.meta.url), 'utf8'));
    for (const name of relayDeploymentFiles) assert.equal(await readFile(path.join(result.directory, name), 'utf8'), await readFile(new URL('../deploy/push-relay/' + name, import.meta.url), 'utf8'), name);
    const before = await readFile(manifestFile);
    await assert.rejects(stageServerRuntime(path.join(result.directory, 'runtime'), { runtime: 'linux-x64' }), /overwrite/);
    assert.deepEqual(await readFile(manifestFile), before);
  } finally { await rm(home, { recursive: true, force: true }); }
});

test('server packaging rejects an unsupported runtime before creating release files', async () => {
  await assert.rejects(stageServerRuntime(path.join(tmpdir(), 'unused-relay-target'), { runtime: 'untrusted-target' }), /Unsupported/);
});

test('relay packaging refuses a deployment template changed during preparation before publishing its manifest', async () => {
  const home = await mkdtemp(path.join(tmpdir(), 'codex-relay-source-'));
  try {
    const workspace = path.join(home, 'source'), releases = path.join(home, 'releases');
    await mkdir(path.join(workspace, 'deploy/push-relay'), { recursive: true });
    execFileSync('git', ['init'], { cwd: workspace, windowsHide: true, stdio: 'pipe' });
    await writeFile(path.join(workspace, 'deploy/push-relay/README.md'), 'original');
    await writeFile(path.join(workspace, 'deploy/push-relay/nginx.conf.example'), 'owned synthetic ingress');
    for (const name of relayDeploymentFiles.filter(name => !['README.md', 'nginx.conf.example', 'relay.env.example'].includes(name)))
      await writeFile(path.join(workspace, 'deploy/push-relay', name), 'owned synthetic deployment file');
    const template = path.join(workspace, 'deploy/push-relay/relay.env.example');
    await writeFile(template, 'Relay__Enabled=false\n');
    await assert.rejects(prepareRelayRelease(releases, { workspace, publish: async directory => {
      await mkdir(directory); await writeFile(path.join(directory, 'synthetic-package'), 'owned synthetic build');
      await writeFile(template, 'Relay__Enabled=true\n');
    } }), /Source changed/);
    const ids = await readdir(releases); assert.equal(ids.length, 1);
    await assert.rejects(readFile(path.join(releases, ids[0], 'manifest.json')), { code: 'ENOENT' });
  } finally { await rm(home, { recursive: true, force: true }); }
});
