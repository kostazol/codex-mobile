import {spawnSync} from 'node:child_process';
import {readFile} from 'node:fs/promises';
import path from 'node:path';
import {createHash} from 'node:crypto';
import {distributionPaths,inspectDistributionApk} from './distribution.mjs';
import {validationInputs,sameValidationInputs} from './validation-inputs.mjs';
import {loadFeatureBaseline,featureSourceDigest,featureDigest,requireFeatureEvidence} from './feature-inventory.mjs';
import {uiFeatureProfiles,inspectUiProfiles} from './feature-baseline.mjs';
export async function checkUiProfiles(root, mode = 'delivery') {
  if (!['delivery', 'server-native', 'ci-native', 'ci-performance'].includes(mode) || mode.startsWith('ci-') && process.env.GITHUB_ACTIONS !== 'true') throw Error('Invalid feature-check scope');
  const baseline = await loadFeatureBaseline(root), reports = {};
  for (const [profile, folder] of mode === 'ci-performance' ? [] : Object.entries(uiFeatureProfiles)) {
    const dir = path.join(root, 'artifacts', (mode === 'server-native' ? 'csharp-' : '') + folder), result = JSON.parse(await readFile(path.join(dir, 'result.json'), 'utf8'));
    if (!result.passed || ['delivery', 'server-native'].includes(mode) && result.ciFunctional || mode === 'server-native' && result.serverRuntime !== 'dotnet') throw Error(`Latest ${profile} run is not passed for this runtime`);
    reports[profile] = JSON.parse(await readFile(path.join(dir, 'feature-regressions.json'), 'utf8'));
  }
  const digest = async file => createHash('sha256').update(await readFile(path.join(root, file))).digest('hex');
  const distribution = await inspectDistributionApk(path.join(root, distributionPaths.apk));
  const { requireCurrentSecurityReceipt } = await import('./security.mjs');
  const security = await requireCurrentSecurityReceipt();
  if (security.distribution?.sha256 !== distribution.sha256 || security.distribution.packageName !== distribution.packageName || security.distribution.signerSha256 !== distribution.signerSha256) throw Error('Security receipt does not bind the current verified distribution APK. Run apk again.');
  const current = { apk: distribution.sha256, tests: await digest(distributionPaths.testApk), sourceInputs: await featureSourceDigest(root), sourceRevision: Object.values(reports).some(report => report.validationInputs !== undefined) ? spawnSync('git', ['rev-parse', 'HEAD'], { cwd: root, encoding: 'utf8', windowsHide: true }).stdout?.trim() : reports.full?.sourceRevision ?? spawnSync('git', ['rev-parse', 'HEAD'], { cwd: root, encoding: 'utf8', windowsHide: true }).stdout?.trim(), distribution };
  current.validationInputs = Object.fromEntries(await Promise.all(['android-reference', 'android-dotnet', 'performance'].map(async scope => [scope, await validationInputs(root, scope)])));
  const native = mode === 'ci-performance' ? null : inspectUiProfiles(baseline, reports, current, mode === 'server-native' ? 'dotnet' : undefined);
  if (mode === 'server-native') return { ...native, scope: mode, serverRuntime: 'dotnet', upstreamSource: 'synthetic-reference', productionCutover: false };
  if (mode === 'ci-native') return { ...native, scope: mode };
  const { checkPerformanceDelivery } = await import('./performance-delivery.mjs');
  const performance = await checkPerformanceDelivery(root, current);
  if (mode === 'ci-performance') return { passed: true, scope: mode, performance };
  return { ...native, performance, debuggable: distribution.debuggable, signerSha256: distribution.signerSha256 };
}
