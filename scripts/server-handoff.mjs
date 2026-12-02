import { copyFile, mkdir, readFile, readdir, realpath, stat, writeFile } from 'node:fs/promises';
import { createHash, randomUUID } from 'node:crypto';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { root, digest } from './bootstrap.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';
import { featureSourceDigest } from './feature-baseline.mjs';
import { pushConfigPath } from './push-config.mjs';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const parsePrivate = bytes => { try { return JSON.parse(bytes); } catch { throw Error('Invalid private handoff record.'); } };
const json = async file => parsePrivate(await readFile(file, 'utf8'));
const same = (a, b) => process.platform === 'win32' ? path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase() : path.resolve(a) === path.resolve(b);
const uuid = value => typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(value);
function requireValue(value, message) { if (!value) throw Error(message); }

function layout(workspace) {
  const state = path.join(workspace, '.local/bff');
  return { workspace, state, port: 8787, home: path.join(workspace, '.local/csharp-handoff'),
    config: path.join(workspace, '.local/server.config.json'),
    protectedDirectories: [state, path.join(workspace, '.local/windows-tray/preview-state'),
      path.join(workspace, '.local/dotnet-preview/state'), path.join(workspace, '.local/dotnet-windows-tray/preview-state')] };
}

/** Only file names, hashes and local paths leave the private ownership reader. */
export async function captureHandoffAuthority(state, port, { request = fetch, requireReady = true } = {}) {
  for (const file of ['admin.json', 'instance.lock', 'devices.json']) await assertReleasePath(path.join(state, file));
  const adminBytes = await readFile(path.join(state, 'admin.json')), leaseBytes = await readFile(path.join(state, 'instance.lock'));
  requireValue(adminBytes.length < 2048 && leaseBytes.length < 2048, 'Invalid private owner record.');
  const admin = parsePrivate(adminBytes), lease = parsePrivate(leaseBytes);
  requireValue(Number.isSafeInteger(lease.pid) && lease.pid > 0 && lease.port === port && !('kind' in lease) && uuid(lease.leaseId), 'Invalid live BFF lease.');
  requireValue(admin.port === port && (admin.pid === undefined || admin.pid === lease.pid)
    && typeof admin.token === 'string' && /^(?:[A-Za-z0-9_-]{43}|[a-f0-9]{64})$/.test(admin.token), 'Invalid private admin authority.');
  const response = await request(`http://127.0.0.1:${port}/internal/readiness`, {
    headers: { 'x-pc-admin': admin.token }, redirect: 'error', signal: AbortSignal.timeout(15000) });
  const ready = await response.json();
  if (requireReady) requireValue(response.status === 200 && ready.ready === true, 'The current BFF must be ready before preparing a handoff.');
  requireValue(adminBytes.equals(await readFile(path.join(state, 'admin.json')))
    && leaseBytes.equals(await readFile(path.join(state, 'instance.lock'))), 'The BFF owner changed during observation.');
  const devices = await json(path.join(state, 'devices.json'));
  requireValue(typeof devices.serverId === 'string' && devices.serverId.length > 0 && Array.isArray(devices.devices), 'Invalid permanent device namespace.');
  const owner = { pid: lease.pid, leaseId: lease.leaseId, adminSha256: sha(adminBytes), leaseSha256: sha(leaseBytes),
    namespaceSha256: sha(JSON.stringify([devices.serverId, devices.accountEpoch])) };
  return { owner, token: admin.token, ready: response.status === 200 && ready.ready === true };
}

export async function observeHandoffOwner(state, port, request = fetch) {
  return (await captureHandoffAuthority(state, port, { request })).owner;
}

async function inventory(directory, prefix = '') {
  await assertReleaseTree(directory);
  const rows = [];
  async function visit(folder, relative) {
    for (const item of await readdir(folder, { withFileTypes: true })) {
      const name = path.join(relative, item.name), file = path.join(folder, item.name);
      if (item.isDirectory()) await visit(file, name);
      else rows.push([name, await digest(file)]);
    }
  }
  await visit(directory, prefix); return rows.sort((a, b) => a[0].localeCompare(b[0], 'en'));
}

async function copyRollback(target, legacy) {
  requireValue(Array.isArray(legacy.files) && legacy.files.length > 0, 'Missing frozen rollback manifest.');
  await assertReleaseTree(legacy.directory);
  const seen = new Set();
  for (const [relative, expected] of legacy.files) {
    requireValue(typeof relative === 'string' && relative.length > 0 && !path.isAbsolute(relative)
      && !relative.split(/[\\/]/).some(part => !part || part === '.' || part === '..')
      && /^[a-f0-9]{64}$/.test(expected) && !seen.has(relative.toLowerCase()), 'Invalid rollback manifest path.');
    seen.add(relative.toLowerCase());
    const source = path.join(legacy.directory, relative), destination = path.join(target, relative);
    requireValue(await digest(source) === expected, 'The frozen rollback runtime changed.');
    await mkdir(path.dirname(destination), { recursive: true }); await copyFile(source, destination);
    requireValue(await digest(destination) === expected, 'Rollback copy verification failed.');
  }
  for (const name of ['node.exe', 'dist/services/bff/main.js']) requireValue(await stat(path.join(target, name)).then(value => value.isFile()), 'Incomplete rollback runtime.');
}

/** Generate a synthetic historical plan for archived-package reader tests. */
export async function prepareLegacyHandoffFixture({ workspace, observe, sourceDigest, publishBridge, publishServer, protectHome } = {}) {
  requireValue(typeof workspace === 'string' && path.isAbsolute(workspace) && /^codex-handoff-[A-Za-z0-9]+$/.test(path.basename(workspace)),
    'A temporary handoff fixture workspace is required.');
  const fixture = await realpath(workspace);
  requireValue(same(fixture, workspace) && same(path.dirname(fixture), await realpath(tmpdir()))
    && [observe, sourceDigest, publishBridge, publishServer, protectHome].every(value => typeof value === 'function'),
    'Use an isolated handoff fixture and synthetic publishers.');
  const target = layout(workspace), id = randomUUID(), release = path.join(target.home, id);
  for (const file of [target.home, release]) await assertReleasePath(file, target.protectedDirectories);
  for (const file of [target.config, target.state]) await assertReleasePath(file);
  const owner = await observe(target.state, target.port), sourceSha256 = await sourceDigest(workspace);
  const configBytes = await readFile(target.config), config = JSON.parse(configBytes);
  const legacy = await json(path.join(workspace, '.local/legacy-0167-restart-plan.json'));
  requireValue(legacy.schema === 2 && legacy.port === target.port && same(legacy.state, target.state)
    && same(legacy.config, target.config) && legacy.configSha256 === sha(configBytes), 'Rollback configuration does not match the production target.');
  requireValue(path.isAbsolute(legacy.directory) && path.dirname(legacy.directory) === path.join(workspace, '.local/legacy-0167-releases')
    && uuid(path.basename(legacy.directory)) && same(legacy.executable, path.join(legacy.directory, 'node.exe'))
    && same(legacy.main, path.join(legacy.directory, 'dist/services/bff/main.js')), 'Rollback runtime must be the prepared legacy release.');
  const executable = config.sessionServerPath || config.codexPath;
  requireValue(typeof executable === 'string' && path.isAbsolute(executable) && (await stat(executable)).isFile(), 'Missing audited Codex executable.');
  requireValue(typeof legacy.codexHome === 'string' && path.isAbsolute(legacy.codexHome), 'Missing existing Codex profile.');
  await protectHome(target.home); await mkdir(release, { mode: 0o700 });
  await publishBridge(path.join(release, 'app')); await publishServer(path.join(release, 'runtime'));
  await copyRollback(path.join(release, 'rollback'), legacy);
  for (const file of ['app/CodexMobileBridge.exe', 'app/CodexMobileBridge.Cli.exe', 'runtime/CodexMobile.Server.exe'])
    requireValue((await stat(path.join(release, file))).isFile(), 'Incomplete handoff package.');
  const push = await json(await pushConfigPath(workspace));
  const settings = { schema: 2, preview: false, profileId: 'production', port: target.port, stateDirectory: target.state,
    runtimeDirectory: path.join(release, 'runtime'), protectedStateDirectory: target.state, protectedPort: target.port,
    protectedStateDirectories: target.protectedDirectories.slice(1), nativeEnabled: true, startDaemon: true,
    codexExecutable: executable, codexHome: legacy.codexHome, pushRelay: push.relayOrigin || null };
  await writeFile(path.join(release, 'production.json'), JSON.stringify(settings, null, 2), { flag: 'wx', mode: 0o600 });
  requireValue(sourceSha256 === await sourceDigest(workspace), 'Source changed while assembling the package; prepare again.');
  requireValue(sha(await readFile(target.config)) === sha(configBytes), 'Production configuration changed; prepare again.');
  requireValue(JSON.stringify(await observe(target.state, target.port)) === JSON.stringify(owner), 'Production owner or namespace changed; prepare again.');
  const plan = { schema: 1, id, createdAt: new Date().toISOString(), workspace, release, state: target.state, port: target.port,
    sourceSha256, configSha256: sha(configBytes), owner, files: await inventory(release),
    rollback: { executable: path.join(release, 'rollback/node.exe'), main: path.join(release, 'rollback/dist/services/bff/main.js'),
      config: target.config, codexHome: legacy.codexHome }, productionCutover: false, startupChanged: false };
  const file = path.join(target.home, `${id}.json`);
  await writeFile(file, JSON.stringify(plan, null, 2), { flag: 'wx', mode: 0o600 });
  return { prepared: true, plan: file, id, files: plan.files.length, productionCutover: false, readyToApply: false };
}

export async function readHandoffPlan(file, workspace = root) {
  const target = layout(workspace);
  await assertReleasePath(file, target.protectedDirectories);
  const plan = await json(file);
  requireValue(plan.schema === 1 && uuid(plan.id) && same(file, path.join(target.home, `${plan.id}.json`))
    && same(plan.workspace, workspace) && same(plan.release, path.join(target.home, plan.id))
    && same(plan.state, target.state) && plan.port === target.port && plan.productionCutover === false && plan.startupChanged === false, 'Invalid handoff plan target.');
  requireValue(plan.configSha256 === sha(await readFile(target.config)), 'Production configuration changed; prepare again.');
  requireValue(JSON.stringify(await inventory(plan.release)) === JSON.stringify(plan.files), 'Handoff package changed; prepare again.');
  requireValue(same(plan.rollback?.executable, path.join(plan.release, 'rollback/node.exe'))
    && same(plan.rollback?.main, path.join(plan.release, 'rollback/dist/services/bff/main.js'))
    && same(plan.rollback?.config, target.config), 'Invalid rollback launch target.');
  const settings = await json(path.join(plan.release, 'production.json'));
  requireValue(settings.preview === false && settings.port === target.port && settings.protectedPort === target.port
    && same(settings.stateDirectory, target.state) && same(settings.protectedStateDirectory, target.state)
    && same(settings.runtimeDirectory, path.join(plan.release, 'runtime')) && settings.codexHome === plan.rollback.codexHome
    && JSON.stringify(settings.protectedStateDirectories) === JSON.stringify(target.protectedDirectories.slice(1)), 'Invalid production launch target.');
  return plan;
}

export async function validateServerHandoff(file, { workspace = root, observe = observeHandoffOwner, sourceDigest = featureSourceDigest } = {}) {
  const plan = await readHandoffPlan(file, workspace), target = layout(workspace);
  requireValue(plan.sourceSha256 === await sourceDigest(workspace), 'Handoff source inputs changed; prepare again.');
  requireValue(JSON.stringify(await observe(target.state, target.port)) === JSON.stringify(plan.owner), 'Production owner or namespace changed; prepare again.');
  return { valid: true, id: plan.id, files: plan.files.length, productionCutover: false, readyToApply: false };
}
