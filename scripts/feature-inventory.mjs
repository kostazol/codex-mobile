import { readFile, readdir } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { createHash } from 'node:crypto';

export const baselinePath = 'contracts/feature-baseline.json';
/** One diagnostic cannot earn a full UI receipt. Unknown modes fail closed. */
export function uiFeatureProfile(args) {
  const profiles = new Map([
    ['--lazy-history-only', 'lazy-history'], ['--project-create-only', 'project-create'], ['--pending-confirmation-only', 'pending-confirmation'],
    ...['performance', 'distribution', 'waveform', 'session-status', 'queue-layout', 'dictation', 'dictation-locale',
      'viewed-image', 'timeline', 'attachments', 'composer-send', 'storage-recovery', 'composer-reference', 'history-reference',
      'navigation', 'push', 'push-live', 'question-history', 'question-answer', 'desktop-launch'].map(mode => [`--${mode}-only`, null])
  ]);
  const modes = [...new Set(args.filter(arg => arg.startsWith('--') && arg.endsWith('-only')))];
  if (modes.some(mode => !profiles.has(mode))) throw Error('Unknown UI diagnostic scope.');
  if (modes.length > 1) throw Error('Choose one diagnostic-only scope.');
  return modes.length ? profiles.get(modes[0]) : 'full';
}
export function validateBaseline(value, previous) {
  const problems = [];
  if (value?.schema !== 1 || !Array.isArray(value.features) || !value.features.length) return ['Missing feature baseline'];
  const ids = new Set();
  for (const feature of value.features) {
    if (!feature.id || ids.has(feature.id)) problems.push(`Duplicate/missing feature ID: ${feature.id}`);
    ids.add(feature.id);
    if (!feature.behavior || !feature.checks?.length) problems.push(`${feature.id}: behavior and checks are required`);
    for (const check of feature.checks ?? []) if (!['node', 'jvm', 'ui'].includes(check.layer) || !check.suite || !check.test) problems.push(`${feature.id}: invalid check`);
    for (const check of feature.checks ?? []) if (check.layer === 'ui' && !['full', 'lazy-history', 'project-create', 'pending-confirmation'].includes(check.profile ?? 'full')) problems.push(`${feature.id}: unknown UI profile: ${check.profile}`);
  }
  for (const old of previous?.features ?? []) {
    const next = value.features.find(item => item.id === old.id);
    if (!next) problems.push(`Accepted feature removed: ${old.id}`);
    else for (const check of old.checks) if (!next.checks.some(item => item.layer === check.layer && item.suite === check.suite && item.test === check.test && (item.profile ?? 'full') === (check.profile ?? 'full'))) problems.push(`${old.id}: accepted check removed or renamed: ${check.layer}/${check.test}. Preserve the old check until its replacement has been reviewed.`);
  }
  return problems;
}
export function inspectFeatureEvidence(baseline, layer, records, profile = 'full') {
  const problems = validateBaseline(baseline);
  for (const feature of baseline.features ?? []) for (const check of feature.checks.filter(item => item.layer === layer && (layer !== 'ui' || (item.profile ?? 'full') === profile))) {
    const found = records.filter(item => item.suite === check.suite && item.test === check.test);
    if (!found.length) problems.push(`${feature.id}: ${layer} check did not run: ${check.test}`);
    else if (found.some(item => item.status !== 'passed')) problems.push(`${feature.id}: ${layer} check was failed, skipped or todo: ${check.test}`);
  }
  return { passed: problems.length === 0, layer, problems };
}
export async function loadFeatureBaseline(root) {
  const baseline = JSON.parse(await readFile(path.join(root, baselinePath), 'utf8'));
  const requested = process.env.CODEX_MOBILE_REGRESSION_BASE;
  const ref = requested && !/^0{40}$/.test(requested) ? requested : 'HEAD';
  if (!/^(?:HEAD|[a-f0-9]{40})$/.test(ref)) throw Error('Regression base must be HEAD or an exact commit SHA.');
  const run = args => { const result = spawnSync('git', args, { cwd: root, encoding: 'utf8', windowsHide: true }); if (result.status !== 0) throw Error(`Cannot inspect regression base ${ref}`); return result.stdout; };
  run(['rev-parse', '--verify', `${ref}^{commit}`]);
  const exists = run(['ls-tree', '--name-only', ref, '--', baselinePath]).trim();
  const previous = exists ? JSON.parse(run(['show', `${ref}:${baselinePath}`])) : undefined;
  const problems = validateBaseline(baseline, previous); if (problems.length) throw Error(problems.join('\n'));
  return baseline;
}
const xmlAttr = (text, name) => new RegExp(`\\b${name}="([^"]*)"`).exec(text)?.[1]?.replaceAll('&quot;', '"').replaceAll('&amp;', '&');
export async function readJvmEvidence(directory) {
  const records = [];
  for (const file of await readdir(directory)) if (file.startsWith('TEST-') && file.endsWith('.xml')) {
    const xml = await readFile(path.join(directory, file), 'utf8');
    for (const match of xml.matchAll(/<testcase\b([^>]*?)(?:\/>|>([\s\S]*?)<\/testcase>)/g)) records.push({ suite: xmlAttr(match[1], 'classname'), test: xmlAttr(match[1], 'name'), status: /<(?:failure|error|skipped)\b/.test(match[2] ?? '') ? 'failed-or-skipped' : 'passed' });
  }
  return records;
}
export function instrumentationEvidence(output) {
  const records = []; let suite, test;
  for (const line of output.split(/\r?\n/)) {
    if (line.startsWith('INSTRUMENTATION_STATUS: class=')) suite = line.slice(line.indexOf('=') + 1);
    if (line.startsWith('INSTRUMENTATION_STATUS: test=')) test = line.slice(line.indexOf('=') + 1);
    const code = /^INSTRUMENTATION_STATUS_CODE: (-?\d+)$/.exec(line);
    // Android tests can publish positive, in-progress status bundles (for example
    // sendStatus(2, captureEvidence)). Only zero/negative codes finish a test.
    if (code && Number(code[1]) <= 0 && suite && test) { records.push({ suite, test, status: code[1] === '0' ? 'passed' : 'failed-or-skipped' }); suite = undefined; test = undefined; }
  }
  return records;
}
export function requireFeatureEvidence(baseline, layer, records, profile = 'full') {
  const result = inspectFeatureEvidence(baseline, layer, records, profile);
  if (!result.passed) throw Error(`Existing functionality regression gate failed:\n${result.problems.join('\n')}`);
  return result;
}
export const featureDigest = baseline => createHash('sha256').update(JSON.stringify(baseline)).digest('hex');
/** Include test/adapter/runner inputs, not just the production APK or Git HEAD. */
export async function featureSourceDigest(root) {
  const listed = spawnSync('git', ['ls-files', '-z', '--cached', '--others', '--exclude-standard', '--',
    'scripts', 'services', 'server', 'contracts', 'tests', 'apps/android', 'apps/desktop', '.github', 'config', 'security', 'deploy',
    'global.json', 'NuGet.Config', 'Directory.Build.props',
    'package.json', 'package-lock.json', 'npm-shrinkwrap.json', 'tsconfig.json', '.npmrc', '.node-version', '.nvmrc', '.gitattributes', '.gitignore'], { cwd: root, encoding: 'utf8', windowsHide: true });
  if (listed.status !== 0) throw Error('Cannot bind feature evidence to source inputs');
  const hash = createHash('sha256');
  for (const file of [...new Set(listed.stdout.split('\0').filter(Boolean))].sort()) {
    let bytes;
    try { bytes = await readFile(path.join(root, file)); }
    catch (error) { if (error.code === 'ENOENT') continue; throw error; }
    // The current tree, including unstaged deletions and new files, is authoritative.
    // Staging a deletion must not change the digest or require reading its old path.
    hash.update(file + '\0'); hash.update(bytes);
  }
  return hash.digest('hex');
}
