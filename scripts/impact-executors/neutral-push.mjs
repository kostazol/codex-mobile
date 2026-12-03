import { writeFile } from 'node:fs/promises';
import path from 'node:path';
import { distributionPaths, inspectDistributionApk } from '../distribution.mjs';
import { requireNeutralPushDistribution, usesNeutralPublicPush } from '../impact-push.mjs';

export async function run(root, plan, stage, directory, { inspect = inspectDistributionApk } = {}) {
  if (!await usesNeutralPublicPush(root)) throw Error('Effective public Push configuration changed');
  const distribution = await inspect(path.join(root, distributionPaths.apk));
  requireNeutralPushDistribution(distribution);
  const output = path.join(directory, 'neutral-push.json');
  await writeFile(output, JSON.stringify({ schema: 1, distribution }), { flag: 'wx' });
  return { outputs: [path.relative(root, output).replaceAll('\\', '/')] };
}
