import { readFile, writeFile, readdir, lstat, mkdir, mkdtemp, rename, unlink } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import { root, environment, win } from './bootstrap.mjs';
import { nativeArtifactTools } from './native-artifact-tools.mjs';

const requireThat = (condition, message) => { if (!condition) throw Error(message); };
const sha = bytes => createHash('sha256').update(bytes).digest('hex');
const platformHolder = 'Landroidx/test/internal/runner/hidden/ExposedInstrumentationApi;->execStartActivity';
const platformCaller = 'Landroidx/test/runner/MonitoringInstrumentation;->execStartActivity';
const decode = value => { requireThat(/^(?:[A-Za-z0-9+/]{4})*(?:[A-Za-z0-9+/]{2}==|[A-Za-z0-9+/]{3}=)?$/.test(value), 'Malformed inference protocol encoding'); return Buffer.from(value, 'base64').toString('utf8'); };

export function inspectInstrumentationInference(output, rules, targetClasses, policy) {
  requireThat(Array.isArray(policy?.platformMethods) && policy.platformMethods.length === 5 && new Set(policy.platformMethods).size === 5 && policy.platformMethods.every(value => typeof value === 'string' && value.startsWith('(Landroid/content/Context;Landroid/os/IBinder;Landroid/os/IBinder;') && value.endsWith(')Landroid/app/Instrumentation$ActivityResult;') && !/[\r\n\t*]/.test(value)), 'Missing exact reviewed platform inference boundary');
  const lines = output.trim().split(/\r?\n/), missing = [], controls = new Set(); let version, classes, complete, mode;
  for (const line of lines) {
    const row = line.split('\t');
    if (row[0] === 'CONTROL' && row[1] === 'positive' && row.length === 3 && row[2] === '0' && !controls.has('positive')) controls.add('positive');
    else if (row[0] === 'CONTROL' && row[1] === 'negative' && row.length === 4 && decode(row[2]) === 'Linferenceprobe/Target;->probe()V' && decode(row[3]) === 'Linferenceprobe/Source;->run()V' && !controls.has('negative')) controls.add('negative');
    else if (row[0] === 'MODE' && row.length === 2 && mode === undefined && row[1] === 'preserve-referenced-names') mode = row[1];
    else if (row[0] === 'NATIVE' && row.length === 2 && version === undefined) version = decode(row[1]);
    else if (row[0] === 'CLASSES' && row.length === 4 && classes === undefined && row.slice(1).every(value => /^(?:0|[1-9][0-9]*)$/.test(value))) classes = row.slice(1).map(Number);
    else if (row[0] === 'MISSING' && row.length === 4 && complete === undefined) missing.push({ kind: row[1], descriptor: decode(row[2]), contexts: decode(row[3]).split('\n') });
    else if (row[0] === 'OK' && row.length === 2 && complete === undefined && /^(?:0|[1-9][0-9]*)$/.test(row[1])) complete = Number(row[1]);
    else throw Error('Unknown, repeated or failed inference protocol record');
  }
  requireThat(controls.size === 2 && version === policy.compilerVersion && classes?.length === 3 && classes.every(Number.isSafeInteger) && classes[0] > 0 && classes[1] > 0 && complete === missing.length && lines.at(-1) === `OK\t${complete}`, 'Incomplete or different native inference');
  const preserveNames = policy.preserveReferencedApiNames === true;
  requireThat(preserveNames ? mode === 'preserve-referenced-names' : mode === undefined, 'Inference binary API mode differs from the requested policy');
  requireThat(Array.isArray(targetClasses) && targetClasses.length === classes[0] && new Set(targetClasses).size === targetClasses.length, 'Incomplete target class inventory');
  const reviewed = new Set();
  for (const item of missing) {
    const descriptor = item.descriptor.slice(platformHolder.length);
    requireThat(item.kind === 'method' && item.descriptor.startsWith(platformHolder) && policy.platformMethods.includes(descriptor) && item.contexts.length === 1 && item.contexts[0] === platformCaller + descriptor && !reviewed.has(item.descriptor), 'Unreviewed missing definition or different caller in instrumentation inference');
    reviewed.add(item.descriptor);
  }
  const available = new Set(targetClasses), kept = new Set(); let active = false, members = new Set();
  for (const line of rules.split(/\r?\n/)) {
    if (!line.trim() || line.startsWith('#')) continue;
    // Legacy obfuscatable receipts remain readable; production preserves the
    // exact external API names because synthesized Kotlin mappings lose names.
    const pattern = preserveNames ? /^-keep (?:class|interface|@interface|enum) ([\p{L}\p{N}_$]+(?:\.[\p{L}\p{N}_$]+)*) \{$/u : /^(?:-keep,allowobfuscation (?:class|interface|@interface)|-keep enum) ([\p{L}\p{N}_$]+(?:\.[\p{L}\p{N}_$]+)*) \{$/u;
    const header = pattern.exec(line);
    if (header) {
      requireThat(!active && available.has(header[1].replaceAll('.', '/') + '.class') && !kept.has(header[1]), 'Inferred keep holder is repeated or outside the actual app class set');
      active = true; kept.add(header[1]); members = new Set();
    } else if (line === '}') { requireThat(active, 'Unmatched inferred keep boundary'); active = false; }
    else {
      requireThat(active && /^  [^*{}\r\n]+;$/.test(line) && !members.has(line), 'Broad, global, duplicate or malformed inferred rule'); members.add(line);
    }
  }
  requireThat(!active && kept.size > 0, 'Incomplete or empty inferred rules');
  return { targetClasses: classes[0], sourceClasses: classes[1], identicalSharedClasses: classes[2], keptClasses: kept.size, reviewedPlatformMethods: [...reviewed].sort() };
}

async function inputFiles(value) {
  const files = [];
  async function visit(file) {
    const info = await lstat(file); requireThat(!info.isSymbolicLink(), 'Symbolic inference input');
    if (info.isDirectory()) for (const entry of await readdir(file, { withFileTypes: true })) {
      requireThat(!entry.isSymbolicLink(), 'Symbolic inference directory member');
      if (entry.isDirectory() || entry.name.endsWith('.class')) await visit(path.join(file, entry.name));
    } else { requireThat(info.isFile(), 'Non-file inference input'); files.push(file); }
  }
  for (const file of value) await visit(file); return [...new Set(files)].sort();
}
export async function runInstrumentationKeepInference(inputsFile, outputFile, env) {
  env ??= await environment(); env = { ...env };
  for (const key of Object.keys(env)) if (/^(?:JAVA_TOOL_OPTIONS|_JAVA_OPTIONS|JDK_JAVA_OPTIONS|CLASSPATH)$/i.test(key)) delete env[key];
  outputFile = path.resolve(outputFile); const boundary = path.resolve(root, 'apps/android/app/build') + path.sep;
  requireThat(outputFile.startsWith(boundary) && path.basename(outputFile) === 'rules.pro', 'Inference output must stay in the app build directory');
  await mkdir(path.dirname(outputFile), { recursive: true });
  await unlink(outputFile).catch(error => { if (error.code !== 'ENOENT') throw error; });
  const receiptFile = outputFile + '.json'; await writeFile(receiptFile, JSON.stringify({ passed: false }));
  const bytes = await readFile(inputsFile), inputs = JSON.parse(bytes), fields = ['schema', 'variant', 'targetJars', 'targetDirectories', 'sourceJars', 'sourceDirectories', 'libraries'];
  requireThat(inputs.schema === 1 && inputs.variant === 'preview' && JSON.stringify(Object.keys(inputs).sort()) === JSON.stringify(fields.sort()), 'Unexpected scoped inference inputs');
  for (const field of fields.filter(field => !['schema', 'variant'].includes(field))) requireThat(Array.isArray(inputs[field]) && inputs[field].length > 0 && inputs[field].length <= 2000 && new Set(inputs[field]).size === inputs[field].length && inputs[field].every(file => typeof file === 'string' && path.isAbsolute(file) && !/[\r\n\0]/.test(file)), 'Incomplete scoped inference paths');
  const tools = await nativeArtifactTools(env), builder = tools.jars.find(value => value.name === 'builder'), helper = path.join(root, 'scripts/java/InferInstrumentationKeeps.java');
  const wholePolicy = JSON.parse(await readFile(path.join(root, 'contracts/performance-policy.json'), 'utf8'));
  const policy = { ...wholePolicy.instrumentationKeepInference, compilerVersion: tools.policy.compilerVersion };
  requireThat(policy.preserveReferencedApiNames === true, 'Shipping instrumentation requires stable inferred binary API names');
  const files = await inputFiles([...inputs.targetJars, ...inputs.targetDirectories, ...inputs.sourceJars, ...inputs.sourceDirectories, ...inputs.libraries, helper, inputsFile]);
  const hashes = new Map(); for (const file of files) hashes.set(file, sha(await readFile(file)));
  const directory = await mkdtemp(path.join(path.dirname(outputFile), 'inference-')), manifest = path.join(directory, 'inputs.tsv');
  const rows = [];
  for (const [role, values] of [['target', [...inputs.targetJars, ...inputs.targetDirectories]], ['source', [...inputs.sourceJars, ...inputs.sourceDirectories]], ['library', inputs.libraries]])
    rows.push(...values.map(file => `${role}\t${Buffer.from(file).toString('base64')}`));
  await writeFile(manifest, rows.join('\n') + '\n');
  const result = spawnSync(path.join(env.JAVA_HOME, 'bin', win ? 'java.exe' : 'java'), ['-Xmx1g', '--class-path', builder.file, helper, manifest, directory, env.JAVA_HOME], { env, encoding: 'utf8', windowsHide: true, timeout: 120000, maxBuffer: 16 * 1024 * 1024 });
  await writeFile(path.join(directory, 'native.txt'), result.stdout || '');
  await writeFile(path.join(directory, 'transport.json'), JSON.stringify({ status: result.status, signal: result.signal, transport: result.error?.code, stderr: result.stderr || '' }));
  requireThat(result.status === 0 && !result.error && !result.stderr?.trim(), 'Native keep inference failed; raw diagnostics retained without acceptance');
  const rules = await readFile(path.join(directory, 'raw.pro'), 'utf8'), targetClasses = (await readFile(path.join(directory, 'target-classes.txt'), 'utf8')).trim().split(/\r?\n/);
  const sourceClasses = (await readFile(path.join(directory, 'source-classes.txt'), 'utf8')).trim().split(/\r?\n/);
  requireThat(targetClasses.includes('dev/codex/mobile/MainActivity.class') && sourceClasses.includes('dev/codex/mobile/VerticalScenarioTest.class') && sourceClasses.includes('androidx/test/runner/AndroidJUnitRunner.class'), 'Actual app and accepted native test entry points are missing');
  const inspected = inspectInstrumentationInference(result.stdout, rules, targetClasses, policy);
  requireThat(inspected.sourceClasses === sourceClasses.length && new Set(sourceClasses).size === sourceClasses.length, 'Incomplete native test class inventory');
  for (const [file, expected] of hashes) requireThat(sha(await readFile(file)) === expected, 'Scoped inference inputs changed during execution');
  const toolsAfter = await nativeArtifactTools(env); requireThat(toolsAfter.policySha256 === tools.policySha256 && toolsAfter.metadataSha256 === tools.metadataSha256 && toolsAfter.lockSha256 === tools.lockSha256, 'Inference tool policy changed during execution');
  const staged = path.join(directory, 'accepted.pro'); await writeFile(staged, rules); await rename(staged, outputFile);
  const report = { schema: 1, passed: true, standaloneDeliveryAcceptance: false, variant: inputs.variant, ...inspected, rulesSha256: sha(rules), scopedInputsSha256: sha(bytes), inputContentSha256: sha(JSON.stringify([...hashes])), toolSha256: builder.sha256, policySha256: tools.policySha256, helperSha256: hashes.get(helper), evidenceDirectory: path.relative(root, directory) };
  await writeFile(receiptFile, JSON.stringify(report, null, 2)); return report;
}
if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const args = process.argv.slice(2); requireThat(args.length === 4 && args[0] === '--inputs' && args[2] === '--output', 'Expected --inputs manifest --output rules.pro');
  console.log(JSON.stringify(await runInstrumentationKeepInference(args[1], args[3])));
}
