import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtemp, writeFile, readFile, rm } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { assembleChunks } from '../scripts/bootstrap.mjs';

test('assembling a many-part SDK archive retains byte order without listener leaks', async t => {
  const dir = await mkdtemp(path.join(os.tmpdir(), 'mobile-chunks-'));
  t.after(() => rm(dir, { recursive: true, force: true }));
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

test('emulator setup retains the installed image and clears its transient archive on success or failure', async t => {
  const { execFile } = await import('node:child_process');
  const { createHash } = await import('node:crypto');
  const { mkdir, readdir } = await import('node:fs/promises');
  const { createServer } = await import('node:http');
  const { promisify } = await import('node:util');
  const run = promisify(execFile);
  const dir = await mkdtemp(path.join(os.tmpdir(), 'mobile-image-'));
  t.after(() => rm(dir, { recursive: true, force: true }));
  await mkdir(path.join(dir, 'image'));
  await writeFile(path.join(dir, 'image', 'source.properties'), 'SystemImage.TagId=google_apis_playstore\n');
  const archive = path.join(dir, 'image.tar.gz');
  await run('tar', ['-czf', archive, '-C', dir, 'image']);
  const bytes = await readFile(archive);
  const invalid = Buffer.from('not an archive');
  let requests = 0;
  const server = createServer((request, response) => {
    requests++;
    response.end(request.url === '/image.tar.gz' ? bytes : invalid);
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  t.after(() => new Promise(resolve => server.close(resolve)));
  const tools = path.join(dir, 'tools');
  const target = path.join(tools, 'android-sdk', 'play-image');
  const install = (name, content, destination) => run(process.execPath, ['--input-type=module', '-e',
    'import { installArchive } from "./scripts/bootstrap.mjs"; await installArchive(JSON.parse(process.argv[1]), process.argv[2], { retainDownload: false });',
    JSON.stringify({ url: `http://127.0.0.1:${server.address().port}/${name}`, checksum: createHash('sha256').update(content).digest('hex'), maxDownloadBytes: 65536 }),
    destination], { cwd: new URL('..', import.meta.url), env: { ...process.env, CODEX_MOBILE_TOOLS: tools } });

  await install('image.tar.gz', bytes, target);
  await install('image.tar.gz', bytes, target);
  assert.equal(requests, 1);
  assert.equal(await readFile(path.join(target, 'source.properties'), 'utf8'), 'SystemImage.TagId=google_apis_playstore\n');
  await assert.rejects(install('invalid.tar.gz', invalid, path.join(tools, 'invalid')), /tar(?:\.exe)? exited/);
  assert.deepEqual(await readdir(tools), ['android-sdk']);
});
