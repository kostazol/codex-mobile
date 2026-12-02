import { spawn, spawnSync } from 'node:child_process';
import { writeFile, rename } from 'node:fs/promises';
import path from 'node:path';

const [cli, settings, mode, receipt] = process.argv.slice(2);
if (mode === 'legacy') {
  const host = spawn(path.join(path.dirname(cli), 'CodexMobileBridge.exe'),
    ['--background', '--controlled', '--settings', settings],
    { detached: true, windowsHide: true, stdio: 'ignore' });
  await new Promise((resolve, reject) => { host.once('spawn', resolve); host.once('error', reject); });
  host.unref();
  let bound = false;
  for (const deadline = Date.now() + 10000; Date.now() < deadline;) {
    const status = spawnSync(cli, ['--settings', settings, 'status'], { encoding: 'utf8', windowsHide: true, timeout: 3000 });
    if (status.status === 0 && JSON.parse(status.stdout).status.hostPid === host.pid) { bound = true; break; }
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  if (!bound) throw Error('Direct-spawn control host did not bind.');
}
const result = spawnSync(cli, ['--settings', settings, 'start'],
  { encoding: 'utf8', windowsHide: true, timeout: 15000 });
await writeFile(receipt + '.tmp', JSON.stringify({ exitCode: result.status, reply: JSON.parse(result.stdout) }), { flag: 'wx' });
await rename(receipt + '.tmp', receipt);
setInterval(() => {}, 1000);
