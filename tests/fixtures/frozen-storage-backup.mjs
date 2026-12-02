import { realpath } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { offlineBackup } from '../../dist/legacy/services/bff/storage-backup.js';
import { StorageCapacity, uploadReserveBytes } from '../../dist/legacy/services/bff/storage-capacity.js';

// Exercise the frozen writer only in a temporary test-owned state directory.
try {
  if (process.argv.length !== 2 || !process.env.CODEX_MOBILE_SNAPSHOT_FIXTURE) throw Error('A snapshot test fixture is required.');
  const directory = await realpath(process.env.CODEX_MOBILE_SNAPSHOT_FIXTURE);
  const relative = path.relative(await realpath(os.tmpdir()), directory).split(path.sep);
  if (relative.length !== 2 || !/^codex-offline-snapshot-[a-zA-Z0-9]+$/.test(relative[0]) || relative[1] !== 'state')
    throw Error('Unexpected snapshot fixture path.');
  const capacity = new StorageCapacity(directory, { reserveBytes: uploadReserveBytes(process.env.CODEX_MOBILE_UPLOAD_RESERVE_BYTES) });
  console.log(JSON.stringify(await offlineBackup(directory, { capacity })));
} catch (error) {
  console.error(error.code === 'storage_in_use' ? 'Offline snapshot refused: state ownership is locked.' : 'Offline snapshot failed.');
  process.exitCode = 1;
}
