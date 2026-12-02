import test from 'node:test';
import assert from 'node:assert/strict';
import { adapterQueueCases, verifyQueueCases } from '../scripts/queue-compatibility.js';
test('accepted queue actions survive every native and Desktop attachment representation', async () => verifyQueueCases(await adapterQueueCases()));
test('the former native rich-input and Desktop pending bans fail the compatibility contract', async () => {
  const cases = await adapterQueueCases();
  for (const id of ['server-native-image', 'desktop-native-mobile-inline', 'desktop-pending-file']) {
    const lost = structuredClone(cases); lost.find(item => item.id === id)!.page.items[0]!.editable = false;
    assert.throws(() => verifyQueueCases(lost), /accepted Edit action disappeared/);
  }
});
