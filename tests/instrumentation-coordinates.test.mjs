import test from 'node:test';
import assert from 'node:assert/strict';
import { validateCoordinates } from '../scripts/security-policy.mjs';
const app = { ecosystem: 'Maven', name: 'androidx.core:core', version: '1.17.0' };
const tool = { ecosystem: 'Maven', name: 'androidx.benchmark:benchmark-macro-junit4', version: '1.5.0' };
const instrumentation = { ecosystem: 'Maven', name: 'androidx.test.espresso:espresso-core', version: '3.7.0' };
const names = ['appBenchmarkRuntimeClasspath', 'appProfileRuntimeClasspath', 'performanceBenchmarkRuntimeClasspath', 'performanceProfileRuntimeClasspath'];
const fixture = () => ({ schema: 3, publicSourcesOnly: true, variants: { previewRuntimeClasspath: [app], releaseRuntimeClasspath: [app] }, tooling: Object.fromEntries(names.map(name => [name, [tool]])), instrumentation: { appPreviewAndroidTestRuntimeClasspath: [instrumentation] } });
test('instrumentation inventory includes the full exact test runtime alongside every existing app and performance variant', () => {
  assert.deepEqual(new Set(validateCoordinates(fixture()).map(value => value.name)), new Set([app.name, tool.name, instrumentation.name]));
  const older = fixture(); older.schema = 2; delete older.instrumentation; assert.equal(validateCoordinates(older).length, 2);
});
test('instrumentation inventory rejects missing empty renamed extra and unresolved test runtime coordinates', () => {
  for (const change of [value => delete value.instrumentation, value => value.instrumentation = {}, value => value.instrumentation.appPreviewAndroidTestRuntimeClasspath = [], value => value.instrumentation.unknown = [instrumentation], value => value.instrumentation = { unknown: [instrumentation] }, value => value.instrumentation.appPreviewAndroidTestRuntimeClasspath = [{ ...instrumentation, version: '+' }], value => value.instrumentation.appPreviewAndroidTestRuntimeClasspath = [{ ...instrumentation, repository: 'private' }], value => value.publicSourcesOnly = false]) { const changed = fixture(); change(changed); assert.throws(() => validateCoordinates(changed)); }
  const older = fixture(); older.schema = 2; assert.throws(() => validateCoordinates(older));
});
