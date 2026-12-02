import {sameValidationInputs} from './validation-inputs.mjs';
import {featureDigest,requireFeatureEvidence} from './feature-inventory.mjs';
export * from './feature-inventory.mjs';
export const uiFeatureProfiles = { full: 'ui', 'lazy-history': 'ui-lazy-history', 'project-create': 'ui-project-create', 'pending-confirmation': 'ui-pending-confirmation' };
export function inspectUiProfiles(baseline, reports, current, serverRuntime) {
  let apk, source, tests, sourceInputs;
  const scoped = Object.values(reports).some(report => report.validationInputs !== undefined);
  for (const [profile, folder] of Object.entries(uiFeatureProfiles)) {
    const report = reports[profile];
    if (!report) throw Error(`Missing UI feature profile: ${profile}`);
    if (serverRuntime && report.serverRuntime !== serverRuntime) throw Error(`Wrong server runtime in ${profile}`);
    if (report.profile !== profile || report.baselineSha256 !== featureDigest(baseline)) throw Error(`Stale/different feature baseline in ${profile}`);
    if (!report.candidateApkSha256 || !report.sourceRevision || !report.instrumentationApkSha256 || !report.featureSourceSha256) throw Error(`Missing source/APK identity in ${profile}`);
    apk ??= report.candidateApkSha256; source ??= report.sourceRevision; tests ??= report.instrumentationApkSha256; sourceInputs ??= report.featureSourceSha256;
    if (apk !== report.candidateApkSha256 || tests !== report.instrumentationApkSha256) throw Error(`Mixed source/APK receipts in ${profile}`);
    if (scoped) {
      if (!['node-reference', 'dotnet'].includes(report.serverRuntime)) throw Error('Unknown native evidence runtime');
      const scope = report.serverRuntime === 'dotnet' ? 'android-dotnet' : 'android-reference';
      if (!sameValidationInputs(report.validationInputs, current.validationInputs?.[scope], scope)) throw Error(`Stale validation inputs in ${profile}`);
    } else if (source !== report.sourceRevision || sourceInputs !== report.featureSourceSha256) throw Error(`Mixed source/APK receipts in ${profile}`);
    requireFeatureEvidence(baseline, 'ui', report.records, profile);
  }
  if (current.apk !== apk || current.tests !== tests || !scoped && current.sourceInputs !== sourceInputs) throw Error('Current app, tests or source inputs differ from accepted feature receipts');
  return { passed: true, profiles: Object.keys(uiFeatureProfiles), candidateApkSha256: apk, sourceRevision: scoped ? current.sourceRevision : source, producerSourceRevisions: [...new Set(Object.values(reports).map(report => report.sourceRevision))] };
}
