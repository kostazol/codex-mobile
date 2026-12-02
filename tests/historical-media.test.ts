import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import os from 'node:os';
import { mkdtemp, mkdir, writeFile, rm, symlink } from 'node:fs/promises';
import { readHistoricalMedia, MAX_HISTORICAL_MEDIA_BYTES } from '#legacy-bff/historical-media';
import { sourceAttachments } from '#legacy-bff/codex/message-attachments';
const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64');
function media(file: string) { return { attachment: sourceAttachments({ id: 'native:image', type: 'userMessage', content: [{ type: 'localImage', path: file }] })[0]! }; }
async function fixture(work: (directory: string, uploads: string) => Promise<void>) {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-media-')), uploads = path.join(directory, 'uploads'); await mkdir(uploads);
  try { await work(directory, uploads); } finally { assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep)); await rm(directory, { recursive: true, force: true }); }
}
test('historical media reads only the exact managed image and validates actual bytes', () => fixture(async (_directory, uploads) => {
  const file = path.join(uploads, 'image.png'); await writeFile(file, png);
  const result = await readHistoricalMedia(media(file), { uploadsDirectory: uploads });
  assert.deepEqual(result.data, png); assert.equal(result.mimeType, 'image/png'); assert.equal(result.name, 'image.png');
}));
test('historical inline images decode without filesystem or remote URL access', async () => {
  const attachment = sourceAttachments({ id: 'native:inline', type: 'userMessage', content: [{ type: 'image', url: 'data:image/png;base64,' + png.toString('base64') }] })[0]!;
  const result = await readHistoricalMedia({ attachment }, { uploadsDirectory: '/not-a-real-directory' });
  assert.deepEqual(result.data, png); assert.equal(result.mimeType, 'image/png');
});
test('historical reads reject out-of-root paths, disguised active content, oversized bytes and missing files', () => fixture(async (directory, uploads) => {
  const outside = path.join(directory, 'private.png'); await writeFile(outside, png);
  await assert.rejects(readHistoricalMedia(media(outside), { uploadsDirectory: uploads }), (e: any) => e.code === 'attachment_unavailable');
  const file = path.join(uploads, 'image.png'); await writeFile(file, '<svg><script>alert(1)</script></svg>');
  await assert.rejects(readHistoricalMedia(media(file), { uploadsDirectory: uploads }), (e: any) => e.code === 'attachment_format_unsupported');
  await writeFile(file, Buffer.alloc(MAX_HISTORICAL_MEDIA_BYTES + 1));
  await assert.rejects(readHistoricalMedia(media(file), { uploadsDirectory: uploads }), (e: any) => e.code === 'attachment_too_large');
  await rm(file);
  await assert.rejects(readHistoricalMedia(media(file), { uploadsDirectory: uploads }), (e: any) => e.code === 'attachment_unavailable');
}));
test('a managed directory junction cannot expose files outside the media root', () => fixture(async (directory, uploads) => {
  const outside = path.join(directory, 'outside'); await mkdir(outside); await writeFile(path.join(outside, 'image.png'), png);
  const link = path.join(uploads, 'escape'); await symlink(outside, link, process.platform === 'win32' ? 'junction' : 'dir');
  await assert.rejects(readHistoricalMedia(media(path.join(link, 'image.png')), { uploadsDirectory: uploads }), (e: any) => e.code === 'attachment_unavailable');
}));
