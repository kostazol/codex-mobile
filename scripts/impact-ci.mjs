import { appendFile, mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { createImpactPlan } from './impact-plan.mjs';

export async function writeCiImpactPlan(root, env = process.env) {
  const module = env.IMPACT_MODULE?.trim();
  const base = env.CODEX_MOBILE_REGRESSION_BASE;
  const plan = await createImpactPlan(root, {
    modules: module ? [module] : [],
    ...(base && !/^0{40}$/.test(base) ? { base } : {}),
  });
  const artifacts = path.join(root, 'artifacts');
  await mkdir(artifacts, { recursive: true });
  await writeFile(path.join(artifacts, 'impact-ci-plan.json'), JSON.stringify(plan, null, 2));
  if (env.GITHUB_OUTPUT) await appendFile(env.GITHUB_OUTPUT, `client=${plan.targets.client}\n`);
  console.log(JSON.stringify({ mode: plan.mode, modules: plan.modules, checks: plan.checks, targets: plan.targets }, null, 2));
  return plan;
}
