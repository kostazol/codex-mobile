import { createHash } from 'node:crypto';
import { readFile, realpath, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { root } from './bootstrap.mjs';

const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const profileKeys = ['widthPx', 'heightPx', 'density', 'fontScale', 'android', 'locale', 'theme', 'ime'];
const liveRows = new Set(['M04', 'M06', 'P01', 'Q02', 'Q07', 'Q08', 'Q09']);

/** Completeness/integrity gate, never an automatic judgment of visual similarity. */
export async function inspectComposerAcceptance(record, apkPath, base = root, now = new Date()) {
  const problems = [];
  const reject = message => problems.push(message);
  const baseReal = await realpath(base);
  const inside = async relative => {
    if (typeof relative !== 'string' || !relative || path.isAbsolute(relative)) throw new Error('Expected a project-relative evidence path');
    const resolved = await realpath(path.resolve(baseReal, relative));
    const part = path.relative(baseReal, resolved);
    if (part.startsWith('..') || path.isAbsolute(part)) throw new Error('Evidence path escapes project');
    return resolved;
  };
  const evidence = async (ref, label) => {
    try {
      if (!ref || !/^[a-f0-9]{64}$/.test(ref.sha256)) throw new Error('Missing evidence/hash');
      const file = await inside(ref.path);
      const sha256 = hash(await readFile(file));
      if (sha256 !== ref.sha256) throw new Error('Evidence changed after review');
      return { file, sha256 };
    } catch (error) { reject(`${label}: ${error.message}`); return null; }
  };
  const manifestBytes = await readFile(path.join(baseReal, 'docs/reference/chatgpt-android.json'));
  const manifest = JSON.parse(manifestBytes);
  const matrix = await readFile(path.join(baseReal, 'docs/reference/composer-state-matrix.md'), 'utf8');
  const required = [...matrix.matchAll(/^\| ([A-Z]\d{2}) \|/gm)].map(match => match[1]);
  if (record?.schema !== 1) reject('Unsupported acceptance record schema');
  if (!required.length) reject('Reference matrix contains no required states');
  if (record?.reference?.manifestSha256 !== hash(manifestBytes)) reject('Reference manifest changed or is not pinned');
  if (record?.reference?.versionName !== manifest.versionName) reject('Original package version does not match the pinned manifest');
  const checked = Date.parse(record?.upstreamCheck?.checkedAt);
  if (!Number.isFinite(checked) || checked > now.getTime() || now.getTime() - checked > 7 * 86400000) reject('Upstream check is absent, future-dated or older than seven days');
  if (record?.upstreamCheck?.versionName !== manifest.versionName || record?.upstreamCheck?.result !== 'confirmed') reject('Current upstream version is not confirmed against this reference');
  if (record?.upstreamCheck?.versionPage !== manifest.versionPage) reject('Required version-page provenance is missing');
  await evidence(record?.reference?.sourceTrace, 'APK component/action trace');
  const apkSha256 = hash(await readFile(await inside(apkPath)));
  if (record?.candidate?.apkSha256 !== apkSha256) reject('Candidate APK changed or is not pinned');
  await evidence(record?.candidate?.functionalTests, 'Candidate regression/upgrade results');
  if (record?.candidate?.functionalPassed !== true || record?.candidate?.upgradePassed !== true) reject('Functional and signed-upgrade checks must both pass');
  const originalProfile = record?.reference?.profile;
  const candidateProfile = record?.candidate?.profile;
  for (const key of profileKeys) {
    const value = originalProfile?.[key];
    if (value === null || value === undefined || value === '' || value === 'unknown') reject(`Original profile ${key} is unknown`);
    else if (candidateProfile?.[key] !== value) reject(`Candidate profile ${key} differs from original`);
  }
  for (const key of ['widthPx', 'heightPx', 'density', 'fontScale']) {
    if (typeof originalProfile?.[key] !== 'number' || !Number.isFinite(originalProfile[key]) || originalProfile[key] <= 0) reject(`Invalid numeric profile ${key}`);
  }
  const states = Array.isArray(record?.states) ? record.states : [];
  for (const item of states) if (!required.includes(item.id)) reject(`Unrecognized matrix row ${item.id}`);
  for (const id of required) {
    const matching = states.filter(item => item.id === id);
    if (matching.length !== 1) { reject(`${id}: expected exactly one result`); continue; }
    const state = matching[0];
    if (state.status !== 'MATCH' && state.status !== 'N/A') { reject(`${id}: ${state.status || 'UNKNOWN'}`); continue; }
    await evidence(state.originalTrace, `${id} original interaction trace`);
    if (state.status === 'N/A') {
      if (typeof state.observedAbsence !== 'string' || state.observedAbsence.trim().length < 20) reject(`${id}: N/A requires observed original absence, not an unsupported candidate feature`);
      continue;
    }
    const original = await evidence(state.originalCapture, `${id} original capture`);
    const prototype = await evidence(state.prototypeCapture, `${id} prototype capture`);
    const candidate = await evidence(state.candidateCapture, `${id} candidate capture`);
    if (original && [prototype, candidate].some(capture =>
      capture?.file === original.file || capture?.sha256 === original.sha256
    )) reject(`${id}: candidate/prototype cannot be the original capture`);
    await evidence(state.candidateTrace, `${id} candidate interaction trace`);
    await evidence(state.comparison, `${id} paired visual/interaction review`);
    if (state.visualReviewed !== true || state.interactionReviewed !== true) reject(`${id}: visual and interaction review are both required`);
    if (liveRows.has(id)) {
      await evidence(state.liveEvidence, `${id} live source evidence`);
      if (state.liveSource !== 'real-codex') reject(`${id}: mock queue/settings tests cannot establish live equivalence`);
    }
  }
  return { schema: 1, passed: problems.length === 0, checkedAt: now.toISOString(), referenceVersion: manifest.versionName,
    candidateApkSha256: apkSha256, requiredStates: required.length, problems,
    meaning: 'Validates recorded review completeness and file integrity; does not automatically judge pixels or gestures.' };
}

export async function runComposerAcceptance(args) {
  if (args.length === 2 && args[0] === '--init') {
    const bytes = await readFile(path.join(root, 'docs/reference/chatgpt-android.json'));
    const manifest = JSON.parse(bytes);
    const matrix = await readFile(path.join(root, 'docs/reference/composer-state-matrix.md'), 'utf8');
    const profile = Object.fromEntries(profileKeys.map(key => [key, null]));
    const record = { schema: 1,
      upstreamCheck: { checkedAt: null, result: 'unknown', versionName: null, versionPage: manifest.versionPage },
      reference: { manifestSha256: hash(bytes), versionName: manifest.versionName, profile, sourceTrace: null },
      candidate: { apkSha256: null, profile: { ...profile }, functionalTests: null, functionalPassed: false, upgradePassed: false },
      states: [...matrix.matchAll(/^\| ([A-Z]\d{2}) \|/gm)].map(match => ({ id: match[1], status: 'UNKNOWN', originalCapture: null,
        originalTrace: null, prototypeCapture: null, candidateCapture: null, candidateTrace: null, comparison: null,
        visualReviewed: false, interactionReviewed: false, ...(liveRows.has(match[1]) ? { liveSource: null, liveEvidence: null } : {}) })) };
    await writeFile(path.resolve(root, args[1]), JSON.stringify(record, null, 2) + '\n', { flag: 'wx' });
    return { passed: false, initialized: true, problems: ['Review initialized with UNKNOWN states; no baseline or release accepted.'] };
  }
  const allowed = new Set(['--record', '--apk', '--output']);
  const parsed = {};
  for (let i = 0; i < args.length; i += 2) {
    if (!allowed.has(args[i]) || !args[i + 1] || parsed[args[i]]) throw new Error('Use composer-acceptance --record <json> --apk <apk> --output <new-json>');
    parsed[args[i]] = args[i + 1];
  }
  if (Object.keys(parsed).length !== 3) throw new Error('Record, APK and a new output path are required');
  const record = JSON.parse(await readFile(path.resolve(root, parsed['--record']), 'utf8'));
  const result = await inspectComposerAcceptance(record, parsed['--apk']);
  // Never replace an existing review, input record or reference with a new verdict.
  await writeFile(path.resolve(root, parsed['--output']), JSON.stringify(result, null, 2) + '\n', { flag: 'wx' });
  return result;
}
