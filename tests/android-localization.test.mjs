import test from 'node:test';
import assert from 'node:assert/strict';
import { readdir, readFile, writeFile, mkdir } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import path from 'node:path';
import { parseResourceCatalog, validateResourceCatalogs, loadResourceCatalog, nativeKotlinFiles, scanNativeLabels, inspectLabelScan } from '../scripts/android-localization.mjs';
import { verifySecurityTools } from '../scripts/security-tools.mjs';
import { privateSecurityDirectory, removeSecuritySnapshot } from '../scripts/security-scans.mjs';

const res = new URL('../apps/android/app/src/main/res/', import.meta.url);
const source = new URL('../apps/android/app/src/main/java/dev/codex/mobile/', import.meta.url);
function formats(value) {
  let implicit = 1;
  return [...value.matchAll(/(?<!%)%(?:([1-9]\d*)\$)?(?:[\d.]+)?([sdif])/g)]
    .map(match => `${match[1] ?? implicit++}:${match[2]}`).sort();
}
async function catalog(folder) {
  const directory = new URL(`${folder}/`, res), entries = new Map();
  for (const name of await readdir(directory)) if (name.endsWith('.xml')) {
    const xml = await readFile(new URL(name, directory), 'utf8');
    for (const match of xml.matchAll(/<(string|plurals)\s+name="([^"]+)"[^>]*>([\s\S]*?)<\/\1>/g)) {
      assert(!entries.has(match[2]), `Duplicate resource ${folder}/${match[2]}`);
      assert(match[3].trim(), `Empty resource ${folder}/${match[2]}`);
      const forms = match[1] === 'string' ? [match[3]] : [...match[3].matchAll(/<item\s+quantity="[^"]+"[^>]*>([\s\S]*?)<\/item>/g)].map(item => item[1]);
      entries.set(match[2], forms);
    }
  }
  return entries;
}

test('native English and Russian resource catalogs retain every label and matching format arguments', async () => {
  const english = await catalog('values'), russian = await catalog('values-ru');
  assert.deepEqual([...russian.keys()].sort(), [...english.keys()].sort());
  for (const [name, values] of english) {
    const expected = formats(values[0]);
    for (const value of [...values, ...russian.get(name)]) assert.deepEqual(formats(value), expected, `Format arguments differ for ${name}`);
  }
});

test('owned native labels cannot reintroduce direct English literals or force a locale', async () => {
  const problems = [];
  for (const name of (await readdir(source)).filter(value => value.endsWith('.kt'))) {
    const text = await readFile(new URL(name, source), 'utf8');
    assert(!/Locale\.setDefault\s*\(|setApplicationLocales\s*\(/.test(text), `${name} overrides the system language`);
    for (const expression of [/\b(?:Text|OptionRow)\(\s*"((?:\\.|[^"\\])*)"/g, /\b(?:ChatIcon|ComposerIcon)\([^,\n]+,\s*"((?:\\.|[^"\\])*)"/g]) {
      for (const match of text.matchAll(expression)) {
        const value = match[1];
        if (!value.includes('$') && /[A-Za-z]/.test(value) && value !== 'Codex') problems.push(`${name}: ${value}`);
      }
    }
  }
  assert.deepEqual(problems, [], 'Put app-owned labels in paired Android resources');
});


test('native dynamic labels and accessibility use resources across every parsed Kotlin source', async () => {
  const root = fileURLToPath(new URL('../', import.meta.url)), tools = await verifySecurityTools();
  const rule = path.join(root, 'security/android-ui-labels.yml');
  const result = await scanNativeLabels(tools, fileURLToPath(source), rule, root);
  assert.deepEqual(result.findings, [], 'Put owned labels in resources; findings contain only file/line coordinates');
  // The legacy direct-label/locale test remains; also inventory nested source files.
  for (const file of result.files) assert(!/Locale\.setDefault\s*\(|setApplicationLocales\s*\(/.test(await readFile(file, 'utf8')), `${path.basename(file)} overrides the system language`);
  const privateDirectory = await privateSecurityDirectory();
  try {
    const directory = path.join(privateDirectory, 'labels'); await mkdir(directory);
    // Actual local-flow regressions missed by the former regex, including nested
    // templates and named arguments. No source text is emitted by the scanner.
    const lines = [
      'fun labels(phase: String, busy: Boolean, source: String, duration: Long) {',
      '    Text("Direct owned caption")',
      '    val label = when (phase) { "recording" -> "Recording…"; else -> source }',
      '    Text(label)',
      '    Text(if (busy) "Retry transcription" else source)',
      '    Text("$duration milliseconds")',
      '    stateDescription = "${if (busy) "current" else "saved"}"',
      '    Text(text = "Named owned caption")',
      '    Text(source)',
      '    Text("$source")',
      '    Text(if (phase == "recording") source else source)',
      '    Text(stringResource(R.string.label))',
      '    val localized = pluralStringResource(R.plurals.duration, 2, duration)',
      '    Text(localized)',
      '    Text("Codex")',
      '    Text(source.removePrefix("GPT-").removePrefix("GPT‑"))',
      '    Text(source.split("\\n").joinToString("\\n"))',
      '    Text(goalStatus(ThreadGoal("", status = "unknown", tokensUsed = 0)))',
      '    Text(ThreadGoal("Owned fallback objective", status = "unknown", tokensUsed = 0).objective)',
      '    val russian = if (busy) "Запись…" else source',
      '    Text(russian)',
      '    contentDescription = "Отправить"',
      '    Text(if (busy) "目標" else source)',
      '    Text("↗")',
      '}',
    ];
    await writeFile(path.join(directory, 'labels.kt'), lines.join('\n'));
    const controls = await scanNativeLabels(tools, directory, rule, root);
    assert.deepEqual(controls.findings.map(item => item.line), [2, 4, 5, 6, 7, 8, 19, 21, 22, 23]);
    assert.equal((await nativeKotlinFiles(directory)).length, 1);
  } finally { await removeSecuritySnapshot(privateDirectory); }
});

test('localization catalog gate rejects missing types quantities duplicates and format arguments', async () => {
  const english = await loadResourceCatalog(fileURLToPath(new URL('values/', res)), 'en');
  const russian = await loadResourceCatalog(fileURLToPath(new URL('values-ru/', res)), 'ru');
  validateResourceCatalogs(english, russian);
  const str = '<resources><string name="sample">%1$d value</string></resources>';
  const en = parseResourceCatalog([str], 'en');
  const ruPlural = '<plurals name="sample"><item quantity="one">%1$d</item><item quantity="few">%1$d</item><item quantity="many">%1$d</item><item quantity="other">%1$d</item></plurals>';
  const parseRu = xml => parseResourceCatalog([`<resources>${xml}</resources>`], 'ru');
  assert.throws(() => validateResourceCatalogs(en, parseRu(ruPlural)), /types differ/);
  assert.throws(() => validateResourceCatalogs(en, parseRu('<string name="sample">%1$s значение</string>')), /arguments differ/);
  assert.throws(() => validateResourceCatalogs(en, parseRu('<string name="different">%1$d значение</string>')), /names differ/);
  assert.throws(() => parseRu(ruPlural.replace('<item quantity="few">%1$d</item>', '')), /plural forms/);
  assert.throws(() => parseRu(ruPlural.replace('<item quantity="few">%1$d</item>', '<item quantity="one">%1$d</item>')), /Duplicate/);
  assert.throws(() => parseResourceCatalog([str, str], 'en'), /Duplicate/);
  assert.throws(() => parseRu('<string name="sample"></string>'), /empty/);
  assert.throws(() => parseRu('<string name="sample">unfinished'), /Unparsed/);
});

test('native label gate refuses scanner errors malformed output and omitted source coverage', () => {
  const cwd = process.cwd(), files = [path.join(cwd, 'nested/labels.kt')];
  const good = { results: [], errors: [], paths: { scanned: files } };
  const inspect = data => inspectLabelScan({ status: 0, stdout: JSON.stringify(data) }, files, cwd);
  assert.deepEqual(inspect(good), []);
  assert.throws(() => inspectLabelScan({ status: 2, stdout: JSON.stringify(good) }, files, cwd), /complete/);
  assert.throws(() => inspectLabelScan({ status: 0, stdout: 'incomplete' }, files, cwd), /JSON/);
  assert.throws(() => inspect({ ...good, errors: [{ type: 'Timeout' }] }), /incomplete/);
  assert.throws(() => inspect({ ...good, paths: { scanned: [] } }), /omitted/);
  assert.throws(() => inspect({ ...good, paths: { scanned: [...files, ...files] } }), /duplicated/);
  assert.throws(() => inspect({ ...good, results: [{ check_id: 'unexpected', path: files[0], start: { line: 1 } }] }), /unrecognized/);
});
