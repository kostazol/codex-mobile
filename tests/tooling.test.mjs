import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, writeFile, readFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { assembleChunks } from '../scripts/bootstrap.mjs';

test('assembling a many-part SDK archive retains byte order without listener leaks', async () => {
  const dir = await mkdtemp(path.join(os.tmpdir(), 'mobile-chunks-'));
  const files = Array.from({length: 30}, (_, i) => path.join(dir, `${i}.part`));
  await Promise.all(files.map((p, i) => writeFile(p, Buffer.alloc(128, i))));
  const warnings = [];
  const listen = warning => warnings.push(warning);
  process.on('warning', listen);
  try {
    await assembleChunks(files, path.join(dir, 'archive'));
    await new Promise(resolve => setImmediate(resolve));
    assert.deepEqual(await readFile(path.join(dir, 'archive')), Buffer.concat(files.map((_, i) => Buffer.alloc(128, i))));
    assert.equal(warnings.length, 0, 'Archive assembly must not accumulate stream listeners');
  } finally { process.off('warning', listen); }
});

test('a bounded pinned archive downloads without Content-Length or byte ranges', async t => {
  const { createServer } = await import('node:http');
  const { createHash } = await import('node:crypto');
  const { execFile } = await import('node:child_process');
  const { promisify } = await import('node:util');
  const { rm } = await import('node:fs/promises');
  const dir = await mkdtemp(path.join(os.tmpdir(), 'mobile-bounded-'));
  t.after(() => rm(dir, { recursive: true, force: true }));
  const bytes = Buffer.from('synthetic rules archive');
  const requests = [];
  const server = createServer((request, response) => {
    requests.push([request.method, request.headers.range]);
    response.write(bytes.subarray(0, 5));
    response.end(bytes.subarray(5));
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => new Promise(resolve => server.close(resolve)));
  const run = promisify(execFile);
  const item = {
    url: 'http://127.0.0.1:' + server.address().port + '/rules.tar.gz',
    checksum: createHash('sha256').update(bytes).digest('hex'),
    maxDownloadBytes: 1024
  };
  const get = value => run(process.execPath, ['--input-type=module', '-e',
    'import { download } from "./scripts/bootstrap.mjs"; await download(JSON.parse(process.argv[1]));',
    JSON.stringify(value)], { cwd: new URL('..', import.meta.url), env: { ...process.env, CODEX_MOBILE_TOOLS: dir } });
  await get(item);
  assert.deepEqual(requests, [['GET', undefined]]);
  assert.deepEqual(await readFile(path.join(dir, 'downloads', 'rules.tar.gz')), bytes);
  await assert.rejects(get({ ...item, cacheFile: 'wrong.tar.gz', checksum: '0'.repeat(64) }), /Integrity mismatch/);
  await assert.rejects(get({ ...item, cacheFile: 'oversized.tar.gz', maxDownloadBytes: 8 }), /curl(?:\.exe)? exited 63/);
  await assert.rejects(readFile(path.join(dir, 'downloads', 'wrong.tar.gz')), { code: 'ENOENT' });
  await assert.rejects(readFile(path.join(dir, 'downloads', 'oversized.tar.gz')), { code: 'ENOENT' });
});
