import { readFile, readdir, lstat, realpath } from 'node:fs/promises';
import { createReadStream } from 'node:fs';
import { createHash } from 'node:crypto';
import path from 'node:path';

const escaped = value => value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
export function pinnedJarHash(xml, { group, name, version }) {
  if (![group, name, version].every(value => typeof value === 'string' && /^[A-Za-z0-9_.-]+$/.test(value))) throw Error('Unsafe decoder tool coordinate.');
  const components = [...xml.matchAll(new RegExp(`<component group="${escaped(group)}" name="${escaped(name)}" version="${escaped(version)}">([\\s\\S]*?)</component>`, 'g'))];
  if (components.length !== 1) throw Error('Exactly one pinned decoder component is required.');
  const filename = `${name}-${version}.jar`;
  const artifacts = [...components[0][1].matchAll(new RegExp(`<artifact name="${escaped(filename)}">([\\s\\S]*?)</artifact>`, 'g'))];
  const hashes = artifacts.length === 1 ? [...artifacts[0][1].matchAll(/<sha256 value="([a-f0-9]{64})"(?:\s|\/|>)/g)] : [];
  if (hashes.length !== 1) throw Error('Exactly one reviewed JVM decoder artifact checksum is required.');
  return { filename, sha256: hashes[0][1] };
}

export async function verifiedGradleJar({ gradleHome, metadataXml, group, name, version }) {
  const pin = pinnedJarHash(metadataXml, { group, name, version });
  const directory = path.join(gradleHome, 'caches/modules-2/files-2.1', group, name, version);
  const boundary = await realpath(directory), found = [];
  for (const folder of await readdir(directory, { withFileTypes: true })) {
    if (!folder.isDirectory() || folder.isSymbolicLink()) throw Error('Unexpected decoder cache layout.');
    const candidate = path.join(directory, folder.name, pin.filename);
    let info;
    try { info = await lstat(candidate); } catch (error) { if (error.code === 'ENOENT') continue; throw error; }
    const actual = await realpath(candidate);
    const normalize = value => process.platform === 'win32' ? value.toLowerCase() : value;
    if (!info.isFile() || info.isSymbolicLink() || !normalize(actual).startsWith(normalize(boundary) + path.sep)) throw Error('Unsafe decoder artifact path.');
    const hash = createHash('sha256'); for await (const bytes of createReadStream(candidate)) hash.update(bytes);
    const sha256 = hash.digest('hex');
    if (sha256 !== pin.sha256) throw Error('Decoder artifact checksum differs from reviewed Gradle metadata.');
    found.push({ file: candidate, sha256, group, name, version });
  }
  if (!found.length) throw Error('Pinned JVM decoder artifact is missing; build/bootstrap the performance tooling first.');
  return found[0];
}
