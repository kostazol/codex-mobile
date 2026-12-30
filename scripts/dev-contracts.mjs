import Ajv from 'ajv';
import path from 'node:path';
import { readFile, writeFile, rename, unlink } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import { nativeClassesInSource } from './impact-kotlin.mjs';
import { sourceFiles, git } from './impact-util.mjs';
import { validateBaseline } from './feature-inventory.mjs';
import { validateImpactManifest } from './impact-plan.mjs';
import { assertReleasePath } from './release-paths.mjs';

const text = { type: 'string', minLength: 1 };
const array = items => ({ type: 'array', items, minItems: 1, uniqueItems: true });
const object = (properties, required = Object.keys(properties)) => ({ type: 'object', properties, required });
const check = { ...object({ layer: { enum: ['jvm','ui','node'] }, suite: text, test: text,
  profile: { enum: ['full','lazy-history','project-create','pending-confirmation'] } },
  ['layer','suite','test']), additionalProperties: false };
const ajv = new Ajv({ allErrors: true });
const schemas = {
  'feature-baseline': ajv.compile(object({ schema: { const: 1 }, features: array(object({ id: text, behavior: text, checks: array(check) })) })),
  'server-migration': ajv.compile(object({ schema: { const: 1 }, target: { const: 'dotnet' }, features: array(object({ id: text, status: text, checks: array(text) })) })),
  'test-impact': ajv.compile(object({ schema: { const: 1 }, modules: { type: 'object', minProperties: 1,
    additionalProperties: object({ owns: array(text), target: { enum: ['apk','server','source'] },
      ...Object.fromEntries(['csharp','jvm','native','node','consumers','dependsOn'].map(key =>
        [key, { type: 'array', items: text, uniqueItems: true }])) }, ['owns','target']) } })),
};
const nameOf = c => c.layer + ': ' + c.suite + ' / ' + c.test;

export function checkShapes(documents) {
  for (const [name, validate] of Object.entries(schemas)) {
    if (!validate(documents[name])) throw Error(name + ' ' + validate.errors.slice(0, 5)
      .map(e => e.instancePath + ' ' + e.message).join(', '));
  }
  validateImpactManifest(documents['test-impact']);
  const baseline = documents['feature-baseline'], migration = documents['server-migration'];
  const problems = validateBaseline(baseline);
  if (problems.length) throw Error(problems.slice(0, 5).join('\n'));
  const ids = new Set(migration.features.map(f => f.id));
  if (ids.size !== migration.features.length || ids.size !== baseline.features.length || baseline.features.some(f => !ids.has(f.id)))
    throw Error('Review missing or duplicate feature IDs before registering tests');
}

// Keep reviewed feature ownership and extra server checks. Never infer a
// migration decision or delete evidence when a method disappears.
export function registerChecks(baseline, migration, target, added = []) {
  const features = target === 'all' ? baseline.features : baseline.features.filter(f => f.id === target);
  if (!features.length || (target === 'all' && added.length)) throw Error('Use an existing feature ID for a new check');
  const delta = [];
  for (const feature of features) {
    const entry = migration.features.find(item => item.id === feature.id);
    if (!entry) throw Error('Missing reviewed migration for ' + feature.id);
    for (const item of added) {
      const current = feature.checks.find(c => nameOf(c) === nameOf(item));
      if (current && (current.profile ?? 'full') !== (item.profile ?? 'full')) throw Error('Conflicting UI profile');
      if (!current) {
        feature.checks.push(item);
        delta.push({ feature: feature.id, add: 'baseline', check: nameOf(item) });
      }
    }
    for (const item of feature.checks) {
      const name = nameOf(item);
      if (!entry.checks.includes(name)) {
        entry.checks.push(name);
        delta.push({ feature: feature.id, add: 'migration', check: name });
      }
    }
  }
  return delta;
}

async function selectedTests(root, options, baseline) {
  if (!options.suite) return [];
  const requested = options.suite.replace(/^dev\.codex\.mobile\./, '');
  if (!/^[A-Za-z_]\w*$/.test(requested)) throw Error('Expected Kotlin test class');
  const candidates = [];
  for (const file of await sourceFiles(root)) {
    const match = /^apps\/android\/app\/src\/(test|androidTest)\/.*\.kt$/.exec(file);
    if (!match) continue;
    const source = await readFile(path.join(root, file), 'utf8').catch(e => { if (e.code === 'ENOENT') return ''; throw e; });
    for (const suite of nativeClassesInSource(source)) if (suite.suite === requested && suite.methods.length)
      candidates.push({ layer: match[1] === 'test' ? 'jvm' : 'ui', methods: suite.methods });
  }
  if (candidates.length !== 1) throw Error('Missing or ambiguous test suite ' + requested);
  const { layer, methods } = candidates[0], suite = 'dev.codex.mobile.' + requested;
  if (options.profile && layer !== 'ui') throw Error('Only instrumentation accepts a UI profile');
  const known = new Set(baseline.features.flatMap(f => f.checks).filter(c => c.layer === layer && c.suite === suite).map(c => c.test));
  return (options.test ?? methods.filter(test => !known.has(test))).map(test => {
    if (!methods.includes(test)) throw Error('Test method absent from source: ' + test);
    return { layer, suite, test, ...(options.profile ? { profile: options.profile } : {}) };
  });
}

export async function manageContracts(root, options) {
  const files = Object.keys(schemas).map(name => ({ name, file: path.join(root, 'contracts', name + '.json') }));
  const docs = {};
  for (const item of files) {
    await assertReleasePath(item.file);
    item.raw = await readFile(item.file, 'utf8');
    docs[item.name] = JSON.parse(item.raw);
  }
  checkShapes(docs);
  const baseline = docs['feature-baseline'];
  if (options.action === 'contracts') return { status: 'checked', features: baseline.features.length,
    missing: registerChecks(baseline, docs['server-migration'], 'all') };
  const added = await selectedTests(root, options, baseline);
  const delta = registerChecks(baseline, docs['server-migration'], options.target, added);
  checkShapes(docs);
  if (options.write && delta.length) {
    const issues = validateBaseline(baseline, JSON.parse(git(root, ['show','HEAD:contracts/feature-baseline.json'], { maxBuffer: 8 * 1024 * 1024 })));
    if (issues.length) throw Error(issues[0]);
    // Write only the manifests touched by this request. A second invocation
    // repairs an interrupted mirror update without changing accepted checks.
    for (const item of files.slice(0, 2)) {
      if (JSON.stringify(docs[item.name]) === JSON.stringify(JSON.parse(item.raw))) continue;
      const tmp = item.file + '.' + randomUUID() + '.tmp';
      const data = (JSON.stringify(docs[item.name], null, 2) + '\n').replaceAll('\n', item.raw.includes('\r\n') ? '\r\n' : '\n');
      await writeFile(tmp, data, { flag: 'wx' });
      try {
        if (await readFile(item.file, 'utf8') !== item.raw) throw Error('Concurrent edit to ' + item.name);
        await rename(tmp, item.file);
      } finally { await unlink(tmp).catch(e => { if (e.code !== 'ENOENT') throw e; }); }
    }
  }
  return { status: options.write ? 'registered' : 'preview', delta };
}
