import { mkdir, writeFile, readFile, statfs } from 'node:fs/promises';
import path from 'node:path';
import { randomBytes, createHash } from 'node:crypto';
import { createBff } from '#legacy-bff/server';
import { StorageRecoverySource } from './storage-recovery-source.js';
import { StorageCapacity } from '#legacy-bff/storage-capacity';

// Runner-owned synthetic state only; no fault endpoint or production adapter patch.
const directory = path.resolve(process.env.CODEX_MOBILE_STATE || '');
const boundary = path.resolve('.local') + path.sep;
if (!directory.startsWith(boundary) || !path.basename(directory).startsWith('ui-bff-')) throw Error('Use the isolated UI runner state directory.');
const port = Number(process.env.CODEX_MOBILE_PORT);
if (port !== 8788) throw Error('The UI storage fixture must use its isolated port.');
await mkdir(directory, { recursive: true, mode: 0o700 });
const token = randomBytes(32).toString('base64url');
let nonce = '', probes = 0, failures = 0, evidence: Record<string, unknown> | undefined;
const capacity = new StorageCapacity(directory, { probe: async () => {
  let control: { nonce: string; mode: string } | undefined;
  try { control = JSON.parse(await readFile(path.join(directory, 'capacity-fixture.json'), 'utf8')); }
  catch (error) { if ((error as NodeJS.ErrnoException).code !== 'ENOENT') throw error; }
  if (control) {
    if (!/^[a-f0-9-]{36}$/.test(control.nonce) || !['low', 'outage'].includes(control.mode)) throw Error('Invalid isolated capacity fixture.');
    if (nonce !== control.nonce) { nonce = control.nonce; probes = 0; failures = 0; evidence = undefined; }
    probes++;
    // Allocation and first chunk succeed. Model a transient external space/probe
    // failure; recovery itself never retries or sends on behalf of the phone.
    // The outage covers all four audited HttpApi retries before explicit Retry.
    if (probes >= 3 && probes <= (control.mode === 'low' ? 3 : 6)) {
      if (!evidence) {
        const data = JSON.parse(await readFile(path.join(directory, 'uploads.json'), 'utf8'));
        const transfer = Object.values<any>(data.transfers).find(row => row.data.name === `capacity-${control!.mode}.bin`);
        if (!transfer) throw Error('The native capacity fixture has no allocated original.');
        const prefix = await readFile(transfer.data.path);
        evidence = { nonce, mode: control.mode, originalId: transfer.data.id, savedPrefixBytes: prefix.length, savedPrefixSha256: createHash('sha256').update(prefix).digest('hex') };
      }
      await writeFile(path.join(directory, 'capacity-fault-evidence.json'), JSON.stringify({ ...evidence, failures: ++failures }), { mode: 0o600 });
      if (control.mode === 'outage') throw Error('Synthetic unavailable capacity probe.');
      return { bavail: 0n, bsize: 4096n };
    }
  }
  return statfs(directory, { bigint: true });
} });
const backend = await createBff({ adapter: new StorageRecoverySource(true), stateDir: directory, adminToken: token, storageCapacity: capacity });
await backend.app.listen({ host: '127.0.0.1', port });
await writeFile(path.join(directory, 'admin.json'), JSON.stringify({ port, token }), { mode: 0o600 });
console.log('Synthetic storage owner ready; production BFF and claim writer on loopback 8788.');
process.once('SIGTERM', () => void backend.app.close());
process.once('SIGINT', () => void backend.app.close());
