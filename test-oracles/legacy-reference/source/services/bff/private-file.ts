import { open, rename } from 'node:fs/promises';
import path from 'node:path';

/** Flush the complete private file before publishing its replacement. */
export async function writePrivateFile(file: string, text: string) {
  const temporary = file + '.tmp', handle = await open(temporary, 'w', 0o600);
  try { await handle.writeFile(text, 'utf8'); await handle.sync(); }
  finally { await handle.close(); }
  await rename(temporary, file);
  // Windows does not expose directory fsync through Node. On POSIX, also make
  // the rename durable; a failure must not become a successful acknowledgement.
  if (process.platform !== 'win32') {
    const directory = await open(path.dirname(file), 'r');
    try { await directory.sync(); } finally { await directory.close(); }
  }
}
