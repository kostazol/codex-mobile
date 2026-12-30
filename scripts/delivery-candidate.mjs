import { mkdir, readFile, readdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { isBridgeReleaseTag } from './delivery-bridge.mjs';
import { compareVersion, readBridgeQualificationReceipt } from './delivery-bridge-compatibility.mjs';
import { git, hash, stable } from './impact-util.mjs';
import { impactDirectory } from './impact-proof.mjs';
import { assertReleasePath } from './release-paths.mjs';

const releaseDocs = new Set([
  'README.md', 'README.ru.md', 'docs/handoff.md', 'docs/install-with-agent.md',
  'docs/wiki/Quick-Start.md', 'docs/wiki/Push-Notifications.md',
]);
const protectedPath = (root, file) => assertReleasePath(file, [path.join(root, '.local/bff')]);
const candidateFolder = root => path.join(root, impactDirectory, 'candidates');

export function requireRetainTargets(targets) {
  if (!Array.isArray(targets) || !targets.length || new Set(targets).size !== targets.length ||
      targets.some(target => !['apk', 'bridge', 'macos'].includes(target))) {
    throw Error('Specify the artifact targets with --targets apk,bridge,macos or a subset');
  }
}

function candidateFile(root, tag) {
  if (!isBridgeReleaseTag(tag)) throw Error('Provide a valid release tag');
  return path.join(candidateFolder(root), tag + '.json');
}

export async function retainedTags(root) {
  const folder = candidateFolder(root);
  await protectedPath(root, folder);
  try {
    const files = await readdir(folder);
    return files.filter(file => file.endsWith('.json')).map(file => file.slice(0, -5))
      .filter(isBridgeReleaseTag).sort((a, b) => compareVersion(b.slice(1), a.slice(1)));
  } catch (error) {
    if (error.code === 'ENOENT') return [];
    throw error;
  }
}

// Only release links and the local handoff can follow the build. Some other
// Markdown files (e.g. the Windows installer guide) are themselves packaged.
export function verifyReleaseAncestry(root, source, head, repositoryGit = git) {
  if (![source, head].every(value => /^[a-f0-9]{40}$/.test(value))) throw Error('Invalid candidate commit');
  if (source === head) return;
  repositoryGit(root, ['merge-base', '--is-ancestor', source, head]);
  const changed = repositoryGit(root, ['diff', '--name-only', '--no-renames', '-z', source, head, '--']);
  if (changed.split('\0').some(file => file && !releaseDocs.has(file))) {
    throw Error('Changes since the retained build exceed the release documentation allowlist');
  }
}

export async function readCandidate(root, tag) {
  const file = candidateFile(root, tag);
  await protectedPath(root, file);
  let bytes;
  try { bytes = await readFile(file); }
  catch (error) { if (error.code === 'ENOENT') return null; throw error; }
  const { candidate, sha256 } = JSON.parse(bytes);
  if (candidate?.schema !== 1 || candidate.tag !== tag || hash(stable(candidate)) !== sha256) {
    throw Error('Retained release record changed');
  }
  requireRetainTargets(candidate.targets);
  return candidate;
}

export function admittedBuild(admission) {
  const entry = admission.proofs.find(item => item.stage === 'apk-build');
  if (!entry && !admission.distribution) return null;
  const build = { executionId: entry?.reference?.id, apkSha256: entry?.collection?.distribution?.sha256,
    testsSha256: entry?.collection?.testsSha256 };
  if (!Object.values(build).every(value => /^[a-f0-9]{64}$/.test(value)) ||
      (admission.distribution && admission.distribution.sha256 !== build.apkSha256)) {
    throw Error('Cannot retain an incomplete APK pair');
  }
  return build;
}

// A retained build is private local evidence. It never opens a publication
// request and cannot replace another set of bytes under the same tag.
export async function saveCandidate(root, candidate) {
  const file = candidateFile(root, candidate.tag);
  const bytes = stable({ candidate, sha256: hash(stable(candidate)) });
  await protectedPath(root, file);
  await mkdir(path.dirname(file), { recursive: true });
  try { await writeFile(file, bytes, { flag: 'wx' }); }
  catch (error) {
    if (error.code !== 'EEXIST') throw error;
    await protectedPath(root, file);
    if (await readFile(file, 'utf8') !== bytes) throw Error('This tag already has a different retained build');
  }
  return { retained: true, tag: candidate.tag, source: candidate.source, targets: candidate.targets };
}

export async function qualificationFiles(root, activation, acceptance) {
  if (!activation && !acceptance) return null;
  if (!activation || !acceptance) throw Error('Provide both Bridge qualification receipts');
  const result = {};
  for (const [key, name] of Object.entries({ activation, acceptance })) {
    const file = path.resolve(root, name);
    const { sha256 } = await readBridgeQualificationReceipt(root, file);
    result[key] = { file: path.relative(root, file).split(path.sep).join('/'), sha256 };
  }
  return result;
}

/** Before building a new candidate, catch local collisions before any long test run. */
export async function preflightRelease(root, { targets, tag }, {
  repositoryGit = git, localAppData = process.platform === 'win32' ? process.env.LOCALAPPDATA : undefined,
} = {}) {
  requireRetainTargets(targets);
  if (!isBridgeReleaseTag(tag)) throw Error('Provide the proposed --tag before building');
  if (await readCandidate(root, tag)) throw Error('Already retained. Use deliver prepare with this tag instead of rebuilding');
  if (repositoryGit(root, ['tag', '--list', tag]).trim()) throw Error('This release tag already exists locally');
  const version = tag.slice(1);
  if (targets.includes('bridge') && localAppData) {
    const file = path.join(localAppData, 'CodexMobile/Windows/app/bridge-release.version');
    const installed = await readFile(file, 'utf8').catch(error => {
      if (error.code === 'ENOENT') return null;
      throw error;
    });
    if (installed !== null) {
      const current = installed.trim();
      if (!isBridgeReleaseTag('v' + current)) throw Error('Invalid installed Bridge version');
      if (compareVersion(version, current) <= 0) {
        throw Error('Bridge ' + current + ' is installed. Reuse its exact Setup or choose a newer version before validation');
      }
    }
  }
  if (targets.includes('macos') && version.includes('-')) throw Error('macOS requires a numeric release version');
  if (targets.includes('apk')) {
    const gradle = await readFile(path.join(root, 'apps/android/app/build.gradle.kts'), 'utf8');
    const name = /^\s*versionName = "([0-9.]+)"\s*$/m.exec(gradle)?.[1];
    const code = Number(/^\s*versionCode = (\d+)\s*$/m.exec(gradle)?.[1]);
    if (name !== version.split('-')[0] || !Number.isSafeInteger(code)) throw Error('APK version differs from the proposed tag');
    const baseline = await readFile(path.join(root, impactDirectory, 'published-baseline.json'), 'utf8')
      .catch(error => { if (error.code === 'ENOENT') return readFile(path.join(root, 'contracts/validation-baseline.json'), 'utf8'); throw error; });
    const priorCode = JSON.parse(baseline).versionCode;
    if (!Number.isSafeInteger(priorCode) || code <= priorCode) throw Error('New APK bytes require a greater versionCode before validation');
  }
  return { tag, targets, availableLocally: true };
}
