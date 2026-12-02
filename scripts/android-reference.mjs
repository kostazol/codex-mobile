import { createHash } from 'node:crypto';
import { createReadStream } from 'node:fs';
import { lstat, mkdir, readFile, readdir, realpath, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { environment } from './bootstrap.mjs';

const PACKAGE_NAME = 'com.openai.chatgpt';
const BUILD_TOOLS = '36.0.0';
const compare = (a, b) => a < b ? -1 : a > b ? 1 : 0;
const hash = value => createHash('sha256').update(value).digest('hex');
const isWithin = (directory, target) => {
  const relative = path.relative(directory, target);
  return !relative || (!relative.startsWith('..' + path.sep) && relative !== '..' && !path.isAbsolute(relative));
};
function localPath(value) {
  if (typeof value !== 'string' || !value.trim() || /[\u0000-\u001f\u007f]/.test(value) || value.startsWith('--') || /^(?:[a-z][a-z0-9+.-]*:\/\/|[\\/]{2})/i.test(value)) throw new Error('Expected a local filesystem path argument.');
  return value;
}
function fileName(value) {
  return typeof value === 'string' && value.length <= 240 && !/^[.\-]/.test(value) && !/[\\/:\u0000-\u001f\u007f]/.test(value) && /\.apk$/i.test(value);
}
function fingerprint(value) {
  if (typeof value !== 'string' || !/^(?:[a-f\d]{64}|(?:[a-f\d]{2}:){31}[a-f\d]{2})$/i.test(value)) throw new Error('Invalid baseline or APK signer SHA-256 fingerprint.');
  return value.replaceAll(':', '').toLowerCase();
}
function validateBaseline(baseline) {
  if (!baseline || baseline.schema !== 1 || baseline.packageName !== PACKAGE_NAME || !Array.isArray(baseline.acceptedSignerSha256) || !baseline.acceptedSignerSha256.length || baseline.acceptedSignerSha256.length > 16 || !Array.isArray(baseline.packages) || !baseline.packages.length || baseline.packages.length > 256) throw new Error('Invalid reference baseline package, schema, trust or packages.');
  const acceptedSigners = [...new Set(baseline.acceptedSignerSha256.map(fingerprint))].sort(compare);
  const files = new Set();
  const packages = baseline.packages.map(entry => {
    if (!entry || !fileName(entry.file) || typeof entry.sha256 !== 'string' || !/^[a-f\d]{64}$/i.test(entry.sha256) || files.has(entry.file.toLowerCase())) throw new Error('Invalid or duplicate baseline package file/hash.');
    files.add(entry.file.toLowerCase());
    return {file:entry.file,sha256:entry.sha256.toLowerCase()};
  });
  if (baseline.versionCode != null && (typeof baseline.versionCode !== 'string' || !/^\d{1,20}$/.test(baseline.versionCode))) throw new Error('Invalid baseline versionCode.');
  if (baseline.versionName != null && (typeof baseline.versionName !== 'string' || !baseline.versionName || baseline.versionName.length > 256)) throw new Error('Invalid baseline versionName.');
  return {acceptedSigners,packages};
}
export function parseReferenceArguments(args) {
  const names = new Map([['--package-dir','packageDir'],['--baseline','baseline'],['--output','output']]);
  const result = {};
  for (let index = 0; index < args.length; index += 2) {
    const key = names.get(args[index]);
    if (!key || result[key] !== undefined) throw new Error(`Unknown or duplicate option: ${args[index]}`);
    result[key] = localPath(args[index + 1]);
  }
  if (Object.keys(result).length !== names.size) throw new Error('Required arguments: --package-dir DIRECTORY --baseline FILE.json --output NEW-REPORT.json');
  return result;
}
function parseSigners(output) {
  if (typeof output !== 'string') throw new Error('Missing APK signer certificate output.');
  const matches = [...output.matchAll(/^Signer #(\d+) certificate SHA-256 digest:\s*([^\r\n]+)$/gm)];
  if (!matches.length || new Set(matches.map(match => match[1])).size !== matches.length) throw new Error('Missing or duplicate APK signer certificate fingerprints.');
  return [...new Set(matches.map(match => fingerprint(match[2].trim())))].sort(compare);
}
function parseBadging(output) {
  if (typeof output !== 'string') throw new Error('Missing APK package badging.');
  const lines = output.split(/\r?\n/), packageLines = lines.filter(line => line.startsWith('package: '));
  if (packageLines.length !== 1) throw new Error('APK must expose one package identity.');
  const fields = {};
  for (const match of packageLines[0].matchAll(/([A-Za-z][A-Za-z0-9]*)='([^']*)'/g)) {
    if (Object.hasOwn(fields, match[1])) throw new Error('Duplicate APK package identity field.');
    fields[match[1]] = match[2];
  }
  if (fields.name !== PACKAGE_NAME || !/^\d{1,20}$/.test(fields.versionCode || '')) throw new Error('Wrong APK package or invalid versionCode.');
  const splitId = fields.split || null;
  if (splitId && !/^[A-Za-z0-9_.-]{1,200}$/.test(splitId)) throw new Error('Invalid APK split ID.');
  if (fields.versionName != null && fields.versionName.length > 256) throw new Error('Invalid APK versionName.');
  const values = prefix => [...new Set(lines.filter(line => line.startsWith(prefix)).flatMap(line => [...line.slice(prefix.length).matchAll(/'([^']*)'/g)].map(match => match[1])))].sort(compare);
  return {packageName:fields.name,versionCode:fields.versionCode,versionName:fields.versionName || null,splitId,abis:values('native-code:'),locales:values('locales:'),densities:values('densities:')};
}
async function defaultTools() {
  const env = await environment();
  if (!env.JAVA_HOME || !env.ANDROID_HOME) throw new Error('JDK and Android SDK are required. Run the existing bootstrap and doctor commands.');
  const windows = process.platform === 'win32';
  const java = path.join(env.JAVA_HOME, 'bin', windows ? 'java.exe' : 'java');
  const buildTools = path.join(env.ANDROID_HOME, 'build-tools', BUILD_TOOLS);
  const aapt2 = path.join(buildTools, windows ? 'aapt2.exe' : 'aapt2');
  const signer = path.join(buildTools, 'lib', 'apksigner.jar');
  for (const file of [java, aapt2, signer]) if (!(await lstat(file)).isFile()) throw new Error(`Missing pinned inspection tool: ${path.basename(file)}`);
  const execute = (executable, args, operation) => {
    const result = spawnSync(executable, args, {env,encoding:'utf8',windowsHide:true,shell:false,timeout:120000,maxBuffer:2 * 1024 * 1024});
    if (result.error || result.status !== 0) throw new Error(`${operation} failed: ${result.error?.message || String(result.stderr || result.stdout || `exit ${result.status}`).trim().slice(0, 2000)}`);
    return result.stdout;
  };
  return {
    verifySignature: apk => execute(java, ['-jar',signer,'verify','--print-certs',apk], 'APK signature verification'),
    dumpBadging: apk => execute(aapt2, ['dump','badging',apk], 'APK manifest inspection'),
  };
}
async function digest(file) {
  const result = createHash('sha256');
  for await (const bytes of createReadStream(file)) result.update(bytes);
  return result.digest('hex');
}
/** Static provenance only. Injected tool functions are for synthetic behavioral tests. */
export async function inspectAndroidReference({packageDir,baseline}, tools) {
  const trusted = validateBaseline(baseline), directory = path.resolve(localPath(packageDir));
  const directoryStat = await lstat(directory);
  if (!directoryStat.isDirectory() || directoryStat.isSymbolicLink()) throw new Error('The package input must be a local directory, not a link.');
  const entries = (await readdir(directory, {withFileTypes:true})).filter(entry => /\.apk$/i.test(entry.name)).sort((a,b) => compare(a.name,b.name));
  if (!entries.length || entries.length > 256) throw new Error('The package directory must contain 1–256 APK files.');
  if (new Set(entries.map(entry => entry.name.toLowerCase())).size !== entries.length || entries.some(entry => !fileName(entry.name) || !entry.isFile() || entry.isSymbolicLink())) throw new Error('Invalid, linked or duplicate APK package file.');
  tools ??= await defaultTools();
  const packages = [];
  for (const entry of entries) {
    const file = path.join(directory, entry.name), before = await lstat(file);
    if (!before.isFile() || before.isSymbolicLink() || !before.size) throw new Error('The APK package file must be a nonempty regular file.');
    const signerSha256 = parseSigners(await tools.verifySignature(file));
    if (signerSha256.some(value => !trusted.acceptedSigners.includes(value))) throw new Error(`APK signer is not trusted by the baseline: ${entry.name}`);
    const metadata = parseBadging(await tools.dumpBadging(file));
    const sha256 = await digest(file), after = await lstat(file);
    if (!after.isFile() || after.isSymbolicLink() || ['size','mtimeMs','ctimeMs','ino','dev'].some(key => before[key] !== after[key])) throw new Error(`APK changed during inspection: ${entry.name}`);
    packages.push({file:entry.name,sha256,size:before.size,...metadata,signerSha256});
  }
  const bases = packages.filter(entry => entry.splitId === null);
  if (bases.length !== 1 || !bases[0].versionName) throw new Error('Exactly one base APK with a versionName is required.');
  const base = bases[0], splitIds = packages.filter(entry => entry.splitId !== null).map(entry => entry.splitId);
  if (new Set(splitIds).size !== splitIds.length) throw new Error('Duplicate APK split IDs.');
  for (const entry of packages) {
    if (entry.versionCode !== base.versionCode || entry.versionName && entry.versionName !== base.versionName) throw new Error(`Inconsistent APK split version: ${entry.file}`);
    if (JSON.stringify(entry.signerSha256) !== JSON.stringify(base.signerSha256)) throw new Error(`Inconsistent APK split signer set: ${entry.file}`);
  }
  const pinned = new Map(trusted.packages.map(entry => [entry.file,entry.sha256])), current = new Map(packages.map(entry => [entry.file,entry.sha256]));
  const added = [...current.keys()].filter(file => !pinned.has(file)).sort(compare);
  const removed = [...pinned.keys()].filter(file => !current.has(file)).sort(compare);
  const modified = [...current.keys()].filter(file => pinned.has(file) && pinned.get(file) !== current.get(file)).sort(compare);
  const versionChanged = Boolean(baseline.versionCode != null && baseline.versionCode !== base.versionCode || baseline.versionName != null && baseline.versionName !== base.versionName);
  return {schema:1,inspectedAt:new Date().toISOString(),packageName:PACKAGE_NAME,versionCode:base.versionCode,versionName:base.versionName,verified:true,
    comparison:added.length || removed.length || modified.length || versionChanged ? 'changed' : 'unchanged',added,removed,modified,versionChanged,
    packages,inventorySha256:hash(JSON.stringify(packages)),runtimeObserved:false,uiEquivalence:'unverified'};
}
async function destination(file) {
  try { return await realpath(file); } catch (error) {
    if (error.code !== 'ENOENT') throw error;
    const parent = path.dirname(file);
    if (parent === file) throw error;
    return path.join(await destination(parent), path.basename(file));
  }
}
export async function runAndroidReference(args, {tools} = {}) {
  const options = parseReferenceArguments(args);
  const packageDir = await realpath(path.resolve(options.packageDir));
  const baselinePath = await realpath(path.resolve(options.baseline));
  const output = await destination(path.resolve(options.output));
  if (!/\.json$/i.test(output) || output === baselinePath || isWithin(packageDir, output)) throw new Error('Output must be a new JSON file outside the input package directory and baseline.');
  try { await lstat(output); throw new Error('Output already exists; choose a new timestamped report path.'); } catch (error) { if (error.code !== 'ENOENT') throw error; }
  const baselineStat = await lstat(baselinePath);
  if (!baselineStat.isFile() || baselineStat.size > 1024 * 1024) throw new Error('Invalid or oversized reference baseline file.');
  const baseline = JSON.parse(await readFile(baselinePath, 'utf8'));
  const report = await inspectAndroidReference({packageDir,baseline}, tools);
  await mkdir(path.dirname(output), {recursive:true});
  await writeFile(output, JSON.stringify(report,null,2) + '\n', {flag:'wx',mode:0o600});
  return report;
}
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    const report = await runAndroidReference(process.argv.slice(2));
    console.log(`Verified static package inventory: ${report.comparison}; ${report.packages.length} APKs; ${report.packageName} ${report.versionName} (${report.versionCode}). Runtime not observed; UI equivalence unverified.`);
  } catch (error) { console.error(error.message); process.exitCode = 1; }
}
