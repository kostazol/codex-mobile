import { readFile, writeFile, mkdir, rename } from 'node:fs/promises';
import { randomUUID, createHash } from 'node:crypto';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import { root, win, environment } from './bootstrap.mjs';
import { verifySecurityTools } from './security-tools.mjs';
import { gitInputFiles, privateSecurityDirectory, snapshotSecurityInputs, securityInputDigest, scanSecretInputs, scanSourceInputs, gitHistoryIdentity, captureSecurityCommand, removeSecuritySnapshot, catalogSecurityParent } from './security-scans.mjs';
import { publicNpmPackages, validateCoordinates, queryAdvisories, reviewAdvisories } from './security-policy.mjs';
import { featureSourceDigest } from './feature-inventory.mjs';
import { inspectSecurityReceipt, inspectCatalogSecurityParent, securityValidUntil } from './security-delivery.mjs';
import { auditDotnetDependencies } from './security-dotnet.mjs';
import { auditDotnetServicing } from './security-dotnet-runtime.mjs';
import { prepareLegacyReference } from './legacy-reference.mjs';

export const securityToolIdentity = tools => ({ gitleaks: tools.lock.gitleaks.version, opengrep: tools.lock.opengrep.version, ruleRevision: tools.lock.rules.revision, ruleFiles: tools.lock.rules.ruleFiles });
export async function writeSecurityReport(report) {
  const directory = path.join(root, 'artifacts'); await mkdir(directory, { recursive: true });
  const temporary = path.join(directory, `.security-${randomUUID()}.tmp`);
  await writeFile(temporary, JSON.stringify(report, null, 2));
  await rename(temporary, path.join(directory, 'security.json'));
}
async function currentSecurityIdentity(tools, files) {
  const runtime = JSON.parse(await readFile(path.join(root, 'scripts/desktop-tools.lock.json'), 'utf8'));
  return { sourceInputsSha256: await securityInputDigest(root, files), featureSourceSha256: await featureSourceDigest(root), history: gitHistoryIdentity(root), policySha256: createHash('sha256').update(await readFile(path.join(root, 'security/exception-policy.json'))).digest('hex'), tools: securityToolIdentity(tools), dotnetServicing: { sdkVersion: runtime.version, runtimeVersion: runtime.runtimeVersion } };
}
export async function requireCurrentSecurityReceipt(report) {
  report ??= JSON.parse(await readFile(path.join(root, 'artifacts/security.json'), 'utf8'));
  return inspectSecurityReceipt(report, await currentSecurityIdentity(await verifySecurityTools(), await gitInputFiles(root)));
}
export async function ensureCurrentSecurityReceipt() {
  try { return await requireCurrentSecurityReceipt(); }
  catch { return runSecurityGate(); }
}

/** Publication alone may reuse a still-current full gate for its exact catalog parent. */
export async function ensureCompatibilitySecurityReceipt(parentReport, plan) {
  let tools, files, identity;
  try {
    tools = await verifySecurityTools(); files = await gitInputFiles(root);
    identity = await currentSecurityIdentity(tools, files);
  } catch { return runSecurityGate(); }
  try {
    const existing = JSON.parse(await readFile(path.join(root, 'artifacts/security.json'), 'utf8'));
    return inspectSecurityReceipt(existing, identity);
  } catch { /* The generated tip needs its own current and historical secret coverage. */ }
  if (!parentReport) return runSecurityGate();
  const checkedAt = new Date().toISOString();
  await writeSecurityReport({ schema: 1, passed: false, checkedAt });
  const directory = await privateSecurityDirectory(root);
  let result;
  try {
    const tree = await snapshotSecurityInputs(root, directory, files);
    if (await securityInputDigest(tree, files) !== identity.sourceInputsSha256) throw Error('Repository inputs changed during the security snapshot.');
    const policy = JSON.parse(await readFile(path.join(tree, 'security/exception-policy.json'), 'utf8'));
    let parent;
    try {
      const restored = await catalogSecurityParent(root, files, plan, tree, identity.history);
      parent = inspectCatalogSecurityParent(parentReport, { ...identity, ...restored }, policy);
    } catch { /* Unqualified inputs require the complete gate. */ }
    if (parent) {
      // Only a Markdown report and a JSON catalog changed. All checked source,
      // dependency inputs, security configuration and older history are identical.
      // Renew secret coverage, keeping the original checks' age and expiry.
      console.log('Checking catalog inputs and all reachable Git history for secrets; reusing the matching source and dependency checks.');
      const current = await scanSecretInputs(tools, tree, directory, policy), historical = await scanSecretInputs(tools, root, directory, policy, true, identity.history);
      if (await securityInputDigest(root, await gitInputFiles(root)) !== identity.sourceInputsSha256 || await featureSourceDigest(root) !== identity.featureSourceSha256 || gitHistoryIdentity(root).sha256 !== identity.history.sha256) throw Error('Source or Git history changed during security verification.');
      result = {
        ...parent, ...identity, checkedAt: parent.checkedAt, validUntil: parent.validUntil,
        passed: !current.findings.length && !historical.findings.length, current, historical, dotnetServicing: parent.dotnetServicing,
        catalogReuse: { schema: 1, source: plan.publicationBase ?? plan.source, publicSource: plan.publicSource,
          parentReceiptSha256: createHash('sha256').update(JSON.stringify(parent)).digest('hex'), secretsCheckedAt: checkedAt },
      };
      if (result.passed) inspectSecurityReceipt(result, identity);
    }
  } finally { await removeSecuritySnapshot(directory); }
  if (!result) return runSecurityGate();
  await writeSecurityReport(result);
  return result;
}

export async function exportRuntimeCoordinates() {
  const runId = randomUUID(), env = await environment();
  const args = ['--no-daemon', '--console=plain', ':app:securityCoordinates', `-PcodexSecurityRunId=${runId}`];
  const result = captureSecurityCommand(win ? process.env.ComSpec || 'cmd.exe' : 'bash', win ? ['/d', '/c', 'gradlew.bat', ...args] : ['gradlew', ...args], { cwd: path.join(root, 'apps/android'), env, timeout: 300000 });
  if (result.status !== 0) throw Error('Android runtime dependency export failed; no clean security result is available.');
  let value; try { value = JSON.parse(await readFile(path.join(root, 'apps/android/app/build/reports/security/runtime-coordinates.json'), 'utf8')); }
  catch { throw Error('Android runtime dependency export is incomplete.'); }
  if (value.runId !== runId || value.schema !== 3) throw Error('Android runtime dependency export is stale or omits performance/instrumentation tooling.');
  return validateCoordinates(value);
}
export async function runSecurityGate() {
  const checked = Date.now();
  // A failed or interrupted fresh scan must not leave an earlier green receipt.
  await writeSecurityReport({ schema: 1, passed: false, checkedAt: new Date(checked).toISOString() });
  const tools = await verifySecurityTools(), files = await gitInputFiles(root), before = await securityInputDigest(root, files), source = await featureSourceDigest(root), history = gitHistoryIdentity(root);
  const directory = await privateSecurityDirectory(root);
  let result;
  try {
  const tree = await snapshotSecurityInputs(root, directory, files);
  if (await securityInputDigest(tree, files) !== before) throw Error('Repository inputs changed during the security snapshot.');
  const policy = JSON.parse(await readFile(path.join(tree, 'security/exception-policy.json'), 'utf8'));
  const npm = publicNpmPackages(JSON.parse(await readFile(path.join(tree, 'package-lock.json'), 'utf8')));
  await prepareLegacyReference();
  const types = captureSecurityCommand(process.execPath, ['node_modules/typescript/bin/tsc', '-p', 'tsconfig.json', '--noEmit'], { cwd: root });
  if (types.status !== 0) throw Error('Security TypeScript validation failed; no clean result is available.');
  console.log('Checking current inputs and all reachable Git history for secrets.');
  const current = await scanSecretInputs(tools, tree, directory, policy), historical = await scanSecretInputs(tools, root, directory, policy, true, history);
  console.log('Checking product source with pinned local SAST rules.');
  const sast = await scanSourceInputs(tools, tree, files, policy);
  console.log('Resolving Android runtime dependencies and checking public package advisories.');
  const maven = await exportRuntimeCoordinates(), advisories = reviewAdvisories(await queryAdvisories([...npm, ...maven]), policy);
  console.log('Checking locked C# production and test dependencies against public NuGet advisories.');
  const dotnet = await auditDotnetDependencies(tree);
  console.log('Checking pinned SDK archives and runtime servicing against official .NET release metadata.');
  const dotnetServicing = await auditDotnetServicing(tree);
  if (await securityInputDigest(root, await gitInputFiles(root)) !== before || await featureSourceDigest(root) !== source || gitHistoryIdentity(root).sha256 !== history.sha256) throw Error('Source or Git history changed during security verification.');
  const passed = [current, historical, sast, advisories, dotnet, dotnetServicing].every(result => result.findings.length === 0);
  result = {
    schema: 1, passed, checkedAt: new Date(checked).toISOString(), validUntil: securityValidUntil(policy, checked), sourceInputsSha256: before, featureSourceSha256: source, history,
    policySha256: createHash('sha256').update(await readFile(path.join(tree, 'security/exception-policy.json'))).digest('hex'),
    tools: securityToolIdentity(tools),
    scope: 'Current Git-visible inputs, full reachable history, JS/TS/Kotlin/Java/CSharp/XML/workflow source, all public npm lock entries, resolved preview/release/benchmark/profile Android runtime and test tooling, all locked C# production/test PackageReferences via NuGet VulnerabilityInfo, and pinned SDK archives/runtime servicing via official .NET release metadata. Self-contained builds additionally verify their actual included Core/ASP.NET runtime packs against that source-bound policy. Installed .NET/Windows Desktop Runtime and OS components remain platform prerequisites. Database matches and servicing checks are not proof of exploitability.',
    packages: { npm: npm.length, maven: maven.length, nuget: dotnet.packages }, current, historical, sast, advisories, dotnet, dotnetServicing,
  };
  } finally { await removeSecuritySnapshot(directory); }
  await writeSecurityReport(result);
  return result;
}
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    if (process.argv.length !== 2) throw Error('Security gate accepts no skip, ignore or network-bypass arguments.');
    const report = await runSecurityGate();
    console.log(JSON.stringify({ passed: report.passed, currentSecrets: report.current.findings.length, historySecrets: report.historical.findings.length, sast: report.sast.findings.length, advisoryFindings: report.advisories.findings.length, reviewedAdvisories: report.advisories.accepted, packages: report.packages }));
    if (!report.passed) process.exitCode = 1;
  } catch (error) {
    // Raw native/HTTP/parser output can contain the exact secret being checked.
    // Only controlled messages created by this module family reach the terminal.
    const message = error instanceof Error && /^(?:Security|Pinned|Linked|Default|Full|Secret|SAST|No product|Android|Repository|Source|Advisory|Managed|Invalid pinned)/.test(error.message) ? error.message : 'Security gate failed; no clean result is available. Check prerequisites and the controlled scanner diagnostics.';
    console.error(message); process.exitCode = 1;
  }
}
