import { readFile, writeFile, mkdir } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { root } from './bootstrap.mjs';
import { inspectNativeArtifact, requireEquivalentNativeRuntime } from './native-artifacts.mjs';
import { inspectDistributionApk, distributionPaths } from './distribution.mjs';
import { featureSourceDigest } from './feature-inventory.mjs';
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const requireThat = (condition, message) => { if (!condition) throw Error(message); };
const keys = (value, expected) => value && typeof value === 'object' && !Array.isArray(value) && JSON.stringify(Object.keys(value).sort()) === JSON.stringify([...expected].sort());
export function requirePerformanceConfiguration(report, { mode, runId, policy }) {
  requireThat(['before', 'measure', 'profile'].includes(mode) && /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(runId) && keys(report, ['schema', 'runId', 'mode', 'variants', 'mainKotlinModules', 'unoptimizedBenchmark', 'optimizedResourceShrinking', 'fullMode', 'artifactOutputs']) && report.schema === 1 && report.runId === runId && report.mode === mode, 'Missing or stale resolved Gradle performance configuration');
  requireThat(report.fullMode === true && report.optimizedResourceShrinking === true && report.unoptimizedBenchmark === (mode === 'before'), 'Resolved Gradle optimization differs from the experiment role');
  const modules = ['Debug', 'Release', 'Preview', 'Benchmark', 'Profile'].map(variant => `compile${variant}Kotlin`);
  requireThat(keys(report.mainKotlinModules, modules) && Object.values(report.mainKotlinModules).every(value => value === policy.kotlinModuleName), 'Main compiler modules do not match the profile generator');
  requireThat(keys(report.variants, ['release', 'preview', 'benchmark', 'profile']), 'Incomplete resolved variant inventory');
  for (const [name, variant] of Object.entries(report.variants)) {
    const optimized = name !== 'profile' && !(name === 'benchmark' && mode === 'before');
    requireThat(keys(variant, ['minify', 'shrinkResources', 'debuggable', 'proguardFiles']) && variant.minify === optimized && variant.shrinkResources === optimized && variant.debuggable === false && Array.isArray(variant.proguardFiles) && variant.proguardFiles.every(file => typeof file === 'string' && file.length > 0 && !/[\\/]/.test(file)), 'Resolved shipping, measurement or producer flags differ from their required role');
    if (optimized) requireThat(variant.proguardFiles.some(file => file === 'proguard-android-optimize.txt' || file === `proguard-android-optimize.txt-${policy.artifactInspection.agpVersion}`), 'Optimized variant omits Android optimized default rules');
  }
  requireThat(keys(report.artifactOutputs, ['preview', mode === 'profile' ? 'profile' : 'benchmark']), 'Missing freshly hashed performance outputs');
  for (const [name, outputs] of Object.entries(report.artifactOutputs)) {
    const optimized = report.variants[name].minify;
    requireThat(keys(outputs, ['apkSha256', 'mappingSha256', 'configurationSha256']) && /^[a-f0-9]{64}$/.test(outputs.apkSha256) && (optimized ? /^[a-f0-9]{64}$/.test(outputs.mappingSha256) && /^[a-f0-9]{64}$/.test(outputs.configurationSha256) : outputs.mappingSha256 === null && outputs.configurationSha256 === null), 'Resolved artifact role is not bound to complete current output hashes');
  }
  return report;
}
export async function inspectPerformanceArtifacts({ mode, buildRunId, out, buildEvidence, env }) {
  const source = await featureSourceDigest(root); requireThat(source === buildEvidence.featureSourceSha256, 'Performance build inputs changed before artifact inspection');
  const policy = JSON.parse(await readFile(path.join(root, 'contracts/performance-policy.json'), 'utf8'));
  const configurationFile = path.join(root, 'apps/android/app/build/reports/performance/configuration.json'), configurationBytes = await readFile(configurationFile);
  const configuration = requirePerformanceConfiguration(JSON.parse(configurationBytes), { mode, runId: buildRunId, policy });
  const savedConfiguration = path.join(out, `configuration-${buildRunId}.json`); await writeFile(savedConfiguration, configurationBytes);
  const evidence = { schema: 1, mode, buildRunId, featureSourceSha256: source, configuration, configurationSha256: sha(configurationBytes), savedConfiguration: path.relative(root, savedConfiguration), kind: 'profile-producer-configuration' };
  if (mode !== 'profile') {
    const directory = path.join(out, 'artifact-inspection'); await mkdir(directory, { recursive: true });
    const candidateFile = path.join(root, distributionPaths.apk), targetFile = path.join(root, 'apps/android/app/build/outputs/apk/benchmark/app-benchmark.apk');
    const targetDistribution = await inspectDistributionApk(targetFile, { allowShellProfiling: true, env });
    requireThat(targetDistribution.profileableByShell === true && ['packageName', 'versionCode', 'versionName', 'signerSha256'].every(key => targetDistribution[key] === buildEvidence.distribution[key]), 'Measurement target differs from the installed candidate identity or profiling policy');
    evidence.candidate = await inspectNativeArtifact(candidateFile, { expectedCompiler: 'R8', mapping: path.join(root, 'apps/android/app/build/outputs/mapping/preview/mapping.txt'), outputDirectory: path.join(directory, 'candidate'), env });
    evidence.target = await inspectNativeArtifact(targetFile, { expectedCompiler: mode === 'before' ? 'D8' : 'R8', mapping: mode === 'before' ? undefined : path.join(root, 'apps/android/app/build/outputs/mapping/benchmark/mapping.txt'), outputDirectory: path.join(directory, 'target'), env });
    requireThat(evidence.candidate.apkSha256 === buildEvidence.candidateApkSha256 && evidence.target.apkSha256 === targetDistribution.sha256, 'An inspected performance APK differs from its build metadata');
    for (const [name, report] of [['preview', evidence.candidate], ['benchmark', evidence.target]]) {
      const hashes = configuration.artifactOutputs[name];
      requireThat(hashes.apkSha256 === report.apkSha256 && hashes.mappingSha256 === report.mappingSha256 && hashes.configurationSha256 === report.compiledConfigurationSha256, 'Inspected APK/mapping/configuration differs from the fresh Gradle output binding');
    }
    if (mode === 'measure') requireEquivalentNativeRuntime(evidence.candidate, evidence.target);
    evidence.kind = 'measured-native-artifacts';
  }
  requireThat(await featureSourceDigest(root) === source && sha(await readFile(configurationFile)) === evidence.configurationSha256, 'Performance source/configuration changed during artifact inspection');
  await writeFile(path.join(out, `artifact-evidence-${buildRunId}.json`), JSON.stringify(evidence, null, 2)); return evidence;
}
