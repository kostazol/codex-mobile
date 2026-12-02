import assert from 'node:assert/strict';
import test from 'node:test';
import { projectActivityDetail } from '#legacy-bff/codex/activity-detail';

test('selected terminal detail exposes command, failed output and actual exit code', () => {
  const detail = projectActivityDetail('chat', 'turn', 'cmd', { item: { id: 'cmd', type: 'commandExecution', command: 'dotnet test example.sln', aggregatedOutput: 'One synthetic check failed.', exitCode: 1, status: 'failed', cwd: '/private/path', arguments: { hidden: 'must not leak' } } });
  assert.equal(detail.available, true); assert.equal(detail.command, 'dotnet test example.sln');
  assert.equal(detail.output, 'One synthetic check failed.'); assert.equal(detail.exitCode, 1); assert.equal(detail.status, 'failed');
  assert.equal(detail.truncated, false); assert.ok(!JSON.stringify(detail).includes('must not leak')); assert.ok(!JSON.stringify(detail).includes('/private/path'));
});
test('detail rejects a mismatched item and never exposes raw reasoning or arbitrary tool arguments', () => {
  for (const entry of [undefined, { id: 'different', type: 'commandExecution', command: 'wrong item' }, { id: 'id', type: 'reasoning', content: ['PRIVATE_REASONING'], summary: ['Published summary'] }, { id: 'id', type: 'mcpToolCall', server: 'example', tool: 'inspect', arguments: { token: 'SECRET' }, result: { structuredContent: { secret: 'SECRET' } } }]) {
    const detail = projectActivityDetail('chat', 'turn', 'id', entry);
    assert.equal(detail.available, false); assert.equal(detail.command, null); assert.equal(detail.output, null);
    assert.ok(!/PRIVATE_REASONING|SECRET|wrong item/.test(JSON.stringify(detail)));
  }
});
test('tool detail projects only explicit text result blocks, including dynamic results', () => {
  const mcp = projectActivityDetail('chat', 'turn', 'mcp', { id: 'mcp', type: 'mcpToolCall', server: 'example', tool: 'read', status: 'completed', result: { content: [{ type: 'text', text: 'Synthetic output' }, { type: 'image', data: 'HIDDEN_IMAGE' }, { type: 'resource', resource: { text: 'HIDDEN_RESOURCE' } }] }, arguments: { text: 'HIDDEN_ARGUMENT' } });
  assert.equal(mcp.output, 'Synthetic output'); assert.equal(mcp.available, true); assert.equal(mcp.command, null);
  assert.ok(!JSON.stringify(mcp).includes('HIDDEN_'));
  const dynamic = projectActivityDetail('chat', 'turn', 'dynamic', { id: 'dynamic', type: 'dynamicToolCall', namespace: 'functions', tool: 'example', status: 'completed', contentItems: [{ type: 'inputText', text: 'Dynamic result' }] });
  assert.equal(dynamic.output, 'Dynamic result');
});
test('detail bounds encoded JSON, marks truncation and does not mutate source', () => {
  const entry = { id: 'cmd', type: 'commandExecution', status: 'completed', command: '\u0001\\"🙂'.repeat(20000), aggregatedOutput: '\u0002\\"🙂'.repeat(100000), exitCode: 0 };
  const originalCommand = entry.command, originalOutput = entry.aggregatedOutput;
  const detail = projectActivityDetail('chat', 'turn', 'cmd', entry);
  assert.equal(detail.available, true); assert.equal(detail.truncated, true); assert.ok(Buffer.byteLength(JSON.stringify(detail)) <= 65536);
  assert.ok(Buffer.byteLength(detail.command!) <= 12288); assert.ok(Buffer.byteLength(detail.output!) <= 32768);
  assert.equal(entry.command, originalCommand); assert.equal(entry.aggregatedOutput, originalOutput);
  assert.ok(!JSON.stringify(detail).includes('�'));
});
