import { open } from 'node:fs/promises';
import type { ResolvedAttachment } from '../../../contracts/types.js';
import { HttpError } from '../domain.js';

// Original Desktop stores a display data URL and a separate local model path.
// This is a private queue-memory bound, not a per-file upload policy. Mobile pages
// carry only names/kinds; neither image bytes nor filesystem paths are projected.
export const QUEUE_CONTEXT_BYTES = 12 * 1024 * 1024;
export const QUEUE_CLAIM_BYTES = 24 * 1024 * 1024;
export const QUEUE_JOURNAL_BYTES = 48 * 1024 * 1024;
export async function desktopImage(file: ResolvedAttachment) {
  if (!/^image\/(png|jpeg|webp|gif)$/.test(file.mimeType)) throw new HttpError(400, 'invalid_attachment', 'Unsupported image type.');
  const handle = await open(file.path, 'r');
  try {
    const stat = await handle.stat();
    if (!stat.isFile() || stat.size !== file.size || stat.size === 0) throw new HttpError(409, 'attachment_unavailable', 'The uploaded image changed. Attach it again.');
    if (Math.ceil(stat.size / 3) * 4 + 4096 > QUEUE_CONTEXT_BYTES) throw new HttpError(413, 'queue_context_too_large', 'This image cannot fit in the current Desktop queue transport. The uploaded file and your draft have been kept.');
    const data = Buffer.alloc(stat.size + 1); let length = 0;
    while (length < data.length) { const read = (await handle.read(data, length, data.length - length, null)).bytesRead; if (!read) break; length += read; }
    if (length !== stat.size) throw new HttpError(409, 'attachment_unavailable', 'The uploaded image changed. Attach it again.');
    return { id: file.id, filename: file.name, src: `data:${file.mimeType};base64,${data.subarray(0, length).toString('base64')}`, localPath: file.path };
  } finally { await handle.close(); }
}
