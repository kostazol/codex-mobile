// Build instrumentation against the exact old dependency graph used by an upgrade APK.
import path from 'node:path';
import { constants } from 'node:fs';
import { mkdir, copyFile, writeFile, readFile, stat } from 'node:fs/promises';
import { spawnSync } from 'node:child_process';
import { root, toolsRoot, digest, environment, run, win } from './bootstrap.mjs';
import { createOwnedScratchTree } from './owned-scratch-tree.mjs';
import { assertReleasePath } from './release-paths.mjs';
const [revision] = process.argv.slice(2);
if (!revision || !/^[a-f0-9]{7,40}$/.test(revision)) throw Error('Provide the known baseline Git commit hash.');
const resolved = spawnSync('git', ['rev-parse', '--verify', revision + '^{commit}'], { cwd: root, encoding: 'utf8', windowsHide: true });
const commit = resolved.stdout?.trim();
if (resolved.status !== 0 || !/^[a-f0-9]{40}$/.test(commit ?? '')) throw Error('Baseline commit was not found');
const local = path.join(root, '.local');
const parent = path.join(local, 'ui-baselines');
const key = path.join(local, 'signing/debug.keystore');
await assertReleasePath(key);
const scratch = await createOwnedScratchTree(parent, 'snapshot-', [path.join(local, 'bff'), path.dirname(key)]);
const apk = path.join(parent, `${commit}-androidTest.apk`);
try {
  const archive = path.join(scratch.directory, 'source.tar');
  run('git', ['archive', '--format=tar', '--output', archive, commit], { cwd: root });
  const snapshot = path.join(scratch.directory, 'source');
  await mkdir(snapshot);
  run(win ? 'tar.exe' : 'tar', ['-xf', archive, '-C', snapshot]);
  const signing = path.join(snapshot, '.local/signing');
  await assertReleasePath(signing);
  await mkdir(signing, { recursive: true });
  await copyFile(key, path.join(signing, 'debug.keystore'), constants.COPYFILE_EXCL);
  // Snapshot-side inspection uses the verified Gradle, JDK and SDK cache.
  const env = { ...await environment(), CODEX_MOBILE_TOOLS: toolsRoot }, cwd = path.join(snapshot, 'apps/android');
  const variant = /testBuildType\s*=\s*"preview"/.test(await readFile(path.join(cwd, 'app/build.gradle.kts'), 'utf8')) ? 'preview' : 'debug';
  const task = variant === 'preview' ? 'assemblePreviewAndroidTest' : 'assembleDebugAndroidTest';
  if (win) run(process.env.ComSpec || 'cmd.exe', ['/d', '/c', 'gradlew.bat', '--no-daemon', '--console=plain', task], { cwd, env });
  else run('bash', ['gradlew', '--no-daemon', '--console=plain', task], { cwd, env });
  const built = path.join(cwd, `app/build/outputs/apk/androidTest/${variant}/app-${variant}-androidTest.apk`);
  await assertReleasePath(built);
  const info = await stat(built);
  if (!info.isFile() || info.size === 0) throw Error('Baseline instrumentation APK is missing or empty.');
  const expected = await digest(built);
  await assertReleasePath(apk);
  try { await copyFile(built, apk, constants.COPYFILE_EXCL); }
  catch (error) { if (error.code !== 'EEXIST') throw error; }
  await assertReleasePath(apk);
  if (await digest(apk) !== expected) throw Error('Saved baseline instrumentation APK differs from the built file.');
  await assertReleasePath(apk + '.json');
  await writeFile(apk + '.json', JSON.stringify({ revision: commit, apk, sha256: expected }, null, 2));
} catch (error) {
  console.error(`Baseline build scratch retained at ${scratch.directory}`);
  throw error;
}
try {
  const { files, bytes } = await scratch.dispose();
  console.log(`Disposed owned baseline build scratch (${files} files, ${bytes} bytes).`);
} catch (error) {
  console.warn(`Could not dispose baseline build scratch ${path.basename(scratch.directory)}: ${error.code ?? error.message}`);
}
console.log(apk);
