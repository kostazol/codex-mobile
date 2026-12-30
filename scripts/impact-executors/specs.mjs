import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { execute } from '../impact-command.mjs';

// Check the accepted feature inventory before generating fixtures or starting
// the server test process. The migration suite also verifies route ownership,
// named C# methods and the cutover refusal controls.
export async function checkMigrationInventory(root) {
  const baseline = JSON.parse(await readFile(path.join(root, 'contracts/feature-baseline.json'), 'utf8'));
  const manifest = JSON.parse(await readFile(path.join(root, 'contracts/server-migration.json'), 'utf8'));
  const entries = new Map(manifest.features.map(entry => [entry.id, entry]));
  const missing = [];
  for (const feature of baseline.features) {
    const entry = entries.get(feature.id);
    if (!entry) missing.push(feature.id);
    else for (const check of feature.checks) {
      const name = `${check.layer}: ${check.suite} / ${check.test}`;
      if (!entry.checks.includes(name)) missing.push(feature.id + ' / ' + name);
    }
  }
  if (missing.length) throw Error('Missing entries in contracts/server-migration.json\n' + missing.join('\n'));
  if (entries.size !== baseline.features.length || entries.size !== manifest.features.length)
    throw Error('Unexpected or duplicate features in contracts/server-migration.json');
}

export async function run(root, plan, stage, directory) {
  const { manageContracts } = await import('../dev-contracts.mjs');
  await manageContracts(root, {action:'contracts'});
  await checkMigrationInventory(root);
  const log = path.join(directory, stage.id + '.log');
  execute(process.execPath, ['node_modules/@fission-ai/openspec/bin/openspec.js', 'validate', '--all', '--strict', '--no-interactive'],
    { root, log, env: { ...process.env, OPENSPEC_TELEMETRY: '0' } });
  return { outputs: [path.relative(root, log).replaceAll('\\', '/')] };
}
