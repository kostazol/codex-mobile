import assert from 'node:assert/strict';
import { mkdir, readFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import { collectImpactStage } from '../scripts/impact-collect.mjs';
import { run } from '../scripts/impact-executors/neutral-push.mjs';
import { createImpactPlan } from '../scripts/impact-plan.mjs';
import { impactStages } from '../scripts/impact-stages.mjs';
import { distributionPackage, distributionPaths } from '../scripts/distribution.mjs';
import { usesNeutralPublicPush } from '../scripts/impact-push.mjs';
import { fixture, minimalClient, put } from './impact-fixture.mjs';

const neutral = { relayOrigin: '', firebaseProjectId: '', firebaseApplicationId: '', firebaseSenderId: '', firebaseApiKey: '' };
const method = 'installedDistributionDeclaresItsPushConfiguration';
const setPublicChannel = (root, isPrivate = false) => put(root, 'config/delivery.json', JSON.stringify({
  schema: 1, private: isPrivate, repository: 'owner/public-repository',
}));

const releaseChannelOverride = process.env.CODEX_MOBILE_DELIVERY_CONFIG;
test.before(() => { delete process.env.CODEX_MOBILE_DELIVERY_CONFIG; });
test.after(() => {
  if (releaseChannelOverride !== undefined) process.env.CODEX_MOBILE_DELIVERY_CONFIG = releaseChannelOverride;
});

test('public neutral Push adds exact signed and native Android evidence without turning a server change into an APK release', () => fixture(async root => {
  await minimalClient(root);
  await put(root, 'contracts/test-impact.json', JSON.stringify({ schema: 1, modules: {
    control: { owns: ['**'], fallback: true, target: 'server', liveFcm: true },
  }, explicitModules: {} }));
  await put(root, 'apps/android/app/src/androidTest/java/dev/codex/mobile/DistributionScenarioTest.kt',
    `class DistributionScenarioTest {\n@Test fun ${method}() {}\n}`);
  await setPublicChannel(root);
  await put(root, 'config/push-public.json', JSON.stringify(neutral));
  const plan = await createImpactPlan(root);
  assert.deepEqual(plan.targets, { apk: false, server: true, client: true });
  for (const ci of [false, true]) {
    const stages = await impactStages(root, plan, { ci });
    assert.ok(stages.some(stage => stage.id === 'apk-build'));
    assert.ok(stages.some(stage => stage.id === 'neutral-push'));
    assert.ok(stages.some(stage => stage.tests?.some(test => test.id === `DistributionScenarioTest#${method}`)));
    assert.ok(stages.every(stage => stage.id !== 'live-fcm'));
  }

  await put(root, '.local/push-public.json', JSON.stringify({ ...neutral, firebaseProjectId: 'owner-project' }));
  const configured = await createImpactPlan(root);
  assert.equal(configured.targets.client, false);
  const local = await impactStages(root, configured);
  const ci = await impactStages(root, configured, { ci: true });
  assert.equal(local.find(stage => stage.id === 'live-fcm').kind, 'live');
  assert.equal(ci.find(stage => stage.id === 'live-fcm').kind, 'manual');
}));

test('partial, malformed and private Push configuration cannot select the public neutral check', () => fixture(async root => {
  await setPublicChannel(root);
  for (const config of [{}, [], null, { ...neutral, relayOrigin: 'https://relay.example' }, { ...neutral, firebaseSenderId: 0 }]) {
    await put(root, 'config/push-public.json', JSON.stringify(config));
    assert.equal(await usesNeutralPublicPush(root), false);
  }
  await put(root, 'config/push-public.json', '{');
  await assert.rejects(usesNeutralPublicPush(root), SyntaxError);
  await setPublicChannel(root, true);
  await put(root, 'config/push-public.json', JSON.stringify(neutral));
  assert.equal(await usesNeutralPublicPush(root), false);
}));

test('neutral Push collection requires the explicit signed APK metadata and exact APK digest', () => fixture(async root => {
  await setPublicChannel(root);
  await put(root, 'config/push-public.json', JSON.stringify(neutral));
  const directory = path.join(root, '.local/run');
  await mkdir(directory, { recursive: true });
  const stage = { id: 'neutral-push', kind: 'neutral-push' };
  const distribution = { packageName: distributionPackage, signerSha256: 'a'.repeat(64),
    sha256: 'b'.repeat(64), ownerPushConfigured: false };
  const runWith = candidate => run(root, {}, stage, directory, { inspect: async file => {
    assert.equal(file, path.join(root, distributionPaths.apk));
    return candidate;
  } });
  await assert.rejects(runWith({ ...distribution, ownerPushConfigured: true }), /neutral Push metadata/);
  await assert.rejects(runWith({ ...distribution, ownerPushConfigured: undefined }), /neutral Push metadata/);
  const result = await runWith(distribution), [file] = result.outputs;
  const options = { verifiedText: new Map([[file, await readFile(path.join(root, file), 'utf8')]]) };
  const proof = { executionSchema: 2, phase: 'raw-exit', processExitCode: 0, candidateApkSha256: distribution.sha256,
    outputs: [{ original: file, file }] };
  const collection = await collectImpactStage(root, stage, proof, options);
  assert.deepEqual(collection.records, [{ id: 'signed-apk-neutral-push', status: 'passed' }]);
  await assert.rejects(collectImpactStage(root, stage, { ...proof, candidateApkSha256: 'c'.repeat(64) }, options), /wrong signed APK identity/);
}));
