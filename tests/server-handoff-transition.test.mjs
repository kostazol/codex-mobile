import test from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { mkdtemp, mkdir, readFile, rm } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { transitionServerHandoff, waitHandoffDrain, permanentHandoffKeys, preservedHandoffKeys,
  verifyHandoffSnapshot, ownedHandoffTool, UnconfirmedHandoffStop, stopAndDrainHandoff, ExitedHandoffLaunch, rollbackServerHandoff } from '../scripts/server-handoff-operations.mjs';
import { captureHandoffAuthority } from '../scripts/server-handoff.mjs';
import { stageServerRuntime } from '../scripts/server-package.mjs';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';
import { root, win } from '../scripts/bootstrap.mjs';
import { prepareLegacyReference } from '../scripts/legacy-reference.mjs';

function controls(overrides = {}) {
  const events = [], baseline = { serverId: 'synthetic-host', accountEpoch: 'pc', devices: [{ id: 'phone', refreshHash: 'synthetic-key', revoked: false }] };
  const action = name => async () => { events.push(name); };
  const io = { verify: action('verify'), noBridge: action('noBridge'), verifyPackage: action('verifyPackage'),
    record: async phase => { events.push(phase); }, stopOld: action('stopOld'), drainOld: async () => { events.push('drainOld'); return true; },
    keys: async () => structuredClone(baseline), snapshot: async () => { events.push('snapshot'); return 'private-snapshot'; },
    launchNew: async () => { events.push('launchNew'); return { pid: 2, instance: 'synthetic-instance' }; },
    startNew: action('startNew'), readyNew: action('readyNew'), stopNew: action('stopNew'),
    drainNew: async () => { events.push('drainNew'); return true; }, startOld: async () => { events.push('startOld'); return { pid: 3 }; }, readyOld: action('readyOld'), ...overrides };
  return { io, events, baseline };
}

test('handoff orders verified stop, complete drain, snapshot and readiness before acceptance', async () => {
  const { io, events } = controls(); const result = await transitionServerHandoff(io);
  assert.equal(result.applied, true); assert.equal(result.rolledBack, false);
  assert.deepEqual(events, ['verify', 'noBridge', 'stopping-old', 'stopOld', 'drainOld', 'old-drained', 'snapshot',
    'snapshot-complete', 'verifyPackage', 'launchNew', 'new-host', 'startNew', 'readyNew', 'complete']);
});

test('a lost stop confirmation is observed once without resending or starting before full drain', async () => {
  const { io, events } = controls({ stopOld: async () => { events.push('stopOld'); throw Error('lost response'); } });
  assert.equal((await transitionServerHandoff(io)).applied, true); assert.equal(events.filter(row => row === 'stopOld').length, 1);
  assert.ok(events.indexOf('old-stop-unconfirmed') < events.indexOf('drainOld')); assert.ok(events.indexOf('drainOld') < events.indexOf('launchNew'));
});

test('held or replacement old ownership prevents snapshots, new launch and rollback dispatch', async () => {
  const { io, events } = controls({ drainOld: async () => false });
  await assert.rejects(transitionServerHandoff(io), /stopped_before_new_owner/);
  for (const action of ['snapshot', 'launchNew', 'startOld']) assert.equal(events.includes(action), false);
});

test('snapshot failure restores the old runtime without launching C# or restoring stale state', async () => {
  const { io, events } = controls({ snapshot: async () => { throw Error('disk full'); } });
  assert.equal((await transitionServerHandoff(io)).rolledBack, true); assert.equal(events.includes('launchNew'), false);
  assert.ok(events.indexOf('drainNew') < events.indexOf('startOld')); assert.ok(events.includes('readyOld'));
});

test('unready known C# host is stopped and fully drained before old runtime restart', async () => {
  const { io, events } = controls({ readyNew: async () => { events.push('readyNew'); throw Error('source unavailable'); } });
  const result = await transitionServerHandoff(io); assert.equal(result.rolledBack, true);
  assert.ok(events.indexOf('stopNew') < events.indexOf('drainNew')); assert.ok(events.indexOf('drainNew') < events.indexOf('startOld'));
});

test('an unknown new launch or refused owned quit never triggers blind rollback into occupied state', async () => {
  const unknown = controls({ launchNew: async () => { throw Error('lost host identity'); } });
  await assert.rejects(transitionServerHandoff(unknown.io), /new_host_outcome_unconfirmed/); assert.equal(unknown.events.includes('startOld'), false);
  const replaced = controls({ readyNew: async () => { throw Error('unready'); }, stopNew: async () => { throw Error('bridge changed'); } });
  await assert.rejects(transitionServerHandoff(replaced.io), /recovery_required/); assert.equal(replaced.events.includes('startOld'), false);
});

test('lost owned quit confirmation is observed once and does not strand a fully drained rollback', async () => {
  const { io, events } = controls({ readyNew: async () => { throw Error('unready'); }, stopNew: async () => { events.push('stopNew'); throw new UnconfirmedHandoffStop(); } });
  assert.equal((await transitionServerHandoff(io)).rolledBack, true);
  assert.equal(events.filter(row => row === 'stopNew').length, 1); assert.ok(events.includes('new-stop-unconfirmed'));
  const held = controls({ readyNew: async () => { throw Error('unready'); }, stopNew: async () => { throw new UnconfirmedHandoffStop(); }, drainNew: async () => false });
  await assert.rejects(transitionServerHandoff(held.io), /recovery_required/); assert.equal(held.events.includes('startOld'), false);
  // Explicit rollback uses this same boundary: uncertain ACK is observed,
  // whereas an exact-owner refusal cannot be converted into permission.
  let drained = false;
  await stopAndDrainHandoff(async () => { throw new UnconfirmedHandoffStop(); }, async () => { drained = true; return true; }, async () => {});
  assert.equal(drained, true); drained = false;
  await assert.rejects(stopAndDrainHandoff(async () => { throw Error('bridge_changed'); }, async () => { drained = true; return true; }, async () => {}), /bridge_changed/);
  assert.equal(drained, false);
});

test('a confirmed exited owned GUI restores the old runtime only after an empty state and port', async () => {
  const { io, events } = controls({ launchNew: async () => { throw new ExitedHandoffLaunch(1234); } });
  assert.equal((await transitionServerHandoff(io)).rolledBack, true); assert.equal(events.includes('stopNew'), false); assert.ok(events.includes('drainNew'));
  const occupied = controls({ launchNew: async () => { throw new ExitedHandoffLaunch(1234); }, drainNew: async () => false });
  await assert.rejects(transitionServerHandoff(occupied.io), /recovery_required/); assert.equal(occupied.events.includes('startOld'), false);
});

test('explicit rollback snapshots keys after final admitted pairing and revocation drain', async () => {
  const events = []; let settled = false;
  const prior = { serverId: 'host', accountEpoch: 'pc', devices: [{ id: 'revoked', refreshHash: 'old', revoked: true }] };
  const after = { ...prior, devices: [{ id: 'final-paired', refreshHash: 'final-permanent-key', revoked: false }] };
  const result = await rollbackServerHandoff({
    record: async phase => events.push(phase), stopNew: async () => { events.push('stop'); }, drainNew: async () => { settled = true; events.push('drain'); return true; },
    keys: async () => { events.push('keys'); return settled ? structuredClone(after) : structuredClone(prior); }, verifyPackage: async () => {},
    startOld: async () => { events.push('start'); return { pid: 2 }; }, readyOld: async () => {}
  }, { pid: 1, instance: 'owned' });
  assert.equal(result.rolledBack, true); assert.ok(events.indexOf('drain') < events.indexOf('keys')); assert.ok(events.indexOf('keys') < events.indexOf('start'));
  assert.equal(preservedHandoffKeys(prior, after), true); // Deleted revoked keys stay unusable.
});

test('key preservation accepts new devices and revocations but refuses lost, replaced or resurrected identities', () => {
  const { baseline } = controls();
  assert.equal(preservedHandoffKeys(baseline, { ...baseline, devices: [...baseline.devices, { id: 'new', refreshHash: 'new-key' }] }), true);
  assert.equal(preservedHandoffKeys(baseline, { ...baseline, devices: [{ ...baseline.devices[0], revoked: true }] }), true);
  for (const after of [{ ...baseline, devices: [] }, { ...baseline, accountEpoch: 'changed' }, { ...baseline, devices: [{ id: 'phone', refreshHash: 'replaced' }] }])
    assert.equal(preservedHandoffKeys(baseline, after), false);
  const revoked = { ...baseline, devices: [{ ...baseline.devices[0], revoked: true }] }; assert.equal(preservedHandoffKeys(revoked, baseline), false);
  assert.equal(preservedHandoffKeys(revoked, { ...baseline, devices: [] }), true);
});

async function freePort() {
  const socket = createServer(); await new Promise(resolve => socket.listen(0, '127.0.0.1', resolve));
  const port = socket.address().port; await new Promise(resolve => socket.close(resolve)); return port;
}

test('real legacy shutdown, C# offline snapshot and packaged cold-source refusal roll back with the same permanent phone key', { timeout: 120000 }, async () => {
  const temporary = await mkdtemp(path.join(tmpdir(), 'codex-handoff-process-')), state = path.join(temporary, 'state'), port = await freePort();
  const children = []; let current;
  const dotnet = await pinnedDotnet(), env = { ...dotnetEnvironment(dotnet), CODEX_MOBILE_STATE: state, CODEX_MOBILE_PORT: String(port),
    ...(path.isAbsolute(dotnet) ? { DOTNET_ROOT: path.dirname(dotnet), DOTNET_ROOT_X64: path.dirname(dotnet) } : {}) };
  const start = (exe, args) => {
    const child = spawn(exe, args, { cwd: root, env, windowsHide: true, stdio: ['pipe', 'ignore', 'ignore'] });
    child.done = new Promise((resolve, reject) => { child.once('error', reject); child.once('exit', resolve); }); children.push(child); current = child; return child;
  };
  async function authority(child, ready) {
    for (const until = Date.now() + 12000; Date.now() < until;) {
      try { const result = await captureHandoffAuthority(state, port, { requireReady: ready }); if (result.owner.pid === child.pid) return result; } catch {}
      if (child.exitCode !== null) throw Error('Owned test server exited before readiness.'); await new Promise(resolve => setTimeout(resolve, 50));
    }
    throw Error('Owned test server did not establish its listener.');
  }
  try {
    const reference = await prepareLegacyReference(root);
    const legacyEntrypoint = path.join(reference.output, 'services/bff/main.js');
    const runtime = path.join(temporary, 'runtime'); await stageServerRuntime(runtime);
    const old = start(process.execPath, [legacyEntrypoint, '--mock']); const original = await authority(old, true);
    const pc = (route, options = {}) => fetch(`http://127.0.0.1:${port}${route}`, { ...options, headers: { 'x-pc-admin': original.token, 'content-type': 'application/json' }, signal: AbortSignal.timeout(3000) });
    const enrollment = await pc('/internal/pair', { method: 'POST', body: '{}' }); assert.equal(enrollment.status, 200); const secret = (await enrollment.json()).secret;
    const pairing = await fetch(`http://127.0.0.1:${port}/v1/auth/pair`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ operationId: randomUUID(), secret, deviceName: 'Handoff synthetic phone' }) });
    assert.equal(pairing.status, 200); const paired = await pairing.json(), baseline = await permanentHandoffKeys(state); let newChild;
    const events = [], result = await transitionServerHandoff({
      verify: async () => assert.equal((await authority(old, true)).owner.leaseId, original.owner.leaseId), noBridge: async () => {}, verifyPackage: async () => {},
      record: async phase => { events.push(phase); }, keys: () => permanentHandoffKeys(state),
      stopOld: async () => { assert.equal((await pc('/internal/shutdown', { method: 'POST', body: '{}' })).status, 202); throw Error('Deliberately discard shutdown acknowledgement.'); },
      drainOld: () => waitHandoffDrain(state, port, [old.pid], 12000),
      snapshot: async () => {
        const backup = await ownedHandoffTool(path.join(runtime, win ? 'CodexMobile.Server.exe' : 'CodexMobile.Server'), ['--storage-backup'], env, root);
        assert.equal(backup.status, 0); return verifyHandoffSnapshot(state, JSON.parse(backup.stdout));
      },
      launchNew: async () => {
        newChild = start(path.join(runtime, win ? 'CodexMobile.Server.exe' : 'CodexMobile.Server'), ['--hosted', '--Bff:Native:Enabled=false', '--Bff:Maintenance=false',
          '--Bff:DeploymentMode=Production', `--Bff:StateDirectory=${state}`, `--Bff:Port=${port}`, `--Bff:ProductionTarget:StateDirectory=${state}`,
          `--Bff:ProductionTarget:Port=${port}`, `--Bff:ProtectedStateDirectories:0=${state}`, `--Bff:ProtectedStateDirectories:1=${path.join(temporary, 'other')}`]);
        return { pid: newChild.pid, instance: randomUUID() };
      },
      startNew: async () => { const observed = await authority(newChild, false); assert.equal(observed.ready, false); },
      readyNew: async () => { throw Error('Actual packaged C# source is deliberately unavailable.'); },
      stopNew: async host => { assert.equal(host.pid, newChild.pid); newChild.stdin.end(); await newChild.done; throw new UnconfirmedHandoffStop(); },
      drainNew: () => waitHandoffDrain(state, port, newChild ? [newChild.pid] : [], 12000),
      startOld: async () => ({ pid: start(process.execPath, [legacyEntrypoint, '--mock']).pid }),
      readyOld: async handle => { assert.equal(handle.pid, current.pid); await authority(current, true); }
    });
    assert.equal(result.rolledBack, true); assert.ok(events.includes('old-stop-unconfirmed')); assert.ok(events.includes('new-stop-unconfirmed')); assert.equal(preservedHandoffKeys(baseline, await permanentHandoffKeys(state)), true);
    const refresh = await fetch(`http://127.0.0.1:${port}/v1/auth/refresh`, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ operationId: randomUUID(), deviceId: paired.deviceId, refreshToken: paired.refreshToken }) });
    assert.equal(refresh.status, 200); const renewed = await refresh.json(); assert.equal(renewed.deviceId, paired.deviceId); assert.equal(renewed.refreshToken, paired.refreshToken);
    const restored = await authority(current, true); const stop = await fetch(`http://127.0.0.1:${port}/internal/shutdown`, { method: 'POST', headers: { 'x-pc-admin': restored.token, 'content-type': 'application/json' }, body: '{}' });
    assert.equal(stop.status, 202); assert.equal(await waitHandoffDrain(state, port, [current.pid], 12000), true);
    const manifest = JSON.parse(await readFile(path.join(result.snapshot, 'manifest.json'))); assert.equal(manifest.complete, true);
  } finally {
    for (const child of children) if (child.exitCode === null) { child.stdin.end(); child.kill(); await child.done.catch(() => {}); }
    await rm(temporary, { recursive: true, force: true, maxRetries: 10, retryDelay: 50 });
  }
});
