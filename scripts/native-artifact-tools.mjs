import { readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';
import { environment, root } from './bootstrap.mjs';
import { verifiedGradleJar } from './verified-gradle-jar.mjs';

const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const requireThat = (condition, message) => { if (!condition) throw Error(message); };

export async function nativeArtifactTools(env) {
  env ??= await environment();
  const policyBytes = await readFile(path.join(root, 'contracts/performance-policy.json')), wholePolicy = JSON.parse(policyBytes), policy = wholePolicy.artifactInspection;
  requireThat(policy && /^[0-9]+\.[0-9]+\.[0-9]+$/.test(policy.agpVersion) && /^[0-9]+\.[0-9]+\.[0-9]+$/.test(policy.kotlinVersion) && /^[0-9]+\.[0-9]+\.[0-9]+$/.test(policy.compilerVersion) && policy.minimumApi === 28, 'Pinned native artifact policy is incomplete');
  const plugins = await readFile(path.join(root, 'apps/android/build.gradle.kts'), 'utf8');
  requireThat(plugins.includes(`id("com.android.application") version "${policy.agpVersion}"`) && plugins.includes(`id("org.jetbrains.kotlin.plugin.compose") version "${policy.kotlinVersion}"`), 'Native artifact tool versions differ from the build plugins');
  const metadataPath = path.join(root, 'apps/android/gradle/verification-metadata.xml'), metadataXml = await readFile(metadataPath, 'utf8');
  const coordinates = [{ group: 'com.android.tools.build', name: 'gradle', version: policy.agpVersion }, { group: 'com.android.tools.build', name: 'builder', version: policy.agpVersion }, { group: 'org.jetbrains.kotlin', name: 'kotlin-stdlib', version: policy.kotlinVersion }];
  const jars = []; for (const coordinate of coordinates) jars.push(await verifiedGradleJar({ gradleHome: env.GRADLE_USER_HOME, metadataXml, ...coordinate }));
  const lockPath = path.join(root, 'scripts/toolchain.lock.json'), lockBytes = await readFile(lockPath), lock = JSON.parse(lockBytes).nativeArtifactInspection;
  requireThat(lock && ['agpVersion', 'kotlinVersion', 'compilerVersion'].every(key => lock[key] === policy[key]) && Array.isArray(lock.components) && lock.components.length === jars.length && new Set(lock.components.map(row => `${row.group}:${row.name}:${row.version}`)).size === jars.length && jars.every(jar => lock.components.some(row => row.group === jar.group && row.name === jar.name && row.version === jar.version && row.sha256 === jar.sha256)), 'Native artifact tools differ from the bootstrap integrity lock');
  return { policy, kotlinModuleName: wholePolicy.kotlinModuleName, policySha256: sha(policyBytes), metadataPath, metadataSha256: sha(metadataXml), lockPath, lockSha256: sha(lockBytes), jars };
}
