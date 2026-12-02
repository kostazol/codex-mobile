import test from 'node:test';
import assert from 'node:assert/strict';
import { inspectBenchmarkCase } from '../scripts/performance-evidence.mjs';

const sha = 'a'.repeat(64);
const policy = { cases: ['coldUncompiled', 'coldBaseline', 'scrollUncompiled', 'scrollBaseline'], startupIterations: 10, scrollIterations: 5 };
const payload = { runId: '12345678-1234-4234-9234-123456789abc', featureSourceSha256: sha, candidateApkSha256: sha, targetApkSha256: sha, toolApkSha256: sha, benchmarkVersion: '1.5.0' };
const scalar = { minimum: 1, maximum: 10, median: 5.5, coefficientOfVariation: 0.5504818825631803, runs: [1,2,3,4,5,6,7,8,9,10] };
function fixture(name = 'coldUncompiled') {
  const cold = name.startsWith('cold'), iterations = cold ? 10 : 5;
  const profilerOutputs = Array.from({ length: iterations }, (_, index) => ({ type: 'PerfettoTrace', label: `Trace Iteration ${index}`, filename: `ConversationBenchmark_${name}_iter${String(index).padStart(3, '0')}_2026-11-02-16-22-47.perfetto-trace` }));
  const sample = (lower, upper) => ({ P50: (lower + upper) / 2, P90: upper, P95: upper, P99: upper, runs: Array.from({ length: 5 }, () => [lower, upper]) });
  const row = { name, params: {}, className: 'dev.codex.mobile.performance.ConversationBenchmark', totalRunTimeNs: 1000,
    metrics: cold ? { timeToInitialDisplayMs: structuredClone(scalar), timeToFullDisplayMs: structuredClone(scalar) } : { frameCount: { minimum: 2, maximum: 2, median: 2, coefficientOfVariation: 0, runs: [2,2,2,2,2] } },
    sampledMetrics: cold ? {} : { frameDurationCpuMs: sample(1, 3), frameOverrunMs: sample(-1, 1) },
    repeatIterations: iterations, warmupIterations: 0, thermalThrottleSleepSeconds: 0, profilerOutputs };
  const data = { context: { build: { version: { sdk: 35 }, model: 'Android SDK built for x86_64' }, cpuCoreCount: 4, payload: structuredClone(payload) }, benchmarks: [row] };
  const files = [{ name: `${name}/dev.codex.mobile.performance-benchmarkData.json`, sha256: sha, bytes: 100 }, ...profilerOutputs.map(trace => ({ name: `${name}/${trace.filename}`, sha256: sha, bytes: 100 }))];
  return { data, expected: { name, policy: structuredClone(policy), payload: structuredClone(payload) }, files };
}
const inspect = value => inspectBenchmarkCase(value.data, value.expected, value.files);

test('benchmark evidence admits complete cold and sampled frame representations with negative frame overruns', () => {
  for (const name of policy.cases) assert.doesNotThrow(() => inspect(fixture(name)));
});

test('benchmark evidence refuses incomplete renamed duplicated inconsistent and differently configured native measurements', () => {
  for (const change of [
    x => { x.data.benchmarks = []; }, x => x.data.benchmarks.push(structuredClone(x.data.benchmarks[0])),
    x => { x.data.benchmarks[0].name = 'different'; }, x => { x.data.benchmarks[0].warmupIterations = 1; },
    x => { x.data.benchmarks[0].repeatIterations = 1; }, x => { x.data.benchmarks[0].className = 'Other'; },
    x => { delete x.data.benchmarks[0].metrics.timeToFullDisplayMs; },
    x => { x.data.benchmarks[0].metrics.timeToInitialDisplayMs.runs.pop(); },
    x => { x.data.benchmarks[0].metrics.timeToInitialDisplayMs.minimum = 999; },
    x => { x.data.context.build.version.sdk = 36; }, x => { x.data.context.build.model = 'A physical phone'; },
    x => { x.expected.policy.startupIterations = 1; },
  ]) { const value = fixture(); change(value); assert.throws(() => inspect(value)); }
  for (const change of [
    x => { x.data.benchmarks[0].sampledMetrics.frameDurationCpuMs.runs.pop(); },
    x => { x.data.benchmarks[0].sampledMetrics.frameDurationCpuMs.runs[0].pop(); },
    x => { x.data.benchmarks[0].sampledMetrics.frameDurationCpuMs.P90 = 99; },
    x => { x.data.benchmarks[0].sampledMetrics.frameDurationCpuMs.runs[0][0] = -1; },
    x => { delete x.data.benchmarks[0].sampledMetrics.frameOverrunMs; },
  ]) { const value = fixture('scrollBaseline'); change(value); assert.throws(() => inspect(value)); }
});

test('benchmark evidence binds native JSON to this exact run source candidate target and tool APK', () => {
  for (const key of Object.keys(payload)) {
    const value = fixture(); value.data.context.payload[key] = 'stale-or-different'; assert.throws(() => inspect(value));
  }
  for (const change of [x => { delete x.data.context.payload; }, x => { x.data.context.payload = {}; }, x => { x.expected.payload = {}; }, x => { x.data.context.payload.unexpected = 'extra'; }]) {
    const value = fixture(); change(value); assert.throws(() => inspect(value));
  }
});

test('benchmark evidence refuses missing extra unsafe empty duplicate and mismatched iteration trace inventories', () => {
  for (const change of [
    x => x.files.pop(), x => x.files.push(structuredClone(x.files[1])),
    x => { x.files[1].name = 'coldUncompiled/../../private'; }, x => { x.files[1].bytes = 0; },
    x => { x.files[1].sha256 = 'invalid'; }, x => { x.data.benchmarks[0].profilerOutputs[0].filename = '../wrong'; },
    x => { x.data.benchmarks[0].profilerOutputs[0].label = 'Trace Iteration 99'; },
    x => x.data.benchmarks[0].profilerOutputs.pop(), x => { x.files[0].name = 'coldUncompiled/no-json.txt'; },
  ]) { const value = fixture(); change(value); assert.throws(() => inspect(value)); }
});
