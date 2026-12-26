import { execFileSync } from 'node:child_process';
import { chmod, copyFile, mkdtemp, readFile, readdir } from 'node:fs/promises';
import path from 'node:path';
import { digest, download, exists, root, run, win } from './bootstrap.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';

const identifier = 'dev.codex.mobile.server';
const installLocation = '/usr/local/libexec/codex-mobile';
const title = 'Codex Mobile Server';
const minimumMacOS = '15.0';
export const executableFiles = new Set(['start.sh', 'runtime/CodexMobile.Server', 'Codex Mobile.app/Contents/MacOS/CodexMobile']);
export const executablePattern = '^(\\./)?(' + [...executableFiles].map(file => file.replaceAll('.', '\\.')).join('|') + ')$';
const componentName = 'CodexMobileServerComponent.pkg';
const postinstall = path.join(root, 'scripts/macos-server/postinstall.sh');

function assertWorkChild(work, target) {
  const relative = path.relative(work, target);
  if (!relative || path.isAbsolute(relative) || relative === '..' || relative.startsWith('..' + path.sep))
    throw Error('macOS installer staging must stay inside its build directory.');
}

async function loadPackager(work) {
  const lock = JSON.parse(await readFile(path.join(root, 'scripts/macos-installer.lock.json'), 'utf8'));
  const item = lock[`${process.platform}-${process.arch}`];
  if (!item) throw Error('macOS installer packaging supports Windows and Linux x64 and macOS arm64 build hosts.');
  if (!/^\d+\.\d+\.\d+$/.test(lock.version) || !/^[a-f0-9]{64}$/.test(item.checksum)
      || item.entry !== (win ? 'macospkg.exe' : 'macospkg')
      || !item.url.startsWith(`https://github.com/deploymenttheory/go-macos-pkg/releases/download/v${lock.version}/`))
    throw Error('Invalid pinned macOS installer packager.');
  const tools = await mkdtemp(path.join(work, 'installer-tools-'));
  const archive = await download(item, tools);
  run('tar', ['-xf', archive, '-C', tools, '--', item.entry]);
  const executable = path.join(tools, item.entry);
  await assertReleasePath(executable);
  return executable;
}

async function installerPayload(directory, { normalizeModes = false } = {}) {
  const files = new Map();
  async function visit(folder, relative) {
    if (normalizeModes && !win) await chmod(folder, 0o755);
    files.set(relative || '.', { directory: true, mode: '755' });
    for (const entry of await readdir(folder, { withFileTypes: true })) {
      const source = path.join(folder, entry.name);
      const name = relative ? `${relative}/${entry.name}` : entry.name;
      if (entry.isDirectory()) await visit(source, name);
      else if (entry.isFile()) {
        const executable = executableFiles.has(name);
        if (normalizeModes && !win) await chmod(source, executable ? 0o755 : 0o644);
        files.set(name, { directory: false, mode: executable ? '755' : '644', sha256: await digest(source) });
      } else throw Error('Unexpected non-file in macOS installer payload.');
    }
  }
  await visit(directory, '');
  return files;
}

function packagerCommand(packager, work, args) {
  const env = Object.fromEntries(Object.entries(process.env).filter(([name]) => !/^MACOSPKG_/i.test(name)));
  return execFileSync(packager, ['--output', 'json', '--temp-dir', work, ...args], {
    cwd: work, env, encoding: 'utf8', windowsHide: true, timeout: 120000, maxBuffer: 8 * 1024 * 1024,
  });
}

async function verifyInstaller(packager, work, packagePath, version, expected) {
  const command = (...args) => packagerCommand(packager, work, args);
  const summary = JSON.parse(command('info', packagePath));
  const [component] = summary.packages ?? [];
  const distribution = summary.distribution;
  if (summary.kind !== 'product' || !summary.xar?.tocDigestValid || summary.packages?.length !== 1
      || summary.signature?.signed !== false || summary.staple?.present !== false
      || component?.identifier !== identifier || component?.version !== version
      || component?.installLocation !== installLocation || component?.auth !== 'root'
      || component?.scripts?.length !== 1 || component?.postinstallAction !== 'none'
      || distribution?.title !== title || distribution?.hostArchitectures?.join(',') !== 'arm64'
      || distribution?.allowedOSVersions?.join(',') !== minimumMacOS || distribution?.requireScripts !== 'false')
    throw Error('macOS installer metadata does not match the selected platform and payload.');

  const entries = (...args) => command('list', packagePath, ...args).trim().split(/\r?\n/).map(line => JSON.parse(line));
  const allowedArchiveEntries = ['Distribution', componentName, ...['Bom', 'PackageInfo', 'Payload', 'Scripts'].map(file => `${componentName}/${file}`)].sort();
  const archiveEntries = entries('--archive').map(entry => entry.entry).sort();
  if (archiveEntries.join('\n') !== allowedArchiveEntries.join('\n')) throw Error('Unexpected files inside the macOS installer archive.');

  const seen = new Set();
  for (const entry of entries()) {
    const name = entry.path.replace(/^\.\//, '') || '.';
    const file = expected.get(name);
    if (!file || seen.has(name) || entry.uid !== 0 || entry.gid !== 0 || entry.mode !== file.mode
        || entry.type !== (file.directory ? 'dir' : 'file'))
      throw Error(`Unexpected installer payload entry or permissions: ${name}`);
    seen.add(name);
  }
  if ([...expected.keys()].some(name => !seen.has(name))) throw Error('macOS installer payload is incomplete.');

  const scripts = await mkdtemp(path.join(work, 'installer-scripts-readback-'));
  command('extract', packagePath, scripts, '--scripts');
  await assertReleaseTree(scripts);
  if ((await readdir(scripts)).join() !== 'postinstall' || await digest(path.join(scripts, 'postinstall')) !== await digest(postinstall))
    throw Error('Unexpected macOS installation script.');

  const extracted = await mkdtemp(path.join(work, 'installer-readback-'));
  command('extract', packagePath, extracted, '--verify');
  await assertReleaseTree(extracted);
  const actual = await installerPayload(extracted);
  if (actual.size !== expected.size
      || [...expected].some(([name, file]) => actual.get(name)?.sha256 !== file.sha256 || actual.get(name)?.directory !== file.directory))
    throw Error('macOS installer extracted files do not match the staged server.');
}

/** Build the Apple Installer product archive. The caller owns staging and cleanup. */
export async function buildMacInstaller(payload, packagePath, version, work) {
  await assertReleasePath(work);
  assertWorkChild(work, payload);
  assertWorkChild(work, packagePath);
  await assertReleaseTree(payload);
  await assertReleasePath(packagePath);
  if (await exists(packagePath)) throw Error('Refusing to overwrite an existing macOS installer.');
  const match = /^(\d+\.\d+\.\d+)(?:-macos-preview\.(\d+))?$/.exec(version);
  if (!match) throw Error('Use a numeric macOS installer version or a macos-preview version with a revision.');
  const packageVersion = match[2] ? `${match[1]}.${match[2]}` : match[1];
  const expected = await installerPayload(payload, { normalizeModes: true });
  if ([...executableFiles].some(file => expected.get(file)?.directory !== false)) throw Error('macOS installer launch files are missing.');
  const packager = await loadPackager(work);
  const scripts = await mkdtemp(path.join(work, 'installer-scripts-'));
  await copyFile(postinstall, path.join(scripts, 'postinstall'));
  if (!win) await chmod(path.join(scripts, 'postinstall'), 0o755);
  const component = path.join(work, componentName);
  packagerCommand(packager, work, ['build', payload, component, '--identifier', identifier, '--version', packageVersion,
    '--install-location', installLocation, '--ownership', 'recommended', '--xattrs', 'none', '--scripts', scripts,
    '--executable', executablePattern]);
  packagerCommand(packager, work, ['product', packagePath, '--package', component, '--title', title,
    '--identifier', identifier, '--version', packageVersion, '--host-architectures', 'arm64', '--min-os-version', minimumMacOS]);
  await verifyInstaller(packager, work, packagePath, packageVersion, expected);
  return { identifier, installLocation, packageVersion, sha256: await digest(packagePath) };
}
