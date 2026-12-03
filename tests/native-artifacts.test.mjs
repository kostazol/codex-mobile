import test from 'node:test';
import assert from 'node:assert/strict';
import { link, lstat, mkdir, readFile, readdir, symlink, unlink, writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { root } from '../scripts/bootstrap.mjs';
import { parseNativeArtifact, resolveProfileAnchors, requireGeneratedSourceProfiles, inspectCompiler, requireOptimizedConfiguration, inlinePositionQueries, inspectRetracedAnchors, requireEquivalentNativeRuntime, retainNativeArtifactMapping, readNativeArtifactConfiguration } from '../scripts/native-artifacts.mjs';
import { verifiedGradleJar, pinnedJarHash } from '../scripts/verified-gradle-jar.mjs';
import { createOwnedScratchTree } from '../scripts/owned-scratch-tree.mjs';
const encode = value => Buffer.from(value).toString('base64'), hash = 'b'.repeat(64);
const entry = name => `ENTRY\t${encode(name)}\t${hash}\t3`;
const marker = `MARKER\t${encode('~~D8{"version":"8.13.19"}')}`;
const output = [entry('classes.dex'), entry('resources.arsc'), entry('assets/dexopt/baseline.prof'), `PROFILE_DEX\t${encode('classes.dex')}\t4294967295`, marker, 'OK\t1\t1'].join('\n');
const selectors = [ ['startup', 'MainActivity', 'onCreate'], ['history', 'HistoryUiKt', 'HistoryScreen'], ['message', 'MessageUiKt', 'MessageView'] ].map(([id, holder, method]) => ({ id, holder: `Ldev/codex/mobile/${holder};`, method }));
const original = selectors.map(row => ({ ...row, name: row.method, signature: '()V', descriptor: `${row.holder}->${row.method}()V` }));
const sourceRules = original.map(row => 'HSP' + row.descriptor).join('\n');

test('native reinspection reads verified configuration outside the shared mapping directory', async t => {
  const scratch = await createOwnedScratchTree(path.join(root, '.local'), 'native-configuration-');
  t.after(() => scratch.dispose());
  const mapping = path.join(scratch.directory, 'mappings', 'mapping.txt');
  const original = path.join(path.dirname(mapping), 'configuration.txt');
  const retained = path.join(scratch.directory, 'configuration.txt');
  const bytes = '-keep class demo.Main\n';
  const sha256 = createHash('sha256').update(bytes).digest('hex');
  await mkdir(path.dirname(mapping));
  await writeFile(original, bytes);
  await writeFile(retained, bytes);
  assert.deepEqual(await readNativeArtifactConfiguration(mapping), { file: original, sha256 });
  await unlink(original);
  assert.deepEqual(await readNativeArtifactConfiguration(mapping, { file: retained, sha256 }), { file: retained, sha256 });
  await writeFile(retained, '-keep class demo.Other\n');
  await assert.rejects(readNativeArtifactConfiguration(mapping, { file: retained, sha256 }), /differs from its digest/);
});

test('native mapping snapshots share immutable bytes only inside their own evidence directory', async t => {
  const scratch = await createOwnedScratchTree(path.join(root, '.local'), 'native-mapping-test-');
  t.after(() => scratch.dispose());
  const source = path.join(scratch.directory, 'build-mapping.txt');
  const producer = path.join(scratch.directory, 'artifact-inspection-'.padEnd(120, 'a'), 'candidate-'.padEnd(120, 'b'));
  const mapping = 'original code -> compiled code';
  const sha256 = createHash('sha256').update(mapping).digest('hex');
  await writeFile(source, mapping);

  const copies = await Promise.all(Array.from({ length: 3 }, () => retainNativeArtifactMapping(source, sha256, producer)));
  const retained = path.join(producer, 'mappings', sha256, 'mapping.txt');
  assert.deepEqual(copies, [retained, retained, retained]);
  assert.deepEqual(await readdir(path.join(producer, 'mappings')), [sha256]);
  assert.equal((await lstat(retained)).nlink, 1);
  assert.equal(await readFile(retained, 'utf8'), mapping);

  const separate = await retainNativeArtifactMapping(source, sha256, path.join(scratch.directory, 'another-producer'));
  assert.notEqual(separate, retained);
  const updated = 'updated code -> compiled code';
  const updatedSha256 = createHash('sha256').update(updated).digest('hex');
  await writeFile(source, updated);
  await assert.rejects(retainNativeArtifactMapping(source, sha256, producer), /input changed/);
  const newSnapshot = await retainNativeArtifactMapping(source, updatedSha256, producer);
  assert.equal(await readFile(newSnapshot, 'utf8'), updated);
  assert.equal(await readFile(retained, 'utf8'), mapping);
});

test('native mapping snapshots reject modified or linked evidence without replacing it', async t => {
  const scratch = await createOwnedScratchTree(path.join(root, '.local'), 'native-mapping-test-');
  t.after(() => scratch.dispose());
  const source = path.join(scratch.directory, 'build-mapping.txt');
  const producer = path.join(scratch.directory, 'producer');
  const mapping = 'original code -> compiled code';
  const sha256 = createHash('sha256').update(mapping).digest('hex');
  await writeFile(source, mapping);
  const saved = await retainNativeArtifactMapping(source, sha256, producer);
  const hardlink = path.join(scratch.directory, 'linked-mapping.txt');
  await link(saved, hardlink);
  try {
    await assert.rejects(retainNativeArtifactMapping(source, sha256, producer), /linked files/);
  } finally {
    await unlink(hardlink);
  }
  await writeFile(saved, 'modified copy');
  await assert.rejects(retainNativeArtifactMapping(source, sha256, producer), /differs from its digest/);
  assert.equal(await readFile(saved, 'utf8'), 'modified copy');

  const another = path.join(scratch.directory, 'linked-producer');
  const mappings = path.join(another, 'mappings');
  await mkdir(another);
  await symlink(path.join(producer, 'mappings'), mappings, process.platform === 'win32' ? 'junction' : 'dir');
  try {
    await assert.rejects(retainNativeArtifactMapping(source, sha256, another), /linked or symbolic entries/);
    assert.equal(await readFile(saved, 'utf8'), 'modified copy');
  } finally {
    await unlink(mappings);
  }
});

test('native artifact inspection requires complete unique profile DEX resource and compiler evidence', () => {
  const parsed = parseNativeArtifact(output); assert.equal(parsed.profileDex[0].checksum, 4294967295); assert.equal(parsed.entries.length, 3);
  for (const invalid of [output.replace('OK\t1\t1', ''), output + '\nOK\t1\t1', output + '\n' + entry('classes.dex'), output + '\n' + marker, output.replace('OK\t1\t1', 'OK\t2\t1'), output.replace('4294967295', '4294967296'), output.replace(encode('classes.dex'), encode('../classes.dex')), output.replace(entry('resources.arsc'), ''), output + '\nunexpected']) assert.throws(() => parseNativeArtifact(invalid));
});
test('application anchor resolution requires exact unique generated startup and rendering methods', () => {
  assert.equal(resolveProfileAnchors(sourceRules, selectors).length, 3);
  for (const invalid of [sourceRules.replace('MessageView', 'MessageViewHelper'), sourceRules.replace('HistoryScreen', 'HistoryScreen$lambda'), sourceRules + '\nHLdev/codex/mobile/HistoryUiKt;->HistoryScreen(I)V']) assert.throws(() => resolveProfileAnchors(invalid, selectors));
  assert.throws(() => resolveProfileAnchors(sourceRules, selectors.slice(1)));
  assert.equal(resolveProfileAnchors(sourceRules.replace('HistoryScreen()', 'HistoryScreen-ABC()'), selectors).find(row => row.id === 'history').name, 'HistoryScreen-ABC');
});
test('generated source admission retains startup union and the actual shared serializer module', () => {
  const startup = 'HSPLdev/codex/mobile/MainActivity;->onCreate(Landroid/os/Bundle;)V\n';
  const serializer = 'HSPLdev/codex/mobile/State;->write$Self$codex_mobile()V\n';
  requireGeneratedSourceProfiles(startup + serializer, startup, 'codex_mobile');
  for (const [baseline, first] of [[startup + serializer, ''], [serializer, startup], [startup + serializer.replace('codex_mobile', 'app_profile'), startup], [startup + 'HLandroidx/compose/Composer;\n', startup], [startup + 'HLdev/codex/mobile/**;\n', startup], [startup + 'HLdev/codex/mobile/performance/Producer;\n', startup]]) assert.throws(() => requireGeneratedSourceProfiles(baseline, first, 'codex_mobile'));
});
test('compiler role admission rejects relabeled optimized controls and mismatched incomplete R8 mappings', () => {
  const policy = { compilerVersion: '8.13.19', minimumApi: 28 }, common = { backend: 'dex', 'compilation-mode': 'release', version: '8.13.19', 'min-api': 28 };
  const d8 = { compiler: 'D8', metadata: common }, r8 = { compiler: 'R8', metadata: { ...common, 'r8-mode': 'full', 'pg-map-id': hash } };
  const mapping = `# compiler: R8\n# compiler_version: 8.13.19\n# pg_map_id: ${hash}\n# pg_map_hash: SHA-256 ${hash}\n`;
  assert.equal(inspectCompiler(d8, 'D8', policy).compiler, 'D8'); assert.equal(inspectCompiler(r8, 'R8', policy, mapping).mappingId, hash);
  assert.throws(() => inspectCompiler(r8, 'D8', policy)); assert.throws(() => inspectCompiler(d8, 'R8', policy, mapping));
  for (const invalid of [mapping.replace(hash, 'c'.repeat(64)), mapping + `# pg_map_id: ${hash}\n`, mapping.replace('# compiler_version: 8.13.19\n', ''), mapping.replace('SHA-256', 'unknown')]) assert.throws(() => inspectCompiler(r8, 'R8', policy, invalid));
  assert.throws(() => inspectCompiler({ ...r8, metadata: { ...r8.metadata, 'r8-mode': 'compatibility' } }, 'R8', policy, mapping));
});
const residual = ['HSPLa/a;->x()V', 'HSPLb/b;->y()V', 'HSPLc/c;->z()V'];
test('R8 full mode cannot hide global optimization obfuscation or shrinking bypasses', () => {
  requireOptimizedConfiguration('# -dontoptimize is not an active option\n-keep class synthetic.Entry\n');
  for (const option of ['dontoptimize', 'dontobfuscate', 'dontshrink']) assert.throws(() => requireOptimizedConfiguration(`-keep class synthetic.Entry\n-${option}\n`));
  assert.throws(() => requireOptimizedConfiguration(''));
});
const mapping = original.map((anchor, index) => `synthetic.Merged${index} -> ${String.fromCharCode(97 + index)}.${String.fromCharCode(97 + index)}:\n    ${index + 1}:${index + 3}:void ${anchor.holder.slice(1, -1).replaceAll('/', '.')}.${anchor.name}():2:2 -> ${['x','y','z'][index]}\n`).join('');
test('inline position selection uses actual covered residual overloads and leaves mapping semantics to official retrace', () => {
  const queries = inlinePositionQueries(residual.join('\n'), mapping, original); assert.equal(queries.length, 3); assert.deepEqual(queries.map(row => row.position), [1, 2, 3]);
  assert.throws(() => inlinePositionQueries(residual.slice(1).join('\n'), mapping, original));
  assert.throws(() => inlinePositionQueries(residual.join('\n'), mapping.replace('2:4:void', '2147483648:2147483649:void'), original));
  const overloaded = inlinePositionQueries(residual.join('\n') + '\nHSPLa/a;->x(I)V', mapping, original); assert.equal(overloaded.length, 4);
});
test('official retrace admission requires every exact renderer origin bound to its real query and complete summary', () => {
  const queries = inlinePositionQueries(residual.join('\n'), mapping, original);
  const lines = original.map((anchor, index) => `${anchor.id}\t${anchor.descriptor}\t${residual[index]}\t${index + 1}`).join('\n') + '\n';
  const summary = 'QUERIES\t3\nAPP_ORIGINS\t3\n'; assert.equal(inspectRetracedAnchors(lines, summary, queries, original).length, 3);
  for (const [changed, report] of [[lines.replace('MessageView()', 'MessageView(I)'), summary], [lines.replace(residual[0], 'HSPLa/a;->x(I)V'), summary], [lines.replace('\t1\n', '\t9\n'), summary], [lines + lines.split('\n')[0] + '\n', 'QUERIES\t3\nAPP_ORIGINS\t4\n'], [lines, 'QUERIES\t3\nAPP_ORIGINS\t2\n'], [lines, '']]) assert.throws(() => inspectRetracedAnchors(changed, report, queries, original));
});
test('measured runtime must match shipping compiled code resources and canonical decoded profiles', () => {
  const current = { ...parseNativeArtifact(output), canonicalRulesSha256: hash }; assert(requireEquivalentNativeRuntime(current, structuredClone(current)));
  const profileKey = structuredClone(current); profileKey.entries.find(row => row.name.endsWith('baseline.prof')).sha256 = 'c'.repeat(64); assert(requireEquivalentNativeRuntime(current, profileKey));
  for (const file of ['classes.dex', 'resources.arsc']) { const changed = structuredClone(current); changed.entries.find(row => row.name === file).sha256 = 'c'.repeat(64); assert.throws(() => requireEquivalentNativeRuntime(current, changed)); }
  assert.throws(() => requireEquivalentNativeRuntime(current, { ...current, canonicalRulesSha256: 'd'.repeat(64) }));
});
test('native artifact tool selection rejects metadata-only missing duplicate and tampered JVM jars', async t => {
  const scratch = await createOwnedScratchTree(path.join(root, '.local/test-temp'), 'native-artifact-');
  t.after(() => scratch.dispose());
  const owner = scratch.directory;
  const coordinate = { group: 'synthetic.test', name: 'kotlin-stdlib', version: '2.2.21' }, bytes = Buffer.from('Synthetic pinned JVM artifact');
  const expected = createHash('sha256').update(bytes).digest('hex');
  const xml = `<component group="synthetic.test" name="kotlin-stdlib" version="2.2.21"><artifact name="kotlin-stdlib-2.2.21.jar"><sha256 value="${expected}"/></artifact></component>`;
  const directory = path.join(owner, 'caches/modules-2/files-2.1', coordinate.group, coordinate.name, coordinate.version, 'fixture'); await mkdir(directory, { recursive: true });
  await writeFile(path.join(directory, 'kotlin-stdlib-2.2.21-all.jar'), 'Metadata only'); await assert.rejects(verifiedGradleJar({ gradleHome: owner, metadataXml: xml, ...coordinate }));
  await writeFile(path.join(directory, 'kotlin-stdlib-2.2.21.jar'), bytes); assert.equal((await verifiedGradleJar({ gradleHome: owner, metadataXml: xml, ...coordinate })).sha256, expected);
  for (const invalid of ['', xml + xml, xml.replace(expected, 'bad')]) assert.throws(() => pinnedJarHash(invalid, coordinate));
  await writeFile(path.join(directory, 'kotlin-stdlib-2.2.21.jar'), 'Changed'); await assert.rejects(verifiedGradleJar({ gradleHome: owner, metadataXml: xml, ...coordinate }));
});
