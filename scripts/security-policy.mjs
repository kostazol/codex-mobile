import { createHash } from 'node:crypto';

const object = value => Boolean(value && typeof value === 'object' && !Array.isArray(value));
const sha256 = value => createHash('sha256').update(value).digest('hex');
const invalid = () => Error('Security input is incomplete or invalid; no clean result is available.');
const concreteVersion = value => typeof value === 'string' && /^\d[0-9A-Za-z._+-]{0,127}$/.test(value) && !/[+]|SNAPSHOT|latest/i.test(value);
const packageName = (ecosystem, value) => typeof value === 'string' && (ecosystem === 'npm' ? /^(?:@[a-z0-9._-]+\/)?[a-z0-9._-]+$/.test(value) : /^[A-Za-z0-9_.-]+:[A-Za-z0-9_.-]+$/.test(value));
function repoPath(value) {
  if (typeof value !== 'string' || !value || /[\u0000-\u001f\u007f:*?]/.test(value)) throw invalid();
  const normalized = value.replaceAll('\\', '/');
  if (normalized.startsWith('/') || normalized.split('/').some(part => !part || part === '.' || part === '..')) throw invalid();
  return normalized;
}
function policyExceptions(policy, now) {
  if (!object(policy) || policy.schema !== 1 || Object.keys(policy).some(key => !['schema', 'exceptions'].includes(key)) || !Array.isArray(policy.exceptions) || !Number.isFinite(now)) throw invalid();
  for (const row of policy.exceptions) {
    if (!object(row) || !['secret', 'advisory', 'sast'].includes(row.kind) || typeof row.reason !== 'string' || row.reason.trim().length < 12 || typeof row.expires !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(row.expires) || !Number.isFinite(Date.parse(row.expires)) || new Date(row.expires).toISOString().slice(0, 10) !== row.expires) throw invalid();
    const fields = row.kind === 'secret' ? ['rule', 'file', 'valueDigest'] : row.kind === 'advisory' ? ['ecosystem', 'name', 'version', 'id'] : ['rule', 'file', 'sourceSha256'];
    if (Object.keys(row).some(key => !['kind', 'reason', 'expires', ...fields].includes(key))) throw invalid();
    if (row.kind === 'advisory') {
      if (!['npm', 'Maven'].includes(row.ecosystem) || !packageName(row.ecosystem, row.name) || !concreteVersion(row.version) || typeof row.id !== 'string' || !/^[A-Za-z0-9][A-Za-z0-9._-]{2,127}$/.test(row.id)) throw invalid();
    } else {
      if (typeof row.rule !== 'string' || !row.rule || /[*?]/.test(row.rule) || repoPath(row.file) !== row.file || !/^[a-f0-9]{64}$/.test(row.kind === 'secret' ? row.valueDigest : row.sourceSha256)) throw invalid();
    }
  }
  return policy.exceptions.filter(row => Date.parse(row.expires + 'T23:59:59Z') >= now);
}

/** Raw scanner values exist only in process memory and never in returned reports. */
export function reviewSecrets(raw, policy, now = Date.now()) {
  const exceptions = policyExceptions(policy, now).filter(row => row.kind === 'secret');
  if (!Array.isArray(raw)) throw invalid();
  let accepted = 0; const findings = [];
  for (const row of raw) {
    if (!object(row) || typeof row.RuleID !== 'string' || !row.RuleID || typeof row.Secret !== 'string' || !row.Secret || !Number.isSafeInteger(row.StartLine) || row.StartLine < 1) throw invalid();
    const file = repoPath(row.File), digest = sha256(row.Secret);
    if (exceptions.some(value => value.rule === row.RuleID && value.file === file && value.valueDigest === digest)) { accepted++; continue; }
    findings.push({ kind: 'secret', rule: row.RuleID, file, line: row.StartLine, ...(typeof row.Commit === 'string' && /^[a-f0-9]{40}$/.test(row.Commit) ? { commit: row.Commit } : {}) });
  }
  return { accepted, findings };
}
export function reviewAdvisories(raw, policy, now = Date.now()) {
  const exceptions = policyExceptions(policy, now).filter(row => row.kind === 'advisory');
  if (!Array.isArray(raw)) throw invalid();
  let accepted = 0; const findings = [];
  for (const row of raw) {
    if (!object(row) || !['npm', 'Maven'].includes(row.ecosystem) || !packageName(row.ecosystem, row.name) || !concreteVersion(row.version) || typeof row.id !== 'string' || !/^[A-Za-z0-9][A-Za-z0-9._-]{2,127}$/.test(row.id)) throw invalid();
    if (exceptions.some(value => ['ecosystem', 'name', 'version', 'id'].every(key => value[key] === row[key]))) { accepted++; continue; }
    findings.push({ kind: 'advisory', ecosystem: row.ecosystem, name: row.name, version: row.version, id: row.id });
  }
  return { accepted, findings };
}
export function reviewSast(report, sourceHashes, policy, now = Date.now()) {
  const exceptions = policyExceptions(policy, now).filter(row => row.kind === 'sast');
  if (!object(report) || !Array.isArray(report.errors) || report.errors.length || !object(report.paths) || !Array.isArray(report.paths.scanned) || !Array.isArray(report.results) || !(sourceHashes instanceof Map) || !sourceHashes.size) throw invalid();
  const scanned = new Set(report.paths.scanned.map(repoPath));
  for (const [file, digest] of sourceHashes) if (repoPath(file) !== file || !/^[a-f0-9]{64}$/.test(digest) || !scanned.has(file)) throw Error('SAST did not inspect every required product source file.');
  let accepted = 0; const findings = [], auditFindings = [];
  for (const row of report.results) {
    if (!object(row) || typeof row.check_id !== 'string' || !/^[A-Za-z0-9_.-]{1,512}$/.test(row.check_id) || !object(row.start) || !Number.isSafeInteger(row.start.line) || row.start.line < 1 || !object(row.extra) || !['ERROR', 'WARNING', 'INFO'].includes(row.extra.severity)) throw invalid();
    const file = repoPath(row.path), digest = sourceHashes.get(file);
    if (!digest) throw invalid();
    const confidence = row.extra.metadata?.confidence;
    const blocking = confidence === 'HIGH' && row.extra.severity !== 'INFO' || row.extra.severity === 'ERROR' && !['HIGH', 'MEDIUM', 'LOW'].includes(confidence);
    if (!blocking) { auditFindings.push({ kind: 'sast', rule: row.check_id, file, line: row.start.line, severity: row.extra.severity, confidence: ['HIGH', 'MEDIUM', 'LOW'].includes(confidence) ? confidence : 'UNSPECIFIED' }); continue; }
    if (exceptions.some(value => value.rule === row.check_id && value.file === file && value.sourceSha256 === digest)) { accepted++; continue; }
    findings.push({ kind: 'sast', rule: row.check_id, file, line: row.start.line, severity: row.extra.severity });
  }
  return { accepted, nonBlocking: auditFindings.length, auditFindings, scannedFiles: sourceHashes.size, findings };
}
const sortPackages = values => [...new Map(values.map(value => [JSON.stringify(value), value])).values()].sort((a, b) => `${a.ecosystem}:${a.name}:${a.version}`.localeCompare(`${b.ecosystem}:${b.name}:${b.version}`));
export function publicNpmPackages(lock) {
  if (!object(lock) || lock.lockfileVersion !== 3 || !object(lock.packages)) throw invalid();
  const packages = [];
  for (const [location, value] of Object.entries(lock.packages)) {
    if (location === '') continue; // The private application is not an advisory query.
    if (!object(value) || value.link || !concreteVersion(value.version) || typeof value.resolved !== 'string') throw invalid();
    let url; try { url = new URL(value.resolved); } catch { throw invalid(); }
    if (url.protocol !== 'https:' || url.hostname !== 'registry.npmjs.org' || url.port || url.username || url.password || url.search || url.hash || !url.pathname.includes('/-/')) throw invalid();
    const name = decodeURIComponent(url.pathname.split('/-/')[0].slice(1));
    if (!packageName('npm', name) || value.name !== undefined && value.name !== name) throw invalid();
    packages.push({ ecosystem: 'npm', name, version: value.version });
  }
  if (!packages.length) throw invalid();
  return sortPackages(packages);
}
export function validateCoordinates(value) {
  if (!object(value) || ![1, 2, 3].includes(value.schema) || value.publicSourcesOnly !== true || Object.keys(value).some(key => !['schema', 'runId', 'publicSourcesOnly', 'variants', ...(value.schema >= 2 ? ['tooling'] : []), ...(value.schema === 3 ? ['instrumentation'] : [])].includes(key)) || !object(value.variants) || value.runId !== undefined && (typeof value.runId !== 'string' || !/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(value.runId))) throw invalid();
  const names = ['previewRuntimeClasspath', 'releaseRuntimeClasspath'];
  if (Object.keys(value.variants).length !== names.length) throw invalid();
  const packages = [];
  const groups = names.map(name => value.variants[name]);
  if (value.schema >= 2) {
    const tools = ['appBenchmarkRuntimeClasspath', 'appProfileRuntimeClasspath', 'performanceBenchmarkRuntimeClasspath', 'performanceProfileRuntimeClasspath'];
    if (!object(value.tooling) || Object.keys(value.tooling).length !== tools.length || tools.some(name => !Object.hasOwn(value.tooling, name))) throw invalid();
    groups.push(...tools.map(name => value.tooling[name]));
  }
  if (value.schema === 3) {
    const name = 'appPreviewAndroidTestRuntimeClasspath';
    if (!object(value.instrumentation) || Object.keys(value.instrumentation).length !== 1 || !Object.hasOwn(value.instrumentation, name)) throw invalid();
    groups.push(value.instrumentation[name]);
  }
  for (const values of groups) {
    if (!Array.isArray(values) || !values.length) throw invalid();
    for (const row of values) {
      if (!object(row) || row.ecosystem !== 'Maven' || !packageName('Maven', row.name) || !concreteVersion(row.version) || Object.keys(row).length !== 3) throw invalid();
      packages.push({ ecosystem: 'Maven', name: row.name, version: row.version });
    }
  }
  return sortPackages(packages);
}
async function serviceJson(response) {
  try {
    if (response.body?.getReader) {
      const reader = response.body.getReader(), chunks = []; let length = 0;
      try {
        for (;;) { const { done, value } = await reader.read(); if (done) break; length += value.length; if (length > 2 * 1024 * 1024) throw invalid(); chunks.push(value); }
      } finally { await reader.cancel().catch(() => {}); }
      return JSON.parse(Buffer.concat(chunks).toString('utf8'));
    }
    const value = await response.json(); if (Buffer.byteLength(JSON.stringify(value)) > 2 * 1024 * 1024) throw invalid(); return value;
  } catch { throw Error('Advisory service response is incomplete; no clean result is available.'); }
}
export async function queryAdvisories(packages, fetcher = fetch) {
  if (!Array.isArray(packages) || !packages.length || packages.length > 10000 || packages.some(row => !object(row) || !['npm', 'Maven'].includes(row.ecosystem) || !packageName(row.ecosystem, row.name) || !concreteVersion(row.version))) throw invalid();
  const findings = new Map();
  for (let offset = 0; offset < packages.length; offset += 100) {
    let pending = packages.slice(offset, offset + 100).map(coordinate => ({ coordinate, tokens: new Set(), token: undefined }));
    for (let page = 0; pending.length; page++) {
      if (page >= 10) throw Error('Advisory pagination budget exhausted; no clean result is available.');
      const queries = pending.map(({ coordinate, token }) => ({ package: { ecosystem: coordinate.ecosystem, name: coordinate.name }, version: coordinate.version, ...(token ? { page_token: token } : {}) }));
      let response;
      try { response = await fetcher('https://api.osv.dev/v1/querybatch', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify({ queries }), signal: AbortSignal.timeout(25000) }); }
      catch { throw Error('Advisory service is unavailable; no clean result is available.'); }
      if (!response.ok) throw Error('Advisory service is unavailable; no clean result is available.');
      const body = await serviceJson(response);
      if (!object(body) || Object.keys(body).some(key => key !== 'results') || !Array.isArray(body.results) || body.results.length !== pending.length) throw invalid();
      const next = [];
      for (const [index, result] of body.results.entries()) {
        const item = pending[index];
        if (!object(result) || Object.keys(result).some(key => !['vulns', 'next_page_token'].includes(key)) || result.vulns !== undefined && !Array.isArray(result.vulns) || result.next_page_token !== undefined && (typeof result.next_page_token !== 'string' || !result.next_page_token || result.next_page_token.length > 4096)) throw invalid();
        for (const vuln of result.vulns ?? []) {
          if (!object(vuln) || typeof vuln.id !== 'string' || !/^[A-Za-z0-9][A-Za-z0-9._-]{2,127}$/.test(vuln.id)) throw invalid();
          const row = { ...item.coordinate, id: vuln.id }; findings.set(JSON.stringify(row), row);
        }
        if (result.next_page_token) { if (item.tokens.has(result.next_page_token)) throw invalid(); item.tokens.add(result.next_page_token); next.push({ ...item, token: result.next_page_token }); }
      }
      pending = next;
    }
  }
  return [...findings.values()];
}
