import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdtemp, mkdir, readFile, writeFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { inspectComposerAcceptance } from '../scripts/composer-acceptance.mjs';

const digest = text => createHash('sha256').update(text).digest('hex');
async function fixture(check) {
  const base = await mkdtemp(path.join(tmpdir(), 'composer-gate-'));
  try {
    await mkdir(path.join(base, 'docs/reference'), { recursive: true });
    const manifest = JSON.stringify({ versionName: 'reference-1', versionPage: 'https://reference.invalid/version' });
    await writeFile(path.join(base, 'docs/reference/chatgpt-android.json'), manifest);
    const rows = [['C01', 'Editor'], ['Q08', 'Cross-client queue'], ['M06', 'Service speed'], ['P01', 'Permissions']];
    await writeFile(path.join(base, 'docs/reference/composer-state-matrix.md'), rows.map(([id, label]) => `| ${id} | ${label} | Required |\n`).join(''));
    async function proof(name) { const content = `Synthetic gate fixture: ${name}`; await writeFile(path.join(base, name), content); return { path: name, sha256: digest(content) }; }
    const original = await proof('original.png'); const candidate = await proof('candidate.png');
    const prototype = await proof('prototype.png'); const trace = await proof('review.txt');
    await writeFile(path.join(base, 'candidate.apk'), 'candidate-1');
    const profile = { widthPx: 1080, heightPx: 2400, density: 3, fontScale: 1, android: '35', locale: 'ru', theme: 'dark', ime: 'reference-ime' };
    const record = {
      schema: 1, upstreamCheck: { checkedAt: '2026-10-29T00:00:00Z', result: 'confirmed', versionName: 'reference-1', versionPage: 'https://reference.invalid/version' },
      reference: { manifestSha256: digest(manifest), versionName: 'reference-1', profile, sourceTrace: trace },
      candidate: { apkSha256: digest('candidate-1'), profile: { ...profile }, functionalTests: trace, functionalPassed: true, upgradePassed: true },
      states: rows.map(([id]) => ({ id, status: 'MATCH', originalCapture: original, prototypeCapture: prototype, candidateCapture: candidate,
        originalTrace: trace, candidateTrace: trace, comparison: trace, visualReviewed: true, interactionReviewed: true, liveSource: 'real-codex', liveEvidence: trace }))
    };
    const inspect = () => inspectComposerAcceptance(record, 'candidate.apk', base, new Date('2026-10-29T06:00:00Z'));
    await check({ base, record, inspect });
  } finally { await rm(base, { recursive: true, force: true }); }
}

test('complete independent review is bound to the exact candidate artifact', () => fixture(async ({ base, inspect }) => {
  assert.equal((await inspect()).passed, true);
  await writeFile(path.join(base, 'candidate.apk'), 'candidate-2');
  assert.ok((await inspect()).problems.includes('Candidate APK changed or is not pinned'));
}));
test('candidate-only screenshots, unknown original states and missing rows cannot pass', () => fixture(async ({ record, inspect }) => {
  record.states[0].originalCapture = record.states[0].candidateCapture;
  assert.ok((await inspect()).problems.some(p => p.includes('cannot be the original capture')));
  record.states[0].status = 'UNKNOWN'; record.states.splice(1, 1);
  const result = await inspect();
  assert.equal(result.passed, false);
  assert.ok(result.problems.includes('C01: UNKNOWN'));
  assert.ok(result.problems.includes('Q08: expected exactly one result'));
}));
test('renaming candidate or prototype capture bytes cannot create original evidence', () => fixture(async ({ base, record, inspect }) => {
  const state = record.states[0];
  for (const capture of [state.candidateCapture, state.prototypeCapture]) {
    const renamed = `copy-${capture.path}`;
    await writeFile(path.join(base, renamed), await readFile(path.join(base, capture.path)));
    state.originalCapture = { ...capture, path: renamed };
    assert.deepEqual((await inspect()).problems, ['C01: candidate/prototype cannot be the original capture']);
  }
}));
test('matching APK and green synthetic tests do not prove profile or shared queue parity', () => fixture(async ({ record, inspect }) => {
  record.candidate.profile.fontScale = 1.3;
  record.states[1].liveSource = 'mock';
  const result = await inspect();
  assert.ok(result.problems.includes('Candidate profile fontScale differs from original'));
  assert.ok(result.problems.some(p => p.includes('mock queue/settings')));
}));
test('service speed and permissions require live execution evidence even with a matched UI review', () => fixture(async ({ record, inspect }) => {
  for (const state of record.states.filter(row => row.id === 'M06' || row.id === 'P01')) {
    state.liveSource = 'mock';
    state.liveEvidence = null;
  }
  const result = await inspect();
  assert.equal(result.passed, false);
  for (const id of ['M06', 'P01']) {
    assert.ok(result.problems.some(problem => problem.startsWith(`${id} live source evidence:`)));
    assert.ok(result.problems.some(problem => problem.startsWith(`${id}: mock queue/settings`)));
  }
}));
test('stale upstream check and changed proof invalidate prior acceptance', () => fixture(async ({ base, record, inspect }) => {
  record.upstreamCheck.checkedAt = '2026-10-01T00:00:00Z';
  await writeFile(path.join(base, 'original.png'), 'changed original');
  const result = await inspect();
  assert.ok(result.problems.some(p => p.includes('older than seven days')));
  assert.ok(result.problems.some(p => p.includes('Evidence changed after review')));
}));
test('missing profile, unobserved N/A and duplicate row are rejected', () => fixture(async ({ record, inspect }) => {
  record.reference.profile.density = null;
  record.states[0].status = 'N/A';
  record.states.push({ ...record.states[1] });
  const result = await inspect();
  assert.ok(result.problems.includes('Original profile density is unknown'));
  assert.ok(result.problems.some(p => p.includes('N/A requires observed original absence')));
  assert.ok(result.problems.includes('Q08: expected exactly one result'));
}));
