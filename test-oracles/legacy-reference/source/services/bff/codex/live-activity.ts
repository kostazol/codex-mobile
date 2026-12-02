import type { ActivityParticipant, ActivityProgress, SubagentSummary } from '../../../contracts/types.js';
import { clip } from '../domain.js';
type Native = Record<string, any>;
const sourceId = (value: unknown): value is string => typeof value === 'string' && value.length > 0 && value.length <= 512;

/** Desktop's compact headline is a heading from published summary, never content. */
export function projectProgress(rows: Native[]): ActivityProgress | null {
  for (const row of [...rows].reverse()) {
    const item = row.item || row;
    if (item.type !== 'reasoning' || !sourceId(item.id) || !Array.isArray(item.summary)) continue;
    const parts: string[] = item.summary.filter((part: unknown): part is string => typeof part === 'string' && Boolean(part.trim()));
    if (!parts.length) continue;
    // The first summary part is the source headline when multiple parts exist.
    // Single parts may publish Markdown headings followed by explanation.
    const source = parts.map((part, index) => index === 0 && parts.length > 1 && !part.startsWith('**') ? `**${part}**` : part).join('\n\n');
    const lines = source.split(/\r?\n/).map(line => line.trim()).filter(line => line && !line.startsWith('<!--'));
    const headings = lines.map(line => line.match(/^#{1,6}\s+(.+?)\s*#*$/)?.[1] || line.match(/^\*\*(.+)\*\*$/)?.[1]).filter(Boolean);
    const selected = headings.at(-1) || (parts.length > 1 ? lines[0] : lines.at(-1));
    if (!selected) continue;
    const text = selected.replace(/!?(?:\[([^\]]*)\])\([^)]*\)/g, '$1').replace(/<[^>]*>/g, '').replace(/[*_`~]/g, '').replace(/\s+/g, ' ').trim();
    if (!text) continue;
    return { itemId: item.id, ...clip(text, 240) };
  }
  return null;
}

export function participantEvents(rows: Native[]) {
  const events = new Map<string, { eventId: string; event: ActivityParticipant['event'] }>();
  let truncated = false;
  for (const row of rows) {
    const item = row.item || row;
    if (!sourceId(item.id)) continue;
    if (item.type === 'subAgentActivity' && typeof item.agentThreadId === 'string') {
      const event: ActivityParticipant['event'] = item.kind === 'interacted' ? 'updated' : ['started', 'completed', 'interrupted'].includes(item.kind) ? item.kind : 'unknown';
      events.set(item.agentThreadId, { eventId: item.id, event });
    } else if (item.type === 'collabAgentToolCall' && Array.isArray(item.receiverThreadIds)) {
      truncated ||= item.receiverThreadIds.length > 20;
      for (const id of item.receiverThreadIds.slice(0, 20)) {
        if (typeof id !== 'string') continue;
        const state = item.agentsStates?.[id]?.status;
        const event: ActivityParticipant['event'] = state === 'completed' ? 'completed' : ['interrupted', 'errored', 'shutdown', 'notFound'].includes(state) || ['interruptAgent', 'closeAgent'].includes(item.tool) ? 'interrupted' : item.tool === 'spawnAgent' ? 'started' : ['sendInput', 'resumeAgent', 'sendMessage', 'followupTask'].includes(item.tool) ? 'updated' : 'unknown';
        events.set(id, { eventId: item.id, event });
      }
    }
  }
  return { events, truncated };
}

export function projectParticipants(rows: Native[], agents: SubagentSummary[], parentId: string) {
  const { events, truncated } = participantEvents(rows), participants: ActivityParticipant[] = [];
  let incomplete = truncated;
  for (const [id, event] of events) {
    const agent = agents.find(agent => agent.id === id && agent.parentThreadId === parentId);
    if (!agent) { incomplete = true; continue; }
    participants.push({ agent, ...event });
  }
  return { participants: participants.slice(-20), participantsTruncated: incomplete || participants.length > 20 };
}
