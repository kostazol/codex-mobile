import type { ContextUsage, LimitBucket } from '../../../contracts/types.js';

const counter = (value: unknown): number | null => typeof value === 'number' && Number.isSafeInteger(value) && value >= 0 ? value : null;
export function usagePath(path: (string | number)[]): boolean {
  return !path.length || path.length === 1 && ['modelContextWindow', 'last'].includes(String(path[0])) || path.length === 2 && path[0] === 'last' && path[1] === 'totalTokens';
}
/** No transcript, cumulative token spend or instructions enter the status cache. */
export function tokenUsageFields(value: any) {
  return value && typeof value === 'object' ? { modelContextWindow: counter(value.modelContextWindow), last: { totalTokens: counter(value.last?.totalTokens) } } : null;
}
export function projectContext(value: any): ContextUsage {
  const sample = tokenUsageFields(value), window = sample?.modelContextWindow || null, last = sample?.last.totalTokens ?? null;
  const used = last === null ? null : window === null ? last : Math.min(last, window);
  return { usedTokens: used, contextWindow: window, remainingTokens: window !== null && used !== null ? Math.max(0, window - used) : null,
    usedPercent: window !== null && used !== null ? used / window * 100 : null,
    unavailableReason: window === null || used === null ? 'The current context measurement is unavailable. No session was resumed to obtain it.' : null };
}
export function projectLimits(source: any): { limits: LimitBucket[]; limitsUnavailableReason: string | null; truncated: boolean } {
  const window = (value: any) => {
    if (!value || typeof value.usedPercent !== 'number' || !Number.isFinite(value.usedPercent) || value.usedPercent < 0) return null;
    const reset = counter(value.resetsAt), minutes = counter(value.windowDurationMins);
    return { remainingPercent: Math.max(0, 100 - value.usedPercent), windowDurationMins: minutes && minutes > 0 ? minutes : null,
      resetsAt: reset && Number.isSafeInteger(reset * 1000) ? reset * 1000 : null };
  };
  const multiple = source?.rateLimitsByLimitId;
  const rows = multiple && typeof multiple === 'object' && !Array.isArray(multiple) && Object.keys(multiple).length ? Object.entries(multiple) : source?.rateLimits ? [[source.rateLimits.limitId || 'codex', source.rateLimits]] : [];
  const ordered = [...rows].sort((a, b) => (a[0] === 'codex' ? -1 : 0) - (b[0] === 'codex' ? -1 : 0));
  const limits = ordered.slice(0, 8).flatMap(([key, raw]) => {
    const value = raw as any, primary = window(value?.primary), secondary = window(value?.secondary);
    if (!primary && !secondary) return [];
    return [{ id: String(key).slice(0, 200), name: String(value.limitName || key).slice(0, 200), primary, secondary }];
  });
  return { limits, limitsUnavailableReason: limits.length ? null : 'The account did not return usage limit measurements.', truncated: rows.length > 8 };
}
