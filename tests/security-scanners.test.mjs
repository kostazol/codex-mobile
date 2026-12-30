import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdir, writeFile, readFile, rm } from 'node:fs/promises';
import path from 'node:path';
import { randomBytes, createHash } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import { root } from '../scripts/bootstrap.mjs';
import { verifySecurityTools, verifySecurityBinary, securityEnvironment } from '../scripts/security-tools.mjs';
import { privateSecurityDirectory, gitInputFiles, snapshotSecurityInputs, scanSecretInputs, scanSourceInputs, removeSecuritySnapshot, captureSecurityCommand, sastTargetBatches, gitHistoryIdentity } from '../scripts/security-scans.mjs';

const policy = { schema: 1, exceptions: [] };
test('SAST batches preserve every target and budget executable flags quoting and UTF-16', () => {
  const executable = 'C:\\Pinned Tool\\opengrep.exe';
  const flags = ['scan', '--config', 'C:\\Rule Dir\\rules.yml'];
  const targets = Array.from({ length: 650 }, (_, index) => `server/Unicode folder ${String.fromCodePoint(0x1f680)}/SyntheticFixture${index}.cs`);
  const batches = sastTargetBatches(executable, flags, targets);
  assert.equal(batches.length, 2);
  assert.ok(batches[0].length > 64);
  assert.deepEqual(batches.flat(), targets);

  const backslash = String.fromCharCode(92);
  const difficult = 'x' + backslash.repeat(11800) + '"';
  assert.deepEqual(sastTargetBatches(executable, flags, [difficult, difficult]), [[difficult], [difficult]]);
  assert.throws(() => sastTargetBatches(executable, flags, ['x'.repeat(24000)]), /command-line budget/);
  assert.throws(() => sastTargetBatches(executable, ['x'.repeat(24000)], ['file.cs']), /command-line budget/);
});

async function fixture() {
  const directory = await privateSecurityDirectory(), repo = path.join(directory, 'repo'); await mkdir(repo);
  const git = args => execFileSync('git', ['-c', 'core.hooksPath=' + path.join(directory, 'no-hooks'), '-c', 'commit.gpgsign=false', ...args], { cwd: repo, windowsHide: true, stdio: 'pipe' });
  git(['init']); git(['config', '--local', 'user.name', 'Synthetic Security Fixture']); git(['config', '--local', 'user.email', 'fixture@example.invalid']);
  return { directory, repo, git, async write(file, text) { await mkdir(path.dirname(path.join(repo, file)), { recursive: true }); await writeFile(path.join(repo, file), text); },
    async close() { const parent = path.resolve(root, '.local/security') + path.sep; assert.ok(path.resolve(directory).startsWith(parent)); await rm(directory, { recursive: true }); } };
}

test('real C# SAST detects server shell TLS bypass and unsafe deserialization without flagging the safe counterpart', async () => {
  const f = await fixture(), tools = await verifySecurityTools();
  try {
    await f.write('server/Unsafe.cs', 'using System.Diagnostics; using System.Net.Http; using System.Runtime.Serialization.Formatters.Binary; class UnsafeFixture { void Run() { var info = new ProcessStartInfo(); info.UseShellExecute = true; var handler = new HttpClientHandler(); handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator; var formatter = new BinaryFormatter(); } }');
    await f.write('server/Safe.cs', 'using System.Diagnostics; using System.Net.Http; class SafeFixture { void Run() { var info = new ProcessStartInfo(); info.UseShellExecute = false; var handler = new HttpClientHandler(); } }');
    const result = await scanSourceInputs(tools, f.repo, await gitInputFiles(f.repo), policy);
    for (const suffix of ['server-shell-execution', 'csharp-tls-bypass', 'csharp-binary-deserialization'])
      assert.ok(result.findings.some(row => row.rule.endsWith(suffix) && row.file === 'server/Unsafe.cs'), 'A C# rule did not detect its native positive control: ' + suffix);
    assert.ok(!result.findings.some(row => row.file === 'server/Safe.cs'));
    assert.equal(result.scannedFiles, 2);
  } finally { await f.close(); }
});

test('real secret scanner detects deleted historical secrets and ignores neither inline allow comments nor repository ignore fingerprints', async () => {
  const f = await fixture(), tools = await verifySecurityTools(), token = 'ghp_' + randomBytes(18).toString('hex');
  try {
    await f.write('source.ts', `export const credential = '${token}'; // gitleaks:allow\n`); f.git(['add', 'source.ts']); f.git(['commit', '-m', 'Synthetic historical fixture']);
    await f.write('source.ts', 'export const credential = undefined;\n'); f.git(['add', 'source.ts']); f.git(['commit', '-m', 'Remove synthetic value']);
    const historyIdentity = gitHistoryIdentity(f.repo);
    const historical = await scanSecretInputs(tools, f.repo, f.directory, policy, true, historyIdentity);
    await assert.rejects(scanSecretInputs(tools, f.repo, f.directory, policy, true, { ...historyIdentity, sha256: '0'.repeat(64) }), /history mirror is incomplete/);
    assert.ok(historical.findings.some(row => row.file === 'source.ts' && row.rule === 'github-pat'));
    assert.ok(!JSON.stringify(historical).includes(token));
    const files = await gitInputFiles(f.repo), tree = await snapshotSecurityInputs(f.repo, f.directory, files);
    assert.equal((await scanSecretInputs(tools, tree, f.directory, policy)).findings.length, 0);
    await writeFile(path.join(tree, 'source.ts'), `export const credential = '${token}'; // gitleaks:allow\n`);
    // Establish a valid native fingerprint bypass first. A wildcard which the
    // provider does not recognize cannot prove that our override prevents it.
    const nativeArgs = ['dir', '--config', path.join(root, 'security/gitleaks.toml'), '--no-banner', '--no-color', '--log-level', 'error', '--ignore-gitleaks-allow', '--report-format', 'json', '--report-path', '-', '.'];
    const native = captureSecurityCommand(tools.paths.gitleaks, nativeArgs, { cwd: tree }); assert.equal(native.status, 1);
    const raw = JSON.parse(native.stdout); assert.equal(raw.length, 1); assert.equal(typeof raw[0].Fingerprint, 'string');
    await writeFile(path.join(tree, '.gitleaksignore'), raw[0].Fingerprint + '\ntree/' + raw[0].Fingerprint + '\n');
    const suppressed = captureSecurityCommand(tools.paths.gitleaks, nativeArgs, { cwd: tree });
    assert.equal(suppressed.status, 0); assert.equal(JSON.parse(suppressed.stdout).length, 0);
    const current = await scanSecretInputs(tools, tree, f.directory, policy);
    assert.ok(current.findings.length > 0); assert.ok(!JSON.stringify(current).includes(token));
    const historyArgs = ['git', ...nativeArgs.slice(1, -1), '--log-opts=--all --full-history', '.'];
    const nativeHistory = captureSecurityCommand(tools.paths.gitleaks, historyArgs, { cwd: f.repo }); assert.equal(nativeHistory.status, 1);
    const historyRecords = JSON.parse(nativeHistory.stdout); assert.equal(historyRecords.length, 1);
    await f.write('.gitleaksignore', historyRecords[0].Fingerprint + '\n');
    const suppressedHistory = captureSecurityCommand(tools.paths.gitleaks, historyArgs, { cwd: f.repo }); assert.equal(suppressedHistory.status, 0);
    assert.ok((await scanSecretInputs(tools, f.repo, f.directory, policy, true)).findings.some(row => row.file === 'source.ts'));
  } finally { await f.close(); }
});

test('current secret inventory includes tracked ignored files and untracked source but excludes private ignored working data', async () => {
  const f = await fixture(), tools = await verifySecurityTools(), token = 'ghp_' + randomBytes(18).toString('hex');
  try {
    await f.write('.gitignore', 'private/\n'); await f.write('private/live.txt', 'Synthetic untracked private payload');
    await f.write('private/tracked.key', `credential = '${token}'\n`); f.git(['add', '-f', 'private/tracked.key']);
    await f.write('source.ts', 'export const present = true;');
    const files = await gitInputFiles(f.repo);
    assert.ok(files.includes('private/tracked.key')); assert.ok(files.includes('source.ts')); assert.ok(!files.includes('private/live.txt'));
    const tree = await snapshotSecurityInputs(f.repo, f.directory, files), result = await scanSecretInputs(tools, tree, f.directory, policy);
    assert.ok(result.findings.some(row => row.file === 'private/tracked.key')); assert.ok(!JSON.stringify(result).includes(token));
    await assert.rejects(readFile(path.join(tree, 'private/live.txt')), { code: 'ENOENT' });
  } finally { await f.close(); }
});

test('security snapshots follow unstaged removals and retain their historical secret coverage', async () => {
  const f = await fixture(), tools = await verifySecurityTools(), token = 'ghp_' + randomBytes(18).toString('hex');
  try {
    await f.write('source.ts', `export const credential = '${token}';\n`); f.git(['add', 'source.ts']); f.git(['commit', '-m', 'Synthetic removed source']);
    await rm(path.join(f.repo, 'source.ts'));
    await f.write('replacement.ts', 'export const safe = true;');
    const files = await gitInputFiles(f.repo);
    assert.ok(!files.includes('source.ts')); assert.ok(files.includes('replacement.ts'));
    const tree = await snapshotSecurityInputs(f.repo, f.directory, files);
    assert.equal((await scanSecretInputs(tools, tree, f.directory, policy)).findings.length, 0);
    assert.ok((await scanSecretInputs(tools, f.repo, f.directory, policy, true)).findings.some(row => row.file === 'source.ts'));
  } finally { await f.close(); }
});

test('pinned native SAST rejects dangerous TypeScript and Kotlin beside safe alternatives without returning source text', async () => {
  const f = await fixture(), tools = await verifySecurityTools();
  try {
    await f.write('services/unsafe.ts', 'export const unsafe = (input: string) => eval(input);');
    await f.write('services/safe.ts', 'export const safe = (input: string) => JSON.parse(input);');
    await f.write('apps/android/app/src/main/Unsafe.kt', 'import android.webkit.WebView\nfun unsafe() { WebView.setWebContentsDebuggingEnabled(true) }');
    await f.write('apps/android/app/src/main/Safe.kt', 'import android.webkit.WebView\nfun safe() { var permissionMenuOpen = false; val onClick = { permissionMenuOpen = true }; WebView.setWebContentsDebuggingEnabled(false) }');
    const files = await gitInputFiles(f.repo), result = await scanSourceInputs(tools, f.repo, files, policy);
    assert.ok(result.findings.some(row => row.rule === 'codex-mobile.dynamic-code-execution' && row.file === 'services/unsafe.ts'));
    assert.ok(result.findings.some(row => row.rule === 'codex-mobile.android-webview-debugging' && row.file.endsWith('/Unsafe.kt')));
    assert.ok(result.findings.every(row => !row.file.endsWith('/safe.ts') && !row.file.endsWith('/Safe.kt')));
    assert.ok(!JSON.stringify(result).includes('eval(input)'));
    await f.write('services/unsafe.ts', 'export const safeNow = (input: string) => JSON.parse(input);');
    await f.write('apps/android/app/src/main/Unsafe.kt', 'import android.webkit.WebView\nfun safeNow() { WebView.setWebContentsDebuggingEnabled(false) }');
    assert.equal((await scanSourceInputs(tools, f.repo, files, policy)).findings.length, 0);
  } finally { await f.close(); }
});

test('binary tampering fails before execution and ambient scanner overrides are removed', async () => {
  const f = await fixture(); let executions = 0;
  try {
    const file = path.join(f.directory, 'synthetic-binary'); await writeFile(file, 'Do not execute this synthetic data');
    const sha = createHash('sha256').update('different bytes').digest('hex');
    await assert.rejects(verifySecurityBinary(file, sha, '1.0.0', [], () => { executions++; return '1.0.0'; })); assert.equal(executions, 0);
    assert.deepEqual(securityEnvironment({ PATH: 'synthetic', GITLEAKS_CONFIG: 'bypass', SEMGREP_CONFIG: 'remote', OPENGREP_ENABLE_VERSION_CHECK: '1', PYTHONPATH: 'replace-parser', SAFE: 'value' }), { PATH: 'synthetic', SAFE: 'value' });
  } finally { await f.close(); }
});

test('pinned SAST covers the Windows host and rejects shared process tree termination', async () => {
  const f = await fixture(), tools = await verifySecurityTools();
  try {
    await f.write('apps/desktop/tests/Unsafe.cs', 'using System.Diagnostics; class Unsafe { void Stop(Process process) { process.Kill(true); } }');
    await f.write('apps/desktop/Safe.cs', 'using System.Diagnostics; class Safe { void Stop(Process process) { process.Kill(); } }');
    await f.write('.semgrepignore', 'apps/desktop/**\n');
    const files = await gitInputFiles(f.repo), result = await scanSourceInputs(tools, f.repo, files, policy);
    assert.ok(result.findings.some(row => row.rule === 'codex-mobile.host-kill-tree' && row.file === 'apps/desktop/tests/Unsafe.cs'));
    assert.ok(result.findings.every(row => row.file !== 'apps/desktop/Safe.cs'));
    await f.write('apps/desktop/tests/Unsafe.cs', 'using System.Diagnostics; class SafeNow { void Stop(Process process) { process.Kill(); } }');
    assert.equal((await scanSourceInputs(tools, f.repo, files, policy)).findings.length, 0);
  } finally { await f.close(); }
});

test('security snapshot cleanup removes only a generated private directory and preserves source paths', async () => {
  const f = await fixture();
  try {
    await f.write('preserved.ts', 'export const preserved = true;');
    await assert.rejects(removeSecuritySnapshot(f.repo));
    await assert.rejects(removeSecuritySnapshot(path.join(f.repo, 'preserved.ts')));
    const snapshot = await privateSecurityDirectory(); await writeFile(path.join(snapshot, 'synthetic.txt'), 'Synthetic private snapshot');
    await removeSecuritySnapshot(snapshot);
    await assert.rejects(readFile(path.join(snapshot, 'synthetic.txt')), { code: 'ENOENT' });
    assert.equal(await readFile(path.join(f.repo, 'preserved.ts'), 'utf8'), 'export const preserved = true;');
  } finally { await f.close(); }
});
