import path from 'node:path';
import { createOwnedScratchTree } from './owned-scratch-tree.mjs';

/** Reinspection output is temporary on success; failed attempts retain diagnostics. */
export async function withPerformanceReinspection(workspace, inspect) {
  const parent = path.resolve(workspace, '.local/performance-reinspection');
  const scratch = await createOwnedScratchTree(parent, 'attempt-', [path.resolve(workspace, '.local/bff')]);
  const result = await inspect(scratch.directory);
  try { await scratch.dispose(); }
  catch (error) {
    console.warn(`Could not dispose performance reinspection scratch ${path.basename(scratch.directory)}: ${error.code ?? error.message}`);
  }
  return result;
}
