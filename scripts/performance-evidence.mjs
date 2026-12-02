const cases = ['coldUncompiled', 'coldBaseline', 'scrollUncompiled', 'scrollBaseline'];
const requireThat = (value, message) => { if (!value) throw Error(message); };
const equalKeys = (object, keys) => object && typeof object === 'object' && !Array.isArray(object) && JSON.stringify(Object.keys(object).sort()) === JSON.stringify([...keys].sort());
const close = (actual, expected) => Number.isFinite(actual) && Math.abs(actual - expected) <= 1e-9 * Math.max(1, Math.abs(expected));
const quantile = (values, percentile) => {
  const sorted = [...values].sort((a, b) => a - b), index = percentile / 100 * (sorted.length - 1), lower = Math.floor(index), weight = index - lower;
  return sorted[lower] * (1 - weight) + (sorted[lower + 1] ?? sorted[lower]) * weight;
};
function scalarMetric(metric, iterations, label, integer = false) {
  requireThat(equalKeys(metric, ['minimum', 'maximum', 'median', 'coefficientOfVariation', 'runs']), `Missing or different scalar metric: ${label}`);
  const values = metric.runs;
  requireThat(Array.isArray(values) && values.length === iterations && values.every(value => Number.isFinite(value) && value > 0 && (!integer || Number.isSafeInteger(value))), `Missing or invalid repeated samples: ${label}`);
  const mean = values.reduce((sum, value) => sum + value, 0) / values.length;
  const coefficient = Math.sqrt(values.reduce((sum, value) => sum + (value - mean) ** 2, 0) / (values.length - 1)) / mean;
  requireThat(close(metric.minimum, Math.min(...values)) && close(metric.maximum, Math.max(...values)) && close(metric.median, quantile(values, 50)) && close(metric.coefficientOfVariation, coefficient), `Inconsistent measured statistics: ${label}`);
  return { minimum: metric.minimum, median: metric.median, maximum: metric.maximum, coefficientOfVariation: metric.coefficientOfVariation, iterations };
}

export function inspectBenchmarkCase(data, { name, policy, payload }, files) {
  requireThat(equalKeys(payload, ['runId', 'featureSourceSha256', 'candidateApkSha256', 'targetApkSha256', 'toolApkSha256', 'benchmarkVersion']) && /^[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(payload.runId) && ['featureSourceSha256', 'candidateApkSha256', 'targetApkSha256', 'toolApkSha256'].every(key => /^[a-f0-9]{64}$/.test(payload[key])) && /^[0-9]+\.[0-9]+\.[0-9]+$/.test(payload.benchmarkVersion), 'A complete current run/source/APK binding is required');
  requireThat(cases.includes(name) && JSON.stringify(policy.cases) === JSON.stringify(cases) && Number.isSafeInteger(policy.startupIterations) && policy.startupIterations >= 10 && Number.isSafeInteger(policy.scrollIterations) && policy.scrollIterations >= 5, 'Incomplete benchmark policy or case');
  requireThat(data?.context?.build?.version?.sdk === 35 && data.context.build.model === 'Android SDK built for x86_64' && Number.isSafeInteger(data.context.cpuCoreCount) && data.context.cpuCoreCount > 0, 'Expected the owned API 35 x86_64 diagnostic context');
  requireThat(equalKeys(data.context.payload, Object.keys(payload)) && Object.entries(payload).every(([key, value]) => typeof value === 'string' && data.context.payload[key] === value), 'Native JSON payload differs from this run/source/APK');
  requireThat(Array.isArray(data.benchmarks) && data.benchmarks.length === 1, 'Expected exactly one complete benchmark case');
  const row = data.benchmarks[0], cold = name.startsWith('cold'), iterations = cold ? policy.startupIterations : policy.scrollIterations;
  requireThat(row.name === name && row.className === 'dev.codex.mobile.performance.ConversationBenchmark' && equalKeys(row.params, []) && row.repeatIterations === iterations && row.warmupIterations === 0 && Number.isFinite(row.totalRunTimeNs) && row.totalRunTimeNs > 0 && row.thermalThrottleSleepSeconds === 0, 'Missing, stale or differently configured native case');
  const metrics = {};
  requireThat(equalKeys(row.metrics, cold ? ['timeToInitialDisplayMs', 'timeToFullDisplayMs'] : ['frameCount']) && equalKeys(row.sampledMetrics, cold ? [] : ['frameDurationCpuMs', 'frameOverrunMs']), 'Missing or different startup/frame metrics');
  for (const [key, metric] of Object.entries(row.metrics)) metrics[key] = scalarMetric(metric, iterations, key, key === 'frameCount');
  for (const [key, metric] of Object.entries(row.sampledMetrics)) {
    requireThat(equalKeys(metric, ['P50', 'P90', 'P95', 'P99', 'runs']) && Array.isArray(metric.runs) && metric.runs.length === iterations && metric.runs.every((values, index) => Array.isArray(values) && values.length === row.metrics.frameCount.runs[index] && values.every(value => Number.isFinite(value) && (key !== 'frameDurationCpuMs' || value >= 0))), `Incomplete per-frame samples: ${key}`);
    const samples = metric.runs.flat();
    requireThat([50, 90, 95, 99].every(percentile => close(metric[`P${percentile}`], quantile(samples, percentile))), `Inconsistent frame percentiles: ${key}`);
    metrics[key] = Object.fromEntries([50, 90, 95, 99].map(percentile => [`P${percentile}`, metric[`P${percentile}`]]));
    metrics[key].framesPerIteration = metric.runs.map(values => values.length);
  }
  requireThat(Array.isArray(files) && new Set(files.map(file => file.name)).size === files.length && files.every(file => typeof file.name === 'string' && new RegExp(`^${name}/[A-Za-z0-9_.-]+$`).test(file.name) && !['.', '..'].includes(file.name.split('/')[1]) && /^[a-f0-9]{64}$/.test(file.sha256) && Number.isSafeInteger(file.bytes) && file.bytes > 0), 'Missing or invalid captured file inventory');
  requireThat(Array.isArray(row.profilerOutputs) && row.profilerOutputs.length === iterations && files.filter(file => file.name.endsWith('.perfetto-trace')).length === iterations && files.filter(file => file.name.endsWith('.json')).length === 1, 'Missing, duplicated or extra measured traces/JSON');
  for (let index = 0; index < iterations; index++) {
    const trace = row.profilerOutputs[index], suffix = `iter${String(index).padStart(3, '0')}_\\d{4}-\\d{2}-\\d{2}-\\d{2}-\\d{2}-\\d{2}\\.perfetto-trace`;
    requireThat(equalKeys(trace, ['type', 'label', 'filename']) && trace.type === 'PerfettoTrace' && trace.label === `Trace Iteration ${index}` && new RegExp(`^ConversationBenchmark_${name}_${suffix}$`).test(trace.filename) && files.some(file => file.name === `${name}/${trace.filename}`), 'An iteration has no exact corresponding captured trace');
  }
  return { name, iterations, traceFiles: iterations, metrics, context: data.context };
}
