import { readFile, writeFile, mkdir, readdir, lstat, chmod, copyFile, rename, rm } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { execFileSync } from 'node:child_process';
import path from 'node:path';
import { root, toolsRoot, win, exists, digest, download } from './bootstrap.mjs';

const stamp = '.codex-security-integrity.json';
export function securityEnvironment(base = process.env) {
  return Object.fromEntries(Object.entries(base).filter(([key]) => !/^(?:GITLEAKS_|OPENGREP_|SEMGREP_|PYTHON)/i.test(key)));
}
function inside(parent, file) {
  const boundary = path.resolve(parent) + path.sep, target = path.resolve(file);
  const normalized = value => win ? value.toLowerCase() : value;
  if (!normalized(target).startsWith(normalized(boundary))) throw Error('Managed security path escaped its boundary.');
  return target;
}
export async function loadSecurityLock() {
  const lock = JSON.parse(await readFile(path.join(root, 'scripts/security-tools.lock.json'), 'utf8'));
  if (lock.schema !== 1 || !['win32', 'linux'].includes(process.platform) || process.arch !== 'x64') throw Error('Pinned security tools support Windows/Linux x86_64.');
  for (const name of ['gitleaks', 'opengrep']) {
    if (!/^\d+\.\d+\.\d+$/.test(lock[name]?.version)) throw Error('Invalid security tool version.');
    for (const platform of ['windows', 'linux']) {
      const item = lock[name][platform];
      if (!item || !/^[a-f0-9]{64}$/.test(item.checksum) || !item.url.startsWith(`https://github.com/${name}/${name}/releases/download/v${lock[name].version}/`)) throw Error('Invalid pinned security tool.');
      if (name === 'gitleaks' && (!/^[a-f0-9]{64}$/.test(item.executableSha256) || item.entry !== (platform === 'windows' ? 'gitleaks.exe' : 'gitleaks'))) throw Error('Invalid pinned scanner executable.');
    }
  }
  const rules = lock.rules;
  if (!/^[a-f0-9]{40}$/.test(rules?.revision) || rules.url !== `https://codeload.github.com/semgrep/semgrep-rules/tar.gz/${rules.revision}` || !/^[a-f0-9]{64}$/.test(rules.checksum) || !/^[a-f0-9]{64}$/.test(rules.treeSha256) || !Number.isSafeInteger(rules.ruleFiles) || rules.ruleFiles < 100) throw Error('Invalid pinned security rules.');
  return lock;
}
export function securityPaths(lock) {
  const platform = win ? 'windows' : 'linux', base = path.join(toolsRoot, 'security', platform);
  return { base, gitleaks: path.join(base, `gitleaks-${lock.gitleaks.version}`, win ? 'gitleaks.exe' : 'gitleaks'), opengrep: path.join(base, `opengrep-${lock.opengrep.version}`, win ? 'opengrep.exe' : 'opengrep'), rules: path.join(base, `rules-${lock.rules.revision}`) };
}
export async function verifySecurityBinary(file, expected, version, args, execute = execFileSync) {
  const info = await lstat(file);
  if (!info.isFile() || info.isSymbolicLink() || info.nlink !== 1 || await digest(file) !== expected) throw Error('Security executable integrity failed. Run bootstrap after preserving the altered file.');
  const output = execute(file, args, { encoding: 'utf8', windowsHide: true, timeout: 30000, maxBuffer: 16384, env: securityEnvironment() });
  if (output.trim() !== version) throw Error('Security executable version mismatch.');
}
export async function securityRuleTree(directory) {
  const files = [];
  async function visit(relative = '') {
    for (const entry of await readdir(path.join(directory, relative), { withFileTypes: true })) {
      const name = relative ? relative + '/' + entry.name : entry.name;
      if (name === stamp) continue;
      const file = inside(directory, path.join(directory, name)), info = await lstat(file);
      if (info.isSymbolicLink() || !info.isFile() && !info.isDirectory()) throw Error('Linked/special security rules are not accepted.');
      if (info.isDirectory()) await visit(name); else files.push(name);
    }
  }
  await visit(); const hash = createHash('sha256'); files.sort();
  for (const file of files) { hash.update(file + '\0'); hash.update(await readFile(path.join(directory, file))); }
  return { sha256: hash.digest('hex'), files };
}
export async function verifySecurityTools() {
  const lock = await loadSecurityLock(), paths = securityPaths(lock), platform = win ? 'windows' : 'linux';
  await verifySecurityBinary(paths.gitleaks, lock.gitleaks[platform].executableSha256, lock.gitleaks.version, ['version']);
  await verifySecurityBinary(paths.opengrep, lock.opengrep[platform].checksum, lock.opengrep.version, ['scan', '--disable-version-check', '--version']);
  const rules = await securityRuleTree(paths.rules);
  if (rules.sha256 !== lock.rules.treeSha256 || rules.files.length !== lock.rules.ruleFiles + 1 || !rules.files.includes('LICENSE')) throw Error('Pinned security rule tree changed. Preserve it before bootstrap.');
  return { lock, paths };
}
function tar(archive, args, options = {}) { return execFileSync('tar', [...args, archive], { windowsHide: true, maxBuffer: 16 * 1024 * 1024, ...options }); }
function archiveNames(archive, prefix = '') {
  const names = tar(archive, ['-tf'], { encoding: 'utf8' }).split(/\r?\n/).filter(Boolean);
  if (!names.length || names.some(name => prefix && !name.startsWith(prefix) || name.includes('\\') || name.includes(':') || /[\u0000-\u001f]/.test(name) || name.startsWith('/') || name.split('/').some(part => part === '..'))) throw Error('Unsafe security archive path.');
  const verbose = tar(archive, ['-tvf'], { encoding: 'utf8' }).split(/\r?\n/).filter(Boolean);
  if (verbose.some(line => !/^[-d]/.test(line))) throw Error('Linked/special security archive members are not accepted.');
  return names;
}
async function install(base, name, item, build) {
  const target = inside(base, path.join(base, name));
  if (await exists(target)) {
    const marker = JSON.parse(await readFile(path.join(target, stamp), 'utf8'));
    if (marker.checksum !== item.checksum) throw Error('Refusing to overwrite changed managed security tools.');
    return;
  }
  await mkdir(base, { recursive: true, mode: 0o700 });
  const stage = inside(base, path.join(base, '.stage-' + randomUUID())); await mkdir(stage, { mode: 0o700 });
  await build(await download(item), stage);
  await writeFile(path.join(stage, stamp), JSON.stringify({ checksum: item.checksum }), { mode: 0o600 });
  // Both resolved directory-move targets are confined to this named tool root.
  inside(base, stage); inside(base, target); await rename(stage, target);
}
export async function bootstrapSecurityTools() {
  const lock = await loadSecurityLock(), paths = securityPaths(lock), platform = win ? 'windows' : 'linux';
  await install(paths.base, `gitleaks-${lock.gitleaks.version}`, lock.gitleaks[platform], async (archive, stage) => {
    const names = archiveNames(archive), entry = lock.gitleaks[platform].entry;
    if (!names.includes(entry) || !names.includes('LICENSE')) throw Error('Incomplete scanner archive.');
    execFileSync('tar', ['-xf', archive, '-C', stage, entry, 'LICENSE'], { windowsHide: true });
    await chmod(path.join(stage, entry), 0o755);
    await verifySecurityBinary(path.join(stage, entry), lock.gitleaks[platform].executableSha256, lock.gitleaks.version, ['version']);
  });
  await install(paths.base, `opengrep-${lock.opengrep.version}`, lock.opengrep[platform], async (file, stage) => {
    const target = path.join(stage, path.basename(paths.opengrep)); await copyFile(file, target); await chmod(target, 0o755);
    await verifySecurityBinary(target, lock.opengrep[platform].checksum, lock.opengrep.version, ['scan', '--disable-version-check', '--version']);
  });
  await install(paths.base, `rules-${lock.rules.revision}`, lock.rules, async (archive, stage) => {
    const prefix = 'semgrep-rules-' + lock.rules.revision + '/', names = archiveNames(archive, prefix);
    const unpack = inside(stage, path.join(stage, '.unpack')); await mkdir(unpack);
    execFileSync('tar', ['-xf', archive, '-C', unpack], { windowsHide: true });
    const selected = names.map(name => name.slice(prefix.length)).filter(name => /^(javascript|typescript|kotlin|java|yaml\/github-actions)\//.test(name) && name.includes('/security/') && /\.ya?ml$/.test(name) && !/(?:test|fixed)\.ya?ml$/.test(name));
    for (const file of [...selected, 'LICENSE']) {
      const source = inside(unpack, path.join(unpack, prefix, file)), content = await readFile(source);
      if (file !== 'LICENSE' && !/^rules:/m.test(content.toString('utf8'))) continue;
      const target = inside(stage, path.join(stage, file)); await mkdir(path.dirname(target), { recursive: true, mode: 0o700 }); await writeFile(target, content, { mode: 0o600 });
    }
    // Delete only our freshly generated, resolved unpack directory, never an
    // installed tool, project source, caller path or previous cache entry.
    inside(stage, unpack); inside(paths.base, stage); await rm(unpack, { recursive: true });
    const tree = await securityRuleTree(stage);
    if (tree.sha256 !== lock.rules.treeSha256 || tree.files.length !== lock.rules.ruleFiles + 1) throw Error('Selected security rules differ from the reviewed snapshot.');
  });
  await verifySecurityTools();
  console.log(`Verified Gitleaks ${lock.gitleaks.version}, Opengrep ${lock.opengrep.version} and ${lock.rules.ruleFiles} pinned security rule files. Rules stay in the internal tool cache.`);
}
