import { writeFile } from 'node:fs/promises';
import path from 'node:path';

export async function writeLegacyUsageFixtures(directory) {
  const { projectContext, projectLimits } = await import('../dist/legacy/services/bff/codex/usage.js');
  const { DesktopCodex } = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const contextInputs = [null, false, [], {}, { total: { totalTokens: 999999 } }, { modelContextWindow: 200000, last: { totalTokens: 42000 } },
    { modelContextWindow: 8000, last: { totalTokens: 9000 } }, { modelContextWindow: 0, last: { totalTokens: 20 } },
    { modelContextWindow: 1000, last: { totalTokens: 0 } }, { modelContextWindow: '1000', last: { totalTokens: '42' } },
    { modelContextWindow: 9007199254740991, last: { totalTokens: 9007199254740991 } }, { modelContextWindow: -1, last: { totalTokens: -1 } },
    { modelContextWindow: 1.5, last: { totalTokens: 3.5 } }, { modelContextWindow: 9007199254740992, last: { totalTokens: 9007199254740992 } }];
  const window = { usedPercent: 75, windowDurationMins: 10080, resetsAt: 1793790000 };
  const rates = [null, [], {}, { rateLimits: { primary: window } }, { rateLimits: { limitId: 'codex', limitName: 'Codex Ω🙂', primary: { usedPercent: 0 }, secondary: window } },
    { rateLimits: { limitId: 13, limitName: ['one', null, 'two'], primary: window } },
    { rateLimits: { primary: { ...window, usedPercent: 100.25, resetsAt: 0, windowDurationMins: 0 } } },
    { rateLimits: { primary: { ...window, usedPercent: -1 } } }, { rateLimits: { primary: { ...window, usedPercent: '25' } } },
    { rateLimits: { limitId: 'x'.repeat(220), limitName: 'Ω'.repeat(220), primary: { ...window, resetsAt: 9007199254741, windowDurationMins: 1.5 } } },
    { rateLimitsByLimitId: { later: { primary: window }, codex: { secondary: window }, another: { primary: { ...window, usedPercent: 12.5 } } } },
    { rateLimitsByLimitId: { '10': { primary: window }, '2': { primary: window }, codex: { primary: window }, '01': { secondary: window } } },
    { rateLimitsByLimitId: Object.fromEntries(Array.from({ length: 10 }, (_, i) => [`bucket${i}`, { limitName: i === 0 ? { preserve: 'not raw JSON' } : `Bucket ${i}`, primary: i === 1 ? null : window }])) }];
  const contexts = contextInputs.map(input => ({ input, expected: projectContext(input) }));
  const limits = rates.map(input => ({ input, expected: projectLimits(input) }));
  const pages = [], observedAt = 1767225600000, savedNow = Date.now;
  async function page(name, usage, rate, behavior = {}) {
    const source = new DesktopCodex('synthetic-executable-not-started'); source.epoch = 'synthetic'; source.usageAccountId = 'workspace-one';
    source.start = async () => {};
    const thread = { id: 'fixture', name: 'Synthetic', status: { type: 'idle' } };
    source.rpc.request = async (method, params) => {
      if (method === 'thread/read') return { thread };
      if (method !== 'account/rateLimits/read' || !params.excludeResetCreditDetails) throw Error('Unexpected source operation');
      if (behavior.changeAccount) source.epoch = 'changed';
      if (behavior.rateFailure) throw Error('Synthetic quota outage');
      return rate;
    };
    source.status.tokenUsage = async () => { if (behavior.usageFailure) throw Error('Synthetic context outage'); return usage; };
    try { pages.push({ name, usage, rate, behavior, expected: await source.sessionStatus('fixture') }); }
    catch (error) { pages.push({ name, usage, rate, behavior, error: error.code }); }
    finally { await source.close(); await source.sessions.close(); }
  }
  Date.now = () => observedAt;
  try {
    const usage = contextInputs[5], rate = { ...rates[4], accountId: 'workspace-one' };
    await page('complete', usage, rate); await page('missing-context', null, rate);
    await page('context-outage', null, rate, { usageFailure: true }); await page('quota-outage', usage, null, { rateFailure: true });
    await page('missing-quota', usage, {}); await page('wrong-account-quota', usage, { ...rate, accountId: 'workspace-two' });
    await page('oversize-quota', usage, { ...rate, padding: 'x'.repeat(131072) });
    await page('missing-account-id', usage, rates[4]); await page('account-switch', usage, rate, { changeAccount: true });
    await page('truncated-buckets', usage, rates.at(-1));
  } finally { Date.now = savedNow; }
  await writeFile(path.join(directory, 'usage-cases.json'), JSON.stringify({ contexts, limits, pages }));
}
