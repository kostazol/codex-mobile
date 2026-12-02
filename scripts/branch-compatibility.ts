import { mkdir, writeFile } from 'node:fs/promises';
import { projectTurn } from '#legacy-bff/codex/history-adapter';
import { page } from '#legacy-bff/domain';

const turn = projectTurn({ id: 'earlier', status: 'completed', items: [
  { id: 'request', type: 'userMessage', content: [{ type: 'text', text: 'Earlier request' }] },
  { id: 'answer', type: 'agentMessage', text: 'Earlier answer' },
] });
const output = 'artifacts/feature-fixtures/android';
await mkdir(output, { recursive: true });
await writeFile(output + '/branch-history.json', JSON.stringify(page('one', [turn], null, 1000), null, 2));
