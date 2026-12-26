import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { root, run, exists } from './bootstrap.mjs';
import { pinnedDotnet, dotnetEnvironment } from './dotnet-sdk.mjs';
import { legacyRoutes, cutoverProblems } from './server-inventory.mjs';
import { serverTestArguments } from './server-test-arguments.mjs';

const home = path.join(root, 'server');
export async function serverCommand(command, args = []) {
  if (command === 'relay-rollback-prepare' || command === 'relay-rollback-check') {
    if (args.length !== 2 || args.some(value => !path.isAbsolute(value))) throw Error('Provide an absolute private snapshot/plan directory and an absolute fenced D1 capture file. No cloud writes are performed.');
    const { assertReleasePath } = await import('./release-paths.mjs');
    await assertReleasePath(args[0]); await assertReleasePath(args[1]);
    let captured; try { captured = JSON.parse(await readFile(args[1], 'utf8')); } catch { throw Error('Invalid private relay readback file.'); }
    const { prepareRelayRollback, verifyRelayRollback } = await import('./server-relay-rollback.mjs');
    if (command === 'relay-rollback-check') { console.log(JSON.stringify(await verifyRelayRollback(args[0], captured))); return; }
    const parent = path.join(root, '.local/dotnet-relay-rollback'); await assertReleasePath(parent); await mkdir(parent, { recursive: true, mode: 0o700 });
    const directory = path.join(parent, randomUUID());
    console.log(JSON.stringify({ directory, ...await prepareRelayRollback(directory, args[0], captured) })); return;
  }
  if (command === 'relay-freeze-plan') {
    if (args.length) throw Error('Fence planning is local-only and takes no deployment arguments.');
    const { relayFreezePlan } = await import('./server-relay-state.mjs');
    const plan = relayFreezePlan(), directory = path.join(root, '.local/push-relay/fences', plan.id);
    const { assertReleasePath } = await import('./release-paths.mjs'); await assertReleasePath(directory);
    await mkdir(directory, { recursive: true, mode: 0o700 });
    for (const [name, value] of [['plan.json', JSON.stringify(plan, null, 2)], ['install.sql', plan.installSql], ['remove.sql', plan.removeSql]])
      await writeFile(path.join(directory, name), value + '\n', { flag: 'wx', mode: 0o600 });
    console.log(JSON.stringify({ directory, id: plan.id, triggers: plan.triggers.length, cloudWrites: 0 })); return;
  }
  if (command === 'relay-state-prepare') {
    if (args.length !== 1 || !path.isAbsolute(args[0])) throw Error('Provide one absolute private relay capture file; preparation performs no cloud writes.');
    const { assertReleasePath } = await import('./release-paths.mjs'); await assertReleasePath(args[0]);
    let capture; try { capture = JSON.parse(await readFile(args[0], 'utf8')); } catch { throw Error('Invalid private relay capture file.'); }
    const { prepareRelayState } = await import('./server-relay-state.mjs');
    const parent = path.join(root, '.local/dotnet-relay-state'); await assertReleasePath(parent); await mkdir(parent, { recursive: true, mode: 0o700 });
    const directory = path.join(parent, randomUUID());
    console.log(JSON.stringify({ directory, ...await prepareRelayState(directory, capture, { fenceId: capture.fenceId ?? null }) })); return;
  }
  if (command === 'relay-prepare') {
    if (args.length) throw Error('Relay packaging is local-only and takes no cloud or credential arguments.');
    const { prepareRelayRelease } = await import('./server-relay-package.mjs');
    console.log(JSON.stringify(await prepareRelayRelease())); return;
  }
  if (command === 'native-check') { const { checkUiProfiles } = await import('./feature-admission.mjs'); console.log(JSON.stringify(await checkUiProfiles(root, 'server-native'))); return; }
  if (command === 'fixture-cleanup') {
    const { applyLegacyFixtureCleanup, planLegacyFixtureCleanup, planLegacyFixtureResume, resumeLegacyFixtureCleanup } = await import('./server-fixture-storage.mjs');
    let result;
    if (!args.length) result = await planLegacyFixtureCleanup(root);
    else if (args[0] === '--apply' && args.length === 2) result = await applyLegacyFixtureCleanup(root, args[1]);
    else if (args[0] === '--plan-resume' && args.length === 2) result = await planLegacyFixtureResume(root, args[1]);
    else if (args[0] === '--resume' && args.length === 3) result = await resumeLegacyFixtureCleanup(root, args[1], args[2]);
    else throw Error('Use server-fixture-cleanup [--apply <sha256> | --plan-resume <uuid> | --resume <uuid> <sha256>].');
    console.log(JSON.stringify(result, null, 2));
    return;
  }
  if (command === 'preview-check') { const { checkServerPreview } = await import('./server-preview.mjs'); console.log(JSON.stringify(await checkServerPreview())); return; }
  if (command === 'cutover-check') {
    const manifest = JSON.parse(await readFile(path.join(root, 'contracts/server-migration.json'), 'utf8'));
    const baseline = JSON.parse(await readFile(path.join(root, 'contracts/feature-baseline.json'), 'utf8'));
    const problems = cutoverProblems(manifest, await legacyRoutes(root), baseline);
    if (problems.length) throw Error(`C# cutover is blocked (${problems.length} pending parity requirements). See docs/csharp-server-migration.md.`);
    return;
  }
  const dotnet = await pinnedDotnet(), env = dotnetEnvironment(dotnet);
  if (command === 'relay') {
    if (args.length) throw Error('Relay preview uses isolated state/port; configure optional credentials through Relay__ settings.');
    run(dotnet, ['run', '--project', 'CodexMobile.Server/CodexMobile.Server.csproj', '-c', 'Release', '--no-launch-profile', '--', '--push-relay',
      '--Relay:Port=8791', '--Relay:StateDirectory=' + path.join(root, '.local/dotnet-relay-preview'),
      '--Relay:ProtectedStateDirectories:0=' + path.join(root, '.local/bff'),
      '--Relay:ProtectedStateDirectories:1=' + path.join(root, '.local/windows-tray/preview-state'),
      '--Relay:ProtectedStateDirectories:2=' + path.join(root, '.local/dotnet-preview/state')], { cwd: home, env });
    return;
  }
  if (command === 'backup') {
    if (args.length) throw Error('Set CODEX_MOBILE_STATE explicitly; server-backup takes no arguments.');
    run(dotnet, ['run', '--project', 'CodexMobile.Server/CodexMobile.Server.csproj', '-c', 'Release', '--no-launch-profile', '--', '--storage-backup'],
      { cwd: home, env: { ...env, CODEX_MOBILE_STATE: process.env.CODEX_MOBILE_STATE || path.join(root, '.local/dotnet-preview/state') } });
    return;
  }
  if (command === 'fixtures') { const { writeLegacyJsonFixtures } = await import('./server-fixtures.mjs'); console.log('Exported ' + await writeLegacyJsonFixtures() + ' synthetic legacy JSON vectors.'); return; }
  if (command === 'solution') {
    if (!await exists(path.join(root, 'CodexMobile.slnx'))) run(dotnet, ['new', 'sln', '--name', 'CodexMobile', '--format', 'slnx'], { cwd: root, env });
    const projects = ['Contracts', 'Core', 'Infrastructure', 'Server', 'Tests', 'TestProvider', 'AcceptanceHost'].map(name => `server/CodexMobile.${name}/CodexMobile.${name}.csproj`);
    run(dotnet, ['sln', 'CodexMobile.slnx', 'add', ...projects, 'apps/desktop/core/CodexMobile.Host.Core.csproj', 'apps/desktop/windows/CodexMobile.Bridge.csproj', 'apps/desktop/cli/CodexMobile.Bridge.Cli.csproj', 'apps/desktop/tests/CodexMobile.Host.Tests.csproj'], { cwd: root, env });
    return;
  }
  if (command === 'scaffold') {
    await mkdir(home, { recursive: true });
    for (const [name, template] of [['Contracts', 'classlib'], ['Core', 'classlib'], ['Infrastructure', 'classlib'], ['Server', 'web'], ['Tests', 'console']]) {
      const target = path.join(home, 'CodexMobile.' + name);
      if (await exists(target)) continue;
      run(dotnet, ['new', template, '--name', 'CodexMobile.' + name, '--framework', 'net10.0', '--output', target, '--no-restore'], { cwd: root, env });
    }
    return;
  }
  if (command === 'lock') {
    for (const name of ['Server', 'Tests', 'AcceptanceHost']) run(dotnet, ['restore', `CodexMobile.${name}/CodexMobile.${name}.csproj`, '--force-evaluate', '-p:RestoreLockedMode=false'], { cwd: home, env });
    return;
  }
  if (command === 'build') { run(dotnet, ['build', 'CodexMobile.Server/CodexMobile.Server.csproj', '-c', 'Release'], { cwd: home, env }); return; }
  if (command === 'test') {
    const { prepareLegacyReceiptFixtures, verifyCSharpReceiptFixtures, removeSuccessfulLegacyReceiptFixtures } = await import('./server-fixtures.mjs');
    const fixtures = await prepareLegacyReceiptFixtures();
    const testArgs = serverTestArguments(path.join(root, 'artifacts/server-tests'), { project: 'CodexMobile.Tests/CodexMobile.Tests.csproj' });
    run(dotnet, testArgs, { cwd: home, env: { ...env, CODEX_MOBILE_RECEIPT_FIXTURES: fixtures } });
    console.log('Legacy/C# receipt bridge: ' + JSON.stringify(await verifyCSharpReceiptFixtures(fixtures)));
    await removeSuccessfulLegacyReceiptFixtures(fixtures);
    return;
  }
  if (command === 'run') {
    if (args.length) throw Error('Preview uses a fixed isolated configuration; arbitrary host overrides are not allowed.');
    run(dotnet, ['run', '--project', 'CodexMobile.Server/CodexMobile.Server.csproj', '-c', 'Release', '--no-launch-profile', '--',
      '--Bff:Port=8790', '--Bff:StateDirectory=' + path.join(root, '.local/dotnet-preview/state'),
      '--Bff:ProtectedStateDirectories:0=' + path.join(root, '.local/bff'),
      '--Bff:ProtectedStateDirectories:1=' + path.join(root, '.local/windows-tray/preview-state')], { cwd: home, env }); return;
  }
  throw Error('Use server-scaffold, server-lock, server-build, server-test or server-run.');
}
