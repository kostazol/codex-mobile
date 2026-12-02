import { writeFile } from 'node:fs/promises';
import path from 'node:path';

// Invoke the unchanged TS owner facade. Only its private transport is replaced;
// no Desktop socket, source state or model is opened by this oracle.
export async function writeLegacyOwnerFixtures(directory) {
  const { DesktopStatus } = await import('../dist/legacy/services/bff/codex/ipc.js');
  const rows = [], rich = { message: { id: 'queued', text: 'Context Ω🙂', attachments: [{ kind: 'image', src: 'data:image/png;base64,AA==', localPath: 'C:\\synthetic\\image.png' }, { kind: 'file', localPath: 'C:\\synthetic\\notes.txt' }], extraContext: { preserve: true } }, serverSubmission: { id: 'native-queued', clientUserMessageId: 'native-user', input: [{ type: 'text', text: 'Context Ω🙂' }, { type: 'localImage', path: 'C:\\synthetic\\image.png' }] } };
  const defaults = { start: { result: { turn: { id: 'turn' } } }, stop: { ok: true, interruptedTurnId: 'turn', goalPauseError: null }, mcp: { ok: true }, queueSettings: { applied: true }, composer: { applied: true }, claim: { removed: rich }, set: { ok: true }, steer: { result: { turnId: 'turn' } } };
  async function add(kind, name, override = {}, input = {}, transport = false) {
    const status = new DesktopStatus(); let request;
    status.request = async (method, params, version, owner, timeoutMs) => {
      request = { method, params, version, owner, timeoutMs };
      if (transport) throw Error('Synthetic lost acknowledgement');
      return structuredClone({ resultType: 'success', method, result: defaults[kind], ...override });
    };
    const row = { kind, name, input, transport };
    try {
      let value;
      if (kind === 'start' || kind === 'stop') value = await status.command('owner', `thread-follower-${kind === 'start' ? 'start' : 'interrupt'}-turn`, { conversationId: 'fixture', expectedTurnId: 'turn', input: [{ type: 'text', text: 'Synthetic' }] });
      else if (kind === 'mcp') value = await status.replyMcpElicitation('owner', 'fixture', 42, { action: 'decline', content: null, _meta: null });
      else if (kind === 'queueSettings') value = await status.updateQueueSettings('owner', 'fixture', { model: 'next', effort: 'high' }, 'low');
      else if (kind === 'composer') value = await status.updateComposerSettings('owner', 'fixture', { model: 'next', effort: 'high', ...input }, { model: 'model', effort: 'low' });
      else if (kind === 'claim') value = await status.claimQueued('owner', 'fixture', 'queued');
      else if (kind === 'set') value = await status.setQueued('owner', 'fixture', [rich.message], ['discarded']);
      else value = await status.steerClaimed('owner', 'fixture', rich);
      row.expected = value ?? null;
    } catch (error) { row.error = { code: error.code, status: error.status, diagnostic: error.diagnostic ?? null }; }
    finally { status.close(); }
    row.request = request;
    row.reply = { resultType: 'success', method: request.method, result: defaults[kind], ...override };
    rows.push(row);
  }
  for (const kind of Object.keys(defaults)) {
    await add(kind, `${kind}-ack`); await add(kind, `${kind}-lost`, {}, {}, true);
    await add(kind, `${kind}-error`, { resultType: 'error', error: 'Synthetic owner error' });
    await add(kind, `${kind}-malformed`, { result: {} });
  }
  await add('start', 'start-known-refusal', { resultType: 'error', error: 'User-message admission is unavailable on this app-server transport' });
  await add('start', 'start-unresolved-refusal', { resultType: 'error', error: 'An earlier turn submission is not yet confirmed' });
  await add('start', 'start-lookalike-refusal', { resultType: 'error', error: 'An earlier turn submission is not yet confirmed ' });
  await add('stop', 'stop-wrong-turn', { result: { ok: true, interruptedTurnId: 'another' } });
  await add('stop', 'stop-partial-goal-pause', { result: { ok: true, interruptedTurnId: 'turn', goalPauseError: 'Synthetic error' } });
  await add('queueSettings', 'queue-settings-conflict', { result: { applied: false } });
  await add('composer', 'composer-conflict', { result: { applied: false } });
  await add('composer', 'composer-null-speed', {}, { serviceTier: null });
  await add('composer', 'composer-priority-speed', {}, { serviceTier: 'priority' });
  await add('claim', 'claim-explicit-null', { result: { removed: null } });
  await add('claim', 'claim-explicit-false', { result: { removed: false } });
  await writeFile(path.join(directory, 'owner-cases.json'), JSON.stringify({ rich, rows }));
}
