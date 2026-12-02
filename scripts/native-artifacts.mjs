import { readFile, writeFile, mkdir, mkdtemp, copyFile, lstat, rename } from 'node:fs/promises';
import { constants } from 'node:fs';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { environment, root, win, digest } from './bootstrap.mjs';
import { nativeArtifactTools } from './native-artifact-tools.mjs';
import { createOwnedScratchTree } from './owned-scratch-tree.mjs';
import { assertReleasePath } from './release-paths.mjs';

const dexName = /^classes(?:[2-9]|[1-9][0-9]+)?\.dex$/;
const methodRule = /^[HSP]*(L[^;\s]+;)->([^()\s]+)(\([^\s]*\)[^\s]+)$/;
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const requireThat = (condition, message) => { if (!condition) throw Error(message); };
const sorted = values => [...values].sort();
const absent = error => { if (error.code === 'ENOENT') return null; throw error; };
export function coveredMethod(rule) {
  const match = methodRule.exec(rule);
  return match ? { holder: match[1], name: match[2], signature: match[3], descriptor: match[1] + '->' + match[2] + match[3] } : null;
}

/** Store an ordinary snapshot shared by inspections in the same evidence directory. */
export async function retainNativeArtifactMapping(mapping, expectedSha256, outputDirectory) {
  requireThat(/^[a-f0-9]{64}$/.test(expectedSha256), 'Invalid native mapping digest');
  const parent = path.resolve(outputDirectory, 'mappings');
  const snapshot = path.join(parent, expectedSha256);
  const saved = path.join(snapshot, 'mapping.txt');
  const protectedDirectories = [path.join(root, '.local/bff')];
  const verify = async file => {
    await assertReleasePath(file, protectedDirectories);
    requireThat((await lstat(file)).isFile() && await digest(file) === expectedSha256, 'Native mapping snapshot differs from its digest');
  };

  await assertReleasePath(saved, protectedDirectories);
  if (!await lstat(snapshot).catch(absent)) {
    const staging = await createOwnedScratchTree(parent, 'mapping-', protectedDirectories);
    let published = false;
    try {
      const file = path.join(staging.directory, 'mapping.txt');
      await copyFile(mapping, file, constants.COPYFILE_EXCL);
      await verify(file);
      await assertReleasePath(saved, protectedDirectories);
      if (!await lstat(snapshot).catch(absent)) {
        try {
          // Publishing a complete nonempty directory avoids exposing a partial
          // file or replacing a snapshot another inspector just published.
          await rename(staging.directory, snapshot);
          published = true;
        } catch (error) {
          if (!await lstat(snapshot).catch(absent)) throw error;
        }
      }
    } finally {
      if (!published) await staging.dispose();
    }
  }
  await verify(saved);
  requireThat(await digest(mapping) === expectedSha256, 'A native artifact input changed during inspection');
  return saved;
}

export function parseNativeArtifact(output) {
  const entries = [], profileDex = [], markers = [], summaries = [];
  const decode = value => { const bytes = Buffer.from(value, 'base64'); requireThat(bytes.toString('base64') === value, 'Invalid native inspection encoding'); return bytes.toString('utf8'); };
  const integer = value => { requireThat(/^(?:0|[1-9][0-9]*)$/.test(value) && Number.isSafeInteger(Number(value)), 'Invalid native inspection count'); return Number(value); };
  for (const line of output.trim().split(/\r?\n/)) {
    const fields = line.split('\t');
    if (fields[0] === 'ENTRY' && fields.length === 4) {
      const name = decode(fields[1]);
      requireThat((dexName.test(name) || name === 'resources.arsc' || name.startsWith('res/') || name.startsWith('assets/')) && !name.includes('..') && !/[\x00-\x1f\\]/.test(name) && /^[a-f0-9]{64}$/.test(fields[2]), 'Invalid inspected APK entry');
      entries.push({ name, sha256: fields[2], bytes: integer(fields[3]) });
    } else if (fields[0] === 'PROFILE_DEX' && fields.length === 3) {
      const name = decode(fields[1]), checksum = integer(fields[2]);
      requireThat(dexName.test(name) && checksum <= 0xffffffff, 'Invalid profile DEX binding'); profileDex.push({ name, checksum });
    } else if (fields[0] === 'MARKER' && fields.length === 2) {
      const marker = decode(fields[1]); requireThat(/^~~(?:D8|R8)\{/.test(marker), 'Invalid compiler marker');
      const metadata = JSON.parse(marker.slice(4));
      requireThat(metadata && typeof metadata === 'object' && !Array.isArray(metadata) && typeof metadata.version === 'string', 'Invalid compiler metadata');
      markers.push({ compiler: marker.slice(2, 4), metadata });
    } else if (fields[0] === 'OK' && fields.length === 3) summaries.push({ profileDex: integer(fields[1]), apkDex: integer(fields[2]) });
    else throw Error('Unknown or incomplete native inspection output');
  }
  requireThat(summaries.length === 1 && markers.length === 1 && entries.some(row => row.name === 'resources.arsc') && entries.some(row => row.name === 'assets/dexopt/baseline.prof') && new Set(entries.map(row => row.name)).size === entries.length && profileDex.length > 0 && new Set(profileDex.map(row => row.name)).size === profileDex.length && profileDex.every(row => entries.some(entry => entry.name === row.name)) && summaries[0].profileDex === profileDex.length && summaries[0].apkDex === entries.filter(row => dexName.test(row.name)).length, 'Incomplete native profile/DEX inspection');
  return { entries: entries.sort((a, b) => a.name < b.name ? -1 : a.name > b.name ? 1 : 0), profileDex, markers };
}
export function resolveProfileAnchors(baseline, selectors) {
  requireThat(Array.isArray(selectors) && selectors.length === 3 && new Set(selectors.map(row => row.id)).size === selectors.length && ['startup', 'history', 'message'].every(id => selectors.some(row => row.id === id)), 'Explicit startup and renderer anchors are required');
  const methods = [...new Set(baseline.split(/\r?\n/).filter(line => line && !line.startsWith('#')))].map(coveredMethod).filter(Boolean);
  return selectors.map(selector => {
    requireThat(/^Ldev\/codex\/mobile\/[A-Za-z0-9_$]+;$/.test(selector.holder) && /^[A-Za-z_][A-Za-z0-9_]*$/.test(selector.method), 'Unsafe application anchor');
    const matches = methods.filter(row => row.holder === selector.holder && (row.name === selector.method || row.name.startsWith(selector.method + '-') && !row.name.includes('$')));
    const descriptors = [...new Set(matches.map(row => row.descriptor))];
    requireThat(descriptors.length === 1, `Missing or ambiguous generated application anchor: ${selector.id}`);
    return { id: selector.id, ...matches[0] };
  });
}
export function requireGeneratedSourceProfiles(baseline, startup, kotlinModuleName) {
  requireThat(typeof kotlinModuleName === 'string' && /^[A-Za-z][A-Za-z0-9_]*$/.test(kotlinModuleName), 'Missing main Kotlin module identity');
  const rules = text => text.split(/\r?\n/).filter(line => line && !line.startsWith('#'));
  const baselineRules = rules(baseline), startupRules = rules(startup);
  requireThat(baselineRules.length > 0 && startupRules.length > 0 && startupRules.every(line => baselineRules.includes(line)), 'Generated startup profile is missing or differs from the baseline union');
  for (const line of [...baselineRules, ...startupRules]) {
    requireThat(/^[HSP]*Ldev\/codex\/mobile\//.test(line) && !line.includes('Ldev/codex/mobile/performance/') && !/[\x00*\s]/.test(line), 'Generated source profile contains unrelated or malformed rules');
    const module = /->write\$Self\$([^;(]+)\(/.exec(line)?.[1]; requireThat(!module || module === kotlinModuleName, 'Generated profile serializer module differs from main compilation');
  }
  requireThat(startupRules.some(line => /^[HSP]*Ldev\/codex\/mobile\/MainActivity;->onCreate\(/.test(line)), 'Generated startup profile lacks the real application entry point');
}
export function inspectCompiler(marker, expectedCompiler, policy, mapping) {
  const info = marker?.metadata;
  requireThat(['R8', 'D8'].includes(expectedCompiler) && marker?.compiler === expectedCompiler && info?.backend === 'dex' && info['compilation-mode'] === 'release' && info.version === policy.compilerVersion && info['min-api'] === policy.minimumApi, 'Actual compiled artifact differs from the required compiler role');
  if (expectedCompiler === 'D8') { requireThat(!mapping && !Object.hasOwn(info, 'pg-map-id'), 'Unoptimized control cannot use an R8 mapping'); return { compiler: 'D8', version: info.version }; }
  const header = name => { const matches = [...mapping.matchAll(new RegExp(`^# ${name}: ([^\\r\\n]+)$`, 'gm'))]; requireThat(matches.length === 1, `Missing or duplicated R8 mapping header: ${name}`); return matches[0][1]; };
  requireThat(info['r8-mode'] === 'full' && /^[a-f0-9]{64}$/.test(info['pg-map-id']) && header('compiler') === 'R8' && header('compiler_version') === info.version && header('pg_map_id') === info['pg-map-id'] && header('pg_map_hash') === 'SHA-256 ' + info['pg-map-id'], 'R8 marker and mapping do not belong to the same full-mode build');
  return { compiler: 'R8', version: info.version, mappingId: info['pg-map-id'] };
}
export function requireOptimizedConfiguration(configuration) {
  requireThat(typeof configuration === 'string' && configuration.length > 0 && !/^\s*-(?:dontoptimize|dontobfuscate|dontshrink)(?:\s|$)/m.test(configuration), 'Compiled R8 configuration globally disables required optimization');
}
export function inlinePositionQueries(rawRules, mapping, anchors) {
  const covered = new Map();
  for (const rule of rawRules.split(/\r?\n/)) { const method = coveredMethod(rule); if (method) { const key = method.holder + '->' + method.name; covered.set(key, [...(covered.get(key) ?? []), rule]); } }
  const wanted = new Map(anchors.map(anchor => [anchor.holder.slice(1, -1).replaceAll('/', '.') + '.' + anchor.name, anchor]));
  const queries = new Map(); let holder;
  for (const line of mapping.split(/\r?\n/)) {
    const header = /^(\S+) -> (\S+):$/.exec(line); if (header) { holder = { original: header[1], residual: header[2] }; continue; }
    // Select only candidate positions. Official Retrace, not this text selector,
    // resolves originals, inline chains, residual signatures and overloads.
    const row = /^\s+(\d+):(\d+):\S+ (\S+)\([^)]*\)(?::[0-9:]+)? -> (\S+)$/.exec(line); if (!row || !holder) continue;
    const original = row[3].includes('.') ? row[3] : holder.original + '.' + row[3], anchor = wanted.get(original);
    if (!anchor) continue;
    const position = Number(row[1]); requireThat(Number.isSafeInteger(position) && position >= 0 && position <= 2147483647 && Number(row[2]) >= position, 'Invalid inline candidate position');
    const key = 'L' + holder.residual.replaceAll('.', '/') + ';->' + row[4];
    for (const rule of covered.get(key) ?? []) { const query = { id: anchor.id, rule, position }; queries.set(`${query.id}\t${rule}\t${position}`, query); }
  }
  requireThat(queries.size <= 50000 && anchors.every(anchor => [...queries.values()].some(query => query.id === anchor.id)), 'A renderer/startup anchor has no covered residual method/position');
  return [...queries.values()];
}
export function inspectRetracedAnchors(output, summary, queries, anchors) {
  const native = /^QUERIES\t([0-9]+)\r?\nAPP_ORIGINS\t([0-9]+)\r?\n?$/.exec(summary);
  requireThat(native && Number(native[1]) === queries.length, 'Incomplete official retrace summary');
  const lines = output.trim() ? output.trim().split(/\r?\n/) : [];
  requireThat(Number(native[2]) === lines.length && new Set(lines).size === lines.length, 'Incomplete or duplicated retraced origins');
  const evidence = new Map();
  for (const line of lines) {
    const fields = line.split('\t');
    requireThat(fields.length === 4 && queries.some(row => row.id === fields[0] && row.rule === fields[2] && String(row.position) === fields[3]), 'Retraced origin is not bound to a queried covered method');
    const anchor = anchors.find(row => row.id === fields[0]);
    if (fields[1] === anchor.descriptor && !evidence.has(anchor.id)) evidence.set(anchor.id, { id: anchor.id, originalDescriptor: fields[1], residualRule: fields[2], position: Number(fields[3]) });
  }
  requireThat(anchors.every(anchor => evidence.has(anchor.id)), 'Official retrace did not confirm every exact startup/renderer anchor');
  return anchors.map(anchor => evidence.get(anchor.id));
}
export function requireEquivalentNativeRuntime(candidate, target) {
  const runtime = report => report.entries.filter(row => !['assets/dexopt/baseline.prof', 'assets/dexopt/baseline.profm'].includes(row.name));
  requireThat(JSON.stringify(runtime(candidate)) === JSON.stringify(runtime(target)) && candidate.canonicalRulesSha256 === target.canonicalRulesSha256, 'Measured target differs from shipping code/resources/profile');
  return true;
}
export async function readNativeArtifactConfiguration(mapping, retained) {
  const file = retained?.file ?? path.join(path.dirname(mapping), 'configuration.txt');
  const text = await readFile(file, 'utf8');
  requireOptimizedConfiguration(text);
  const sha256 = sha(text);
  if (retained) requireThat(sha256 === retained.sha256, 'Retained compiled configuration differs from its digest');
  return { file, sha256 };
}

export async function inspectNativeArtifact(apk, { expectedCompiler, mapping, configuration, outputDirectory, env } = {}) {
  env ??= await environment(); env = { ...env };
  for (const key of Object.keys(env)) if (/^(?:JAVA_TOOL_OPTIONS|_JAVA_OPTIONS|JDK_JAVA_OPTIONS|CLASSPATH)$/i.test(key)) delete env[key];
  const tools = await nativeArtifactTools(env), baselineFile = path.join(root, 'apps/android/app/src/main/baseline-prof.txt');
  const startupFile = path.join(root, 'apps/android/app/src/main/startup-prof.txt'), startup = await readFile(startupFile, 'utf8');
  const baseline = await readFile(baselineFile, 'utf8'), anchors = resolveProfileAnchors(baseline, tools.policy.anchors);
  requireGeneratedSourceProfiles(baseline, startup, tools.kotlinModuleName);
  const inspectorFile = fileURLToPath(import.meta.url), selectorFile = path.join(root, 'scripts/verified-gradle-jar.mjs');
  await mkdir(outputDirectory, { recursive: true }); const directory = await mkdtemp(path.join(outputDirectory, 'artifact-'));
  const java = path.join(env.JAVA_HOME, 'bin', win ? 'java.exe' : 'java');
  const decoder = path.join(root, 'scripts/java/InspectNativePerformance.java'), retracer = path.join(root, 'scripts/java/RetraceProfilePositions.java');
  const inputHashes = { apkSha256: await digest(apk), baselineSha256: sha(baseline), startupSha256: sha(startup), inspectorSha256: await digest(inspectorFile), jarSelectorSha256: await digest(selectorFile), decoderSha256: await digest(decoder), retracerSha256: await digest(retracer), mappingSha256: mapping ? await digest(mapping) : null };
  const execute = (args, stage) => {
    const result = spawnSync(java, ['-Xmx512m', ...args], { env, input: '', encoding: 'utf8', windowsHide: true, timeout: 120000, maxBuffer: 16 * 1024 * 1024 });
    requireThat(result.status === 0 && !result.error && !result.stderr?.trim(), `Official native artifact tool failed during ${stage} (exit ${result.status}, ${result.error?.code ?? result.signal ?? 'no transport error'}); no artifact acceptance was recorded`);
    return result.stdout;
  };
  const rulesFile = path.join(directory, 'raw-rules.txt');
  const native = execute(['--class-path', tools.jars.filter(row => row.name !== 'builder').map(row => row.file).join(path.delimiter), decoder, apk, rulesFile], 'profile/DEX inspection');
  const inspected = parseNativeArtifact(native); await writeFile(path.join(directory, 'native-inspection.txt'), native);
  const mappingText = mapping ? await readFile(mapping, 'utf8') : null;
  const compiler = inspectCompiler(inspected.markers[0], expectedCompiler, tools.policy, mappingText);
  const rules = await readFile(rulesFile, 'utf8'); let anchorEvidence, compiledConfigurationFile, compiledConfigurationSha256 = null;
  if (expectedCompiler === 'R8') {
    const builder = tools.jars.find(row => row.name === 'builder');
    const hashOutput = execute(['--class-path', builder.file, 'com.android.tools.r8.retrace.Retrace', '--verify-mapping-file-hash', mapping], 'mapping hash verification');
    requireThat(!hashOutput.trim(), 'Unexpected official mapping hash output');
    const compiled = await readNativeArtifactConfiguration(mapping, configuration);
    compiledConfigurationFile = compiled.file; compiledConfigurationSha256 = compiled.sha256;
    const queries = inlinePositionQueries(rules, mappingText, anchors), queryFile = path.join(directory, 'inline-queries.tsv'), originsFile = path.join(directory, 'inline-origins.tsv');
    await writeFile(queryFile, queries.map(row => `${row.id}\t${row.rule}\t${row.position}`).join('\n') + '\n');
    const summary = execute(['--class-path', builder.file, retracer, queryFile, mapping, originsFile], 'position-specific renderer retrace');
    await writeFile(path.join(directory, 'retrace-summary.txt'), summary);
    anchorEvidence = inspectRetracedAnchors(await readFile(originsFile, 'utf8'), summary, queries, anchors);
  } else {
    const methods = new Map(rules.split(/\r?\n/).map(rule => [coveredMethod(rule)?.descriptor, rule]));
    anchorEvidence = anchors.map(anchor => { requireThat(methods.has(anchor.descriptor), 'Unoptimized control lacks a compiled startup/renderer profile anchor'); return { id: anchor.id, originalDescriptor: anchor.descriptor, residualRule: methods.get(anchor.descriptor), position: null }; });
  }
  const compare = async (file, expected) => requireThat(await digest(file) === expected, 'A native artifact input changed during inspection');
  await compare(apk, inputHashes.apkSha256); await compare(baselineFile, inputHashes.baselineSha256); await compare(decoder, inputHashes.decoderSha256); await compare(retracer, inputHashes.retracerSha256);
  await compare(startupFile, inputHashes.startupSha256); await compare(inspectorFile, inputHashes.inspectorSha256); await compare(selectorFile, inputHashes.jarSelectorSha256);
  await compare(tools.metadataPath, tools.metadataSha256); await compare(path.join(root, 'contracts/performance-policy.json'), tools.policySha256);
  await compare(tools.lockPath, tools.lockSha256);
  if (mapping) { await compare(mapping, inputHashes.mappingSha256); await compare(compiledConfigurationFile, compiledConfigurationSha256); }
  for (const jar of tools.jars) await compare(jar.file, jar.sha256);
  const savedApk = path.join(directory, 'artifact.apk'); await copyFile(apk, savedApk, constants.COPYFILE_EXCL); await compare(savedApk, inputHashes.apkSha256); await compare(apk, inputHashes.apkSha256);
  let savedMapping = null;
  if (mapping) {
    savedMapping = await retainNativeArtifactMapping(mapping, inputHashes.mappingSha256, outputDirectory);
    const savedConfiguration = path.join(directory, 'configuration.txt'); await copyFile(compiledConfigurationFile, savedConfiguration, constants.COPYFILE_EXCL); await compare(savedConfiguration, compiledConfigurationSha256);
  }
  const report = { schema: 1, artifactChecksPassed: true, standaloneDeliveryAcceptance: false, ...inputHashes, ...inspected, compiler, compiledConfigurationSha256, anchorEvidence, toolJars: tools.jars.map(({ file, ...pin }) => pin), policySha256: tools.policySha256, verificationMetadataSha256: tools.metadataSha256, bootstrapLockSha256: tools.lockSha256, decodedRulesSha256: sha(rules), canonicalRulesSha256: sha(sorted(new Set(rules.trim().split(/\r?\n/))).join('\n') + '\n'), evidenceDirectory: path.relative(root, directory), savedApk: path.relative(root, savedApk), savedMapping: savedMapping ? path.relative(root, savedMapping) : null };
  await writeFile(path.join(directory, 'artifact.json'), JSON.stringify(report, null, 2)); return report;
}
