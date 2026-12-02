import type { ActivityDetail } from '../../../contracts/types.js';
import { bytes, clip, revision } from '../domain.js';
import { projectActivity } from './activity.js';
type Native = Record<string, any>;
/** Explicit inspection only: never include arbitrary arguments, resources or reasoning. */
export function projectActivityDetail(threadId: string, turnId: string, itemId: string, entry?: Native, turnStatus?: string): ActivityDetail {
  const detail: ActivityDetail = { schemaVersion: 1, threadId, turnId, itemId, kind: 'tool', title: 'Tool', status: 'unknown', command: null, output: null, exitCode: null, truncated: false, available: false, unavailableReason: 'This item is outside the available detail window.', revision: '', observedAt: Date.now() };
  const item = entry?.item || entry;
  if (!item || item.id !== itemId) return finish(detail);
  const projected = projectActivity([entry!], 1, turnStatus).items[0];
  if (!projected || projected.kind !== 'tool') return finish(detail);
  detail.title = clip(projected.title, 256).text; detail.status = projected.status;
  const bounded = (value: string, limit: number) => { const result = clip(value, limit); detail.truncated ||= result.truncated; return result.text; };
  const textBlocks = (values: unknown, allowed: string[]): string | null => {
    if (!Array.isArray(values)) return null;
    const parts: string[] = []; let used = 0;
    for (let index = 0; index < values.length; index++) {
      const value = values[index];
      if (!value || !allowed.includes(value.type) || typeof value.text !== 'string') continue;
      const remaining = 32768 - used - (parts.length ? 2 : 0);
      if (remaining <= 0) { detail.truncated = true; break; }
      const part = bounded(value.text, remaining); parts.push(part); used += Buffer.byteLength(part) + (parts.length > 1 ? 2 : 0);
      if (parts.length >= 64) { detail.truncated ||= index + 1 < values.length; break; }
    }
    return parts.length ? parts.join('\n\n') : null;
  };
  switch (item.type) {
    case 'commandExecution':
      if (typeof item.command === 'string') detail.command = bounded(item.command, 12288);
      if (typeof item.aggregatedOutput === 'string') detail.output = bounded(item.aggregatedOutput, 32768);
      if (Number.isSafeInteger(item.exitCode) && item.exitCode >= -2147483648 && item.exitCode <= 2147483647) detail.exitCode = item.exitCode;
      break;
    case 'mcpToolCall':
      detail.output = textBlocks(item.result?.content, ['text']);
      if (detail.output === null && typeof item.error?.message === 'string') detail.output = bounded(item.error.message, 32768);
      if (item.error || item.result?.isError === true) detail.status = 'failed';
      break;
    case 'dynamicToolCall':
      detail.output = textBlocks(item.contentItems, ['inputText']);
      if (item.success === false) detail.status = 'failed';
      break;
    case 'fileChange': {
      const changes = Array.isArray(item.changes) ? item.changes : [];
      detail.truncated ||= changes.length > 32;
      detail.output = textBlocks(changes.slice(0, 32).filter((change: Native) => typeof change.diff === 'string').map((change: Native) => ({ type: 'text', text: `${typeof change.path === 'string' ? clip(change.path, 1024).text + '\n' : ''}${clip(change.diff, 32768).text}` })), ['text']);
      detail.truncated ||= changes.some((change: Native) => (typeof change.diff === 'string' && Buffer.byteLength(change.diff) > 32768) || (typeof change.path === 'string' && Buffer.byteLength(change.path) > 1024));
      break;
    }
  }
  detail.available = detail.command !== null || detail.output !== null;
  detail.unavailableReason = detail.available ? null : 'The source has no readable command or output for this item.';
  // Escaped control characters can take six JSON bytes for one source byte.
  while (bytes(detail) > 65000 && (detail.command?.length || detail.output?.length)) {
    if (detail.command) detail.command = clip(detail.command, Math.floor(Buffer.byteLength(detail.command) / 2)).text;
    if (detail.output) detail.output = clip(detail.output, Math.floor(Buffer.byteLength(detail.output) / 2)).text;
    detail.truncated = true;
  }
  return finish(detail);
}
function finish(detail: ActivityDetail): ActivityDetail {
  const { observedAt: _time, revision: _revision, ...data } = detail;
  detail.revision = revision(data); return detail;
}
