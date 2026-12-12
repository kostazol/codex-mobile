import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { desktopDotnet, desktopEnvironment } from '../scripts/desktop.mjs';
import { root, win } from '../scripts/bootstrap.mjs';
import path from 'node:path';
import { readFile } from 'node:fs/promises';

test('Windows Bridge identifies ChatGPT Desktop and ships a branded configurable-port window', async () => {
  const directory = path.join(root, 'apps/desktop/windows');
  const text = await readFile(path.join(directory, 'UiText.cs'), 'utf8');
  assert.ok(text.includes('Connected to ChatGPT Desktop'));
  assert.ok(text.includes('Ожидание ChatGPT Desktop'));
  const project = await readFile(path.join(directory, 'CodexMobile.Bridge.csproj'), 'utf8');
  assert.match(project, /<ApplicationIcon>Assets\/codex-mobile\.ico<\/ApplicationIcon>/);
  assert.match(project, /EmbeddedResource Include="Assets\/codex-mobile\.ico"/);
  const icon = await readFile(path.join(directory, 'Assets/codex-mobile.ico'));
  assert.equal(icon.readUInt16LE(2), 1);
  const sizes = Array.from({ length: icon.readUInt16LE(4) }, (_, index) => icon[6 + index * 16] || 256);
  for (const size of [16, 32, 48, 256]) assert.ok(sizes.includes(size));
  const [tray, window] = await Promise.all(['TrayContext.cs', 'StatusWindow.cs']
    .map(file => readFile(path.join(directory, file), 'utf8')));
  assert.ok(!(tray + window).includes('SystemIcons.Application'));
  assert.match(tray, /new StatusWindow\(/);
  assert.match(window, /Start ChatGPT Desktop/);
  assert.match(window, /switchCodex\.Visible = HasSharedModeRestart;/);
  assert.match(window, /switchCodex\.Click[^\n]+SwitchCodexAsync\(\)/);
  assert.match(tray, /if \(window\.HasSharedModeRestart\)/);
  assert.match(tray, /new ToolStripMenuItem\(UiText\.RestartInSharedMode[^\n]+SwitchCodexAsync\(\)/);
  assert.match(window, /NumericUpDown/);
  assert.match(window, /await supervisor.ChangePortAsync\(/);
  assert.match(window, /Clipboard.SetText\(supervisor.Settings.Address\)/);
  assert.match(window, /checkUpdates\.Click[^\n]+CheckForUpdatesAsync\(\)/);
  assert.match(window, /CanUseUpdateActions => CanUseConnectionActions && !checkingUpdates;/);
  assert.doesNotMatch(window, /CanUseConnectionActions =>[^\n]+checkingUpdates/);
  const releaseCheck = window.split('private async Task CheckForUpdatesAsync')[1].split('private async Task InstallUpdateAsync')[0];
  assert.match(releaseCheck, /checkingUpdates = true;/);
  assert.doesNotMatch(releaseCheck, /updating = true;/);
  assert.match(window, /installBridge\.Click[^\n]+InstallUpdateAsync\(UpdateChoice\.Bridge\)/);
  assert.match(window, /installAppServer\.Click[^\n]+InstallUpdateAsync\(UpdateChoice\.AppServer\)/);
  assert.match(window, /installBoth\.Click[^\n]+InstallUpdateAsync\(UpdateChoice\.Both\)/);
  assert.match(window, /BridgeUpdatePreferences\.Load\(settingsFile\)/);
  assert.match(window, /BridgeUpdatePreferences\.Save\(settingsFile, enabled\)/);
  assert.match(window, /releaseTimer\.Tick[^\n]+CheckForUpdatesAsync\(reportResult: false\)/);
  assert.match(window, /else CancelBackgroundDownload\(\);/);
  assert.match(window, /await cache\.GetOrDownloadAsync\(release, request\.Token\);/);
  assert.match(window, /await updateCache\.GetOrDownloadAsync\(release, deadline\.Token\);/);
  assert.match(releaseCheck, /if \(IsDisposed \|\| stopping \|\| updating\) return;/);
  const setupHandoff = window.split('private async Task InstallUpdateAsync')[1].split('private static async Task<string> PrepareAppServerAsync')[0];
  assert.match(setupHandoff, /var setup = new ProcessStartInfo\(executable\)\s*\{[^}]*UseShellExecute = false,[^}]*CreateNoWindow = true[^}]*\}/);
  assert.match(setupHandoff, /ArgumentList\.Add\("-ShowUpdateUi"\)/);
  assert.match(setupHandoff, /AddAppServerPin\(setup, release\.AppServer!\)/);
  assert.match(setupHandoff, /ArgumentList\.Add\("-PreparedAppServerDirectory"\)/);
  assert.doesNotMatch(setupHandoff, /MessageBoxButtons\.YesNo|ArgumentList\.Add\("-NonInteractive"\)/);
  const nativePreparation = window.split('private static async Task<string> PrepareAppServerAsync')[1].split('private static bool IsUpdateFailure')[0];
  assert.match(nativePreparation, /ArgumentList\.Add\("-PrepareAppServer"\)/);
  assert.match(nativePreparation, /ArgumentList\.Add\("-PreparationCancelEvent"\)/);
  assert.match(nativePreparation, /deadline\.Token\.Register\(\(\) => cancellation\.Set\(\)\)/);
  assert.match(nativePreparation, /ArgumentList\.Add\("-NonInteractive"\)/);
  assert.match(nativePreparation, /ArgumentList\.Add\("-ExpectedAppServerSha256"\)/);
  assert.doesNotMatch(nativePreparation, /ArgumentList\.Add\("-UpdateAppServer"\)/);
});

test('Windows overview covers Desktop modes, update choices, DPI layout and placement', { skip: !win, timeout: 120000 }, async () => {
  const dotnet = await desktopDotnet();
  const result = spawnSync(dotnet, ['run', '--project', 'windows-tests/BridgeWindow.Tests.csproj', '--configuration', 'Release'], {
    cwd: path.join(root, 'apps/desktop'), env: desktopEnvironment(dotnet), encoding: 'utf8', windowsHide: true, timeout: 110000
  });
  assert.equal(result.status, 0, result.error?.message || 'The isolated Windows Bridge overview checks failed.');
  assert.match(result.stdout, /^PASS Windows overview\b/m, 'The Windows Bridge overview test did not complete.');
});

test('the portable tray supervisor preserves isolation recovery ownership and cancellation', { timeout: 60000 }, async () => {
  const dotnet = await desktopDotnet();
  const result = spawnSync(dotnet, ['run', '--project', 'tests/CodexMobile.Host.Tests.csproj', '--configuration', 'Release'], {
    cwd: path.join(root, 'apps/desktop'), env: desktopEnvironment(dotnet), encoding: 'utf8', windowsHide: true, timeout: 55000
  });
  assert.equal(result.status, 0, 'Portable host checks failed; run desktop-test for bounded synthetic diagnostics.');
  for (const name of ['preview rejects production port and overlapping state', 'concurrent start coalesces and stop owns only its child',
    'production declares its exact target and rejects linked state before writes',
    'source loss and recovery keep the same bridge process', 'restart retries failed factories with bounded backoff',
    'stop cancels a pending recovery', 'late source observation cannot overwrite a new generation',
    'dispose serializes with start and prevents resurrection', 'occupied candidate port never starts or stops a foreign server',
    'C# preview rejects the existing tray port and legacy host configuration', 'private readiness accepts the C# owner token and rejects foreign records',
    'dispose joins retired observations before releasing its probe', 'dispose immediately closes start and restart admission',
    'dispose immediately closes automatic recovery admission',
    'local control reports status without launching the backend or Codex', 'local control coalesces replay and rejects changed payload or host',
    'local control reports backend startup failures without a false success',
    'local control receipts retain their own outcome across a later host command',
    'local control cannot dispatch unknown fields commands or oversized frames', 'local control drains an admitted operation after its caller disconnects',
    'local quit returns its receipt and signals the host exactly once',
    'port changes persist the exact profile and current control address',
    'occupied and invalid ports preserve the running backend and settings',
    'failed port starts and concurrent configuration edits roll back safely',
    'concurrent port changes serialize and stale probes retain their generation',
    'explicit shared restart uses the installed launcher while Desktop is running',
    'a newer ordinary Desktop after a shared exit prompts for the shared restart'])
    assert.ok(result.stdout.split(/\r?\n/).includes('PASS ' + name), 'A required host journey did not execute: ' + name);
});
