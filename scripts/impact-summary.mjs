import { fork } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { access, open, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createImpactPlan } from './impact-plan.mjs';
import { impactDirectory, safeImpactDirectory } from './impact-proof.mjs';
import { hash } from './impact-util.mjs';

// Only project controlled identifiers reach the console. Exception text, test
// output and potentially private tool arguments stay in the local run directory.
const ids = values => [...new Set(values.filter(v => typeof v === 'string' && /^[a-z0-9_-]{1,64}$/i.test(v)))].slice(0, 16);
const isAttempt = value => typeof value === 'string' && /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i.test(value);

export function summarizeExecution(executionBytes, admission, now = Date.now()) {
  const run = JSON.parse(executionBytes);
  if (!isAttempt(run?.attempt) || run.schema !== 2) return { status: 'incomplete' };
  const report = { status: 'incomplete', attempt: run.attempt };
  if (run.state === 'running') return { ...report, status: 'running' };
  if (run.state === 'failed') {
    const failedStages = ids([run.stage, ...(run.batchFailures ?? []).map(failure => failure.stage)]);
    return { ...report, status: 'failed', failedStages };
  }
  const actions = run.actions ?? [];
  report.executed = actions.filter(item => item.state === 'executed').length;
  report.reused = actions.filter(item => item.state === 'reused').length;
  report.pending = ids(run.pendingManual ?? []);
  if (run.functionalPassed !== true) return report;
  if (run.options?.functionalOnly || run.options?.offline)
    return run.passed === false && ['complete', 'incomplete'].includes(run.state) ? { ...report, status: 'functional' } : report;
  if (run.state !== 'complete' || run.passed !== true || run.pendingManual?.length !== 0 ||
      admission?.schema !== 1 || admission.kind !== 'impact-admission' || admission.passed !== true ||
      admission.executionSchema !== 2 || admission.executionSha256 !== hash(executionBytes) ||
      !run.planId || run.plan?.id !== run.planId || admission.planId !== run.planId ||
      !/^[a-f0-9]{40}$/.test(run.plan.producer) || admission.producer !== run.plan.producer ||
      !run.plan.sourceSha256 || admission.sourceSha256 !== run.plan.sourceSha256) return report;
  const until = Date.parse(admission.security?.validUntil);
  if (!Number.isFinite(until)) return report;
  return { ...report, status: until > now ? 'passed' : 'expired', producer: admission.producer };
}

async function optional(file) {
  try { return await readFile(file); }
  catch (error) { if (error.code !== 'ENOENT') throw error; return null; }
}

async function readReport(root, attempt) {
  const dir = path.join(root, impactDirectory);
  const receipt = attempt ? path.join('runs', attempt, 'execution.json') : 'execution.json';
  const bytes = await optional(path.join(dir, receipt));
  if (!bytes) return { status: 'missing' };
  const admission = await optional(path.join(dir, 'admission.json'));
  const report = summarizeExecution(bytes, admission && JSON.parse(admission));
  if (!isAttempt(report.attempt) || (attempt && report.attempt !== attempt)) return { status: 'incomplete' };
  if (report.status === 'running' && !await optional(path.join(root, '.local/validation-runner.lock')))
    report.status = 'interrupted';
  if (report.status === 'failed') {
    const run = path.posix.join(impactDirectory, 'runs', report.attempt);
    report.details = run + '/execution.json';
    report.logs = [];
    for (const stage of report.failedStages) {
      const log = run + '/' + stage + '.log';
      if (await access(path.join(root, log)).then(() => true, () => false)) report.logs.push(log);
    }
  }
  return report;
}

// Give the worker private stdout/stderr descriptors. Inherited child output
// never fills a pipe or enters the model's context, even for long test runs.
async function quietRun(root, options, file) {
  const log = await open(file, 'wx', 0o600);
  try {
    const worker = fork(fileURLToPath(import.meta.url), [], {
      cwd: root, windowsHide: true, execArgv: [], stdio: ['ignore', log.fd, log.fd, 'ipc'],
      env: { ...process.env, DOTNET_ADD_GLOBAL_TOOLS_TO_PATH: '0' },
    });
    let attempt, interrupted = false;
    const stop = () => {
      interrupted = true;
      if (worker.connected) worker.send('interrupt', () => {});
    };
    process.on('SIGINT', stop);
    process.on('SIGTERM', stop);
    try {
      const done = new Promise((resolve, reject) => {
        worker.once('error', reject);
        worker.on('message', value => { if (isAttempt(value)) attempt = value; });
        worker.once('close', resolve);
      });
      worker.send(options);
      const code = await done;
      const report = attempt ? await readReport(root, attempt) : { status: 'failed' };
      if (interrupted) report.status = 'interrupted';
      else if (code !== 0) report.status = 'failed';
      return report;
    } finally {
      process.off('SIGINT', stop);
      process.off('SIGTERM', stop);
    }
  } finally { await log.close(); }
}

export async function summaryCommand(root, action, options) {
  if (action === 'status') return { report: await readReport(root), exitCode: 0 };
  if (!['plan', 'run'].includes(action)) throw Error('Use --summary with validation plan, run or status.');
  const dir = await safeImpactDirectory(root);
  if (action === 'plan') {
    const plan = await createImpactPlan(root, options);
    const bytes = JSON.stringify(plan, null, 2);
    const name = 'plan-' + hash(bytes) + '.json';
    const file = path.join(dir, name);
    try { await writeFile(file, bytes, { flag: 'wx', mode: 0o600 }); }
    catch (error) {
      if (error.code !== 'EEXIST' || await readFile(file, 'utf8') !== bytes) throw error;
    }
    return { report: { status: 'planned', changed: plan.changed.length, unknown: plan.unknown.length,
      targets: plan.targets, modules: plan.modules, details: impactDirectory + '/' + name }, exitCode: 0 };
  }
  const name = 'runner-' + randomUUID() + '.log';
  const report = await quietRun(root, options, path.join(dir, name));
  report.log = impactDirectory + '/' + name;
  const success = report.status === 'passed' ||
    (report.status === 'functional' && (options.functionalOnly || options.offline));
  return { report, exitCode: success ? 0 : 1 };
}

if (import.meta.main) {
  // Use the ordinary runner, admission, lock, proof cache and teardown.
  process.once('message', async options => {
    const interrupt = () => process.emit('SIGINT', 'SIGINT');
    let stopped = false;
    const cancel = () => { stopped = true; interrupt(); };
    process.on('message', cancel);
    try {
      const { executePlan } = await import('./impact-validation.mjs');
      const root = process.cwd();
      const plan = await createImpactPlan(root, options);
      if (stopped) throw Error('Validation interrupted before start');
      await executePlan(root, plan, { ...options, onAttempt(attempt) {
        if (process.connected) process.send(attempt, () => {});
        if (stopped) interrupt();
      } });
    } catch (error) {
      console.error(error.message);
      process.exitCode = 1;
    } finally {
      process.off('message', cancel);
      if (process.connected) process.disconnect();
    }
  });
}
