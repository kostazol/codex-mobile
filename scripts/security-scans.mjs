import { spawnSync, execFileSync } from 'node:child_process';
import { readFile, writeFile, mkdir, lstat, realpath, copyFile, rm } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID, createHash } from 'node:crypto';
import { root, win } from './bootstrap.mjs';
import { securityEnvironment } from './security-tools.mjs';
import { reviewSecrets, reviewSast } from './security-policy.mjs';

const git = (directory, args) => execFileSync('git', args, { cwd: directory, encoding: 'utf8', windowsHide: true, maxBuffer: 16 * 1024 * 1024 });
export async function gitInputFiles(directory) {
  const base = await realpath(directory), names = git(directory, ['ls-files', '-z', '--cached', '--others', '--exclude-standard']).split('\0').filter(Boolean);
  const files = [];
  for (const file of [...new Set(names)].sort()) {
    if (file.startsWith('/') || /[\u0000-\u001f\u007f:*?]/.test(file) || file.split(/[\\/]/).some(part => !part || part === '.' || part === '..')) throw Error('Unsafe repository input path.');
    const target = path.resolve(directory, file);
    let info; try { info = await lstat(target); } catch (error) { if (error.code === 'ENOENT') continue; throw error; }
    const actual = await realpath(target);
    const normalize = value => win ? value.toLowerCase() : value;
    if (!info.isFile() || info.isSymbolicLink() || !normalize(actual).startsWith(normalize(base) + path.sep)) throw Error('Linked or unavailable repository input cannot be scanned safely.');
    files.push(file);
  }
  if (!files.length) throw Error('Security input inventory is empty.');
  return files;
}
export async function privateSecurityDirectory(directory = root) {
  const target = path.join(directory, '.local', 'security', randomUUID());
  await mkdir(target, { recursive: true, mode: 0o700 });
  if (win) {
    const sid = execFileSync('whoami', ['/user', '/fo', 'csv', '/nh'], { encoding: 'utf8', windowsHide: true }).match(/S-1-5-[\d-]+/)?.[0];
    if (!sid) throw Error('Private security workspace owner is unavailable.');
    execFileSync('icacls', [target, '/inheritance:r', '/grant:r', `*${sid}:(OI)(CI)F`], { windowsHide: true, stdio: 'ignore' });
  }
  return target;
}
export async function snapshotSecurityInputs(directory, privateDirectory, files) {
  // Gitleaks loads SOURCE/.gitleaksignore in addition to its explicit flag.
  // Give the current source an owned parent without that repository control file.
  const tree = path.join(privateDirectory, 'current-inputs', 'tree'); await mkdir(tree, { recursive: true, mode: 0o700 });
  for (const file of files) {
    const target = path.resolve(tree, file);
    if (!target.startsWith(tree + path.sep)) throw Error('Security snapshot escaped its generated boundary.');
    await mkdir(path.dirname(target), { recursive: true, mode: 0o700 }); await copyFile(path.join(directory, file), target);
  }
  return tree;
}
export async function removeSecuritySnapshot(directory, repository = root) {
  const parent = await realpath(path.join(repository, '.local/security')), actual = await realpath(directory), info = await lstat(directory);
  const normalize = value => win ? value.toLowerCase() : value;
  if (!info.isDirectory() || info.isSymbolicLink() || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(path.basename(actual)) || normalize(path.dirname(actual)) !== normalize(parent)) throw Error('Security snapshot cleanup escaped its generated boundary.');
  await rm(actual, { recursive: true });
}
export async function securityInputDigest(directory, files) {
  const hash = createHash('sha256');
  for (const file of files) { hash.update(file + '\0'); hash.update(await readFile(path.join(directory, file))); }
  return hash.digest('hex');
}
export function captureSecurityCommand(executable, args, options = {}) {
  const result = spawnSync(executable, args, { encoding: 'utf8', windowsHide: true, timeout: 180000, maxBuffer: 64 * 1024 * 1024, env: securityEnvironment(), ...options });
  if (result.error || result.signal || !Number.isInteger(result.status)) throw Error('Security scanner did not complete; no clean result is available.');
  return result;
}
function scannerJson(result) {
  try { return JSON.parse(result.stdout); }
  catch { throw Error('Security scanner output is incomplete; raw output has been withheld.'); }
}
export async function scanSecretInputs(tools, directory, privateDirectory, policy, history = false, expectedHistory) {
  const config = path.join(root, 'security/gitleaks.toml');
  const lines = (await readFile(config, 'utf8')).split(/\r?\n/).map(line => line.trim()).filter(line => line && !line.startsWith('#'));
  if (JSON.stringify(lines) !== JSON.stringify(['title = "Codex Mobile default provider and generic secret detection"', '[extend]', 'useDefault = true'])) throw Error('Default secret detectors must not be overridden or disabled.');
  if (history && git(directory, ['rev-parse', '--is-shallow-repository']).trim() !== 'false') throw Error('Full reachable Git history is required; fetch depth must be zero.');
  const empty = path.join(privateDirectory, 'empty.gitleaksignore'); await writeFile(empty, '', { mode: 0o600 });
  let scanRoot;
  if (history) {
    // A local shared-object mirror copies every ref, not the worktree's native
    // ignore controls. No remote fetch, checkout, hook or source mutation occurs.
    scanRoot = path.join(privateDirectory, 'history-' + randomUUID() + '.git');
    const copied = captureSecurityCommand('git', ['clone', '--mirror', '--shared', '--no-hardlinks', '--', directory, scanRoot], { cwd: privateDirectory });
    if (copied.status !== 0) throw Error('Full security history mirror is incomplete.');
    const observed = gitHistoryIdentity(scanRoot).sha256;
    if (observed !== gitHistoryIdentity(directory).sha256 || expectedHistory && observed !== expectedHistory.sha256) throw Error('Full security history mirror is incomplete.');
  } else {
    scanRoot = path.join(privateDirectory, 'current-inputs');
    if (path.resolve(directory) !== path.join(scanRoot, 'tree')) throw Error('Security current-input scan requires its generated private snapshot.');
  }
  try { await lstat(path.join(scanRoot, '.gitleaksignore')); throw Error('Security scan root must not inherit repository ignore controls.'); }
  catch (error) { if (error.code !== 'ENOENT') throw error; }
  const args = [history ? 'git' : 'dir', '--config', config, '--no-banner', '--no-color', '--log-level', 'error', '--ignore-gitleaks-allow', '--gitleaks-ignore-path', empty, '--report-format', 'json', '--report-path', '-', '--timeout', '120', ...(history ? ['--log-opts=--all --full-history'] : []), '.'];
  // Raw findings are captured only in memory. No native stdout/stderr, author,
  // message, token, match or credential digest enters logs or public receipts.
  const result = captureSecurityCommand(tools.paths.gitleaks, args, { cwd: scanRoot });
  if (![0, 1].includes(result.status)) throw Error('Secret scanner failed; raw output has been withheld.');
  const raw = scannerJson(result);
  if (!Array.isArray(raw) || (result.status === 0) !== (raw.length === 0)) throw Error('Secret scanner exit/result mismatch.');
  for (const row of raw) if (typeof row.File === 'string') row.File = history ? row.File.replaceAll('\\', '/') : path.relative(directory, path.resolve(scanRoot, row.File)).replaceAll('\\', '/');
  return reviewSecrets(raw, policy);
}
export function gitHistoryIdentity(directory) {
  if (git(directory, ['rev-parse', '--is-shallow-repository']).trim() !== 'false') throw Error('Full Git history is required.');
  // Scanning --all depends on reachable commits, not names of local tracking refs.
  // A push can move origin/main without adding any input to the history scan.
  const head = git(directory, ['rev-parse', 'HEAD']).trim();
  const commits = git(directory, ['rev-list', '--all']).trim().split(/\r?\n/).filter(Boolean).sort();
  return historyIdentity(head, commits);
}
function historyIdentity(head, commits) {
  return { sha256: createHash('sha256').update(head + '\n' + commits.join('\n')).digest('hex'), commits: commits.length };
}

/** Recover the exact pre-catalog security inputs, including checkout line endings. */
export async function catalogSecurityParent(directory, files, plan, tree = directory, expectedHistory) {
  const companion = plan.bridgeCompatibility, source = plan.publicationBase ?? plan.source;
  const catalog = 'compatibility/windows-shared.json';
  const commitId = /^[a-f0-9]{40}$/;
  const valid = value => { if (!value) throw Error('Security catalog reuse inputs differ from the admitted parent.'); };
  valid(companion && commitId.test(source) && commitId.test(companion.reportSource) && commitId.test(plan.publicSource)
    && companion.publicSource === plan.publicSource && /^v\d+\.\d+\.\d+(?:-preview\.\d+)?$/.test(plan.tag));
  const { reportPath, reportSource, publicSource } = companion;
  valid(reportPath === 'docs/reference/shared-compatibility-bridge-' + plan.tag.slice(1).replaceAll('.', '-') + '.md');
  valid(git(directory, ['rev-parse', '--is-shallow-repository']).trim() === 'false'
    && git(directory, ['rev-parse', 'HEAD']).trim() === publicSource
    && !git(directory, ['status', '--porcelain', '--untracked-files=all']).trim());
  for (const [parent, child, change, file, digest] of [
    [source, reportSource, 'A', reportPath, companion.reportSha256],
    [reportSource, publicSource, 'M', catalog, companion.catalogSha256],
  ]) {
    valid(git(directory, ['rev-list', '--parents', '-n', '1', child]).trim() === child + ' ' + parent
      && git(directory, ['diff', '--name-status', '--no-renames', parent, child, '--']).trim() === change + '\t' + file
      && /^100644 blob [a-f0-9]{40}\t/.test(git(directory, ['ls-tree', child, '--', file])));
    const bytes = execFileSync('git', ['cat-file', 'blob', child + ':' + file], { cwd: directory, windowsHide: true });
    const checkout = execFileSync('git', ['cat-file', '--filters', child + ':' + file], { cwd: directory, windowsHide: true });
    valid(createHash('sha256').update(bytes).digest('hex') === digest && checkout.equals(await readFile(path.join(tree, file))));
  }
  valid(files.includes(catalog) && files.includes(reportPath));
  const parentCatalog = execFileSync('git', ['cat-file', '--filters', source + ':' + catalog], { cwd: directory, windowsHide: true });
  const hash = createHash('sha256');
  for (const file of files) {
    if (file === reportPath) continue;
    hash.update(file + '\0');
    hash.update(file === catalog ? parentCatalog : await readFile(path.join(tree, file)));
  }
  const commits = git(directory, ['rev-list', '--all']).trim().split(/\r?\n/).filter(Boolean).sort();
  valid(commits.includes(source) && commits.includes(reportSource) && commits.includes(publicSource)
    && (!expectedHistory || historyIdentity(publicSource, commits).sha256 === expectedHistory.sha256));
  return { sourceInputsSha256: hash.digest('hex'), history: historyIdentity(source, commits.filter(commit => commit !== reportSource && commit !== publicSource)) };
}
export function sastTargetBatches(executable, flags, targets) {
  // Leave headroom below the Windows UTF-16 command-line limit. Reserve space
  // for quotes, a separator and possible escaping of every backslash or quote.
  const budget = 24000;
  const units = value => value.length + 3 + (value.match(/[\\"]/g)?.length ?? 0);
  const fixed = 1 + units(executable) + flags.reduce((sum, flag) => sum + units(flag), 0);
  const batches = [];
  let batch = [], size = fixed;
  for (const target of targets) {
    const cost = units(target);
    if (fixed + cost > budget) throw Error('SAST target exceeds the command-line budget.');
    if (size + cost > budget) {
      batches.push(batch);
      batch = [];
      size = fixed;
    }
    batch.push(target);
    size += cost;
  }
  if (batch.length) batches.push(batch);
  return batches;
}

export async function scanSourceInputs(tools, directory, files, policy) {
  const targets = ['services', 'server', 'scripts', 'contracts', 'apps/desktop', 'apps/android/app/src/main', '.github', 'apps/android/app/build.gradle.kts', 'apps/android/build.gradle.kts', 'apps/android/settings.gradle.kts'].filter(target => files.some(file => file === target || file.startsWith(target + '/')));
  if (!targets.length) throw Error('No product source targets were provided for SAST.');
  const expected = files.filter(file => targets.some(target => file === target || file.startsWith(target + '/')) && /\.(?:[cm]?js|tsx?|kt|kts|java|cs|xml|ya?ml)$/.test(file));
  const hashes = new Map(); for (const file of expected) hashes.set(file, createHash('sha256').update(await readFile(path.join(directory, file))).digest('hex'));
  // Explicit files bypass the provider's default nested-test ignore list.
  // Bound argv for Windows; every source must still appear in native coverage.
  const flags = ['scan', '--config', tools.paths.rules, '--config', path.join(root, 'security/project-rules.yml'),
    '--disable-version-check', '--no-git-ignore', '--no-rewrite-rule-ids', '--json', '--strict',
    '--jobs=2', '--max-target-bytes=0', '--timeout=10'];
  const report = { errors: [], paths: { scanned: [] }, results: [] };
  for (const targets of sastTargetBatches(tools.paths.opengrep, flags, expected)) {
    const result = captureSecurityCommand(tools.paths.opengrep, [...flags, ...targets], { cwd: directory });
    if (result.status !== 0) throw Error('SAST did not complete; raw output has been withheld.');
    const batch = scannerJson(result);
    if (!Array.isArray(batch.errors) || !Array.isArray(batch.paths?.scanned) || !Array.isArray(batch.results)) throw Error('SAST coverage output is incomplete.');
    report.errors.push(...batch.errors); report.paths.scanned.push(...batch.paths.scanned); report.results.push(...batch.results);
  }
  if (Array.isArray(report.paths?.scanned)) report.paths.scanned = report.paths.scanned.map(file => path.isAbsolute(file) ? path.relative(directory, file).replaceAll('\\', '/') : file);
  for (const row of report.results ?? []) if (typeof row.path === 'string' && path.isAbsolute(row.path)) row.path = path.relative(directory, row.path).replaceAll('\\', '/');
  return reviewSast(report, hashes, policy);
}
