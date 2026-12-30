import { mkdir, open, readFile, readdir, unlink } from 'node:fs/promises';
import path from 'node:path';
import { randomUUID } from 'node:crypto';
import { parseDev, classesFor, normalizedTarget, quickGradleTasks, directTestFile } from './dev-scope.mjs';
import { owners, selectImpact, validateImpactManifest } from './impact-plan.mjs';
import { sourceFiles, matches } from './impact-util.mjs';
import { assertReleasePath } from './release-paths.mjs';
import { executeAsync, ensureSigningKey } from './impact-command.mjs';
import { environment, win } from './bootstrap.mjs';

// Fast checks use the owners' direct suites. The impact runner still expands
// all consumers and owns all publication evidence.
export function scopeFor(manifest, input, files) {
  const target = normalizedTarget(input);
  const byFile = target.includes('/') || target.includes('.');
  if (byFile && !files.includes(target)) throw Error('Unknown source path');
  const selected = byFile ? owners(manifest, target) : [target];
  if (!selected.length || selected.some(id => !Object.hasOwn(manifest.modules, id) && id !== 'server'))
    throw Error('Unknown module. Choose one of ' + Object.keys(manifest.modules).join(', '));
  const modules = selected.map(id => id === 'server' ? {
    owns: ['server/CodexMobile.Server/Http/*.cs', 'server/CodexMobile.Server/Endpoints/*.cs'],
    csharp: ['HttpSourceAdmissionTests', 'HttpIsolationTests', 'SourceLifecycleTests'],
  } : manifest.modules[id]);
  const list = key => [...new Set(modules.flatMap(m => m[key] ?? []))];
  const owned = files.filter(f => list('owns').some(pattern => matches(pattern, f)) &&
    (selected.includes('server') || owners(manifest, f).some(k => selected.includes(k))));
  const patterns = list('node');
  const sources = owned.filter(f => !f.startsWith('tests/') && !/\/src\/(test|androidTest)\//.test(f));
  if (byFile && sources.includes(target)) sources.unshift(...sources.splice(sources.indexOf(target), 1));
  const impact = selectImpact(manifest, byFile ? [target] : [], byFile ? [] : selected);
  const specs = selected.flatMap(id => {
    if (['history','navigation','activity','settings-ui','questions'].includes(id)) return ['remote-navigation','read-observation'];
    if (['composer','queue','dictation'].includes(id)) return ['session-composer'];
    if (['desktop','windows-installer'].includes(id)) return ['windows-installation'];
    if (id.startsWith('server') || id.startsWith('android-') || id === 'attachments') return ['native-chat','remote-navigation'];
    return ['validation-delivery'];
  });
  return { target, selected, sources, specs: [...new Set(specs)].map(s => 'openspec/specs/' + s + '/spec.md'),
    jvm: list('jvm'), csharp: list('csharp'),
    node: files.filter(file => patterns.some(pattern => matches(pattern, file))),
    native: list('native'), consumers: impact.modules.filter(id => !selected.includes(id)) };
}

async function check(root, scope, dir) {
  const { jvm, csharp, node } = scope;
  if (jvm.length) {
    const tasks = quickGradleTasks(jvm);
    const { ensureFixtureAssets } = await import('./impact-fixtures.mjs');
    await ensureFixtureAssets(root, path.join(dir, 'fixtures.log'));
    await ensureSigningKey(root);
    const env = await environment();
    await executeAsync(win ? env.ComSpec : 'bash', win ? ['/d', '/c', 'gradlew.bat', ...tasks] : ['gradlew', ...tasks],
      { root, env, cwd: path.join(root, 'apps/android'), log: path.join(dir, 'gradle.log') });
    const { readJvmEvidence } = await import('./feature-inventory.mjs');
    const { distributionPaths } = await import('./distribution.mjs');
    const records = await readJvmEvidence(path.join(root, distributionPaths.unitResults));
    for (const suite of jvm) if (!records.some(r => r.suite === 'dev.codex.mobile.' + suite && r.status === 'passed'))
      throw Error('Missing JVM result for ' + suite);
  }
  if (csharp.length) {
    const classes = classesFor(csharp, 'C#');
    const { prepareLegacyReceiptFixtures, removeSuccessfulLegacyReceiptFixtures } = await import('./server-fixtures.mjs');
    const { serverTestArguments } = await import('./server-test-arguments.mjs');
    const { pinnedDotnet, dotnetEnvironment } = await import('./dotnet-sdk.mjs');
    const sdk = await pinnedDotnet();
    const fixtures = await prepareLegacyReceiptFixtures({ classes });
    const env = { ...dotnetEnvironment(sdk), CODEX_MOBILE_RECEIPT_FIXTURES: fixtures };
    const report = path.join(dir, 'trx');
    await mkdir(report);
    await executeAsync(sdk, serverTestArguments(report, { classes }), { root, env, log: path.join(dir, 'server.log') });
    const { parseTrx } = await import('./impact-collect.mjs');
    const results = [];
    for (const file of await readdir(report)) if (file.endsWith('.trx'))
      results.push(...parseTrx(await readFile(path.join(report, file), 'utf8')).records);
    for (const suite of classes) if (!results.some(r => r.id === suite && r.status === 'passed'))
      throw Error('Missing C# result for ' + suite);
    await removeSuccessfulLegacyReceiptFixtures(fixtures);
  }
  if (!jvm.length && !csharp.length) {
    if (!node.length) throw Error('No focused automated suite for this selection. Use validation plan --summary.');
    const { prepareNodeAttempt } = await import('./impact-executors/node.mjs');
    await prepareNodeAttempt(root, node);
    const files = node.map(file => file.endsWith('.ts') ? 'dist/' + file.replace(/\.ts$/, '.js') : file);
    await executeAsync(process.execPath, ['--test', '--test-concurrency=1', ...files], { root, log: path.join(dir, 'node.log') });
  }
  return { jvm, csharp, node: jvm.length || csharp.length ? [] : node };
}

async function exclusive(root, action) {
  const lock = path.join(root, '.local/validation-runner.lock');
  await assertReleasePath(lock);
  await mkdir(path.dirname(lock), { recursive: true });
  const handle = await open(lock, 'wx').catch(e => {
    if (e.code === 'EEXIST') throw Error('Another validation runner is active');
    throw e;
  });
  try { await handle.writeFile(String(process.pid)); return await action(); }
  finally { await handle.close(); await unlink(lock); }
}

export async function dev(root, args) {
  const options = parseDev(args);
  const emit = result => console.log(JSON.stringify(result));
  if (options.action === 'deps') return emit(await (await import('./dev-deps.mjs')).dependencyReport(root, options));
  if (options.action === 'contracts' || options.action === 'register') {
    const { manageContracts } = await import('./dev-contracts.mjs');
    const action = () => manageContracts(root, options);
    const report = options.write ? await exclusive(root, action) : await action();
    emit(report);
    if (report.missing?.length) throw Error('Review dev register all to synchronize the migration inventory');
    return;
  }
  const manifest = validateImpactManifest(JSON.parse(await readFile(path.join(root, 'contracts/test-impact.json'), 'utf8')));
  const scope = scopeFor(manifest, options.target, await sourceFiles(root));
  if (/^(?:server\/CodexMobile\.Tests\/|apps\/android\/app\/src\/test\/|tests\/)/.test(scope.target)) {
    const source = path.join(root, scope.target);
    await assertReleasePath(source);
    Object.assign(scope, directTestFile(scope.target, await readFile(source, 'utf8')));
  }
  if (options.action === 'context') {
    const { sources, ...detail } = scope;
    return emit({ ...detail, files: sources.length, sources: sources.slice(0, 40), guidance: 'docs/agent-workflows.md',
      contract: 'contracts/README.md', next: 'node scripts/mobile.mjs dev check ' + scope.target });
  }
  await exclusive(root, async () => {
    const started = Date.now(), log = '.local/dev-checks/' + randomUUID(), dir = path.join(root, log);
    await assertReleasePath(dir);
    await mkdir(dir, { recursive: true });
    const report = { target: scope.target, admission: false, log };
    try { emit({ ...report, ...await check(root, scope, dir), status: 'dev-passed', ms: Date.now() - started }); }
    catch (error) {
      emit({ ...report, status: 'dev-failed', ms: Date.now() - started });
      throw error;
    }
  });
}
