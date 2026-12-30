import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { hash } from './impact-util.mjs';
import { impactDirectory, readJson, validateProof } from './impact-proof.mjs';
import { assertReleasePath } from './release-paths.mjs';

// Each successful run already has an immutable execution receipt. A release
// pins its digest instead of depending on which scope was checked most recently.
export async function retainValidation(root, admission) {
  if (!admission.executionSha256) return undefined;
  const bytes = await readFile(path.join(root, impactDirectory, 'execution.json'));
  const { attempt, planId } = JSON.parse(bytes);
  if (hash(bytes) !== admission.executionSha256 || planId !== admission.planId)
    throw Error('Validation changed during retention');
  const ref = { attempt, planId, sha256: admission.executionSha256, sourceSha256: admission.sourceSha256 };
  await retainedBytes(root, ref);
  return ref;
}

export async function retainedBytes(root, ref) {
  if (!/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/.test(ref.attempt)) throw Error('Invalid retained validation attempt');
  const file = path.join(root, impactDirectory, 'runs', ref.attempt, 'execution.json');
  await assertReleasePath(file, [path.join(root, '.local/bff')]);
  const bytes = await readFile(file);
  if (hash(bytes) !== ref.sha256) throw Error('Retained validation receipt changed');
  const execution = JSON.parse(bytes);
  if (execution.attempt !== ref.attempt || execution.planId !== ref.planId || execution.schema !== 2 ||
      !execution.passed || execution.pendingManual?.length || execution.options?.offline || execution.options?.functionalOnly)
    throw Error('Retained validation is incomplete');
  return bytes;
}

export function stageIndex(directory, stage) {
  if (!/^[a-z0-9-]+$/.test(stage.id) || !/^[a-f0-9]{64}$/.test(stage.key)) throw Error('Invalid validation stage identity');
  return path.join(directory, 'by-input', stage.id + '-' + stage.key + '.json');
}

// A failed forced run invalidates its key even if a different plan succeeds
// later. Never resolve a release from an index for another stage or key.
export async function requireCurrentIndex(root, stage, reference) {
  const file = stageIndex(path.join(root, impactDirectory), stage);
  await assertReleasePath(file, [path.join(root, '.local/bff')]);
  const entry = await readJson(file);
  if (!entry.reference || entry.collectionRejectedBy) throw Error('Retained stage invalidated: ' + stage.id);
  if (entry.reference.id !== reference.id)
    await validateProof(root, entry.reference, { stage: stage.id, key: stage.key });
}
