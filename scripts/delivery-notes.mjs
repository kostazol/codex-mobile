import { lstat, mkdir, readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { impactDirectory } from './impact-proof.mjs';
import { hash } from './impact-util.mjs';
import { assertReleasePath } from './release-paths.mjs';

const notesLimit = 64 * 1024;
const sha256 = /^[a-f0-9]{64}$/;
const requiredSections = [
  { language: 'Русский', sections: ['Изменения'] },
  { language: 'English', sections: ['Changes'] }
];
const validationReportHeadings = /^(?:validation|verification|testing|checks|test results|validation results|проверки|валидация|тестирование|результаты проверок|результаты тестирования)$/iu;
const ensure = (ok, message) => { if (!ok) throw Error(message); };

function meaningfulSection(content, stageNames) {
  return content.split('\n').map(line => line.trim().replace(/^(?:[-*+] |\d+\. )/, '')).some(line => {
    if (line.startsWith('#') || !/\p{L}/u.test(line) || (line.match(/[\p{L}\p{N}]+/gu) ?? []).length < 2) return false;
    const plain = line.replace(/[*_`]/g, '').replace(/[.!]+$/, '').trim();
    const tokens = plain.toLowerCase().split(/[\s,;+():/]+/).filter(Boolean);
    const scopeOnly = tokens.every(token => /^(?:codex|mobile|bridge|android|windows|macos|apk|setup|public|private|owner|preview|version|release|update|build|and|пк|релиз|версия|обновление|предпросмотр|сборка|и|v?\d+(?:\.\d+)*(?:-[a-z\d.-]+)?)$/iu.test(token));
    const stagesOnly = tokens.every(token => stageNames.includes(token));
    return !scopeOnly && !stagesOnly
      && !/^(?:TODO\b.*|TBD\b.*|N\/A|placeholder|заполнить|описание позже|release notes|bug fixes and improvements|various fixes|исправления и улучшения|all tests passed|проверки пройдены|все проверки пройдены)$/iu.test(plain)
      && !/^Selected impact validation passed\b/i.test(line);
  });
}

// Freeze the body as UTF-8 with LF line endings and a single final newline.
// A structural check rejects generic templates and dedicated validation reports.
// The author verifies the changes and product limitations against the evidence.
function normalizeReleaseNotes(bytes) {
  ensure(bytes.length > 0 && bytes.length <= notesLimit, 'Release notes must be a nonempty Markdown file of at most 64 KiB');
  let text;
  try { text = new TextDecoder('utf-8', { fatal: true }).decode(bytes); }
  catch { throw Error('Release notes must use UTF-8'); }
  ensure(!/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]/.test(text), 'Release notes contain invalid control characters');
  return text.replace(/\r\n?/g, '\n').trimEnd() + '\n';
}

function visibleMarkdown(text) {
  let fence = null;
  const comments = new RegExp('<!--[\\s\\S]*?(?:-->|$)', 'g');
  return text.replace(comments, '').split('\n').filter(line => {
    const marker = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line);
    if (!fence && marker) { fence = marker[1]; return false; }
    if (fence && marker && marker[1][0] === fence[0] && marker[1].length >= fence.length && !marker[2].trim()) {
      fence = null; return false;
    }
    return !fence;
  }).join('\n');
}

function validateReleaseNotes(text, stages) {
  const visible = visibleMarkdown(text);
  const stageNames = stages.map(stage => stage.toLowerCase());
  const allHeadings = [...visible.matchAll(/^(#{1,6}) +([^\n]+?)[ \t]*$/gm)];
  ensure(!allHeadings.some(heading => validationReportHeadings.test(heading[2])),
    'Release notes omit validation reports; retain them in validation evidence');
  const headings = allHeadings.filter(heading => heading[1].length <= 2);
  for (const { language, sections } of requiredSections) {
    const languageMatches = headings.filter(heading => heading[1] === '#' && heading[2] === language);
    ensure(languageMatches.length === 1, `Release notes require one # ${language} heading`);
    const start = headings.indexOf(languageMatches[0]);
    const end = headings.findIndex((heading, index) => index > start && heading[1] === '#');
    const sectionHeadings = headings.slice(start + 1, end === -1 ? headings.length : end);
    for (const section of sections) {
      const matches = sectionHeadings.filter(heading => heading[2] === section);
      ensure(matches.length === 1, `Release notes require ## ${section} under # ${language}`);
      const heading = matches[0];
      const next = headings[headings.indexOf(heading) + 1];
      ensure(meaningfulSection(visible.slice(heading.index + heading[0].length, next?.index), stageNames),
        `Release notes require concrete content in ## ${section} under # ${language}`);
    }
  }
}

const frozenPath = digest => `${impactDirectory}/delivery/notes/${digest}.md`;

export async function checkReleaseNotes(root, notesFile, stages = []) {
  ensure(typeof notesFile === 'string' && notesFile, 'Provide substantive bilingual release notes with --notes-file');
  const file = path.resolve(root, notesFile);
  const relative = path.relative(root, file);
  ensure(relative && relative !== '..' && !relative.startsWith('..' + path.sep) && !path.isAbsolute(relative)
    && path.extname(relative).toLowerCase() === '.md', 'Release notes must be a Markdown file inside the workspace');
  await assertReleasePath(file, [path.join(root, '.local/bff')]);
  const info = await lstat(file);
  ensure(info.isFile() && info.size > 0 && info.size <= notesLimit, 'Release notes must be a nonempty Markdown file of at most 64 KiB');
  const text = normalizeReleaseNotes(await readFile(file));
  validateReleaseNotes(text, stages);
  const bytes = Buffer.from(text);
  ensure(bytes.length <= notesLimit, 'Canonical release notes exceed 64 KiB');
  return bytes;
}

export async function freezeReleaseNotes(root, notesFile, stages = []) {
  const bytes = await checkReleaseNotes(root, notesFile, stages);
  const digest = hash(bytes);
  const destination = path.join(root, frozenPath(digest));
  await assertReleasePath(destination, [path.join(root, '.local/bff')]);
  await mkdir(path.dirname(destination), { recursive: true });
  try { await writeFile(destination, bytes, { flag: 'wx' }); }
  catch (error) {
    if (error.code !== 'EEXIST') throw error;
    await assertReleasePath(destination, [path.join(root, '.local/bff')]);
    ensure((await readFile(destination)).equals(bytes), 'Existing frozen release notes differ from their digest');
  }
  return { file: frozenPath(digest), sha256: digest, sizeBytes: bytes.length };
}

export async function readFrozenReleaseNotes(root, notes, stages = []) {
  ensure(notes && sha256.test(notes.sha256) && notes.file === frozenPath(notes.sha256)
    && Number.isSafeInteger(notes.sizeBytes) && notes.sizeBytes > 0 && notes.sizeBytes <= notesLimit,
    'Missing or invalid frozen release notes; run deliver prepare with --notes-file');
  const file = path.join(root, notes.file);
  await assertReleasePath(file, [path.join(root, '.local/bff')]);
  const info = await lstat(file);
  ensure(info.isFile() && info.size === notes.sizeBytes, 'Frozen release notes changed');
  const bytes = await readFile(file);
  ensure(hash(bytes) === notes.sha256, 'Frozen release notes changed');
  const text = normalizeReleaseNotes(bytes);
  ensure(Buffer.from(text).equals(bytes), 'Frozen release notes are not canonical');
  validateReleaseNotes(text, stages);
  return { file, text };
}
