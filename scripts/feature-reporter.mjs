import { writeFile, mkdir } from 'node:fs/promises';
import path from 'node:path';
/** Collect actual Node runner outcomes, not test-source string presence. */
export default async function* reporter(events) {
  const records = [];
  for await (const event of events) if (event.type === 'test:pass' || event.type === 'test:fail') {
    const data = event.data;
    records.push({ suite: data.file?.replaceAll('\\', '/').split('/').at(-1), test: data.name, status: event.type === 'test:pass' && !data.skip && !data.todo ? 'passed' : 'failed-or-skipped' });
  }
  const file = process.env.CODEX_MOBILE_FEATURE_EVIDENCE;
  if (!file || !process.env.CODEX_MOBILE_FEATURE_RUN) throw Error('Feature reporter requires an evidence path and run ID.');
  await mkdir(path.dirname(file), { recursive: true });
  await writeFile(file, JSON.stringify({ schema: 1, runId: process.env.CODEX_MOBILE_FEATURE_RUN, records }, null, 2));
}
