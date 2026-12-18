import { execFile } from 'node:child_process';
import { createHash, randomUUID } from 'node:crypto';
import { lstat, open, rename, unlink } from 'node:fs/promises';
import path from 'node:path';
import { promisify } from 'node:util';
import { assertReleasePath } from './release-paths.mjs';
import { pushConfigPath } from './push-config.mjs';
import { captureHandoffAuthority } from './server-handoff.mjs';

const execute = promisify(execFile);
const digest = value => createHash('sha256').update(value).digest('hex');
const samePath = (left, right) => typeof left === 'string' && path.isAbsolute(left) &&
  path.normalize(left).toLowerCase() === path.normalize(right).toLowerCase();
const fileIdentity = value => value.dev + ':' + value.ino;
const missing = error => {
  if (error.code !== 'ENOENT') throw error;
  return null;
};

function relayOrigin(value) {
  if (typeof value !== 'string' || value.length > 512 || value.trim() !== value ||
      !/^https:\/\/[^/\\?#\s]+\/?$/i.test(value)) throw Error('A valid HTTPS Push relay origin is required.');
  let url;
  try { url = new URL(value); } catch { throw Error('A valid HTTPS Push relay origin is required.'); }
  if (url.protocol !== 'https:' || url.username || url.password) throw Error('A valid HTTPS Push relay origin is required.');
  return url.origin;
}

async function boundedFile(file, maximumBytes, { optional = false } = {}) {
  await assertReleasePath(file);
  const info = await lstat(file).catch(missing);
  if (!info && optional) return null;
  if (!info?.isFile() || info.size > maximumBytes) throw Error('Invalid bounded Push configuration or bridge record.');
  const handle = await open(file, 'r');
  try {
    const current = await handle.stat();
    if (fileIdentity(current) !== fileIdentity(info) || !current.isFile() || current.size > maximumBytes)
      throw Error('Push configuration or bridge record changed while reading.');
    const output = Buffer.alloc(current.size + 1);
    let length = 0;
    while (length < output.length) {
      const { bytesRead } = await handle.read(output, length);
      if (!bytesRead) break;
      length += bytesRead;
    }
    if (length !== current.size) throw Error('Push configuration or bridge record changed while reading.');
    return output.subarray(0, length);
  } finally { await handle.close(); }
}

function parse(bytes) {
  try { return JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/, '')); }
  catch { throw Error('Invalid Push configuration or bridge record JSON.'); }
}

export function pushClientDescriptor(value) {
  const fields = ['relayOrigin', 'firebaseApplicationId', 'firebaseApiKey', 'firebaseProjectId', 'firebaseSenderId'];
  if (!value || Array.isArray(value) || typeof value !== 'object' ||
      Object.keys(value).length !== fields.length || !fields.every(field => typeof value[field] === 'string'))
    throw Error('Use a Push client file containing only the five public configuration fields.');
  const { firebaseApplicationId, firebaseApiKey, firebaseProjectId, firebaseSenderId } = value;
  const app = /^1:([0-9]{1,32}):android:[A-Za-z0-9_-]{1,96}$/.exec(firebaseApplicationId);
  if (app?.[1] !== firebaseSenderId || !/^[a-z][a-z0-9-]{4,28}[a-z0-9]$/.test(firebaseProjectId) ||
      !/^[A-Za-z0-9_-]{20,128}$/.test(firebaseApiKey)) throw Error('Invalid public Firebase Android client configuration.');
  return { schema: 1, relayOrigin: relayOrigin(value.relayOrigin), firebaseApplicationId, firebaseApiKey, firebaseProjectId, firebaseSenderId };
}

async function installedRoute(root, install) {
  const descriptor = path.join(install, 'launch.json');
  const settings = path.join(install, 'bridge.settings.json');
  const cli = path.join(install, 'app', 'CodexMobileBridge.Cli.exe');
  const descriptorBytes = await boundedFile(descriptor, 8192);
  const launch = parse(descriptorBytes);
  if (launch?.schema !== 1 || !samePath(launch.settings, settings) || !samePath(launch.cli, cli))
    throw Error('The installed Bridge launcher descriptor does not match Windows Setup.');
  const route = { descriptor, descriptorSha256: digest(descriptorBytes), settings, cli };
  const managedState = path.join(install, 'bff');
  if (samePath(launch.stateDirectory, managedState)) return { ...route, state: managedState };
  const workspaceState = path.join(root, '.local', 'bff');
  if (launch.adoptedState !== true || !samePath(launch.stateDirectory, workspaceState))
    throw Error('The installed Bridge does not own this workspace state.');
  const workspaceDescriptor = path.join(root, '.local', 'csharp-production-launch.json');
  const localBytes = await boundedFile(workspaceDescriptor, 8192);
  const local = parse(localBytes);
  if (!samePath(local?.settings, settings) || !samePath(local.cli, cli))
    throw Error('The adopted Bridge state is not bound to the workspace production descriptor.');
  return { ...route, state: workspaceState, workspaceDescriptor, workspaceDescriptorSha256: digest(localBytes) };
}

async function readOwner(root, install, expected, relay) {
  const route = await installedRoute(root, install);
  if (!samePath(route.state, expected.state)) throw Error('The installed Bridge changed its state target.');
  const bytes = await boundedFile(route.settings, 32768);
  const configuration = parse(bytes);
  if (configuration?.schema !== 2 || configuration.preview !== false ||
      configuration.port !== configuration.protectedPort || !Number.isInteger(configuration.port) ||
      configuration.port < 1024 || configuration.port > 65535 || configuration.profileId !== 'windows-install' ||
      !samePath(configuration.stateDirectory, route.state) || !samePath(configuration.protectedStateDirectory, route.state))
    throw Error('The installed Bridge settings do not match the production profile.');
  const explicitRelay = Boolean(configuration.pushRelay);
  if (explicitRelay && relayOrigin(configuration.pushRelay) !== relay)
    throw Error('The client file uses a different relay from the installed PushRelay setting.');
  await assertReleasePath(route.cli);
  let status;
  try {
    const result = await execute(route.cli, ['--settings', route.settings, 'status'],
      { encoding: 'utf8', windowsHide: true, timeout: 8000, maxBuffer: 16384 });
    status = JSON.parse(result.stdout).status;
  } catch { throw Error('The installed Bridge status could not be verified.'); }
  const authority = await captureHandoffAuthority(route.state, configuration.port);
  if (status?.schema !== 1 || status.preview !== false || status.profileId !== configuration.profileId ||
      !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(status.hostInstance ?? '') ||
      !Number.isSafeInteger(status.hostPid) || status.hostPid <= 0 ||
      status.address !== 'http://127.0.0.1:' + configuration.port || status.backend?.phase !== 'ready' ||
      status.backend.processId !== authority.owner.pid)
    throw Error('The installed Bridge does not own the ready production backend.');
  const response = await fetch(status.address + '/internal/push', {
    headers: { 'x-pc-admin': authority.token }, redirect: 'error', signal: AbortSignal.timeout(5000)
  });
  if (!response.ok) throw Error('The installed Bridge Push status could not be verified.');
  const push = await response.json();
  if (push.apiVersion !== 1 || (push.configured !== undefined && typeof push.configured !== 'boolean'))
    throw Error('The installed Bridge Push status has an invalid shape.');
  if (!explicitRelay && push.configured === undefined)
    throw Error('Update the installed Bridge before staging Push on this neutral profile.');
  return { hostInstance: status.hostInstance, hostPid: status.hostPid, backend: authority.owner,
    settings: digest(bytes), descriptor: route.descriptorSha256, workspaceDescriptor: route.workspaceDescriptorSha256,
    restartRequired: !explicitRelay && push.configured !== true };
}

async function releaseOwnedFile(file, owner) {
  await assertReleasePath(file);
  const info = await lstat(file, { bigint: true }).catch(missing);
  if (!info) return;
  if (!info.isFile() || fileIdentity(info) !== owner) throw Error('Temporary Push configuration ownership changed.');
  await unlink(file);
}

async function requireRelayPin(state, existing, origin) {
  const descriptor = existing && parse(existing);
  if (descriptor && relayOrigin(descriptor.relayOrigin) !== origin)
    throw Error('The saved Push client configuration uses a different relay.');
  // The signing identity and any historic registration stay tied to their relay.
  const persisted = await boundedFile(path.join(state, 'push-v1.json'), 16 * 1024 * 1024, { optional: true });
  if (persisted && relayOrigin(parse(persisted)?.relay) !== origin)
    throw Error('The installed Push signing state is pinned to a different relay.');
}

export async function publishPushClientConfig(state, configuration, observeOwner) {
  const file = path.join(state, 'push-client.json');
  const lockFile = path.join(state, '.push-client-config.lock');
  await assertReleasePath(file);
  await assertReleasePath(lockFile);
  const lock = await open(lockFile, 'wx', 0o600);
  const lockOwner = fileIdentity(await lock.stat({ bigint: true }));
  try {
    const owner = await observeOwner();
    const bytes = Buffer.from(JSON.stringify(configuration) + '\n');
    const before = await boundedFile(file, 16384, { optional: true });
    await requireRelayPin(state, before, configuration.relayOrigin);
    if (before?.equals(bytes)) return { configured: true, changed: false, restartRequired: owner.restartRequired };
    const temporary = path.join(state, '.push-client-' + randomUUID() + '.tmp');
    await assertReleasePath(temporary);
    const stage = await open(temporary, 'wx', 0o600);
    const stageOwner = fileIdentity(await stage.stat({ bigint: true }));
    let published = false;
    try {
      try { await stage.writeFile(bytes); await stage.sync(); }
      finally { await stage.close(); }
      const current = await boundedFile(file, 16384, { optional: true });
      await requireRelayPin(state, current, configuration.relayOrigin);
      if ((before === null ? current !== null : !current?.equals(before)) ||
          JSON.stringify(await observeOwner()) !== JSON.stringify(owner))
        throw Error('Bridge owner or Push client configuration changed before applying.');
      await rename(temporary, file);
      published = true;
      if (!(await boundedFile(file, 16384)).equals(bytes) || JSON.stringify(await observeOwner()) !== JSON.stringify(owner))
        throw Error('Push client configuration was written; verify the current installed Bridge before retrying.');
      return { configured: true, changed: true, restartRequired: owner.restartRequired };
    } finally { if (!published) await releaseOwnedFile(temporary, stageOwner); }
  } finally { await lock.close(); await releaseOwnedFile(lockFile, lockOwner); }
}

export async function configurePushClient(root, args) {
  if (process.platform !== 'win32' || args.length > 1 || args.some(file => !path.isAbsolute(file)))
    throw Error('Use push-client-config [absolute path to push-public.json] on the installed Windows Bridge.');
  if (!process.env.LOCALAPPDATA || !path.isAbsolute(process.env.LOCALAPPDATA))
    throw Error('Windows Local AppData could not be resolved.');
  const install = path.join(process.env.LOCALAPPDATA, 'CodexMobile', 'Windows');
  const input = args[0] ?? await pushConfigPath(root);
  const configuration = pushClientDescriptor(parse(await boundedFile(input, 16384)));
  const route = await installedRoute(root, install);
  return await publishPushClientConfig(route.state, configuration,
    () => readOwner(root, install, route, configuration.relayOrigin));
}
