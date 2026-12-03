import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import { root, win } from '../scripts/bootstrap.mjs';

const cases = {
  setup: 'tests/windows-installer-setup.test.ps1',
  prerequisites: 'tests/windows-installer-prerequisites.test.ps1',
  pair: 'tests/windows-installer-pair.test.ps1',
  update: 'scripts/windows-installer/tests/update-contract.test.ps1',
  'app-server-update': 'scripts/windows-installer/tests/app-server-update.test.ps1',
  'paired-transaction': 'tests/windows-installer-paired-transaction.test.ps1',
};
for (const [name, file] of Object.entries(cases)) {
  test(`Windows installer ${name} checks`, { skip: !win }, () => {
    const powershell = path.join(process.env.SystemRoot, 'System32/WindowsPowerShell/v1.0/powershell.exe');
    const result = spawnSync(powershell, ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
      '-File', path.join(root, file)], {
      cwd: root, encoding: 'utf8', windowsHide: true, timeout: 30000
    });
    assert.equal(result.status, 0, result.error?.message || result.stdout + result.stderr);
  });
}

test('the shared launcher reports an untested Desktop build without requiring a dismissal', async () => {
  const launcher = path.join(root, 'scripts/windows-installer/launcher');
  const source = await readFile(path.join(launcher, 'Program.cs'), 'utf8');
  const notification = await readFile(path.join(launcher, 'CompatibilityNotification.cs'), 'utf8');
  assert.match(source, /Process\.Start\(start\)[^\n]*\n\s*if \(compatibilityWarning is not null\)\s+CompatibilityNotification\.Post\(compatibilityWarning\);/);
  assert.match(source, /phase = "connected"[^\n]*compatibilityWarning/);
  assert.doesNotMatch(source, /\bShow\(compatibilityWarning\)/);
  assert.match(notification, /\.ShowBalloonTip\(/);
  assert.doesNotMatch(notification, /\bMessageBox/);
});
