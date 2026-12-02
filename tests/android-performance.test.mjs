import test from 'node:test';
import assert from 'node:assert/strict';
import { parsePerformanceMode, requirePerformanceMethods, collectedApplicationProfiles } from '../scripts/android-performance.mjs';

test('performance command admits only one explicit isolated mode and rejects physical or mixed UI arguments', () => {
  for (const [args, expected] of [[[], 'measure'], [['--collect-baseline'], 'profile'], [['--measure-unoptimized'], 'before'], [['--check-reading'], 'measure'], [['--check-reading', '--measure-unoptimized'], 'before']]) {
    assert.equal(parsePerformanceMode(['--performance-only', ...args]), expected);
  }
  assert.throws(() => parsePerformanceMode([]));
  for (const args of [['--serial', 'physical'], ['--collect-baseline', '--measure-unoptimized'], ['--check-reading', '--collect-baseline'], ['--check-reading', '--check-reading'], ['--performance-only'], ['--upgrade-from', 'file.apk'], ['--suppressErrors', 'DEBUGGABLE'], ['--pending-confirmation-only'], ['--prove-unprofileable']]) {
    assert.throws(() => parsePerformanceMode(['--performance-only', ...args]));
  }
});

const record = (name, code = 0, suite = 'ConversationBenchmark') => `INSTRUMENTATION_STATUS: class=dev.codex.mobile.performance.${suite}\nINSTRUMENTATION_STATUS: test=${name}\nINSTRUMENTATION_STATUS_CODE: ${code}\n`;
test('performance admission requires exact completed named methods and rejects skipped duplicate stale and partial instrumentation', () => {
  const names = ['coldUncompiled', 'coldBaseline', 'scrollUncompiled', 'scrollBaseline'];
  const good = names.map(name => record(name)).join('') + 'OK (4 tests)';
  assert.equal(requirePerformanceMethods(good, 'ConversationBenchmark', names).length, 4);
  for (const output of [good.replace('OK (4 tests)', ''), good.replace('scrollBaseline', 'scrollUncompiled'), good.replace('CODE: 0', 'CODE: -3'), good.replace('ConversationBenchmark', 'OtherSuite'), good + record('extra'), names.slice(1).map(name => record(name)).join('') + 'OK (4 tests)']) {
    assert.throws(() => requirePerformanceMethods(output, 'ConversationBenchmark', names));
  }
});

test('application profiles require real startup and conversation rules and reject library-only wildcard or producer substitutes', () => {
  const startup = { name: 'ConversationProfile_startup-startup-prof.txt', text: 'HSPLdev/codex/mobile/MainActivity;->onCreate(Landroid/os/Bundle;)V\n' };
  const reading = { name: 'ConversationProfile_reading-baseline-prof.txt', text: 'HLdev/codex/mobile/ChatTimelineKt;->History()V\n' };
  const accepted = collectedApplicationProfiles([startup, reading]);
  assert.equal(accepted.startupRules, 1); assert.equal(accepted.readingRules, 1);
  assert.ok(accepted.baseline.includes(startup.text.trim()) && accepted.baseline.includes(reading.text.trim()));
  for (const files of [[startup], [reading], [startup, { ...reading, text: 'HLandroidx/compose/Composer;\n' }], [startup, { ...reading, text: 'HLdev/codex/mobile/**;\n' }], [startup, { ...reading, text: 'HLdev/codex/mobile/performance/ConversationProfile;\n' }], [{ ...startup, text: 'HLdev/codex/mobile/Unrelated;\n' }, reading]]) {
    assert.throws(() => collectedApplicationProfiles(files));
  }
});
