import type { HistoricalMediaSource } from './codex/message-attachments.js';
import { workspaceFilePath } from './codex/workspace-links.js';
import { HttpError } from './domain.js';
import path from 'node:path';
import os from 'node:os';
import { constants } from 'node:fs';
import { lstat, open, realpath } from 'node:fs/promises';
export const MAX_HISTORICAL_MEDIA_BYTES = 8 * 1024 * 1024;
export interface MediaRoots { uploadsDirectory: string; codexHome?: string; desktopTempDirectory?: string }
export interface MediaContent { data: Buffer; name: string; mimeType: string }
const unavailable = () => new HttpError(404, 'attachment_unavailable', 'The original attachment is missing or is outside supported attachment storage.');
const tooLarge = () => new HttpError(413, 'attachment_too_large', 'This attachment exceeds the 8 MiB viewing limit.');
const uuid = '[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}';
const managedRelative = new RegExp(`^${uuid}[\\\\/](${uuid}[\\\\/])?[^\\\\/]+$`, 'i');
const clipboardName = new RegExp(`^codex-clipboard-${uuid}\\.(png|jpe?g|gif|webp)$`, 'i');
const normalized = (value: string) => process.platform === 'win32' ? value.toLowerCase() : value;
const inside = (root: string, file: string) => normalized(file).startsWith(normalized(root) + path.sep);
export function safeLocalMediaPath(value: string) {
  return value.length <= 4096 && path.isAbsolute(value) && !/^[\\/]{2}|[\u0000-\u001f\u007f]/.test(value) && !value.slice(process.platform === 'win32' ? 2 : 0).includes(':') && !value.split(/[\\/]/).includes('..');
}
export function defaultMediaRoots() {
  return { codexHome: process.env.CODEX_HOME || path.join(os.homedir(), '.codex'), desktopTempDirectory: process.platform === 'win32' ? path.join(process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local'), 'Temp') : os.tmpdir() };
}
export function isManagedClipboardPath(value: string, root = defaultMediaRoots().desktopTempDirectory) { return safeLocalMediaPath(value) && normalized(path.dirname(path.resolve(value))) === normalized(path.resolve(root)) && clipboardName.test(path.basename(value)); }
export function imageMime(data: Buffer): string | null {
  if (data.length >= 24 && data.subarray(0, 8).equals(Buffer.from([137, 80, 78, 71, 13, 10, 26, 10])) && data.toString('ascii', 12, 16) === 'IHDR') return 'image/png';
  if (data.length >= 4 && data[0] === 255 && data[1] === 216 && data[2] === 255) return 'image/jpeg';
  if (data.length >= 13 && /^GIF8[79]a$/.test(data.toString('ascii', 0, 6))) return 'image/gif';
  if (data.length >= 16 && data.toString('ascii', 0, 4) === 'RIFF' && data.toString('ascii', 8, 12) === 'WEBP' && /^VP8[ LX]$/.test(data.toString('ascii', 12, 16))) return 'image/webp';
  return null;
}
export async function readHistoricalMedia(source: HistoricalMediaSource, roots: MediaRoots): Promise<MediaContent> {
  const { descriptor, source: media } = source.attachment;
  let data: Buffer;
  if (!descriptor.canOpen || media.type === 'unavailable') throw unavailable();
  if (media.type === 'data') {
    const match = (descriptor.kind === 'image' ? /^data:image\/(?:png|jpeg|gif|webp);base64,/i : /^data:application\/octet-stream;base64,/i).exec(media.value);
    if (!match) throw unavailable();
    const encoded = media.value.slice(match[0].length);
    if (encoded.length > Math.ceil(MAX_HISTORICAL_MEDIA_BYTES / 3) * 4) throw tooLarge();
    if (!encoded.length || encoded.length % 4 !== 0 || /[^a-zA-Z0-9+/=]/.test(encoded)) throw unavailable();
    data = Buffer.from(encoded, 'base64'); if (data.toString('base64') !== encoded) throw unavailable();
  } else {
    if (!safeLocalMediaPath(media.value)) throw unavailable();
    const file = path.resolve(media.value), defaults = defaultMediaRoots();
    const candidates = [path.resolve(roots.uploadsDirectory)];
    // Exact native imageView provenance permits images within this thread's
    // workspace, retaining all existing signature, realpath and size checks.
    if (source.attachment.imageView && descriptor.kind === 'image' && source.cwd && safeLocalMediaPath(source.cwd)) candidates.push(path.resolve(source.cwd));
    if (source.attachment.workspaceLink && source.cwd && descriptor.linkTarget && workspaceFilePath(descriptor.linkTarget, source.cwd) === file) candidates.push(path.resolve(source.cwd));
    const managed = [path.join(roots.codexHome || defaults.codexHome, 'attachments'), ...(source.cwd && safeLocalMediaPath(source.cwd) ? [path.join(source.cwd, '.codex-attachments')] : [])];
    for (const root of managed) if (inside(path.resolve(root), file) && managedRelative.test(path.relative(root, file))) candidates.push(path.resolve(root));
    const temp = path.resolve(roots.desktopTempDirectory || defaults.desktopTempDirectory);
    if (descriptor.kind === 'image' && isManagedClipboardPath(file, temp)) candidates.push(temp);
    const root = candidates.find(candidate => inside(candidate, file));
    if (!root) throw unavailable();
    try {
      // Reject directory junctions/symlinks at every component, including the root.
      if ((await lstat(root)).isSymbolicLink() || normalized(await realpath(root)) !== normalized(root)) throw unavailable();
      let current = root;
      for (const part of path.relative(root, file).split(path.sep)) { current = path.join(current, part); if ((await lstat(current)).isSymbolicLink()) throw unavailable(); }
      const canonical = await realpath(file); if (!inside(root, canonical)) throw unavailable();
      const handle = await open(canonical, constants.O_RDONLY | (constants.O_NOFOLLOW || 0));
      try {
        const before = await handle.stat(), visible = await lstat(file);
        if (!before.isFile() || visible.isSymbolicLink() || before.ino !== visible.ino || before.dev !== visible.dev) throw unavailable();
        if (before.size > MAX_HISTORICAL_MEDIA_BYTES) throw tooLarge();
        data = Buffer.alloc(before.size); let offset = 0;
        while (offset < data.length) { const read = await handle.read(data, offset, data.length - offset, offset); if (!read.bytesRead) throw unavailable(); offset += read.bytesRead; }
        const after = await handle.stat();
        if (after.size !== before.size || after.mtimeMs !== before.mtimeMs || normalized(await realpath(file)) !== normalized(canonical)) throw unavailable();
      } finally { await handle.close(); }
    } catch (error) { if (error instanceof HttpError) throw error; throw unavailable(); }
  }
  if (data.length > MAX_HISTORICAL_MEDIA_BYTES) throw tooLarge();
  const image = imageMime(data);
  if (descriptor.kind === 'image' && !image) throw new HttpError(415, 'attachment_format_unsupported', 'This image is not a supported PNG, JPEG, GIF or WebP file.');
  let mimeType = descriptor.kind === 'image' ? image! : data.subarray(0, 5).toString() === '%PDF-' ? 'application/pdf' : 'application/octet-stream';
  if (descriptor.kind === 'file' && /\.(txt|log|md|json|csv|yaml|yml|ts|tsx|js|jsx|cjs|mjs|kt|java|cs|py|xml|toml|sh|ps1)$/i.test(descriptor.name) && !data.includes(0)) {
    try { new TextDecoder('utf-8', { fatal: true }).decode(data); mimeType = 'text/plain; charset=utf-8'; } catch { /* Unsupported text encoding stays a generic download. */ }
  }
  return { data, name: descriptor.name, mimeType };
}
