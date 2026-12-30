const day = 24 * 60 * 60 * 1000;
const failure = () => Error('Security receipt is missing, incomplete, expired or different from current inputs. Run security again.');
const count = value => Number.isSafeInteger(value) && value >= 0;
const date = value => typeof value === 'string' && /^\d{4}-\d{2}-\d{2}$/.test(value)
  && Number.isFinite(Date.parse(value)) && new Date(value).toISOString().slice(0, 10) === value;

export function securityValidUntil(policy, checkedAt) {
  const deadlines = (policy.exceptions ?? []).map(row => Date.parse(row.expires + 'T23:59:59.999Z')).filter(value => value > checkedAt);
  return new Date(Math.min(checkedAt + day, ...deadlines)).toISOString();
}

export function inspectSecurityReceipt(report, current, now = Date.now()) {
  if (report?.schema !== 1 || report.passed !== true || !Number.isFinite(now)) throw failure();
  const checked = Date.parse(report.checkedAt), until = Date.parse(report.validUntil);
  if (!Number.isFinite(checked) || !Number.isFinite(until) || checked > now || until <= now || until <= checked || until > checked + day) throw failure();
  for (const key of ['sourceInputsSha256', 'featureSourceSha256', 'policySha256']) if (!/^[a-f0-9]{64}$/.test(report[key]) || report[key] !== current[key]) throw failure();
  if (!/^[a-f0-9]{64}$/.test(report.history?.sha256) || report.history.sha256 !== current.history?.sha256 || !count(report.history.commits) || !report.history.commits || report.history.commits !== current.history.commits) throw failure();
  for (const key of ['gitleaks', 'opengrep', 'ruleRevision', 'ruleFiles']) if (report.tools?.[key] === undefined || report.tools[key] !== current.tools?.[key]) throw failure();
  for (const section of ['current', 'historical', 'sast', 'advisories']) if (!Array.isArray(report[section]?.findings) || report[section].findings.length || !count(report[section].accepted)) throw failure();
  if (!count(report.sast.scannedFiles) || !report.sast.scannedFiles || !count(report.sast.nonBlocking) || !Array.isArray(report.sast.auditFindings) || report.sast.auditFindings.length !== report.sast.nonBlocking) throw failure();
  for (const ecosystem of ['npm', 'maven']) if (!count(report.packages?.[ecosystem]) || !report.packages[ecosystem]) throw failure();
  if (!count(report.packages.nuget) || report.packages.nuget === 0 || report.dotnet?.provider !== 'NuGet VulnerabilityInfo'
      || report.dotnet.source !== 'https://api.nuget.org/v3/index.json' || !count(report.dotnet.projects) || !report.dotnet.projects
      || report.dotnet.packages !== report.packages.nuget || !Array.isArray(report.dotnet.findings) || report.dotnet.findings.length) throw failure();
  const servicing = report.dotnetServicing;
  if (servicing?.provider !== 'Microsoft .NET release metadata' || servicing.source !== 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json'
      || servicing.sdkVersion !== current.dotnetServicing?.sdkVersion || servicing.runtimeVersion !== current.dotnetServicing?.runtimeVersion
      || !/^10\.0\.\d+$/.test(servicing.sdkVersion) || !/^10\.0\.\d+$/.test(servicing.runtimeVersion)
      || !/^[a-f0-9]{64}$/.test(servicing.metadataSha256) || !['active', 'maintenance'].includes(servicing.supportPhase)
      || !date(servicing.eolDate) || Date.parse(servicing.eolDate + 'T23:59:59.999Z') <= now
      || !date(servicing.latestReleaseDate) || Date.parse(servicing.latestReleaseDate) > checked
      || typeof servicing.securityRelease !== 'boolean' || servicing.archivesChecked !== 2
      || !Array.isArray(servicing.components) || [...servicing.components].sort().join() !== ['Microsoft.AspNetCore.App', 'Microsoft.NETCore.App'].join()
      || !Array.isArray(servicing.findings) || servicing.findings.length) throw failure();
  if (report.catalogReuse !== undefined) {
    const reuse = report.catalogReuse, scan = Date.parse(reuse?.secretsCheckedAt);
    if (reuse?.schema !== 1 || !/^[a-f0-9]{40}$/.test(reuse.source) || !/^[a-f0-9]{40}$/.test(reuse.publicSource)
        || !/^[a-f0-9]{64}$/.test(reuse.parentReceiptSha256) || !Number.isFinite(scan) || scan < checked || scan > now || scan >= until) throw failure();
  }
  return report;
}

/** A catalog refresh can only reuse the original full gate before its deadline. */
export function inspectCatalogSecurityParent(report, current, policy, now = Date.now()) {
  inspectSecurityReceipt(report, current, now);
  if (report.catalogReuse !== undefined || Date.parse(report.validUntil) > Date.parse(securityValidUntil(policy, Date.parse(report.checkedAt)))) throw failure();
  return report;
}

/** Both boundaries are checked: a clean scan cannot authorize a changed build. */
export async function buildWithSecurity({ check, validate, build }) {
  const security = await check();
  if (security?.passed !== true) throw failure();
  await validate(security);
  const artifact = await build();
  await validate(security);
  return { artifact, security };
}
