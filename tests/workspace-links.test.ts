import test from 'node:test';
import assert from 'node:assert/strict';
import path from 'node:path';
import { mkdtemp, writeFile, rm } from 'node:fs/promises';
import os from 'node:os';
import { projectMessage, sourceAttachments } from '#legacy-bff/codex/message-attachments';
import { readHistoricalMedia } from '#legacy-bff/historical-media';

test('published assistant file link has a stable attachment identity and bounded workspace preview', async () => {
  const cwd = await mkdtemp(path.join(os.tmpdir(), 'codex-mobile-link-'));
  try {
    const file = path.join(cwd, 'Guide with spaces.md'); await writeFile(file, '# Synthetic guide');
    const item = { id: 'answer', type: 'agentMessage', text: `[Guide](<${file}:2>)` };
    const message = projectMessage(item, 'fallback', 2048, { cwd });
    assert.equal(message.attachments?.length, 1);
    assert.equal(message.attachments?.[0]?.name, 'Guide with spaces.md');
    const source = sourceAttachments(item, { cwd })[0]!;
    const media = await readHistoricalMedia({ attachment: source, cwd }, { uploadsDirectory: path.join(cwd, 'uploads') });
    assert.equal(media.data.toString(), '# Synthetic guide');
    assert.match(media.mimeType, /^text\/plain/);
    assert.deepEqual(sourceAttachments(item, { cwd })[0]?.descriptor, source.descriptor);
  } finally { assert.ok(path.basename(cwd).startsWith('codex-mobile-link-')); await rm(cwd, { recursive: true }); }
});

test('workspace links do not authorize plain text, user markup, code, credentials or outside files', () => {
  const cwd = path.resolve('synthetic-workspace');
  for (const text of [`${cwd}/notes.md`, '`[file](notes.md)`', '```\n[file](notes.md)\n```']) assert.equal(sourceAttachments({ id: 'a', type: 'agentMessage', text }, { cwd }).length, 0);
  assert.equal(sourceAttachments({ id: 'u', type: 'userMessage', content: [{ type: 'text', text: '[File](notes.md)' }] }, { cwd }).length, 0);
  for (const target of ['../private.txt', '.env', '.git/config', '.local/bff/devices.json', 'file://remote/private.txt', 'https://example.com/a']) {
    const source = sourceAttachments({ id: 'a', type: 'agentMessage', text: `[file](${target})` }, { cwd });
    assert.ok(source.length === 0 || source.every(item => !item.descriptor.canOpen), target);
  }
});
