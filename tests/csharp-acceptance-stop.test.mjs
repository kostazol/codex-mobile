import test from 'node:test';
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, readFile, rm, writeFile, access } from 'node:fs/promises';
import path from 'node:path';
import { root } from '../scripts/bootstrap.mjs';
import { stopCSharpAcceptanceHost } from '../scripts/server-acceptance.mjs';

async function owned(t, script) {
  const prefix = path.join(root, '.local/acceptance-stop-test-'), directory = await mkdtemp(prefix);
  await writeFile(path.join(directory, 'result.json'), JSON.stringify({ passed: true, functionalTestsPassed: true }));
  await writeFile(path.join(directory, 'feature-regressions.json'), JSON.stringify({ passed: true }));
  const child = spawn(process.execPath, ['-e', script], { windowsHide: true, stdio: ['pipe', 'ignore', 'ignore'] });
  const closed = once(child, 'close'); await once(child, 'spawn');
  t.after(async () => {
    if (child.exitCode === null && child.signalCode === null) child.kill(); await closed;
    assert.ok(path.resolve(directory).startsWith(path.resolve(prefix))); await rm(directory, { recursive: true });
  });
  return { child, closed, directory, options: { evidenceDirectory: directory, timeoutMs: 3000 } };
}
async function refused(directory) {
  assert.equal(JSON.parse(await readFile(path.join(directory, 'result.json'))).passed, false);
  await assert.rejects(access(path.join(directory, 'feature-regressions.json')), { code: 'ENOENT' });
}
test('CSharp acceptance rejects an already failed owned process and invalidates its green receipts', async t => {
  const state = await owned(t, 'process.exit(7)'); await state.closed;
  await assert.rejects(stopCSharpAcceptanceHost(state.child, state.options), /did not exit cleanly/); await refused(state.directory);
});
test('CSharp acceptance rejects a failed EOF shutdown and invalidates its green receipts', async t => {
  const state = await owned(t, 'process.stdin.resume();process.stdin.on("end",()=>process.exit(7))');
  await assert.rejects(stopCSharpAcceptanceHost(state.child, state.options), /did not exit cleanly/); await refused(state.directory);
});
test('CSharp acceptance rejects a signalled child and cannot retain a green feature receipt', async t => {
  const state = await owned(t, 'setInterval(()=>{},1000)'); state.child.kill(); await state.closed;
  await assert.rejects(stopCSharpAcceptanceHost(state.child, state.options), /did not exit cleanly/); await refused(state.directory);
});
test('CSharp acceptance times out only its owned child joins its exit and invalidates success', async t => {
  const state = await owned(t, 'process.stdin.resume();setInterval(()=>{},1000)');
  await assert.rejects(stopCSharpAcceptanceHost(state.child, { ...state.options, timeoutMs: 150 }), /did not drain/); await state.closed;
  assert.ok(state.child.exitCode !== null || state.child.signalCode !== null); await refused(state.directory);
});
test('CSharp acceptance accepts and rechecks a clean EOF exit without erasing valid evidence', async t => {
  const state = await owned(t, 'process.stdin.resume();process.stdin.on("end",()=>process.exit(0))');
  await stopCSharpAcceptanceHost(state.child, { ...state.options, timeoutMs: 3000 }); await state.closed;
  await stopCSharpAcceptanceHost(state.child, state.options); assert.equal(state.child.exitCode, 0);
  assert.equal(JSON.parse(await readFile(path.join(state.directory, 'result.json'))).passed, true);
  assert.equal(JSON.parse(await readFile(path.join(state.directory, 'feature-regressions.json'))).passed, true);
});
