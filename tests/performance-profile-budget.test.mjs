import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { runPerformanceCases } from '../scripts/android-performance.mjs';
const policy = JSON.parse(await readFile(new URL('../contracts/performance-policy.json', import.meta.url), 'utf8'));
const completed = name => `INSTRUMENTATION_STATUS: class=dev.codex.mobile.performance.ConversationProfile\nINSTRUMENTATION_STATUS: test=${name}\nINSTRUMENTATION_STATUS_CODE: 0\nOK (1 test)\n`;

// Keep the accepted regression ID. This test checks the diagnostic budgets.
test('profile generation has a separate bounded collection budget while startup scroll and functional timing policies remain unchanged', async () => {
  assert.equal(policy.profileMethodTimeoutMs, 1200000);
  assert.equal(policy.startupIterations, 10); assert.equal(policy.scrollIterations, 5);
  const calls = [];
  const result = await runPerformanceCases({ className: 'ConversationProfile', names: ['startup', 'reading'], timeoutMs: policy.profileMethodTimeoutMs,
    execute: async (selection, timeout) => { assert.equal(timeout, 1200000); const name = selection.split('#')[1]; calls.push(name); return completed(name); },
    capture: async name => ({ name }),
  });
  assert.deepEqual(calls, ['startup', 'reading']); assert.equal(result.records.length, 2);
});

test('performance rejects missing profile or enlarged measurement host budgets before any native dispatch', async () => {
  for (const [className, timeoutMs] of [['ConversationProfile', undefined], ['ConversationProfile', 600000], ['ConversationProfile', 1200001], ['ConversationBenchmark', 1200000]]) {
    let dispatched = false;
    await assert.rejects(runPerformanceCases({ className, names: ['startup'], timeoutMs,
      execute: async () => { dispatched = true; return completed('startup'); }, capture: async () => ({}),
    }), /budget/);
    assert.equal(dispatched, false);
  }
});
