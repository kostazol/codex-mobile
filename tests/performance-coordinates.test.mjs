import test from 'node:test';
import assert from 'node:assert/strict';
import { validateCoordinates } from '../scripts/security-policy.mjs';

const app = { ecosystem: 'Maven', name: 'androidx.core:core', version: '1.17.0' };
const tool = { ecosystem: 'Maven', name: 'androidx.benchmark:benchmark-macro-junit4', version: '1.5.0' };
const toolNames = ['appBenchmarkRuntimeClasspath', 'appProfileRuntimeClasspath', 'performanceBenchmarkRuntimeClasspath', 'performanceProfileRuntimeClasspath'];
const legacy = () => ({ schema: 1, publicSourcesOnly: true, variants: { previewRuntimeClasspath: [app], releaseRuntimeClasspath: [app] } });
const current = () => ({ ...legacy(), schema: 2, tooling: Object.fromEntries(toolNames.map(name => [name, [tool]])) });

test('performance inventory admits all four exact tooling variants while preserving legacy runtime coordinates', () => {
  assert.deepEqual(validateCoordinates(legacy()), [app]);
  const output = validateCoordinates(current());
  assert.equal(output.length, 2);
  assert.ok(output.some(value => value.name === app.name));
  assert.ok(output.some(value => value.name === tool.name));
});

test('performance inventory refuses missing empty renamed and incomplete tooling variants', () => {
  for (const name of toolNames) {
    const missing = current(); delete missing.tooling[name]; assert.throws(() => validateCoordinates(missing));
    const empty = current(); empty.tooling[name] = []; assert.throws(() => validateCoordinates(empty));
    const renamed = current(); renamed.tooling.unknown = renamed.tooling[name]; delete renamed.tooling[name]; assert.throws(() => validateCoordinates(renamed));
  }
  const missing = current(); delete missing.tooling; assert.throws(() => validateCoordinates(missing));
  assert.throws(() => validateCoordinates({ ...current(), schema: 1 }));
});

test('performance inventory refuses unresolved private and unexpected tooling coordinate fields', () => {
  for (const coordinate of [{ ...tool, version: '+' }, { ...tool, repository: 'private' }, { ...tool, ecosystem: 'unknown' }, { ...tool, name: 'https://private.invalid' }]) {
    const changed = current(); changed.tooling.performanceBenchmarkRuntimeClasspath = [coordinate];
    assert.throws(() => validateCoordinates(changed));
  }
  assert.throws(() => validateCoordinates({ ...current(), publicSourcesOnly: false }));
});
