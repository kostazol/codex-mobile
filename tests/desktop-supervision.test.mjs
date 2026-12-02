import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, writeFile, rm } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';
import { root, win } from '../scripts/bootstrap.mjs';

test('B2 startup status independently reports actual live supervision without activating anything', { timeout: 35000 }, async () => {
  const directory = await mkdtemp(path.join(tmpdir(), 'codex-bridge-review-'));
  try {
    const dotnet = await pinnedDotnet();
    const env = { ...dotnetEnvironment(dotnet), ...(path.isAbsolute(dotnet)
      ? { DOTNET_ROOT: path.dirname(dotnet), DOTNET_ROOT_X64: path.dirname(dotnet) } : {}) };
    const output = path.join(directory, 'cli');
    const build = spawnSync(dotnet, ['publish', path.join(root, 'apps/desktop/cli/CodexMobile.Bridge.Cli.csproj'),
      '-c', 'Release', '--self-contained', 'false', '--artifacts-path', path.join(directory, 'build'), '-o', output],
    { cwd: root, env, encoding: 'utf8', windowsHide: true, timeout: 20000 });
    assert.equal(build.status, 0, build.stdout + build.stderr);
    const cli = path.join(output, win ? 'CodexMobileBridge.Cli.exe' : 'CodexMobileBridge.Cli');
    const codexHome = path.join(directory, 'codex');
    await mkdir(codexHome);
    const file = path.join(directory, 'preview.json');
    await writeFile(file, JSON.stringify({ schema: 2, preview: true, port: 17932, profileId: 'review-b2',
      stateDirectory: path.join(directory, 'state'), runtimeDirectory: path.join(directory, 'runtime'),
      codexExecutable: process.execPath, codexHome, nativeEnabled: false,
      protectedStateDirectory: path.join(directory, 'production'), protectedStateDirectories: [path.join(directory, 'legacy')] }));
    const result = spawnSync(cli, ['--settings', file, 'startup', 'status'], { env, encoding: 'utf8', windowsHide: true, timeout: 10000 });
    const reply = JSON.parse(result.stdout.trim());
    if (!win) {
      assert.equal(result.status, 3, result.stderr);
      assert.equal(reply.error, 'bridge_unavailable');
      assert.equal(reply.status, null);
      return;
    }
    assert.equal(result.status, 0, result.stderr);
    assert.deepEqual(reply.startup, { enabled: false, mode: 'disabled', autoRecovery: false });
    assert.equal(reply.supervision?.state, 'notRunning',
      'Startup registration alone does not report whether a live supervisor protects this session.');
    assert.equal(reply.supervision.supervisorPid, null);
    assert.equal(reply.supervision.hostPid, null);
  } finally {
    assert.equal(path.dirname(directory), tmpdir());
    await rm(directory, { recursive: true, force: true });
  }
});
