import { readFile, writeFile, mkdir, lstat } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import path from 'node:path';
const hash = value => createHash('sha256').update(value).digest('hex');
export async function validationOutputs(root, files) {
  const values = {};
  for (const file of files) {
    if (path.isAbsolute(file) || file.split(/[\\/]/).some(part => !part || part === '..' || part === '.')) throw Error('Invalid validation artifact path');
    const target = path.join(root, file), info = await lstat(target);
    if (!info.isFile() || info.isSymbolicLink()) throw Error('Validation artifact must be an ordinary file');
    values[file] = hash(await readFile(target));
  }
  return values;
}
/** A completed phase is reusable only with unchanged inputs AND original outputs. */
export async function runValidationStages({ root, directory, phases, execute, event = () => {} }) {
  await mkdir(directory, { recursive: true });
  const completed = [];
  for (const phase of phases) {
    if (!/^[a-z][a-z0-9-]*$/.test(phase.id) || !phase.outputs.length) throw Error('Invalid validation phase');
    const key = hash(JSON.stringify(await phase.inputs()));
    const stamp = path.join(directory, phase.id + '.json');
    let old;
    try { old = JSON.parse(await readFile(stamp, 'utf8')); } catch (error) { if (error.code !== 'ENOENT' && !(error instanceof SyntaxError)) throw error; }
    let outputs;
    try { outputs = await validationOutputs(root, phase.outputs); } catch (error) { if (error.code !== 'ENOENT') throw error; }
    if (!phase.always && old?.schema === 1 && old.key === key && outputs && JSON.stringify(old.outputs) === JSON.stringify(outputs) && (!phase.validate || await phase.validate())) {
      event({ phase: phase.id, state: 'reused', elapsedMs: 0 }); completed.push(phase.id); continue;
    }
    const started = Date.now(); event({ phase: phase.id, state: 'running' });
    await execute(phase);
    if (hash(JSON.stringify(await phase.inputs())) !== key) throw Error('Validation inputs changed during ' + phase.id);
    outputs = await validationOutputs(root, phase.outputs);
    const result = { schema: 1, key, outputs, elapsedMs: Date.now() - started, finishedAt: new Date().toISOString() };
    await writeFile(stamp, JSON.stringify(result, null, 2) + '\n');
    event({ phase: phase.id, state: 'passed', elapsedMs: result.elapsedMs }); completed.push(phase.id);
  }
  return completed;
}
