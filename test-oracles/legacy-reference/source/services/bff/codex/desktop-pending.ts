import { QUEUE_CONTEXT_BYTES } from './queue-media.js';
import { open } from 'node:fs/promises';
import { homedir } from 'node:os';
import path from 'node:path';
import { bytes, HttpError } from '../domain.js';
type Native = Record<string, any>;
/** Read-only original coordinator state. All writes go through native IPC. */
export class DesktopPending {
  constructor(private file = path.join(process.env.CODEX_HOME || path.join(homedir(), '.codex'), '.codex-global-state.json')) {}
  async read(id: string): Promise<Native[]> {
    try {
      const handle = await open(this.file, 'r'); let data: Buffer;
      try {
        const size = (await handle.stat()).size;
        if (size > 64 * 1024 * 1024) throw Error('budget');
        const buffer = Buffer.alloc(size + 1); let length = 0;
        while (length < buffer.length) { const n = (await handle.read(buffer, length, buffer.length - length, null)).bytesRead; if (!n) break; length += n; }
        if (length === buffer.length) throw Error('budget'); data = buffer.subarray(0, length);
      } finally { await handle.close(); }
      const value = JSON.parse(data.toString('utf8'))['queued-follow-ups']?.[id] ?? [];
      if (!Array.isArray(value) || value.length > 20 || bytes(value) > QUEUE_CONTEXT_BYTES || value.some(row => !row || typeof row.id !== 'string' || row.id.length > 128 || typeof row.text !== 'string' || !row.context || typeof row.context !== 'object')) throw Error('invalid queue');
      return value;
    } catch { throw new HttpError(503, 'queue_state_unavailable', 'The current queue could not be read. Refresh before changing it.', true); }
  }
}
