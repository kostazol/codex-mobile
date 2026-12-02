import { spawn } from 'node:child_process';
import { mkdtemp, rm, readFile, writeFile, unlink } from 'node:fs/promises';
import path from 'node:path';
import os from 'node:os';
import { root, run } from './bootstrap.mjs';
import { pinnedDotnet, dotnetEnvironment } from './dotnet-sdk.mjs';
import { featureSourceDigest } from './feature-inventory.mjs';
import { prepareImpactAcceptanceHost } from './impact-acceptance-host.mjs';
import { hash, stable } from './impact-util.mjs';
import { assertReleasePath } from './release-paths.mjs';
import { prepareLegacyReference } from './legacy-reference.mjs';
import { createOwnedScratchTree } from './owned-scratch-tree.mjs';

const project = 'server/CodexMobile.AcceptanceHost/CodexMobile.AcceptanceHost.csproj';
export async function prepareCSharpAcceptanceHost({ runDirectory } = {}) {
  await prepareLegacyReference(root);
  const dotnet = await pinnedDotnet(), environment = dotnetEnvironment(dotnet);
  const publish = async directory => {
    const temporary = await mkdtemp(path.join(os.tmpdir(), 'codex-acceptance-build-'));
    try {
      run(dotnet, ['publish', project, '-c', 'Release', '--self-contained', 'false',
        '--artifacts-path', temporary, '--output', directory], { cwd: root, env: environment });
    } finally {
      await assertReleasePath(temporary);
      await rm(temporary, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
    }
  };
  if (runDirectory) {
    const fingerprint = async () => {
      const lock = await readFile(path.join(root, 'scripts/desktop-tools.lock.json'));
      const sdk = path.join(path.dirname(dotnet), 'sdk', JSON.parse(lock).version, '.version');
      return hash(stable({
        source: await featureSourceDigest(root), sdkLock: hash(lock), dotnet,
        host: hash(await readFile(dotnet)), sdk: hash(await readFile(sdk)),
      }));
    };
    const dll = await prepareImpactAcceptanceHost(root, runDirectory, { fingerprint, publish });
    return { dotnet, environment, dll };
  }
  const scratch = await createOwnedScratchTree(path.join(root, '.local'), 'acceptance-runtime-', [path.join(root, '.local/bff')]);
  try {
    await publish(scratch.directory);
  } catch (error) {
    await scratch.dispose().catch(cleanup => console.warn('Could not dispose standalone acceptance package: ' + cleanup.message));
    throw error;
  }
  const children = new Set();
  return {
    dotnet, environment, dll: path.join(scratch.directory, 'CodexMobile.AcceptanceHost.dll'),
    track(child) {
      children.add(child);
      child.once('close', () => children.delete(child));
    },
    async dispose() {
      if ([...children].some(child => child.pid && child.exitCode === null && child.signalCode === null))
        throw Error('The standalone acceptance package still has an active host.');
      return scratch.dispose();
    },
  };
}
export function startCSharpAcceptanceHost(prepared,stateDirectory,env,output,options={}) {
  if(options.livePush&&(process.env.GITHUB_ACTIONS==='true'||env.GITHUB_ACTIONS==='true'))throw Error('Live push diagnostics are local only.');
  const parent=path.resolve(stateDirectory), boundary=path.join(root,'.local')+path.sep;
  if(!parent.startsWith(boundary)||!path.basename(parent).startsWith('ui-bff-'))throw Error('C# acceptance needs a runner-owned state.');
  const child = spawn(prepared.dotnet,[prepared.dll],{cwd:root,env:{...prepared.environment,...env,CODEX_MOBILE_STATE:parent,
    CODEX_MOBILE_FIXTURE_WORKSPACE:root,CODEX_MOBILE_FIXTURE_NODE:process.execPath,
    CODEX_MOBILE_LIVE_PUSH_TEST:options.livePush?'1':'',
    CODEX_MOBILE_FIXTURE_SIGNED_UPGRADE:options.signedUpgrade?'1':'',
    CODEX_MOBILE_FIXTURE_LAZY:options.lazy?'1':'',CODEX_MOBILE_FIXTURE_CONFIRMATION:options.confirmation?'1':''},
    windowsHide:true,stdio:['pipe',output,output]});
  prepared.track?.(child);
  return child;
}
export async function stopCSharpAcceptanceHost(child, { evidenceDirectory, timeoutMs = 60000 } = {}) {
  if (!child) return;
  try {
    if (!Number.isSafeInteger(timeoutMs) || timeoutMs < 10 || timeoutMs > 60000) throw Error('Invalid acceptance drain deadline.');
    if (child.exitCode === null && child.signalCode === null) {
      const done = new Promise(resolve => child.once('close', resolve));
      child.stdin.once('error', () => {}); child.stdin.end();
      let timer;
      try { await Promise.race([done, new Promise((_, reject) => { timer = setTimeout(() => reject(Error('C# acceptance host did not drain.')), timeoutMs); })]); }
      finally {
        clearTimeout(timer);
        if (child.exitCode === null && child.signalCode === null) { child.kill(); await done; }
      }
    }
    if (child.exitCode !== 0 || child.signalCode !== null) throw Error('C# acceptance host did not exit cleanly.');
  } catch (error) {
    if (evidenceDirectory) {
      let measured = {};
      try { measured = JSON.parse(await readFile(path.join(evidenceDirectory, 'result.json'), 'utf8')); } catch {}
      try {
        await writeFile(path.join(evidenceDirectory, 'result.json'), JSON.stringify({ ...measured, passed: false, cleanupFailed: true, message: 'C# acceptance host cleanup failed.', checkedAt: new Date().toISOString() }, null, 2));
      } finally {
        await unlink(path.join(evidenceDirectory, 'feature-regressions.json')).catch(failure => { if (failure.code !== 'ENOENT') throw failure; });
      }
    }
    throw error;
  }
}

export async function advanceCSharpAcceptanceRateWindow(child, admin) {
  if (!Number.isSafeInteger(child?.pid) || child.pid <= 0 || child.exitCode !== null || child.signalCode !== null ||
      admin?.pid !== child.pid || admin.port !== 8788 || typeof admin.token !== 'string' || !admin.token) {
    throw Error('Rate advancement requires the running owned C# acceptance host.');
  }
  const response = await fetch('http://127.0.0.1:8788/internal/acceptance/rate-window/advance', {
    method: 'POST',
    headers: { 'x-pc-admin': admin.token },
    redirect: 'error',
    signal: AbortSignal.timeout(5000),
  });
  if (response.status !== 200 || (await response.json()).advancedMs !== 60000) {
    throw Error('The owned C# acceptance host did not advance the rate window.');
  }
}
