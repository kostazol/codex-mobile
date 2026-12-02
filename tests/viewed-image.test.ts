import test from 'node:test';
import assert from 'node:assert/strict';
import { projectTimeline } from '#legacy-bff/codex/timeline';
import { projectTurn } from '#legacy-bff/codex/history-adapter';
import { sourceAttachments } from '#legacy-bff/codex/message-attachments';
import { Ajv } from 'ajv';
import { timelinePageSchema } from '../contracts/schemas.js';
import path from 'node:path';
import os from 'node:os';
import { mkdtemp, mkdir, writeFile, rm } from 'node:fs/promises';
import { readHistoricalMedia } from '#legacy-bff/historical-media';

const image = { id: 'viewed-image', type: 'imageView', path: 'C:/Synthetic/workspace/artifacts/screenshot.png' };

test('viewed images stay in source order with a safe attachment instead of disappearing', () => {
  const rows = [{ id: 'before', type: 'agentMessage', text: 'Checking the screenshot.' },
    { item: image, completedAtMs: 1000 }, { id: 'after', type: 'agentMessage', text: 'Checked.' }];
  const page = projectTimeline('chat', 'turn', rows, null, [], { cwd: 'C:/Synthetic/workspace' });
  assert.deepEqual(page.events.map(event => [event.id, event.kind]), [['before', 'message'], ['viewed-image', 'activity'], ['after', 'message']]);
  const activity = (page.events[1] as any).activity;
  assert.equal(activity.title, 'Viewed an image');
  assert.equal(activity.status, 'completed');
  assert.equal(activity.image.itemId, image.id);
  assert.equal(activity.image.name, 'screenshot.png');
  assert.equal(activity.image.kind, 'image');
  assert.equal(page.truncated, false);
  assert.ok(!JSON.stringify(page).includes('Synthetic'));
  assert.equal(new Ajv().validate(timelinePageSchema, page), true);
});

test('summary history and exact media lookup share the viewed-image source identity', () => {
  const turn = projectTurn({ id: 'turn', status: 'completed', items: [image] }, { cwd: 'C:/Synthetic/workspace' });
  const media = sourceAttachments(image, { cwd: 'C:/Synthetic/workspace' });
  assert.equal(media.length, 1);
  assert.equal((turn.activity?.[0] as any)?.image.id, media[0]?.descriptor.id);
  assert.equal(media[0]?.source.value, image.path);
  assert.equal(turn.messages.length, 0, 'A viewed image is activity, not an invented user/assistant message');
});

test('unavailable viewed images retain an honest activity row without authorizing URLs or plain paths', () => {
  const page = projectTimeline('chat', 'turn', [{ ...image, path: 'https://invalid.example/private.png' }], null);
  assert.equal(page.events.length, 1);
  assert.equal((page.events[0] as any).activity.image.canOpen, false);
  assert.equal(sourceAttachments({ id: 'text', type: 'agentMessage', text: image.path }).length, 0);
});

test('viewed image bytes require exact native provenance, workspace bounds and image signatures', async () => {
  const directory = await mkdtemp(path.join(os.tmpdir(), 'codex-viewed-image-'));
  const cwd = path.join(directory, 'workspace'), uploadsDirectory = path.join(directory, 'uploads');
  await mkdir(cwd); await mkdir(uploadsDirectory);
  const png = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=', 'base64');
  const file = path.join(cwd, 'screenshot.png'), outside = path.join(directory, 'outside.png');
  await writeFile(file, png); await writeFile(outside, png);
  const source = (value: string) => ({ attachment: sourceAttachments({ ...image, path: value })[0]!, cwd });
  try {
    const result = await readHistoricalMedia(source(file), { uploadsDirectory });
    assert.deepEqual(result.data, png); assert.equal(result.mimeType, 'image/png');
    await assert.rejects(readHistoricalMedia(source(outside), { uploadsDirectory }), (e: any) => e.code === 'attachment_unavailable');
    const userInput = sourceAttachments({ id: 'user', type: 'userMessage', content: [{ type: 'localImage', path: file }] })[0]!;
    await assert.rejects(readHistoricalMedia({ attachment: userInput, cwd }, { uploadsDirectory }), (e: any) => e.code === 'attachment_unavailable');
    await writeFile(file, 'not an image');
    await assert.rejects(readHistoricalMedia(source(file), { uploadsDirectory }), (e: any) => e.code === 'attachment_format_unsupported');
  } finally {
    assert.ok(path.resolve(directory).startsWith(path.resolve(os.tmpdir()) + path.sep));
    await rm(directory, { recursive: true, force: true });
  }
});
