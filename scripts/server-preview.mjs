import { spawn } from 'node:child_process';
import { createServer } from 'node:net';
import { readFile } from 'node:fs/promises';
import { randomUUID } from 'node:crypto';
import path from 'node:path';
import { root, run } from './bootstrap.mjs';
import { pinnedDotnet, dotnetEnvironment } from './dotnet-sdk.mjs';

export async function checkServerPreview() {
  const port = 8790;
  await new Promise((resolve, reject) => {
    const probe = createServer();
    probe.once('error', () => reject(Error('C# preview port is occupied; no process was changed.')));
    probe.listen(port, '127.0.0.1', () => probe.close(resolve));
  });
  const dotnet = await pinnedDotnet(), env = dotnetEnvironment(dotnet);
  run(dotnet, ['build', 'server/CodexMobile.Server/CodexMobile.Server.csproj', '-c', 'Release'], { cwd: root, env });
  const directory = path.join(root, '.local/dotnet-preview/smoke-' + randomUUID());
  const child = spawn(dotnet, [path.join(root, 'server/CodexMobile.Server/bin/Release/net10.0/CodexMobile.Server.dll'),
    '--Bff:Native:Enabled=false', // Smoke is synthetic even with ambient native-preview configuration.
    '--Bff:Port=' + port, '--Bff:StateDirectory=' + directory,
    '--Bff:ProtectedStateDirectories:0=' + path.join(root, '.local/bff'),
    '--Bff:ProtectedStateDirectories:1=' + path.join(root, '.local/windows-tray/preview-state')], { cwd: root, env, windowsHide: true, stdio: ['pipe', 'ignore', 'ignore'] });
  let exited = false;
  const exit = new Promise((resolve, reject) => {
    child.once('error', reject);
    child.once('exit', code => { exited = true; resolve(code); });
  });
  const base = 'http://127.0.0.1:' + port;
  try {
    const deadline = performance.now() + 15000;
    let admin;
    while (performance.now() < deadline && !exited) {
      try {
        const record = JSON.parse(await readFile(path.join(directory, 'admin.json'), 'utf8'));
        if (record.pid !== child.pid || record.port !== port || !/^[a-f0-9]{64}$/.test(record.token)) throw Error('C# preview owner is inconsistent.');
        const health = await fetch(base + '/healthz', { signal: AbortSignal.timeout(1000) });
        if (health.ok && (await health.json()).apiVersion === 1) { admin = record.token; break; }
      } catch {}
      await new Promise(resolve => setTimeout(resolve, 75));
    }
    if (!admin) throw Error('C# preview did not establish its own isolated listener.');
    const request = (route, options = {}) => fetch(base + route, { ...options, headers: { 'x-pc-admin': admin, ...options.headers }, signal: AbortSignal.timeout(3000) });
    const readiness = await request('/internal/readiness');
    if (readiness.status !== 503 || (await readiness.json()).migration !== 'incomplete') throw Error('C# preview incorrectly claims migration readiness.');
    const anonymous = await fetch(base + '/internal/devices', { signal: AbortSignal.timeout(3000) });
    if (anonymous.status !== 401) throw Error('C# preview private authority failed.');
    if ((await request('/internal/devices')).status !== 200) throw Error('C# preview cannot inspect its own empty device store.');
    const stop = await request('/internal/shutdown', { method: 'POST', headers: { 'content-type': 'application/json' }, body: '{}' });
    if (stop.status !== 202) throw Error('C# preview did not accept private graceful shutdown.');
    const code = await Promise.race([exit, new Promise((_, reject) => { const timer = setTimeout(() => reject(Error('C# preview drain timed out.')), 10000); timer.unref(); })]);
    if (code !== 0) throw Error('C# preview did not exit cleanly.');
    // Only public process evidence leaves this function. Admin credentials and
    // state are private; production is never queried with the candidate key.
    return { port, gracefulExit: true, privateAuthority: true, migrationReady: false };
  } finally {
    if (!exited) child.kill(); // Direct child only; never a process tree/daemon.
    child.stdin?.end();
    await exit.catch(() => {});
  }
}
