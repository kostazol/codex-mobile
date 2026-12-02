import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { reviewSecrets, reviewAdvisories, publicNpmPackages, validateCoordinates, queryAdvisories } from '../scripts/security-policy.mjs';

const now = Date.parse('2026-11-02T00:00:00Z');
const hash = text => createHash('sha256').update(text).digest('hex');
const publicValue = 'SYNTHETIC_PUBLIC_VALUE';
const secret = (overrides = {}) => ({ RuleID: 'synthetic-key', File: 'config/public.json', StartLine: 6, Secret: publicValue, Commit: 'a'.repeat(40), ...overrides });
const exception = { kind: 'secret', rule: 'synthetic-key', file: 'config/public.json', valueDigest: hash(publicValue), reason: 'Known synthetic public identifier only', expires: '2027-01-01' };
const policy = (...exceptions) => ({ schema: 1, exceptions });
const advisory = (overrides = {}) => ({ ecosystem: 'npm', name: 'example', version: '1.0.0', id: 'GHSA-abcd-efgh-1234', ...overrides });
const advisoryException = { kind: 'advisory', ecosystem: 'npm', name: 'example', version: '1.0.0', id: 'GHSA-abcd-efgh-1234', reason: 'Synthetic reviewed path pending replacement', expires: '2026-11-09' };

test('secret exceptions require exact rule path and public-value digest rather than a file or line bypass', () => {
  assert.equal(reviewSecrets([secret()], policy(exception), now).accepted, 1);
  for (const overrides of [{ RuleID: 'different-key' }, { File: 'another/public.json' }, { Secret: publicValue + 'different' }]) {
    const result = reviewSecrets([secret(overrides)], policy(exception), now); assert.equal(result.findings.length, 1); assert.equal(result.accepted, 0);
  }
  assert.equal(reviewSecrets([secret({ File: 'config\\public.json', StartLine: 100 })], policy(exception), now).accepted, 1);
  assert.equal(reviewSecrets([secret()], policy(exception), Date.parse('2027-01-02')).findings.length, 1);
});

test('secret reports never expose raw matches values credential digests authors or scanner metadata', () => {
  const raw = secret({ Secret: 'SYNTHETIC_PRIVATE_SENTINEL', Match: 'SYNTHETIC_PRIVATE_SENTINEL', Email: 'synthetic@example.invalid', Message: 'SYNTHETIC_PRIVATE_SENTINEL' });
  const report = reviewSecrets([raw], policy(), now), serialized = JSON.stringify(report);
  assert.equal(report.findings.length, 1);
  for (const text of [raw.Secret, raw.Email, hash(raw.Secret), 'Secret', 'Match', 'Message']) assert.ok(!serialized.includes(text));
  assert.equal(report.findings[0].file, raw.File); assert.equal(report.findings[0].line, 6);
});

test('malformed scanner records and broad or unreasoned exceptions cannot become a clean security result', () => {
  for (const records of [null, {}, [null], [secret({ Secret: undefined })], [secret({ RuleID: undefined })], [secret({ File: '../outside' })]]) assert.throws(() => reviewSecrets(records, policy(), now));
  for (const changed of [{ ...exception, file: '**' }, { ...exception, valueDigest: '' }, { ...exception, reason: '' }, { ...exception, expires: 'never' }, { ...exception, expires: '2026-02-31' }, { ...exception, allowAll: true }]) assert.throws(() => reviewSecrets([], policy(changed), now));
  assert.throws(() => reviewSecrets([], { ...policy(), allowAll: true }, now));
});

test('advisory exceptions bind exact ecosystem package version and ID and expire without hiding newer findings', () => {
  assert.equal(reviewAdvisories([advisory()], policy(advisoryException), now).accepted, 1);
  for (const changed of [{ ecosystem: 'Maven', name: 'example:example' }, { name: 'different' }, { version: '1.0.1' }, { id: 'GHSA-abcd-efgh-5678' }]) assert.equal(reviewAdvisories([advisory(changed)], policy(advisoryException), now).findings.length, 1);
  assert.throws(() => reviewAdvisories([advisory({ ecosystem: 'Maven' })], policy(advisoryException), now));
  assert.equal(reviewAdvisories([advisory()], policy(advisoryException), Date.parse('2026-11-10')).findings.length, 1);
});

test('public npm coordinates include nested development and optional packages while rejecting private sources before upload', () => {
  const lock = { lockfileVersion: 3, packages: { '': { name: 'synthetic-private-root' }, 'node_modules/example': { name: 'example', version: '1.0.0', resolved: 'https://registry.npmjs.org/example/-/example-1.0.0.tgz' }, 'node_modules/other/node_modules/@scope/nested': { version: '2.0.0', dev: true, optional: true, resolved: 'https://registry.npmjs.org/@scope/nested/-/nested-2.0.0.tgz' } } };
  assert.deepEqual(publicNpmPackages(lock), [{ ecosystem: 'npm', name: '@scope/nested', version: '2.0.0' }, { ecosystem: 'npm', name: 'example', version: '1.0.0' }]);
  for (const resolved of ['file:../private', 'https://private.example.invalid/example.tgz', 'https://token@registry.npmjs.org/example.tgz']) {
    const changed = structuredClone(lock); changed.packages['node_modules/example'].resolved = resolved; assert.throws(() => publicNpmPackages(changed));
  }
  assert.throws(() => publicNpmPackages({ lockfileVersion: 3, packages: {} }));
});

test('Android coordinate validation requires both exact runtime variants and rejects partial unresolved or empty exports', () => {
  const coordinate = { ecosystem: 'Maven', name: 'androidx.core:core', version: '1.17.0' }, value = { schema: 1, publicSourcesOnly: true, variants: { previewRuntimeClasspath: [coordinate], releaseRuntimeClasspath: [coordinate] } };
  assert.deepEqual(validateCoordinates(value), [coordinate]);
  for (const changed of [{ ...value, publicSourcesOnly: false }, { ...value, variants: {} }, { ...value, variants: { releaseRuntimeClasspath: [] } }, { ...value, variants: { previewRuntimeClasspath: [coordinate], releaseRuntimeClasspath: [{ ...coordinate, version: '+' }] } }, { ...value, unresolved: ['synthetic'] }]) assert.throws(() => validateCoordinates(changed));
});

test('dependency queries send only public coordinates preserve pagination and fail closed on incomplete service replies', async () => {
  const packages = [{ ecosystem: 'npm', name: 'example', version: '1.0.0' }], bodies = [];
  const findings = await queryAdvisories(packages, async (_url, request) => {
    const body = JSON.parse(request.body); bodies.push(body);
    return { ok: true, json: async () => ({ results: [{ vulns: [{ id: bodies.length === 1 ? 'GHSA-abcd-efgh-1234' : 'GHSA-abcd-efgh-5678' }], ...(bodies.length === 1 ? { next_page_token: 'synthetic-next' } : {}) }] }) };
  });
  assert.equal(findings.length, 2); assert.equal(bodies[1].queries[0].page_token, 'synthetic-next');
  assert.deepEqual(Object.keys(bodies[0].queries[0]).sort(), ['package', 'version']);
  for (const response of [{ ok: false, status: 503 }, { ok: true, json: async () => ({ results: [] }) }, { ok: true, json: async () => ({ results: [{ vulns: 'invalid' }] }) }]) await assert.rejects(queryAdvisories(packages, async () => response));
  await assert.rejects(queryAdvisories(packages, async () => ({ ok: true, json: async () => ({ results: [{ next_page_token: 'loop' }] }) })));
});

test('advisory HTTP success cannot hide per-query errors unknown fields or mixed pagination identities', async () => {
  const packages = [{ ecosystem: 'npm', name: 'example', version: '1.0.0' }, { ecosystem: 'Maven', name: 'example:other', version: '2.0.0' }];
  for (const body of [{ error: 'Synthetic upstream error', results: [{}, {}] }, { results: [{ error: 'Synthetic per-query failure' }, {}] }, { results: [{ status: 'unknown' }, {}] }]) await assert.rejects(queryAdvisories(packages, async () => ({ ok: true, json: async () => body })));
  const bodies = [];
  const result = await queryAdvisories(packages, async (_url, request) => {
    const body = JSON.parse(request.body); bodies.push(body);
    return { ok: true, json: async () => ({ results: bodies.length === 1 ? [{ next_page_token: 'synthetic-next' }, { vulns: [{ id: 'GHSA-abcd-efgh-1234' }] }] : [{ vulns: [{ id: 'GHSA-abcd-efgh-5678' }] }] }) };
  });
  assert.equal(bodies[1].queries.length, 1); assert.equal(bodies[1].queries[0].package.name, 'example');
  assert.deepEqual(result.map(row => [row.ecosystem, row.name, row.id]), [['Maven', 'example:other', 'GHSA-abcd-efgh-1234'], ['npm', 'example', 'GHSA-abcd-efgh-5678']]);
});

test('SAST requires complete source coverage and binds exceptions to the exact rule and current file bytes', async () => {
  const { reviewSast } = await import('../scripts/security-policy.mjs');
  const files = new Map([['services/example.ts', hash('synthetic source')], ['apps/Main.kt', hash('synthetic Kotlin')]]);
  const finding = { check_id: 'synthetic.rule', path: 'services/example.ts', start: { line: 10 }, extra: { severity: 'WARNING', metadata: { confidence: 'HIGH' }, message: 'SYNTHETIC_PRIVATE_CODE' } };
  const report = { errors: [], paths: { scanned: [...files.keys()] }, results: [finding] };
  const row = { kind: 'sast', rule: finding.check_id, file: finding.path, sourceSha256: files.get(finding.path), reason: 'Synthetic exact source review', expires: '2027-01-01' };
  assert.equal(reviewSast(report, files, policy(row), now).accepted, 1);
  const changed = new Map(files); changed.set(finding.path, hash('new source')); assert.equal(reviewSast(report, changed, policy(row), now).findings.length, 1);
  assert.equal(reviewSast({ ...report, results: [{ ...finding, check_id: 'another.rule' }] }, files, policy(row), now).findings.length, 1);
  assert.ok(!JSON.stringify(reviewSast(report, files, policy(), now)).includes('SYNTHETIC_PRIVATE_CODE'));
  for (const invalid of [{ ...report, errors: [{ type: 'ParseError' }] }, { ...report, paths: { scanned: ['services/example.ts'] } }, { ...report, results: [{ ...finding, path: '../outside' }] }]) assert.throws(() => reviewSast(invalid, files, policy(), now));
});

test('SAST blocks high-confidence findings and unclassified errors while retaining lower-confidence audit counts', async () => {
  const { reviewSast } = await import('../scripts/security-policy.mjs');
  const files = new Map([['services/example.ts', hash('synthetic source')]]);
  const finding = (severity, confidence) => ({ check_id: 'synthetic.rule', path: 'services/example.ts', start: { line: 1 }, extra: { severity, metadata: { confidence } } });
  const review = (...results) => reviewSast({ errors: [], paths: { scanned: [...files.keys()] }, results }, files, policy(), now);
  for (const severity of ['ERROR', 'WARNING']) assert.equal(review(finding(severity, 'HIGH')).findings.length, 1);
  for (const confidence of [undefined, 'unknown']) assert.equal(review(finding('ERROR', confidence)).findings.length, 1);
  const audit = review(finding('ERROR', 'LOW'), finding('WARNING', 'MEDIUM'), finding('INFO', 'HIGH'));
  assert.equal(audit.findings.length, 0); assert.equal(audit.nonBlocking, 3);
  assert.equal(review(finding('ERROR', 'HIGH')).nonBlocking, 0);
});
