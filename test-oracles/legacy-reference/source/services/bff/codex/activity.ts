import type { ActivityItem, TurnFailure } from '../../../contracts/types.js';
import { clip } from '../domain.js';
import { sourceAttachments, type AttachmentContext } from './message-attachments.js';
type Native = Record<string, any>;
function state(value: unknown): ActivityItem['status'] {
  if (value === 'inProgress') return 'running';
  if (['completed', 'success'].includes(String(value))) return 'completed';
  if (['failed', 'declined', 'interrupted', 'errored'].includes(String(value))) return 'failed';
  return 'unknown';
}
export function projectTurnFailure(turn?: Native): TurnFailure | undefined {
  if (turn?.status !== 'failed' || typeof turn.id !== 'string' || !/^[a-zA-Z0-9_-]{1,128}$/.test(turn.id)) return;
  const code = turn.error?.codexErrorInfo;
  const kind = code === 'serverOverloaded' ? 'capacity' : code === 'usageLimitExceeded' ? 'usage_limit' : 'failed';
  return { turnId: turn.id, kind };
}

/** Display only published summaries and tool metadata, never raw reasoning or arguments. */
export function projectActivity(native: Native[], limit = 20, turnStatus?: string, textBytes = 2048, context: AttachmentContext = {}) {
  const items: ActivityItem[] = [];
  let omitted = false;
  for (const entry of native) {
    const item = entry.item || entry;
    if (typeof item?.id !== 'string') continue;
    let kind: ActivityItem['kind'] = 'tool', title = '', text = '', status = state(item.status);
    switch (item.type) {
      case 'reasoning':
        kind = 'reasoning'; title = 'Reasoning summary';
        text = (Array.isArray(item.summary) ? item.summary.filter((s: unknown) => typeof s === 'string') : []).join('\n\n');
        if (!text) continue;
        status = turnStatus === 'completed' ? 'completed' : 'unknown'; break;
      case 'plan': kind = 'plan'; title = 'Plan'; text = String(item.text || ''); status = turnStatus === 'completed' ? 'completed' : 'unknown'; break;
      case 'commandExecution': title = 'Terminal'; text = String(item.command || ''); break;
      case 'imageView':
        title = 'Viewed an image';
        status = typeof entry.completedAtMs === 'number' || turnStatus === 'completed' ? 'completed'
          : typeof entry.startedAtMs === 'number' && turnStatus === 'inProgress' ? 'running' : 'unknown';
        break;
      case 'sleep':
        title = 'Clock';
        text = typeof item.durationMs === 'number' && Number.isFinite(item.durationMs) && item.durationMs >= 0 ? `Waiting ${item.durationMs} ms` : 'Waiting';
        // Sleep has no item status. The bounded item envelope supplies lifecycle
        // timestamps; an unfinished sleep is running only while its owner is active.
        if (typeof entry.completedAtMs === 'number') status = 'completed';
        else if (typeof entry.startedAtMs === 'number' && turnStatus === 'inProgress') status = 'running';
        break;
      case 'mcpToolCall': title = [item.server, item.tool].filter(v => typeof v === 'string').join(' / '); break;
      case 'dynamicToolCall': title = [item.namespace, item.tool].filter(v => typeof v === 'string').join(' / '); break;
      case 'webSearch': title = 'Web search'; text = String(item.query || ''); break;
      case 'fileChange': title = 'File changes'; text = (Array.isArray(item.changes) ? item.changes : []).slice(0, 8).map((c: Native) => String(c.path || '')).join('\n'); omitted ||= Array.isArray(item.changes) && item.changes.length > 8; break;
      case 'collabAgentToolCall': title = 'Agent · ' + String(item.tool || 'activity'); break;
      case 'subAgentActivity': title = 'Agent · ' + String(item.kind || 'activity'); break;
      default: continue;
    }
    // Background running-summary tools are rendered from their explicit summary,
    // not as a tool call with arguments containing private context.
    if (item.tool === 'update_running_summary') continue;
    const label = clip(title, 160), body = clip(text, textBytes);
    const image = item.type === 'imageView' ? sourceAttachments(item, context)[0]?.descriptor : undefined;
    items.push({ id: item.id, kind, title: label.text, text: body.text, status, truncated: label.truncated || body.truncated, ...(['mcpToolCall', 'dynamicToolCall'].includes(item.type) ? { groupable: true } : {}), ...(image ? { image } : {}) });
  }
  const unique = [...new Map(items.map(item => [item.id, item])).values()];
  return { items: unique.slice(-limit), truncated: omitted || unique.length > limit || unique.some(item => item.truncated) };
}
