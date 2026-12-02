import { readFile } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import path from 'node:path';

const scopes = new Map([['android-reference', 1], ['android-dotnet', 1], ['performance', 2]]);
const roots = ['scripts', 'services', 'server', 'contracts', 'tests', 'apps/android', 'apps/desktop', '.github', 'config', 'security', 'deploy',
  'global.json', 'NuGet.Config', 'Directory.Build.props', 'package.json', 'package-lock.json', 'npm-shrinkwrap.json', 'tsconfig.json', '.npmrc', '.node-version', '.nvmrc', '.gitattributes', '.gitignore'];
const performanceAdmissionOnly = /^scripts\/(?:performance-delivery|performance-reinspection-storage|impact-executors\/performance-admission)\.mjs$/;
/** Conservative dependencies: APK/test/build/fixture inputs remain bound. */
export function validationInputPaths(files, scope) {
  if (!scopes.has(scope)) throw Error('Unknown validation input scope');
  return [...new Set(files)].filter(file => {
    if (!roots.some(root => file === root || file.startsWith(root + '/'))) return false;
    if (file.startsWith('.github/') || file.startsWith('scripts/release-validation')) return false;
    // Pair admission has its own execution key. Capture and shared inspection stay bound here.
    if (performanceAdmissionOnly.test(file)) return false;
    if (scope !== 'performance' && (file.startsWith('apps/android/performance/') || new RegExp('^scripts/(?:android-performance|performance-)').test(file))) return false;
    if (scope === 'android-dotnet') return true;
    if (file.startsWith('tests/')) return false;
    if (file.startsWith('server/') || file.startsWith('apps/desktop/') || file.startsWith('deploy/')) return false;
    if (['global.json', 'NuGet.Config', 'Directory.Build.props', 'contracts/server-migration.json'].includes(file)) return false;
    return true;
  }).sort();
}
export async function validationInputs(root, scope) {
  const schema = scopes.get(scope);
  if (!schema) throw Error('Unknown validation input scope');
  const result = spawnSync('git', ['ls-files', '-z', '--cached', '--others', '--exclude-standard', '--', ...roots], { cwd: root, encoding: 'utf8', windowsHide: true });
  if (result.status !== 0) throw Error('Cannot inspect validation inputs');
  const hash = createHash('sha256').update('validation-inputs-v' + schema + ':' + scope + '\0');
  for (const file of validationInputPaths(result.stdout.split('\0').filter(Boolean), scope)) {
    let bytes;
    try { bytes = await readFile(path.join(root, file)); }
    catch (error) { if (error.code === 'ENOENT') continue; throw error; }
    hash.update(file + '\0'); hash.update(bytes);
  }
  return { schema, scope, sha256: hash.digest('hex') };
}
export function sameValidationInputs(actual, expected, scope) {
  const schema = scopes.get(scope);
  return schema !== undefined && actual?.schema === schema && expected?.schema === schema && actual.scope === scope && expected.scope === scope &&
    /^[a-f0-9]{64}$/.test(actual.sha256) && actual.sha256 === expected.sha256;
}
