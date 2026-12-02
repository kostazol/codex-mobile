import { readdir, readFile, writeFile, lstat } from 'node:fs/promises';
import path from 'node:path';
import { captureSecurityCommand, privateSecurityDirectory } from './security-scans.mjs';

export function formatArguments(value) {
  let implicit = 1;
  return [...value.matchAll(/(?<!%)%(?:([1-9]\d*)\$)?(?:[\d.]+)?([sdif])/g)]
    .map(match => `${match[1] ?? implicit++}:${match[2]}`).sort();
}

/** Validate the string/plural resource subset; Android compilation checks XML syntax. */
export function parseResourceCatalog(documents, language) {
  const catalog = new Map(), quantities = language === 'ru' ? ['few', 'many', 'one', 'other'] : ['one', 'other'];
  for (const xml of documents) {
    const matches = [...xml.matchAll(/<(string|plurals)\s+name="([^"]+)"[^>]*>([\s\S]*?)<\/\1>/g)];
    if (matches.length !== [...xml.matchAll(/<(?:string|plurals)\s/g)].length) throw Error('Unparsed localization declaration.');
    for (const [, type, name, content] of matches) {
      if (catalog.has(name) || !content.trim()) throw Error(`Duplicate or empty resource: ${name}`);
      const forms = new Map();
      if (type === 'string') forms.set('string', content);
      else {
        const items = [...content.matchAll(/<item\s+quantity="([^"]+)"[^>]*>([\s\S]*?)<\/item>/g)];
        if (items.length !== [...content.matchAll(/<item\b/g)].length) throw Error(`Unparsed plural: ${name}`);
        for (const [, quantity, value] of items) {
          if (forms.has(quantity) || !value.trim()) throw Error(`Duplicate or empty plural form: ${name}`);
          forms.set(quantity, value);
        }
        if (JSON.stringify([...forms.keys()].sort()) !== JSON.stringify(quantities)) throw Error(`Missing or unexpected ${language} plural forms: ${name}`);
      }
      catalog.set(name, { type, forms });
    }
  }
  if (!catalog.size) throw Error('Resource catalog is empty.');
  return catalog;
}

export function validateResourceCatalogs(english, russian) {
  if (JSON.stringify([...english.keys()].sort()) !== JSON.stringify([...russian.keys()].sort())) throw Error('Localized resource names differ.');
  for (const [name, entry] of english) {
    const translated = russian.get(name);
    if (entry.type !== translated.type) throw Error(`Localized resource types differ: ${name}`);
    const argumentsFor = value => JSON.stringify(formatArguments(value));
    const expected = argumentsFor(entry.forms.values().next().value);
    for (const value of [...entry.forms.values(), ...translated.forms.values()]) if (argumentsFor(value) !== expected) throw Error(`Localized format arguments differ: ${name}`);
  }
}

export async function loadResourceCatalog(directory, language) {
  const names = (await readdir(directory)).filter(name => name.endsWith('.xml')).sort();
  return parseResourceCatalog(await Promise.all(names.map(name => readFile(path.join(directory, name), 'utf8'))), language);
}

export async function nativeKotlinFiles(directory) {
  const files = [];
  async function visit(base) {
    for (const name of (await readdir(base)).sort()) {
      const file = path.join(base, name), info = await lstat(file);
      if (info.isSymbolicLink()) throw Error('Linked native sources cannot satisfy localization coverage.');
      if (info.isDirectory()) await visit(file);
      else if (name.endsWith('.kt')) {
        if (!info.isFile()) throw Error('Native source is unavailable.');
        files.push(path.resolve(file));
      }
    }
  }
  await visit(directory);
  if (!files.length) throw Error('Native localization input is empty.');
  return files;
}

/** Fail closed on incomplete AST/taint coverage; never expose raw source/findings. */
export function inspectLabelScan(result, files, cwd) {
  if (result.status !== 0) throw Error('Native label scanner did not complete cleanly.');
  let data; try { data = JSON.parse(result.stdout); } catch { throw Error('Native label scanner returned invalid JSON.'); }
  if (!Array.isArray(data.results) || !Array.isArray(data.errors) || data.errors.length || !Array.isArray(data.paths?.scanned)) throw Error('Native label scanner reported incomplete parsing or coverage.');
  const normalize = value => { const resolved = path.resolve(cwd, value); return process.platform === 'win32' ? resolved.toLowerCase() : resolved; };
  const expected = files.map(normalize).sort(), actual = data.paths.scanned.map(normalize).sort();
  if (JSON.stringify(actual) !== JSON.stringify(expected)) throw Error('Native label scanner omitted or duplicated source inputs.');
  return data.results.map(row => {
    if (row.check_id !== 'owned-kotlin-ui-literal' || !expected.includes(normalize(row.path)) || !Number.isSafeInteger(row.start?.line) || row.start.line < 1) throw Error('Native label scanner returned an unrecognized finding.');
    return { file: path.relative(cwd, path.resolve(cwd, row.path)).replaceAll('\\', '/'), line: row.start.line };
  });
}

export async function scanNativeLabels(tools, directory, rule, cwd) {
  const files = await nativeKotlinFiles(directory);
  const result = captureSecurityCommand(tools.paths.opengrep, ['scan', '--config', rule, '--disable-version-check', '--no-git-ignore', '--no-rewrite-rule-ids', '--strict', '--json', '--jobs=2', '--timeout=10', path.resolve(directory)], { cwd, timeout: 60000 });
  try { return { files, findings: inspectLabelScan(result, files, cwd) }; }
  catch (failure) {
    // Native diagnostics can include source and private paths. Retain them in
    // the owner-only ignored scan directory, never in TAP/CI logs or artifacts.
    const diagnostic = await privateSecurityDirectory();
    await writeFile(path.join(diagnostic, 'native-label-failure.json'), JSON.stringify({ status: result.status, stdout: result.stdout, stderr: result.stderr }));
    throw Error(`${failure.message} Private diagnostic: ${path.basename(diagnostic)}.`);
  }
}
