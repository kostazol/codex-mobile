import { spawn } from 'node:child_process';
import { createConnection } from 'node:net';
import { readFile, lstat } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { root, digest } from './bootstrap.mjs';
import { assertReleasePath, assertReleaseTree } from './release-paths.mjs';

const json = async file => { const bytes = await readFile(file, 'utf8'); try { return JSON.parse(bytes); } catch { throw Error('invalid_private_handoff_record'); } };
const check = (value, code) => { if (!value) throw Error(code); };
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
const absent = async file => { try { await lstat(file); return false; } catch (error) { if (error.code === 'ENOENT') return true; throw error; } };
const alive = pid => { try { process.kill(pid, 0); return true; } catch (error) { return error.code !== 'ESRCH'; } };

export class UnconfirmedHandoffStop extends Error {
  constructor() { super('owned_stop_confirmation_unknown'); }
}

export class ExitedHandoffLaunch extends Error {
  constructor(pid) { super('owned_new_host_exited'); this.pid = pid; }
}

export async function stopAndDrainHandoff(stop, drain, record) {
  try { await stop(); }
  catch (error) { if (!(error instanceof UnconfirmedHandoffStop)) throw error; await record('new-stop-unconfirmed'); }
  check(await drain(), 'new_owner_not_drained');
}

export function portClosed(port) {
  return new Promise(resolve => {
    const socket = createConnection(port, '127.0.0.1'); socket.setTimeout(500);
    socket.once('connect', () => { socket.destroy(); resolve(false); }); socket.once('timeout', () => { socket.destroy(); resolve(false); });
    socket.once('error', error => { socket.destroy(); resolve(error.code === 'ECONNREFUSED'); });
  });
}

export async function waitHandoffDrain(state, port, pids = [], milliseconds = 75000) {
  for (const until = Date.now() + milliseconds; Date.now() < until;) {
    if (await absent(path.join(state, 'admin.json')) && await absent(path.join(state, 'instance.lock'))
        && await portClosed(port) && pids.every(pid => !alive(pid))) return true;
    await pause(100);
  }
  return false;
}

/** Owned tools are joined to completion, including snapshot lease cleanup. Never kill on timeout. */
export async function ownedHandoffTool(executable, args, env, cwd) {
  const child = spawn(executable, args, { env, cwd, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
  let stdout = '', stderr = '', overflow = false;
  const collect = (current, bytes) => { if (Buffer.byteLength(current) + bytes.length > 65536) { overflow = true; return current; } return current + bytes.toString(); };
  child.stdout.on('data', bytes => { stdout = collect(stdout, bytes); }); child.stderr.on('data', bytes => { stderr = collect(stderr, bytes); });
  const status = await new Promise((resolve, reject) => { child.once('error', reject); child.once('close', resolve); });
  check(!overflow, 'tool_output_overflow'); return { status, stdout, stderr };
}

export async function permanentHandoffKeys(state) {
  await assertReleasePath(path.join(state, 'devices.json'));
  const data = await json(path.join(state, 'devices.json'));
  check(typeof data.serverId === 'string' && Array.isArray(data.devices), 'invalid_device_namespace');
  check(data.devices.every(row => typeof row.id === 'string' && row.id.length > 0 && typeof row.refreshHash === 'string' && row.refreshHash.length > 0)
    && new Set(data.devices.map(row => row.id)).size === data.devices.length, 'invalid_permanent_device_identity');
  return { serverId: data.serverId, accountEpoch: data.accountEpoch,
    devices: data.devices.map(row => ({ id: row.id, refreshHash: row.refreshHash, revoked: row.revoked === true })) };
}

export function preservedHandoffKeys(before, after) {
  return before.serverId === after.serverId && before.accountEpoch === after.accountEpoch
    && before.devices.every(prior => {
      const row = after.devices.find(row => row.id === prior.id);
      return prior.revoked && !row || row && row.refreshHash === prior.refreshHash && (!prior.revoked || row.revoked);
    });
}

const namespace = keys => createHash('sha256').update(JSON.stringify([keys.serverId, keys.accountEpoch])).digest('hex');

export async function verifyHandoffSnapshot(state, result) {
  check(typeof result.backupPath === 'string' && path.dirname(result.backupPath) === path.join(state, '.backups')
    && /^[a-f0-9-]{36}$/.test(path.basename(result.backupPath)), 'invalid_snapshot_target');
  await assertReleaseTree(result.backupPath);
  const manifest = await json(path.join(result.backupPath, 'manifest.json'));
  check(manifest.schema === 1 && manifest.complete === true && manifest.sourceDirectory === state
    && manifest.restoreNamespace === 'original-path-only' && Array.isArray(manifest.files) && manifest.files.length === result.files, 'incomplete_snapshot');
  const seen = new Set();
  for (const file of manifest.files) {
    check(typeof file.path === 'string' && file.path.length > 0 && !path.isAbsolute(file.path)
      && !file.path.split(/[\\/]/).some(part => !part || part === '.' || part === '..') && !seen.has(file.path.toLowerCase())
      && /^[a-f0-9]{64}$/.test(file.sha256), 'invalid_snapshot_manifest');
    seen.add(file.path.toLowerCase());
    check(await digest(path.join(result.backupPath, 'data', file.path)) === file.sha256, 'snapshot_hash_mismatch');
  }
  return result.backupPath;
}

/** The transition is shared by production adapters and isolated process acceptance. */
export async function transitionServerHandoff(io) {
  let oldDrained = false, newAttempted = false, newHost, baseline, snapshot;
  await io.verify(); await io.noBridge(); await io.record('stopping-old');
  try {
    // A lost stop confirmation is not permission to resend or start another owner.
    try { await io.stopOld(); } catch { await io.record('old-stop-unconfirmed'); }
    check(await io.drainOld(), 'old_owner_not_drained'); oldDrained = true;
    baseline = await io.keys(); await io.record('old-drained');
    snapshot = await io.snapshot(); check(preservedHandoffKeys(baseline, await io.keys()), 'snapshot_changed_permanent_keys');
    await io.record('snapshot-complete', { snapshot });
    await io.verifyPackage(); newAttempted = true; newHost = await io.launchNew();
    await io.record('new-host', { newHost }); await io.startNew(newHost);
    await io.readyNew(newHost); check(preservedHandoffKeys(baseline, await io.keys()), 'new_server_changed_permanent_keys');
    await io.record('complete', { newHost, snapshot });
    return { applied: true, rolledBack: false, snapshot };
  } catch (failure) {
    if (!oldDrained) { await io.record('old-owner-unconfirmed'); throw Error('handoff_stopped_before_new_owner'); }
    if (failure instanceof ExitedHandoffLaunch) newHost = { pid: failure.pid, exited: true };
    if (newAttempted && !newHost) { await io.record('new-outcome-unconfirmed'); throw Error('handoff_new_host_outcome_unconfirmed'); }
    try {
      await io.record('rolling-back', { newHost, snapshot });
      if (newHost && !newHost.exited) await stopAndDrainHandoff(() => io.stopNew(newHost), () => io.drainNew(newHost), io.record);
      else check(await io.drainNew(newHost), 'new_owner_not_drained');
      const settled = await io.keys(); if (baseline) check(preservedHandoffKeys(baseline, settled), 'new_server_changed_permanent_keys'); baseline = settled;
      await io.verifyPackage(); const old = await io.startOld(); await io.readyOld(old, namespace(baseline));
      if (baseline) check(preservedHandoffKeys(baseline, await io.keys()), 'rollback_changed_permanent_keys');
      await io.record('rolled-back', { snapshot, oldPid: old.pid });
      return { applied: false, rolledBack: true, snapshot };
    } catch { await io.record('recovery-required'); throw Error('handoff_recovery_required_no_state_restored'); }
  }
}

export async function rollbackServerHandoff(io, host) {
  await stopAndDrainHandoff(() => io.stopNew(host), () => io.drainNew(host), io.record);
  // Pair/revoke/refresh admitted before closing must settle before this baseline.
  const baseline = await io.keys(); await io.verifyPackage(); const old = await io.startOld(); await io.readyOld(old, namespace(baseline));
  check(preservedHandoffKeys(baseline, await io.keys()), 'rollback_changed_permanent_keys');
  await io.record('rolled-back', { oldPid: old.pid }); return { applied: false, rolledBack: true };
}

export async function requireServerHandoffEvidence({
  inventory = async () => { const { serverCommand } = await import('./server.mjs'); await serverCommand('cutover-check'); },
  security = async () => { const { requireCurrentSecurityReceipt } = await import('./security.mjs'); await requireCurrentSecurityReceipt(); },
  native = async () => { const { checkUiProfiles } = await import('./feature-admission.mjs'); await checkUiProfiles(root, 'server-native'); },
  aggregate = async () => { const { requireServerCodeEvidence } = await import('./server-acceptance-evidence.mjs'); await requireServerCodeEvidence(root); }
} = {}) {
  await inventory(); await aggregate(); await security(); await native();
}
