import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import { root, win } from '../scripts/bootstrap.mjs';
import { dotnetEnvironment, pinnedDotnet } from '../scripts/dotnet-sdk.mjs';

const cases = {
  setup: 'tests/windows-installer-setup.test.ps1',
  'setup-ui': 'scripts/windows-installer/tests/setup-ui.test.ps1',
  'shutdown-inspection': 'scripts/windows-installer/tests/shutdown-inspection.test.ps1',
  prerequisites: 'tests/windows-installer-prerequisites.test.ps1',
  pair: 'tests/windows-installer-pair.test.ps1',
  update: 'scripts/windows-installer/tests/update-contract.test.ps1',
  'app-server-update': 'scripts/windows-installer/tests/app-server-update.test.ps1',
  'app-server-cache': 'scripts/windows-installer/tests/app-server-cache.test.ps1',
  'paired-transaction': 'tests/windows-installer-paired-transaction.test.ps1',
};
for (const [name, file] of Object.entries(cases)) {
  test(`Windows installer ${name} checks`, { skip: !win }, () => {
    const powershell = path.join(process.env.SystemRoot, 'System32/WindowsPowerShell/v1.0/powershell.exe');
    // The full transaction matrix also exercises controller discovery and recovery waits.
    const timeout = name === 'update' ? 180000 : 30000;
    const result = spawnSync(powershell, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
      '-File', path.join(root, file)], {
      cwd: root, encoding: 'utf8', windowsHide: true, timeout
    });
    assert.equal(result.status, 0, result.error?.message || result.stdout + result.stderr);
  });
}

test('Windows launcher gracefully switches only the exact hidden Desktop owner', { skip: !win }, async () => {
  const dotnet = await pinnedDotnet();
  const project = path.join(root, 'scripts/windows-installer/tests/launcher-switching/LauncherSwitching.Tests.csproj');
  const result = spawnSync(dotnet, ['run', '--project', project, '--configuration', 'Release'], {
    cwd: root, env: dotnetEnvironment(dotnet), encoding: 'utf8', windowsHide: true, timeout: 120000,
  });
  assert.equal(result.status, 0, result.error?.message || result.stdout + result.stderr);
});

test('a connected shared Desktop stays quiet even when the version differs from the tested baseline', async () => {
  const source = await readFile(path.join(root, 'scripts/windows-installer/launcher/Program.cs'), 'utf8');
  const start = source.indexOf('using var process = Process.Start(start)');
  const connect = source.indexOf('stage = "desktop-connect";', start);
  const failure = source.indexOf('catch (OperationCanceledException)', connect);
  assert.ok(start >= 0 && connect > start && failure > connect, 'The launch must precede the connection outcome.');
  const success = source.slice(start, failure);
  assert.match(source, /var compatibilityWarning = package\.Version == qualification\.DesktopVersion \? null/);
  assert.match(success, /gateway\.AcceptedConnections <= previousConnections \|\| gateway\.ActiveConnections == 0/);
  assert.match(success, /Require\(!windowExit\.IsCompleted,/);
  assert.match(success, /phase = "connected"[^\n]*compatibilityWarning/);
  assert.doesNotMatch(success, /\bShow\s*\(/);
  assert.equal(/\bCompatibilityNotification\.Post\s*\(|\bShow\s*\(\s*compatibilityWarning\b/.test(source), false,
    'Desktop version metadata must not produce a launcher notification.');
});

test('the shared launcher warns about a timeout or failed manual launch regardless of Desktop version', async () => {
  const source = await readFile(path.join(root, 'scripts/windows-installer/launcher/Program.cs'), 'utf8');
  const connect = source.indexOf('stage = "desktop-connect";');
  const failure = source.indexOf('catch (OperationCanceledException)', connect);
  const wait = source.indexOf('stage = "desktop-wait-exit";', failure);
  assert.ok(connect >= 0 && failure > connect && wait > failure, 'The failure branch must handle the connection outcome.');
  const timeout = source.slice(failure, wait);
  assert.match(timeout, /phase = "connection-not-confirmed"/);
  assert.match(timeout, /\bShow\(/);
  assert.doesNotMatch(timeout, /\bif\s*\([^)]*(?:compatibilityWarning|qualification\.DesktopVersion)/);
  const refusal = source.indexOf('catch (Exception error)', wait);
  const prepare = source.indexOf(' PrepareAsync(', refusal);
  assert.ok(refusal > wait && prepare > refusal, 'The launch refusal must be handled before the preflight helper.');
  const failedLaunch = source.slice(refusal, prepare);
  assert.match(failedLaunch, /phase = "refused"/);
  assert.match(failedLaunch, /if \(!preflightOnly && !logon\)[\s\S]*\bShow\(/);
});
