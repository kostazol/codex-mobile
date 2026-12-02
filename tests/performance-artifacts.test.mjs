import test from 'node:test';
import assert from 'node:assert/strict';
import { requirePerformanceConfiguration } from '../scripts/performance-artifacts.mjs';
const runId = '11111111-2222-3333-4444-555555555555', hash = 'a'.repeat(64), policy = { kotlinModuleName: 'codex_mobile', artifactInspection: { agpVersion: '8.13.2' } };
function configuration(mode) {
  const variants = Object.fromEntries(['release', 'preview', 'benchmark', 'profile'].map(name => { const optimized = name !== 'profile' && !(name === 'benchmark' && mode === 'before'); return [name, { minify: optimized, shrinkResources: optimized, debuggable: false, proguardFiles: ['proguard-android-optimize.txt-8.13.2'] }]; }));
  const artifactOutputs = Object.fromEntries(['preview', mode === 'profile' ? 'profile' : 'benchmark'].map(name => [name, { apkSha256: hash, mappingSha256: variants[name].minify ? hash : null, configurationSha256: variants[name].minify ? hash : null }]));
  return { schema: 1, runId, mode, variants, artifactOutputs, mainKotlinModules: Object.fromEntries(['Debug', 'Release', 'Preview', 'Benchmark', 'Profile'].map(name => [`compile${name}Kotlin`, 'codex_mobile'])), unoptimizedBenchmark: mode === 'before', optimizedResourceShrinking: true, fullMode: true };
}
test('fresh Gradle performance configuration preserves shipping R8 and distinct measured before and producer roles', () => {
  for (const mode of ['before', 'measure', 'profile']) assert.equal(requirePerformanceConfiguration(configuration(mode), { mode, runId, policy }).mode, mode);
});
test('performance configuration refuses stale IDs disabled optimization mixed roles modules and incomplete output hashes', () => {
  const mutate = change => { const value = configuration('before'); change(value); return value; };
  for (const value of [mutate(row => row.runId = 'stale'), mutate(row => row.fullMode = false), mutate(row => row.optimizedResourceShrinking = false), mutate(row => row.unoptimizedBenchmark = false), mutate(row => row.variants.preview.minify = false), mutate(row => row.variants.benchmark.minify = true), mutate(row => row.variants.profile.shrinkResources = true), mutate(row => row.variants.release.debuggable = true), mutate(row => row.variants.preview.proguardFiles = ['proguard-android.txt']), mutate(row => delete row.mainKotlinModules.compileProfileKotlin), mutate(row => row.mainKotlinModules.compileBenchmarkKotlin = 'app_benchmark'), mutate(row => row.artifactOutputs.preview.mappingSha256 = null), mutate(row => row.artifactOutputs.benchmark.configurationSha256 = hash)]) assert.throws(() => requirePerformanceConfiguration(value, { mode: 'before', runId, policy }));
});
