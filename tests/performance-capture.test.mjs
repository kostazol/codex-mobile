import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, mkdir, readFile, readdir, rm, access } from 'node:fs/promises';
import { writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { capturePerformanceFiles } from '../scripts/android-performance.mjs';

const filename = 'ConversationBenchmark_scrollUncompiled_iter000_2026-11-02-16-22-47.perfetto-trace';
const trace = Buffer.from([10, 0, 255, 42, 13, 10]);
const sha = bytes => createHash('sha256').update(bytes).digest('hex');

test('performance capture uses a short native staging path and preserves exact original names bytes and hashes in deep artifacts', async () => {
  const owner = await mkdtemp(path.join(tmpdir(), 'perf-capture-check-'));
  const directory = path.join(owner, 'deep-artifacts-'.repeat(12)); await mkdir(directory);
  let staging;
  try {
    const files = await capturePerformanceFiles({ directory, adbText: (args, timeout) => {
      assert.deepEqual(args.slice(0, 2), ['pull', '/sdcard/Android/media/dev.codex.mobile.performance/.']);
      assert.equal(timeout, 60000); staging = args[2];
      assert.notEqual(staging, directory);
      assert(path.resolve(staging, '.', filename).length < 240, 'Native ADB must avoid the reproduced Windows path ceiling');
      // The real ADB probe fails only the long directory path. Use the same bytes
      // behind a fake transport so this control also runs on non-Windows CI.
      writeFileSync(path.join(staging, filename), trace);
      writeFileSync(path.join(staging, 'ConversationProfile_reading-baseline-prof.txt'), 'HLdev/codex/mobile/ChatTimelineKt;\n');
      return '';
    } });
    const actual = files.find(file => file.name === filename);
    assert.equal(actual.sha256, sha(trace)); assert.equal(actual.bytes, trace.length);
    assert.deepEqual(await readFile(path.join(directory, filename)), trace);
    assert.equal(files.find(file => file.name.endsWith('.txt')).text, 'HLdev/codex/mobile/ChatTimelineKt;\n');
    await assert.rejects(access(staging));
  } finally { assert.equal(path.dirname(owner), path.resolve(tmpdir())); await rm(owner, { recursive: true, force: true }); }
});

test('performance capture cleans its owned partial staging files and preserves transport failure without accepting partial artifacts', async () => {
  const owner = await mkdtemp(path.join(tmpdir(), 'perf-capture-check-'));
  const directory = path.join(owner, 'artifacts'); await mkdir(directory);
  const failure = Error('adb: cannot create directory output'); let staging;
  try {
    await assert.rejects(capturePerformanceFiles({ directory, adbText: args => {
      staging = args[2]; writeFileSync(path.join(staging, filename), trace); throw failure;
    } }), error => error === failure);
    assert.deepEqual(await readdir(directory), []);
    await assert.rejects(access(staging));
  } finally { assert.equal(path.dirname(owner), path.resolve(tmpdir())); await rm(owner, { recursive: true, force: true }); }
});
