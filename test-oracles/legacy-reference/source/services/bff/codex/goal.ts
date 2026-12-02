import type { ThreadGoal } from '../../../contracts/types.js';
import { clip, HttpError, revision } from '../domain.js';
import type { GoalPage } from '../../../contracts/types.js';

/** Audited thread/goal/get projection. Unknown must never masquerade as cleared. */
export function projectGoal(threadId: string, source: any, limit = 2048): { goalKnown: boolean; goal: ThreadGoal | null } {
  if (source?.goal === null) return { goalKnown: true, goal: null };
  const g = source?.goal;
  const statuses = ['active', 'paused', 'blocked', 'usageLimited', 'budgetLimited', 'complete'];
  if (!g || g.threadId !== threadId || typeof g.objective !== 'string' || !statuses.includes(g.status) ||
      !['tokensUsed', 'timeUsedSeconds'].every(k => Number.isSafeInteger(g[k]) && g[k] >= 0) ||
      (g.tokenBudget != null && (!Number.isSafeInteger(g.tokenBudget) || g.tokenBudget < 0))) return { goalKnown: false, goal: null };
  const objective = clip(g.objective, limit);
  return { goalKnown: true, goal: { objective: objective.text, truncated: objective.truncated, status: g.status,
    tokensUsed: g.tokensUsed, tokenBudget: g.tokenBudget ?? null, timeUsedSeconds: g.timeUsedSeconds } };
}

export function goalPage(id: string, source: any, unavailableReason: string | null = null): GoalPage {
  const { goalKnown, goal } = projectGoal(id, source, 16000);
  if (!goalKnown) throw new HttpError(503, 'goal_unavailable', 'The current goal could not be read. Refresh before changing it.', true);
  // Usage updates do not invalidate an open editor; control-bearing fields do.
  const version = revision({ threadId: id, goal: source.goal && { objective: source.goal.objective, status: source.goal.status, tokenBudget: source.goal.tokenBudget ?? null, createdAt: source.goal.createdAt } });
  const fileBacked = goal?.objective.startsWith('Read the Codex goal objective file at ') === true;
  const editUnavailableReason = fileBacked ? 'File-backed goals must be edited on the PC.' : goal?.truncated ? 'The objective is too long to edit here.' : null;
  const actions: GoalPage['actions'] = goal && !unavailableReason ? ['remove', ...(editUnavailableReason ? [] : ['edit'] as const), ...(goal.status === 'active' ? ['pause'] as const : ['paused', 'blocked', 'usageLimited'].includes(goal.status) ? ['resume'] as const : [])] : [];
  return { threadId: id, revision: version, goal, actions, canCreate: goal === null && !unavailableReason, unavailableReason, editUnavailableReason };
}
