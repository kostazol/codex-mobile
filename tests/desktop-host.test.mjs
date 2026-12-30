import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { desktopDotnet, desktopEnvironment } from '../scripts/desktop.mjs';
import { portableHostScenarios, requirePortableHostEvidence } from '../scripts/desktop-host-evidence.mjs';
import { root, win } from '../scripts/bootstrap.mjs';
import path from 'node:path';
import { readdir, readFile } from 'node:fs/promises';
import { SaxesParser } from 'saxes';

function bridgeStrings(xml) {
  const resources = new Map();
  const parser = new SaxesParser();
  let key, value;
  parser.on('doctype', () => { throw Error('A resource file cannot contain a DTD'); });
  parser.on('opentag', tag => {
    if (tag.name === 'data') key = tag.attributes.name;
    if (key && tag.name === 'value') value = '';
  });
  parser.on('text', text => { if (value !== undefined) value += text; });
  parser.on('closetag', tag => {
    if (key && tag.name === 'value') {
      assert.ok(!resources.has(key) && value?.trim(), 'Missing or duplicate Bridge string ' + key);
      resources.set(key, value);
      value = undefined;
    }
    if (tag.name === 'data') key = undefined;
  });
  parser.write(xml).close();
  return resources;
}

test('Windows Bridge identifies ChatGPT Desktop and ships a branded configurable-port window', async () => {
  const directory = path.join(root, 'apps/desktop/windows');
  const text = await readFile(path.join(directory, 'UiText.cs'), 'utf8');
  const [english, russian] = await Promise.all(['BridgeStrings.resx', 'BridgeStrings.ru.resx']
    .map(file => readFile(path.join(directory, file), 'utf8').then(bridgeStrings)));
  assert.match(text, /BridgePhase\.Ready => Get\("PhaseReady"\)/);
  assert.equal(english.get('PhaseReady'), 'Connected to ChatGPT Desktop');
  assert.match(text, /BridgePhase\.WaitingForCodex => Get\("PhaseWaitingForDesktop"\)/);
  assert.equal(russian.get('PhaseWaitingForDesktop'), 'Ожидание ChatGPT Desktop');
  // The layout test checks the compiled resource sets. Also cover references
  // in rarely visited failure branches and the production-only entry point.
  const files = (await readdir(directory)).filter(file => file.endsWith('.cs'));
  const used = new Set();
  for (const file of files) {
    const source = await readFile(path.join(directory, file), 'utf8');
    const pattern = file === 'UiText.cs' ? /\b(Get|Format)\("(\w+)"/g : /\bUiText\.(Get|Format)\("(\w+)"/g;
    for (const [, method, key] of source.matchAll(pattern)) {
      used.add(key);
      for (const resources of [english, russian]) {
        const value = resources.get(key);
        assert.ok(value, file + ' references a missing resource ' + key);
        assert.equal(/\{0[:}]/.test(value), method === 'Format', file + ' must match the format of ' + key);
      }
    }
  }
  for (const resources of [english, russian]) {
    assert.deepEqual(new Set(resources.keys()), used);
  }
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
  assert.match(window, /startCodex = BridgeUi\.Button\(UiText\.Get\("StartDesktop"\)/);
  assert.equal(english.get('StartDesktop'), 'Start ChatGPT Desktop');
  assert.match(window, /switchCodex\.Visible = HasSharedModeRestart;/);
  assert.match(window, /switchCodex\.Click[^\n]+SwitchCodexAsync\(\)/);
  assert.match(tray, /if \(window\.HasSharedModeRestart\)/);
  assert.match(tray, /new ToolStripMenuItem\(UiText\.RestartInSharedMode[^\n]+SwitchCodexAsync\(\)/);
  assert.match(window, /NumericUpDown/);
  assert.match(window, /await supervisor.ChangePortAsync\(/);
  assert.match(window, /Clipboard.SetText\(supervisor.Settings.Address\)/);
  assert.match(window, /checkUpdates\.Click[^\n]+CheckForUpdatesAsync\(\)/);
  assert.match(window, /releaseTimer\.Tick[^\n]+CheckForUpdatesAsync\(reportResult: false\)/);
  const updates = window.slice(window.indexOf('private void UpdateVersionLabels'));
  assert.doesNotMatch(updates, /MessageBox|ShowDialog|CompatibilityWarningObserved|ReportUpdateFailure/);
  assert.doesNotMatch(tray, /ObserveCompatibilityWarning/);
  assert.match(updates, /await Task\.WhenAll\(RefreshAppServerAsync\(manual: reportResult\), CheckReleaseAsync\(\)\)/);
  assert.match(updates, /manual\s*\? await catalog\.RefreshNowAsync\(identity, lifetime\.Token\)\s*: await catalog\.CheckAsync\(identity, lifetime\.Token\)/);
  assert.match(updates, /BridgeCatalogError\.Timeout/);
  assert.match(updates, /BridgeReleaseError\.Timeout/);
  assert.match(updates, /UiText\.Get\("CompatibilityRefreshFailed"\)/);
  assert.match(english.get('CompatibilityRefreshFailed'), /Could not refresh the compatibility catalog/);
  assert.match(window, /CanUseUpdateActions => CanUseConnectionActions && !checkingUpdates;/);
  assert.doesNotMatch(window, /CanUseConnectionActions =>[^\n]+checkingUpdates/);
  const releaseCheck = window.split('private async Task CheckForUpdatesAsync')[1].split('private async Task InstallBridgeUpdateAsync')[0];
  assert.match(releaseCheck, /checkingUpdates = true;/);
  assert.doesNotMatch(releaseCheck, /updating = true;/);
  assert.match(window, /installBridge\.Click[^\n]+InstallBridgeUpdateAsync\(\)/);
  assert.doesNotMatch(window, /installAppServer|installBoth/);
  assert.match(window, /BridgeUpdatePreferences\.Load\(settingsFile\)/);
  assert.match(window, /BridgeUpdatePreferences\.Save\(settingsFile, enabled\)/);
  assert.match(window, /releaseTimer\.Tick[^\n]+CheckForUpdatesAsync\(reportResult: false\)/);
  assert.match(window, /else CancelBackgroundDownload\(\);/);
  assert.match(window, /await cache\.GetOrDownloadAsync\(release, request\.Token\);/);
  assert.match(window, /await updateCache\.GetOrDownloadAsync\(release, deadline\.Token\);/);
  assert.match(releaseCheck, /if \(IsDisposed \|\| stopping \|\| updating\) return;/);
  const setupHandoff = window.split('private async Task InstallBridgeUpdateAsync')[1].split('private static bool IsUpdateFailure')[0];
  assert.match(setupHandoff, /var setup = new ProcessStartInfo\(executable\)\s*\{[^}]*UseShellExecute = false,[^}]*CreateNoWindow = true[^}]*\}/);
  assert.match(setupHandoff, /ArgumentList\.Add\("-ShowUpdateUi"\)/);
  assert.match(setupHandoff, /ArgumentList\.Add\("-Update"\)/);
  assert.doesNotMatch(setupHandoff, /MessageBoxButtons\.YesNo|ArgumentList\.Add\("-NonInteractive"\)/);
  // App Server version observations inform the warning. Only Bridge is downloaded and handed to Setup for updating.
  assert.match(window, /observed\.UntestedVersion\(tested\.Version\)/);
  assert.doesNotMatch(window, /"-(?:PrepareAppServer|PreparedAppServerDirectory|UpdateAppServer|ExpectedAppServerSha256)"/);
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
  requirePortableHostEvidence(result.stdout);
});

test('portable Desktop evidence requires every accepted behavioral result exactly once', () => {
  const lines = portableHostScenarios.map(name => 'PASS ' + name);
  assert.equal(lines.length, 39);
  const summary = 'Desktop host: 39 behavioral checks passed.';
  assert.doesNotThrow(() => requirePortableHostEvidence([...lines, summary].join('\n')));
  assert.throws(() => requirePortableHostEvidence([...lines.slice(1), summary].join('\n')));
  assert.throws(() => requirePortableHostEvidence([...lines.slice(1), lines[1], summary].join('\n')));
  assert.throws(() => requirePortableHostEvidence(lines.join('\n')));
});
