import { readdir, mkdir } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { root as workspace, run as runCommand } from '../bootstrap.mjs';
import { assertOwnedRun } from '../impact-acceptance-host.mjs';
import { executeAsync } from '../impact-command.mjs';
import { assertReleasePath } from '../release-paths.mjs';
import { prepareLegacyReceiptFixtures, removeSuccessfulLegacyReceiptFixtures } from '../server-fixtures.mjs';
import { pinnedDotnet, dotnetEnvironment } from '../dotnet-sdk.mjs';

const worker = fileURLToPath(import.meta.url);
const resultsDirectory = directory => path.join(directory, 'server-trx');
const reportNames = async directory => (await readdir(directory)).filter(file => file.endsWith('.trx'));

function requireClasses(classes) {
  for (const name of classes) {
    if (name !== '*' && !/^[A-Za-z0-9_]+$/.test(name)) throw Error('Invalid C# class');
  }
}

export async function run(root, plan, stage, directory, {workerEnvironment} = {}) {
  requireClasses(stage.classes);
  await assertOwnedRun(root, directory, process.pid, true);
  const log = path.join(directory, 'server.log');
  await assertReleasePath(log, [path.join(root, '.local/bff')]);
  await executeAsync(process.execPath, [worker, directory, ...stage.classes], { root, log, env: { ...process.env, ...workerEnvironment } });
  const results = resultsDirectory(directory);
  const reports = (await reportNames(results)).map(file => path.join(results, file));
  return { outputs: [log, ...reports].map(file => path.relative(root, file).replaceAll('\\', '/')) };
}

async function runWorker(directory, classes) {
  let interruption;
  const stop = signal => { interruption ??= signal; };
  const requireRunning = () => { if (interruption) throw Error('C# validation interrupted by ' + interruption); };
  process.on('SIGINT', stop);
  process.on('SIGTERM', stop);
  try {
    requireClasses(classes);
    await assertOwnedRun(workspace, directory, process.ppid, true);
    const results = resultsDirectory(directory);
    await assertReleasePath(results, [path.join(workspace, '.local/bff')]);
    await mkdir(results);
    requireRunning();
    // Frozen fixture generators temporarily change the process clock and environment.
    const fixtureStarted = performance.now();
    const fixtures = await prepareLegacyReceiptFixtures({ classes });
    console.log(`Prepared C# test fixtures (${Math.round(performance.now() - fixtureStarted)} ms).`);
    const dotnet = await pinnedDotnet();
    requireRunning();
    const env = { ...dotnetEnvironment(dotnet), CODEX_MOBILE_RECEIPT_FIXTURES: fixtures };
    const filters = classes.includes('*') ? [] : ['--filter-class', ...classes.map(name => 'CodexMobile.Tests.' + name)];
    runCommand(dotnet, ['test', '--project', 'server/CodexMobile.Tests/CodexMobile.Tests.csproj', '-c', 'Release', '--report-trx', '--results-directory=' + results, ...filters], { cwd: workspace, env });
    const reports = await reportNames(results);
    requireRunning();
    if (reports.length) await removeSuccessfulLegacyReceiptFixtures(fixtures);
  } finally {
    process.off('SIGINT', stop);
    process.off('SIGTERM', stop);
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === worker) {
  const [directory, ...classes] = process.argv.slice(2);
  if (!directory || !path.isAbsolute(directory) || !classes.length) throw Error('C# worker requires an absolute owned run directory and selected classes.');
  await runWorker(directory, classes);
}
