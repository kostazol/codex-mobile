import test from 'node:test';
import assert from 'node:assert/strict';
import { runPerformanceCases } from '../scripts/android-performance.mjs';

const names = ['coldUncompiled', 'coldBaseline', 'scrollUncompiled', 'scrollBaseline'];
const completed = name => `INSTRUMENTATION_STATUS: class=dev.codex.mobile.performance.ConversationBenchmark\nINSTRUMENTATION_STATUS: test=${name}\nINSTRUMENTATION_STATUS_CODE: 0\nOK (1 test)\n`;

test('performance orchestration measures every unchanged method under its own bounded invocation and captures it before the next', async () => {
  const events = [];
  const result = await runPerformanceCases({ className: 'ConversationBenchmark', names,
    execute: async (selection, timeout) => {
      assert.equal(timeout, 600000);
      if (!selection.includes('#')) throw Error('Four complete methods exceed the single original host timeout');
      const name = selection.split('#')[1]; events.push(`execute:${name}`); return completed(name);
    },
    capture: async (name, output, failure) => {
      assert.equal(failure, undefined); assert.equal(output, completed(name)); events.push(`capture:${name}`);
      return { name, captured: true };
    },
  });
  assert.deepEqual(result.records.map(row => row.test), names);
  assert.deepEqual(result.cohorts.map(row => row.name), names);
  assert.deepEqual(events, names.flatMap(name => [`execute:${name}`, `capture:${name}`]));
});

test('performance orchestration retains partial transport and assertion evidence before stopping without replaying a method', async () => {
  for (const transport of [false, true]) {
    const events = [], failure = Object.assign(Error('bounded transport timeout'), { output: 'partial native output' });
    await assert.rejects(runPerformanceCases({ className: 'ConversationBenchmark', names,
      execute: async selection => { events.push(`execute:${selection}`); if (transport) throw failure; return completed(names[0]).replace('CODE: 0', 'CODE: -3'); },
      capture: async (name, output, error) => { events.push(`capture:${name}`); assert.equal(output, transport ? failure.output : completed(names[0]).replace('CODE: 0', 'CODE: -3')); assert.equal(error, transport ? failure : undefined); return {}; },
    }), transport ? error => error === failure : /incomplete/);
    assert.equal(events.length, 2); assert(events[0].startsWith('execute:')); assert(events[1].startsWith('capture:'));
  }
});

test('performance orchestration validates captured native measurements before admitting or dispatching the next method', async () => {
  const events = [], failure = Error('native JSON has a stale run or missing sample');
  await assert.rejects(runPerformanceCases({ className: 'ConversationBenchmark', names,
    execute: async selection => { events.push('execute'); return completed(selection.split('#')[1]); },
    capture: async name => { events.push('capture'); return { name, rawSaved: true }; },
    validate: async (cohort, { name, output }) => { events.push('validate'); assert.equal(cohort.rawSaved, true); assert.equal(name, names[0]); assert.equal(output, completed(name)); throw failure; },
  }), error => error === failure);
  assert.deepEqual(events, ['execute', 'capture', 'validate']);
});
