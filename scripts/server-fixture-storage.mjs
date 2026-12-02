import { createHash, randomUUID } from 'node:crypto';
import { closeSync, fstatSync, fsyncSync, lstatSync, mkdirSync, mkdtempSync, openSync, readFileSync, readdirSync, readlinkSync, realpathSync, renameSync, rmdirSync, unlinkSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { assertReleasePath } from './release-paths.mjs';

const corpusName = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const managed = '.fixture-owner.json';
const backupPrefix = 'codex-mobile-backup-';
const backupMarker = 'fixture-owner';
const retentionMs = 48 * 60 * 60 * 1000;
const ownership = new Map();

const basePath = workspace => path.resolve(workspace, '.local/server-compatibility');
const retirementPath = workspace => path.resolve(workspace, '.local/server-fixture-retirements');
const sha256 = value => createHash('sha256').update(value).digest('hex');
const digest = value => sha256(JSON.stringify(value));
const isSha256 = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const normalized = value => process.platform === 'win32' ? path.resolve(value).toLowerCase() : path.resolve(value);
const within = (base, file) => normalized(file).startsWith(normalized(base) + path.sep);

function present(file) {
  try { return lstatSync(file); }
  catch (error) { if (error.code !== 'ENOENT') throw error; return null; }
}

function canonicalDirectory(directory) {
  const info = lstatSync(directory);
  if (!info.isDirectory() || info.isSymbolicLink() || normalized(realpathSync(directory)) !== normalized(directory))
    throw Error('Fixture directories must be ordinary and canonical.');
  return info;
}

function requireCorpus(base, directory) {
  if (path.dirname(directory) !== base || !corpusName.test(path.basename(directory))) throw Error('Fixture corpus is outside its generated namespace.');
  canonicalDirectory(base);
  return canonicalDirectory(directory);
}

function requireInternalLink(corpus, file) {
  const name = readlinkSync(file).replace(/^\\\\\?\\(?=[A-Za-z]:\\)/, '');
  const target = path.resolve(path.dirname(file), name);
  if (!within(corpus, target)) throw Error('Fixture corpus contains a link outside its own tree.');
  return name;
}

function inspectCorpus(directory, requireSingleLinkFiles = false) {
  const pending = [directory];
  const files = [];
  const directories = [];
  let bytes = 0, links = 0, newest = 0, changed = 0;
  while (pending.length) {
    const folder = pending.pop();
    const parent = canonicalDirectory(folder);
    directories.push(folder);
    newest = Math.max(newest, parent.mtimeMs, parent.birthtimeMs);
    changed = Math.max(changed, parent.ctimeMs);
    for (const name of readdirSync(folder).sort()) {
      const file = path.join(folder, name);
      const info = lstatSync(file);
      newest = Math.max(newest, info.mtimeMs, info.birthtimeMs);
      changed = Math.max(changed, info.ctimeMs);
      if (info.isSymbolicLink()) { requireInternalLink(directory, file); links++; }
      else if (info.isDirectory()) { pending.push(file); continue; }
      else if (info.isFile() && (!requireSingleLinkFiles || info.nlink === 1)) bytes += info.size;
      else throw Error('Unexpected fixture filesystem entry.');
      files.push(file);
    }
  }
  return { bytes, links, newest, changed, files, directories, requireSingleLinkFiles };
}

// Unlink only exact names from a checked inventory. In particular, Windows
// recursive rm can fall back to chmod/stat after EPERM and follow a junction.
function removeCorpus(directory, inventory, lastNames = ['cases.json', managed], checkEntry) {
  const removeFile = file => {
    if (!within(directory, file)) throw Error('Fixture removal escaped its corpus.');
    canonicalDirectory(path.dirname(file));
    const info = lstatSync(file);
    if (info.isSymbolicLink()) requireInternalLink(directory, file);
    else if (!info.isFile() || (inventory.requireSingleLinkFiles && info.nlink !== 1)) throw Error('Fixture entry changed before removal.');
    checkEntry?.(file);
    unlinkSync(file);
  };
  const last = new Set(lastNames.map(name => path.join(directory, name)));
  for (const file of inventory.files) {
    if (!last.has(file)) removeFile(file);
  }
  for (const folder of inventory.directories.toReversed()) {
    canonicalDirectory(folder);
    if (folder !== directory) { checkEntry?.(folder); rmdirSync(folder); }
  }
  for (const file of last) if (present(file)) removeFile(file);
  canonicalDirectory(directory);
  checkEntry?.(directory);
  rmdirSync(directory);
}

const identity = info => `${info.dev}:${info.ino}`;
const exactIdentity = file => identity(lstatSync(file, { bigint: true }));

export async function createLegacyFixtureDirectory(workspace) {
  const base = basePath(workspace);
  await assertReleasePath(base, [path.resolve(workspace, '.local/bff')]);
  mkdirSync(base, { recursive: true, mode: 0o700 });
  canonicalDirectory(base);
  const directory = path.join(base, randomUUID());
  mkdirSync(directory, { mode: 0o700 });
  const owner = randomUUID();
  writeFileSync(path.join(directory, managed), JSON.stringify({ owner, pid: process.pid }), { flag: 'wx', mode: 0o600 });
  ownership.set(directory, { owner, identity: identity(canonicalDirectory(directory)) });
  return directory;
}

export function createLegacyFixtureBackup(directory) {
  const record = ownership.get(directory);
  if (!record || record.backup || identity(requireCorpus(path.dirname(directory), directory)) !== record.identity)
    throw Error('Only an owned fixture corpus may create one backup companion.');
  const base = path.resolve(tmpdir());
  canonicalDirectory(base);
  const backup = mkdtempSync(path.join(base, backupPrefix));
  const info = canonicalDirectory(backup);
  writeFileSync(path.join(backup, backupMarker), directory, { flag: 'wx', mode: 0o600 });
  record.backup = { path: backup, identity: identity(info) };
  return backup;
}

function requireOwnedBackup(directory, backup) {
  const base = path.resolve(tmpdir());
  if (path.dirname(backup.path) !== base || !/^codex-mobile-backup-[a-z0-9]{6}$/i.test(path.basename(backup.path)))
    throw Error('Fixture backup is outside its generated namespace.');
  canonicalDirectory(base);
  if (identity(canonicalDirectory(backup.path)) !== backup.identity) throw Error('Fixture backup identity changed.');
  const marker = path.join(backup.path, backupMarker);
  const info = lstatSync(marker);
  if (!info.isFile() || info.isSymbolicLink() || info.nlink !== 1 || info.size !== Buffer.byteLength(directory) || readFileSync(marker, 'utf8') !== directory)
    throw Error('Fixture backup ownership changed.');
}

export async function removeSuccessfulLegacyReceiptFixtures(directory) {
  const record = ownership.get(directory);
  if (!record) throw Error('Only fixtures created by this runner may be cleaned automatically.');
  await assertReleasePath(directory);
  if (identity(requireCorpus(path.dirname(directory), directory)) !== record.identity) throw Error('Fixture ownership changed.');
  const marker = path.join(directory, managed);
  const info = lstatSync(marker);
  if (!info.isFile() || info.isSymbolicLink() || info.nlink !== 1 || info.size > 1024 || JSON.parse(readFileSync(marker, 'utf8')).owner !== record.owner)
    throw Error('Fixture ownership changed.');
  if (present(path.join(directory, '.retain'))) return;
  const inventory = inspectCorpus(directory);
  try {
    const backup = record.backup;
    let backupInventory;
    if (backup) {
      requireOwnedBackup(directory, backup);
      backupInventory = inspectCorpus(backup.path, true);
    }
    removeCorpus(directory, inventory);
    if (backup) {
      requireOwnedBackup(directory, backup);
      removeCorpus(backup.path, backupInventory, [backupMarker]);
    }
  }
  catch (error) {
    if (!['EACCES', 'EBUSY', 'EPERM'].includes(error.code)) throw error;
    console.warn(`Synthetic fixture cleanup stopped on ${error.code}: ${path.basename(directory)}`);
  }
  ownership.delete(directory);
}

function knownLegacyCorpus(directory) {
  const manifest = path.join(directory, 'cases.json');
  const info = present(manifest);
  if (!info?.isFile() || info.nlink !== 1 || info.size > 1024 * 1024) return false;
  const cases = JSON.parse(readFileSync(manifest, 'utf8'));
  return cases.scope === 'fixture-host:fixture-phone' && cases.epoch === 'fixture-account' && cases.sourceId === 'fixture-source-thread'
    && cases.commands?.length === 280 && cases.branches?.length === 280;
}

function retirementEntry(directory, file) {
  const info = lstatSync(file, { bigint: true });
  const entry = { name: path.relative(directory, file), identity: identity(info) };
  if (info.isDirectory()) return { ...entry, kind: 'directory' };
  if (info.isSymbolicLink() && info.nlink === 1n)
    return { ...entry, kind: 'link', target: requireInternalLink(directory, file) };
  if (!info.isFile()) throw Error('Unexpected fixture retirement entry.');
  return { ...entry, kind: 'file', size: String(info.size), mode: String(info.mode), modified: String(info.mtimeNs), changed: String(info.ctimeNs), links: Number(info.nlink) };
}

function fileAliases(entries) {
  const counts = new Map();
  for (const entry of entries) if (entry.kind === 'file') counts.set(entry.identity, (counts.get(entry.identity) ?? 0) + 1);
  for (const entry of entries) if (entry.kind === 'file' && entry.links !== counts.get(entry.identity))
    throw Error('Fixture corpus contains a hardlink outside its own tree.');
  return counts;
}

function retirementEntries(directory, inventory) {
  const entries = [...inventory.directories, ...inventory.files].sort().map(file => retirementEntry(directory, file));
  fileAliases(entries);
  return entries;
}

function sameRetirementEntry(prior, current) {
  if (!prior || prior.identity !== current.identity || prior.kind !== current.kind) return false;
  if (current.kind === 'directory') return true;
  if (current.kind === 'link') return prior.target === current.target;
  // Removing an internal alias may update the inode's change time and link count.
  return prior.size === current.size && prior.mode === current.mode && prior.modified === current.modified
    && prior.links >= current.links && (prior.links > current.links || prior.changed === current.changed);
}

function checkRetirementRemoval(directory, entries) {
  const expected = new Map(entries.map(entry => [entry.name, entry]));
  const rootIdentity = expected.get('').identity;
  const counts = fileAliases(entries);
  return file => {
    if (exactIdentity(directory) !== rootIdentity) throw Error('Fixture retirement root changed before removal.');
    const current = retirementEntry(directory, file);
    if (!sameRetirementEntry(expected.get(current.name), current) || (current.kind === 'file' && current.links !== counts.get(current.identity)))
      throw Error('Fixture retirement entry changed before removal.');
    if (current.kind === 'file') counts.set(current.identity, current.links - 1);
  };
}

const retirementLimit = 8 * 1024 * 1024;

async function writeRetirement(workspace, base, id, planSha256, entries) {
  const folder = retirementPath(workspace), file = path.join(folder, id + '.json');
  await assertReleasePath(file, [path.resolve(workspace, '.local/bff')]);
  mkdirSync(folder, { recursive: true, mode: 0o700 });
  canonicalDirectory(folder);
  const directory = path.join(base, id);
  const bytes = Buffer.from(JSON.stringify({ schema: 1, base, id, planSha256,
    casesSha256: sha256(readFileSync(path.join(directory, 'cases.json'))), entries }));
  if (bytes.length > retirementLimit) throw Error('Fixture retirement inventory exceeds its bounds.');
  const stage = path.join(folder, `.${id}-${randomUUID()}.tmp`);
  const receipt = openSync(stage, 'wx', 0o600);
  let stageOwner, published = false;
  const ownsStage = () => {
    canonicalDirectory(folder);
    if (!stageOwner || !present(stage)) return false;
    const info = lstatSync(stage, { bigint: true });
    return info.isFile() && info.nlink === 1n && identity(info) === stageOwner;
  };
  try {
    try {
      stageOwner = identity(fstatSync(receipt, { bigint: true }));
      writeFileSync(receipt, bytes);
      fsyncSync(receipt);
    } finally { closeSync(receipt); }
    if (!ownsStage() || present(file)) throw Error('Fixture retirement journal ownership changed before publication.');
    renameSync(stage, file);
    published = true;
  } finally {
    if (!published && ownsStage()) unlinkSync(stage);
  }
  return { file, journalSha256: sha256(bytes) };
}

async function prepareFixtureResume(workspace, id) {
  if (!corpusName.test(id)) throw Error('A fixture resume requires an exact corpus UUID.');
  const base = basePath(workspace), directory = path.join(base, id), file = path.join(retirementPath(workspace), id + '.json');
  const protectedState = [path.resolve(workspace, '.local/bff')];
  await assertReleasePath(base, protectedState);
  await assertReleasePath(file, protectedState);
  canonicalDirectory(base);
  const info = present(file);
  if (!info?.isFile() || info.nlink !== 1 || info.size > retirementLimit) throw Error('Missing or unsafe fixture retirement journal.');
  const bytes = readFileSync(file), journal = JSON.parse(bytes);
  if (journal.schema !== 1 || journal.base !== base || journal.id !== id || !isSha256(journal.planSha256)
      || !isSha256(journal.casesSha256) || !Array.isArray(journal.entries)) throw Error('Invalid fixture retirement journal.');
  const original = new Map(journal.entries.map(entry => [entry.name, entry]));
  if (original.size !== journal.entries.length || original.get('')?.kind !== 'directory') throw Error('Invalid fixture retirement inventory.');
  let inventory, entries = [];
  if (present(directory)) {
    requireCorpus(base, directory);
    if (present(path.join(directory, managed)) || present(path.join(directory, '.retain')))
      throw Error('Managed or pinned fixture cannot be resumed.');
    inventory = inspectCorpus(directory);
    entries = retirementEntries(directory, inventory);
    if (entries.some(entry => !sameRetirementEntry(original.get(entry.name), entry)))
      throw Error('Fixture retirement no longer matches the reviewed corpus.');
    const cases = path.join(directory, 'cases.json');
    const markerMatches = present(cases) ? knownLegacyCorpus(directory) && sha256(readFileSync(cases)) === journal.casesSha256 : entries.length === 1;
    if (!markerMatches) throw Error('Fixture retirement ownership marker changed.');
  }
  const plan = { scope: directory, id, originalPlanSha256: journal.planSha256, journalSha256: sha256(bytes),
    contentsSha256: digest(entries), bytes: inventory?.bytes ?? 0, files: inventory?.files.length ?? 0, links: inventory?.links ?? 0,
    alreadyRemoved: !inventory };
  return { file, directory, inventory, entries, plan: { ...plan, sha256: digest(plan) } };
}

export async function planLegacyFixtureResume(workspace, id) {
  return (await prepareFixtureResume(workspace, id)).plan;
}

export async function planLegacyFixtureCleanup(workspace, now = Date.now()) {
  const base = basePath(workspace), folder = retirementPath(workspace), protectedState = [path.resolve(workspace, '.local/bff')];
  await assertReleasePath(base, protectedState);
  await assertReleasePath(folder, protectedState);
  const pending = present(folder) ? readdirSync(folder).filter(name => name.endsWith('.json') && corpusName.test(name.slice(0, -5))).sort().map(name => name.slice(0, -5)) : [];
  const selected = [];
  const preserved = { managedOrPinned: 0, recent: 0, unknownOrUnsafe: 0 };
  for (const id of present(base) ? readdirSync(base).sort() : []) {
    const directory = path.join(base, id);
    try {
      const info = requireCorpus(base, directory);
      if (present(path.join(directory, managed)) || present(path.join(directory, '.retain'))) { preserved.managedOrPinned++; continue; }
      if (pending.includes(id)) continue;
      if (Math.max(info.mtimeMs, info.birthtimeMs) >= now - retentionMs) { preserved.recent++; continue; }
      if (!knownLegacyCorpus(directory)) { preserved.unknownOrUnsafe++; continue; }
      // An ACL-only metadata touch does not restart the retention window.
      // The reviewed fingerprint still detects later metadata changes.
      const { bytes, links, newest, changed, files } = inspectCorpus(directory);
      if (newest >= now - retentionMs) { preserved.recent++; continue; }
      selected.push({ id, bytes, links, files: files.length, newest, changed, identity: exactIdentity(directory) });
    } catch { preserved.unknownOrUnsafe++; }
  }
  return { scope: base, sha256: digest({ base, selected }), bytes: selected.reduce((sum, entry) => sum + entry.bytes, 0), preserved, selected, pending };
}

function finishRetirement(file, expectedSha256) {
  canonicalDirectory(path.dirname(file));
  const info = present(file);
  if (!info?.isFile() || info.nlink !== 1 || info.size > retirementLimit || sha256(readFileSync(file)) !== expectedSha256)
    throw Error('Fixture retirement journal changed.');
  unlinkSync(file);
}

async function withCleanupLock(workspace, run) {
  const lockFile = path.resolve(workspace, '.local/validation-runner.lock');
  await assertReleasePath(lockFile);
  let lock;
  try { lock = openSync(lockFile, 'wx', 0o600); }
  catch (error) { if (error.code === 'EEXIST') throw Error('A validation runner owns the cleanup lock.'); throw error; }
  try {
    writeFileSync(lock, String(process.pid));
    return await run();
  } finally {
    closeSync(lock);
    unlinkSync(lockFile);
  }
}

export async function applyLegacyFixtureCleanup(workspace, expectedSha256, now = Date.now()) {
  if (!isSha256(expectedSha256)) throw Error('Review a fixture cleanup plan before applying its SHA-256.');
  return withCleanupLock(workspace, async () => {
    const plan = await planLegacyFixtureCleanup(workspace, now);
    if (plan.sha256 !== expectedSha256) throw Error('Fixture cleanup selection changed. Review the new plan.');
    for (const entry of plan.selected) {
      const directory = path.join(plan.scope, entry.id);
      requireCorpus(plan.scope, directory);
      if (exactIdentity(directory) !== entry.identity || present(path.join(directory, managed)) || present(path.join(directory, '.retain')) || !knownLegacyCorpus(directory))
        throw Error('Fixture identity changed before removal.');
      const inventory = inspectCorpus(directory);
      if (inventory.newest !== entry.newest || inventory.changed !== entry.changed || inventory.bytes !== entry.bytes || inventory.links !== entry.links || inventory.files.length !== entry.files)
        throw Error('Fixture contents changed before removal.');
      const entries = retirementEntries(directory, inventory);
      if (entries.find(candidate => candidate.name === '')?.identity !== entry.identity) throw Error('Fixture retirement root changed before publication.');
      const retirement = await writeRetirement(workspace, plan.scope, entry.id, plan.sha256, entries);
      removeCorpus(directory, inventory, ['cases.json'], checkRetirementRemoval(directory, entries));
      finishRetirement(retirement.file, retirement.journalSha256);
    }
    return { applied: true, sha256: plan.sha256, removed: plan.selected.length, logicalBytes: plan.bytes };
  });
}

export async function resumeLegacyFixtureCleanup(workspace, id, expectedSha256) {
  if (!isSha256(expectedSha256)) throw Error('Review a fixture resume plan before applying its SHA-256.');
  return withCleanupLock(workspace, async () => {
    const { file, directory, inventory, entries, plan } = await prepareFixtureResume(workspace, id);
    if (plan.sha256 !== expectedSha256) throw Error('Fixture resume selection changed. Review the new plan.');
    if (inventory) removeCorpus(directory, inventory, ['cases.json'], checkRetirementRemoval(directory, entries));
    finishRetirement(file, plan.journalSha256);
    return { applied: true, resumed: id, sha256: plan.sha256, removed: inventory ? 1 : 0, logicalBytes: plan.bytes };
  });
}
