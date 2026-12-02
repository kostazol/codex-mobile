import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { inspectInstrumentationInference } from '../scripts/instrumentation-keeps.mjs';
const policyFile = JSON.parse(await readFile(new URL('../contracts/performance-policy.json', import.meta.url), 'utf8'));
const policy = { ...policyFile.instrumentationKeepInference, compilerVersion: policyFile.artifactInspection.compilerVersion, preserveReferencedApiNames: false };
const encode = text => Buffer.from(text).toString('base64');
const controls = `CONTROL\tpositive\t0\nCONTROL\tnegative\t${encode('Linferenceprobe/Target;->probe()V')}\t${encode('Linferenceprobe/Source;->run()V')}\n`;
const missing = (descriptor, caller = descriptor.replace('Landroidx/test/internal/runner/hidden/ExposedInstrumentationApi;', 'Landroidx/test/runner/MonitoringInstrumentation;'), kind = 'method') => `MISSING\t${kind}\t${encode(descriptor)}\t${encode(caller)}\n`;
const platform = policy.platformMethods.map(value => 'Landroidx/test/internal/runner/hidden/ExposedInstrumentationApi;->execStartActivity' + value);
const output = (rows = []) => `${controls}NATIVE\t${encode(policy.compilerVersion)}\nCLASSES\t2\t3\t0\n${rows.join('')}OK\t${rows.length}\n`;
const classes = ['sample/Main.class', 'sample/State.class'];
const rules = '-keep,allowobfuscation class sample.Main {\n  public static void run();\n}\n-keep enum sample.State {\n  public static sample.State READY;\n}\n';
const inspect = (text = output(), value = rules, targets = classes) => inspectInstrumentationInference(text, value, targets, policy);

test('instrumentation keep admission preserves exact inferred methods enums and the five reviewed platform signatures', () => {
  for (const rows of [[], platform.slice(0, 1).map(value => missing(value)), platform.map(value => missing(value))]) {
    const result = inspect(output(rows)); assert.equal(result.keptClasses, 2); assert.equal(result.reviewedPlatformMethods.length, rows.length);
  }
});
test('instrumentation keep admission refuses unknown missing classes methods callers duplicates and diagnostic records', () => {
  for (const row of [missing('Lsample/Main;->unknown()V'), missing(platform[0], 'Lsample/Main;->run()V'), missing(platform[0], undefined, 'other'), missing(platform[0], 'non-method-context'), missing(platform[0], platform[0]), `DIAGNOSTIC\twarning\t${encode('unexpected')}\n`]) assert.throws(() => inspect(output([row])));
  assert.throws(() => inspect(output([missing(platform[0]), missing(platform[0])])));
  assert.throws(() => inspect(output([missing(platform[0] + 'different')])));
});
test('instrumentation keep admission requires real positive and missing-method controls exact tool version and complete inventories', () => {
  for (const changed of [output().replace(controls, ''), output().replace('CONTROL\tpositive\t0', 'CONTROL\tpositive\t1'), output().replace(encode('Linferenceprobe/Target;->probe()V'), encode('Linferenceprobe/Target;->different()V')), output().replace(encode(policy.compilerVersion), encode('different')), output().replace('CLASSES\t2', 'CLASSES\t1'), output().replace('OK\t0', 'OK\t1'), output().replace('OK\t0\n', ''), output() + 'extra\n', output().replace('NATIVE\t', 'NATIVE\t!')]) assert.throws(() => inspect(changed));
  assert.throws(() => inspect(output(), rules, ['sample/Main.class', 'sample/Main.class']));
  assert.throws(() => inspect(output().replace('CLASSES\t2\t3', 'CLASSES\t2\t0')));
});
test('instrumentation keep admission refuses blanket global wildcard malformed and foreign-holder rules', () => {
  for (const changed of [rules.replace('sample.Main', '**'), rules.replace('sample.Main', 'foreign.Main'), rules.replace('public static void run();', '*;'), rules + '-dontoptimize\n', rules.replace('-keep,allowobfuscation class', '-keep class'), rules.replace('public static void run();', 'public static void run();\n  public static void run();'), rules.slice(0, -2), rules + rules, '']) assert.throws(() => inspect(output(), changed));
});

test('stable binary API inference preserves exact referenced names while keeping legacy obfuscatable receipts readable', () => {
  const current = { ...policy, preserveReferencedApiNames: true };
  const stableOutput = output().replace('NATIVE\t', 'MODE\tpreserve-referenced-names\nNATIVE\t');
  const stableRules = rules.replaceAll('-keep,allowobfuscation', '-keep');
  assert.equal(inspectInstrumentationInference(stableOutput, stableRules, classes, current).keptClasses, 2);
  assert.equal(inspect().keptClasses, 2);
  assert.equal(policyFile.instrumentationKeepInference.preserveReferencedApiNames, true);
  for (const [text, value, selected] of [[output(), stableRules, current], [stableOutput, rules, current], [stableOutput, stableRules, policy], [stableOutput.replace('preserve-referenced-names', 'unknown'), stableRules, current]]) assert.throws(() => inspectInstrumentationInference(text, value, classes, selected));
});
test('stable binary API inference still rejects blanket members global bypasses and holders outside the target', () => {
  const current = { ...policy, preserveReferencedApiNames: true }, text = output().replace('NATIVE\t', 'MODE\tpreserve-referenced-names\nNATIVE\t');
  const stable = rules.replaceAll('-keep,allowobfuscation', '-keep');
  for (const value of [stable.replace('sample.Main', '**'), stable.replace('sample.Main', 'foreign.Main'), stable.replace('public static void run();', '*;'), stable + '-dontobfuscate\n', stable + '-dontoptimize\n', stable + stable]) assert.throws(() => inspectInstrumentationInference(text, value, classes, current));
});
