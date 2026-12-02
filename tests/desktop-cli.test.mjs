import test from 'node:test';
import assert from 'node:assert/strict';
import { spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, mkdir, writeFile, cp, copyFile, rm } from 'node:fs/promises';
import path from 'node:path';
import { tmpdir } from 'node:os';
import { randomUUID, createHash } from 'node:crypto';
import { root, win, run } from '../scripts/bootstrap.mjs';
import { pinnedDotnet, dotnetEnvironment } from '../scripts/dotnet-sdk.mjs';

test('Bridge CLI controls only its current local host with structured output and replay-safe actions', { timeout: 230000 }, async () => {
  const temporary = await mkdtemp(path.join(tmpdir(), 'codex-bridge-cli-')); let peer, cli, file, childEnvironment, startupName;
  try {
    const dotnet = await pinnedDotnet();
    const env = { ...dotnetEnvironment(dotnet), ...(path.isAbsolute(dotnet) ? { DOTNET_ROOT: path.dirname(dotnet), DOTNET_ROOT_X64: path.dirname(dotnet) } : {}) };
    childEnvironment = env;
    for (const [project, output] of [['cli/CodexMobile.Bridge.Cli.csproj', 'cli'], ['tests/CodexMobile.Host.Tests.csproj', 'peer']])
      run(dotnet, ['publish', path.join('apps/desktop', project), '-c', 'Release', '--self-contained', 'false', '--artifacts-path', path.join(temporary, output + '-build'), '-o', path.join(temporary, output)], { cwd: root, env });
    cli = path.join(temporary, 'cli', win ? 'CodexMobileBridge.Cli.exe' : 'CodexMobileBridge.Cli');
    const settings = { schema: 2, preview: true, port: 17932, profileId: 'synthetic-cli', stateDirectory: path.join(temporary, 'state'),
      runtimeDirectory: path.join(temporary, 'runtime'), codexExecutable: process.execPath, codexHome: path.join(temporary, 'codex'),
      protectedStateDirectory: path.join(temporary, 'production'), protectedStateDirectories: [path.join(temporary, 'legacy-tray')], nativeEnabled: false };
    await mkdir(settings.codexHome); file = path.join(temporary, 'host.json'); await writeFile(file, JSON.stringify(settings));
    const invoke = (args, expected = 0) => {
      const result = spawnSync(cli, ['--settings', file, ...args], { cwd: root, env, encoding: 'utf8', windowsHide: true, timeout: 10000 });
      const label = args.map(word => /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(word) ? '<id>' : word).join(' ');
      let refusal = 'unreadable_response';
      try { const error = JSON.parse(result.stdout.trim()).error; if (error === null || /^[a-z_]{1,100}$/.test(error)) refusal = error ?? 'none'; } catch {}
      assert.equal(result.status, expected, `CLI ${label} returned an unexpected exit code (${refusal}).`);
      assert.equal(result.stderr, ''); const reply = JSON.parse(result.stdout.trim());
      assert.ok(!result.stdout.includes(temporary) && !/adminToken|refreshToken|codexHome/.test(result.stdout)); return reply;
    };
    assert.equal(invoke(['status'], 3).error, 'bridge_unavailable');
    if (win) {
      assert.deepEqual(invoke(['startup', 'status']).startup, { enabled: false, mode: 'disabled', autoRecovery: false });
      assert.equal(invoke(['startup', 'enable'], 4).error, 'startup_refused');
    }
    assert.equal(invoke(['--expected-host', randomUUID(), 'start'], 3).error, 'bridge_unavailable');
    assert.equal(invoke(['start'], 3).error, 'bridge_unavailable');
    assert.equal(invoke(['untrusted-command'], 2).error, 'invalid_arguments');
    peer = spawn(path.join(temporary, 'peer', win ? 'CodexMobile.Host.Tests.exe' : 'CodexMobile.Host.Tests'), ['--control-peer', file], { cwd: root, env, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
    const exited = once(peer, 'exit');
    await Promise.race([once(peer.stdout, 'data').then(([data]) => assert.equal(String(data).trim(), 'READY')), new Promise((_, reject) => { const timer = setTimeout(() => reject(Error('Synthetic control peer did not start.')), 10000); timer.unref(); })]);
    const initial = invoke(['status']); assert.equal(initial.status.hostPid, peer.pid); assert.equal(initial.status.backend.phase, 'stopped'); assert.equal(initial.status.codexRunning, false);
    if (win) assert.equal(invoke(['bootstrap'], 4).error, 'bridge_changed');
    const staleHost = randomUUID();
    for (const command of ['status', 'start', 'stop', 'restart', 'quit'])
      assert.equal(invoke(['--expected-host', staleHost, command], 4).error, 'bridge_changed');
    assert.equal(invoke(['status']).status.backend.phase, 'stopped');
    assert.equal(invoke(['--expected-host', initial.status.hostInstance, 'status']).status.hostPid, peer.pid);
    const start = invoke(['start']); assert.equal(start.error, null);
    const stable = invoke(['status']); assert.equal(stable.status.backend.processId, 1); assert.equal(stable.status.backend.phase, 'ready');
    const restartId = randomUUID(); const restarted = invoke(['--operation', restartId, 'restart']); assert.equal(restarted.status.backend.processId, 2);
    assert.equal(invoke(['--operation', restartId, 'restart']).status.backend.processId, 2);
    assert.equal(invoke(['--operation', restartId, 'stop'], 4).error, 'operation_conflict');
    const stopId = randomUUID(); assert.equal(invoke(['--operation', stopId, 'stop']).status.backend.phase, 'stopped'); invoke(['start']);
    invoke(['--operation', stopId, 'stop']); assert.equal(invoke(['status']).status.backend.processId, 3);
    const launchId = randomUUID(); invoke(['--operation', launchId, 'codex', 'start']); invoke(['--operation', launchId, 'codex', 'start']);
    assert.equal(invoke(['codex', 'status']).status.codexRunning, true);
    const quit = invoke(['quit']); assert.equal(quit.status.backend.phase, 'stopped');
    const [code] = await exited; assert.equal(code, 0); peer = undefined; assert.equal(invoke(['status'], 3).error, 'bridge_unavailable');
    if (win) {
      await cp(path.join(temporary, 'peer'), path.join(temporary, 'cli'), { recursive: true });
      await copyFile(path.join(temporary, 'peer', 'CodexMobile.Host.Tests.exe'), path.join(temporary, 'cli', 'CodexMobileBridge.exe'));
      const launchFromJob = (mode, receipt = mode) => {
        const result = spawnSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
          path.join(root, 'tests/fixtures/bridge-job.ps1'), '-NodePath', process.execPath,
          '-WorkerPath', path.join(root, 'tests/fixtures/bridge-job-worker.mjs'), '-CliPath', cli,
          '-SettingsPath', file, '-Mode', mode, '-ReceiptPath', path.join(temporary, receipt + '-job.json')],
        { env, encoding: 'utf8', windowsHide: true, timeout: 30000 });
        assert.equal(result.status, 0, result.stderr);
        return JSON.parse(result.stdout);
      };
      assert.deepEqual(launchFromJob('legacy'), { inheritedLauncherJob: true, aliveAfterLauncherExit: false });
      assert.deepEqual(launchFromJob('cli'), { inheritedLauncherJob: false, aliveAfterLauncherExit: true },
        'A background Bridge must survive termination of the automation launcher job.');
      invoke(['quit']);
      const concurrentStart = () => new Promise((resolve, reject) => {
        const child = spawn(cli, ['--settings', file, 'start'], { cwd: root, env, windowsHide: true, stdio: ['ignore', 'pipe', 'pipe'] });
        const timer = setTimeout(() => { child.kill(); reject(Error('CLI bootstrap retained its caller beyond the control deadline.')); }, 15000); timer.unref();
        let stdout = '', stderr = ''; child.stdout.on('data', data => stdout += data); child.stderr.on('data', data => stderr += data);
        child.once('error', error => { clearTimeout(timer); reject(error); }); child.once('close', code => { clearTimeout(timer); try { assert.equal(code, 0); assert.equal(stderr, ''); resolve(JSON.parse(stdout)); } catch (error) { reject(error); } });
      });
      const [one, two] = await Promise.all([concurrentStart(), concurrentStart()]);
      assert.equal(one.error, null); assert.equal(two.error, null); assert.equal(one.status.hostPid, two.status.hostPid);
      assert.equal(invoke(['bootstrap']).status.hostPid, one.status.hostPid);
      assert.equal(invoke(['status']).status.backend.processId, 1); invoke(['quit']);

      file = path.join(temporary, 'production.json');
      await writeFile(file, JSON.stringify({ ...settings, preview: false, protectedPort: settings.port,
        protectedStateDirectory: settings.stateDirectory }));
      assert.deepEqual(invoke(['startup', 'status']).startup, { enabled: false, mode: 'disabled', autoRecovery: false });
      const enabled = { enabled: true, mode: 'startup-folder', autoRecovery: true };
      startupName = 'CodexMobileBridge-' + createHash('sha256').update(settings.stateDirectory.toUpperCase()).digest('hex');
      assert.deepEqual(invoke(['startup', 'enable']).startup, enabled);
      assert.deepEqual(invoke(['startup', 'enable']).startup, enabled);
      const inspectStartup = (mode = 'read') => {
        const result = spawnSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
          path.join(root, 'tests/fixtures/bridge-startup.ps1'), '-StartupName', startupName, '-Mode', mode],
        { env, encoding: 'utf8', windowsHide: true, timeout: 10000 });
        assert.equal(result.status, 0, result.stderr);
        return JSON.parse(result.stdout);
      };
      assert.deepEqual(inspectStartup(), { startupFolder: true, targetExists: true, directoryMatches: true,
        supervisorArguments: true, supervisors: 0, currentSession: true });
      inspectStartup('change-command');
      assert.equal(invoke(['startup', 'disable'], 3).error, 'bridge_unavailable');
      assert.equal(invoke(['startup', 'enable'], 3).error, 'bridge_unavailable');
      inspectStartup('restore-command');
      assert.deepEqual(invoke(['startup', 'status']).startup, enabled);
      assert.deepEqual(launchFromJob('cli', 'startup'), { inheritedLauncherJob: false, aliveAfterLauncherExit: true });
      const beforeCrash = invoke(['status']).status;
      assert.equal(inspectStartup().supervisors, 1, 'The Startup controller must supervise the running host.');
      process.kill(beforeCrash.hostPid);
      let recovered;
      for (const deadline = Date.now() + 15000; Date.now() < deadline;) {
        await new Promise(resolve => setTimeout(resolve, 2000));
        const result = spawnSync(cli, ['--settings', file, 'status'], { env, encoding: 'utf8', windowsHide: true, timeout: 6000 });
        if (result.status === 3) continue;
        assert.equal(result.status, 0);
        recovered = JSON.parse(result.stdout).status;
        if (recovered.hostInstance !== beforeCrash.hostInstance) break;
      }
      assert.ok(recovered && recovered.hostInstance !== beforeCrash.hostInstance,
        'The signed-in user supervisor must recover the failed Bridge without another CLI start. ' + JSON.stringify(inspectStartup()));
      assert.equal(inspectStartup().supervisors, 1);
      assert.equal(inspectStartup().currentSession, true);
      invoke(['start']); invoke(['quit']);
      await new Promise(resolve => setTimeout(resolve, 500));
      assert.equal(inspectStartup().supervisors, 0, 'Explicit quit must end supervision.');
      for (const deadline = Date.now() + 65000; Date.now() < deadline;) {
        await new Promise(resolve => setTimeout(resolve, 5000));
        assert.equal(invoke(['status'], 3).error, 'bridge_unavailable', 'Recovery must preserve successful explicit quit.');
      }
      assert.deepEqual(invoke(['startup', 'disable']).startup, { enabled: false, mode: 'disabled', autoRecovery: false });
    }
  } finally {
    if (peer && peer.exitCode === null) { peer.kill(); await once(peer, 'exit'); }
    // Ask only this synthetic profile to quit; never kill a PID read from disk.
    if (cli && file) {
      spawnSync(cli, ['--settings', file, 'quit'], { env: childEnvironment, windowsHide: true, timeout: 6000, stdio: 'ignore' });
      if (startupName) spawnSync('powershell.exe', ['-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
        path.join(root, 'tests/fixtures/bridge-startup.ps1'), '-StartupName', startupName, '-Mode', 'restore-command'],
      { env: childEnvironment, windowsHide: true, timeout: 10000, stdio: 'ignore' });
      if (win) spawnSync(cli, ['--settings', file, 'startup', 'disable'], { env: childEnvironment, windowsHide: true, timeout: 10000, stdio: 'ignore' });
    }
    await rm(temporary, { recursive: true, force: true, maxRetries: 10, retryDelay: 50 });
  }
});
