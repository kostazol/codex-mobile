import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {readFile,mkdtemp,mkdir,writeFile,rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import path from 'node:path';
import {selectImpact,validateImpactManifest,createImpactPlan,resolveImpactBase,git,hash,matches} from '../scripts/impact-plan.mjs';
import {impactStages} from '../scripts/impact-stages.mjs';
const manifest=JSON.parse(await readFile(new URL('../contracts/test-impact.json',import.meta.url),'utf8'));
const file='apps/android/app/src/main/java/dev/codex/mobile/QuotaResetTime.kt';
async function put(root,name,value){await mkdir(path.dirname(path.join(root,name)),{recursive:true});await writeFile(path.join(root,name),value);}
async function fixture(body){const root=await mkdtemp(path.join(tmpdir(),'impact-plan-'));try{
 git(root,['init','-q']);await put(root,'.gitignore','.local/\n');await put(root,'contracts/test-impact.json',JSON.stringify(manifest));
 await put(root,'contracts/feature-baseline.json',JSON.stringify({schema:1,features:[{id:'synthetic',behavior:'Preserve accepted tests',checks:[{layer:'node',suite:'synthetic.test.mjs',test:'synthetic'}]}]}));
 await put(root,file,'val quota=1');await put(root,'apps/android/app/build.gradle.kts','versionCode = 51\nversionName = "0.11.38"\nother = true\n');
 for(const f of ['tests/impact-plan.test.mjs','tests/release-validation.test.mjs','tests/feature-baseline.test.mjs','tests/performance-synthetic.test.mjs','tests/android-performance.test.mjs','tests/impact-performance.test.mjs','tests/instrumentation-keeps.test.mjs','tests/native-artifacts.test.mjs','tests/composer-acceptance.test.mjs'])await put(root,f,'synthetic');
 git(root,['add','.']);git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','baseline']);const base=git(root,['rev-parse','HEAD']).trim();
 const delivered=JSON.stringify({source:base,passed:true,state:'published',apkSha256:'a'.repeat(64)}),delivery='.local/impact-validation/deliveries/'+hash(delivered)+'.json';await put(root,delivery,delivered);
 await put(root,'.local/impact-validation/published-baseline.json',JSON.stringify({schema:1,state:'published',source:base,apkSha256:'a'.repeat(64),delivery:{file:delivery,sha256:hash(delivered)}}));
 await body(root,base);
}finally{await rm(root,{recursive:true,force:true});}}

test('quota selects status without unrelated history queue FCM or benchmarks',()=>{const p=selectImpact(manifest,[file]);assert.deepEqual(p.modules,['status']);});
test('push UI does not require runtime reenrollment but runtime changes reach its UI consumer',()=>{
 const android = 'apps/android/app/src/main/java/dev/codex/mobile/';
 assert.deepEqual(selectImpact(manifest,[android+'PushSettings.kt']).modules,['push-ui','settings-ui']);
 assert.deepEqual(selectImpact(manifest,[android+'PushNotifications.kt']).modules,['push-runtime','push-ui','settings-ui']);
});
test('transport source auth and build changes expand reverse dependencies',()=>{
 assert(selectImpact(manifest,['apps/android/app/src/main/java/dev/codex/mobile/HttpApi.kt']).modules.includes('status'));
 assert(selectImpact(manifest,['server/CodexMobile.Infrastructure/Codex/NativeSourceContext.cs']).modules.includes('server-push'));
 assert(selectImpact(manifest,['apps/android/app/build.gradle.kts']).modules.includes('history'));
});
test('a single composer or queue edit selects continuity and durable receipt regressions',()=>{
 const android='apps/android/app/src/main/java/dev/codex/mobile/';
 for(const [file,specific,ui] of [
  ['composer/ComposerSettingsCoordinator.kt','NewChatDraftCoordinatorTest','ComposerScenarioTest'],
  ['composer/QueueCoordinator.kt','SharedQueueStateTest','QueueScenarioTest'],
  ['storage/PrivateStateRepository.kt','SharedQueueStateTest','QueueScenarioTest'],
  ['transport/MessagesHttp.kt','SharedQueueStateTest','QueueScenarioTest'],
  ['CommandCoordinator.kt','NewChatDraftCoordinatorTest','ComposerScenarioTest']
 ]){
  const {modules,unknown}=selectImpact(manifest,[android+file]);
  assert.deepEqual(unknown,[],file);
  const checks=modules.map(id=>manifest.modules[id]);
  const jvm=checks.flatMap(entry=>entry.jvm??[]);
  for(const suite of ['StateTest','DispatchCoordinatorTest',specific])
   assert(jvm.includes(suite)||jvm.includes('*'),file+' must select '+suite);
  assert(checks.flatMap(entry=>entry.native??[]).includes(ui),file);
 }
 for(const [file,suite] of [['Queues/NativeQueueProjection.cs','NativeQueueCommandTests'],
  ['Queues/NativeQueues.Session.cs','NativeChatHttpTests'],
  ['Composer/NativeSessionConnection.cs','NativeComposerControlTests']]){
  const {modules}=selectImpact(manifest,['server/CodexMobile.Infrastructure/Codex/'+file]);
  const checks=modules.flatMap(id=>manifest.modules[id].csharp??[]);
  assert(checks.includes(suite)||checks.includes('*'),file);
 }
});
test('goal implementation edits select goal scenarios without editing the test files',()=>{
 const android = 'apps/android/app/src/main/java/dev/codex/mobile/';
 for (const file of ['GoalComposer.kt', 'ChatComposer.kt', 'ChatGoal.kt', 'ChatGoalDialog.kt']) {
  const {modules} = selectImpact(manifest, [android + file]);
  assert(modules.flatMap(id=>manifest.modules[id].jvm??[]).includes('GoalStateTest'), file);
  assert(modules.flatMap(id=>manifest.modules[id].native??[]).includes('ComposerFeedbackScenarioTest'), file);
 }
 const {modules} = selectImpact(manifest, ['server/CodexMobile.Infrastructure/Codex/Composer/NativeGoals.cs']);
 assert(modules.flatMap(id=>manifest.modules[id].csharp??[]).includes('GoalTests'));
});
test('performance consumer tests do not request APK or benchmark experiments',()=>{
 for(const file of ['scripts/impact-executors/performance-admission.mjs','scripts/performance-delivery.mjs','scripts/performance-reinspection-storage.mjs'])assert.deepEqual(selectImpact(manifest,[file]).modules,['performance-consumer']);
 assert.deepEqual(selectImpact(manifest,['scripts/composer-acceptance.mjs']).modules,['composer-reference']);
});
test('performance capture and shared inspection changes select both controlled measurements',()=>{
 for(const file of ['scripts/impact-executors/performance.mjs','scripts/performance-artifacts.mjs','scripts/performance-evidence.mjs','scripts/native-artifacts.mjs','scripts/native-artifact-tools.mjs','scripts/verified-gradle-jar.mjs','scripts/java/InspectNativePerformance.java','scripts/java/RetraceProfilePositions.java']){
  assert.deepEqual(selectImpact(manifest,[file]).modules,['performance'],file);
 }
 assert.deepEqual(selectImpact(manifest,['scripts/owned-scratch-tree.mjs']).modules,['native-harness','performance']);
});
test('SAST worker edits select scanner coverage and policy tests without requesting an APK', () => {
 const selected = selectImpact(manifest, ['scripts/security-scans.mjs']);
 assert.deepEqual(selected.modules, ['security-scans']);
 const scanner = manifest.modules['security-scans'];
 assert.equal(scanner.target, 'source');
 assert(!scanner.smoke);
 assert.deepEqual(scanner.node, ['tests/security-scanners.test.mjs', 'tests/security-policy.test.mjs', 'tests/security-delivery.test.mjs']);
});
const deliveryChecks = ['impact-bridge-catalog','impact-bridge-delivery','impact-macos-delivery',
 'impact-execution','impact-reuse-execution','impact-reuse-v2','security-delivery'].map(name=>`tests/${name}.test.mjs`);

test('publication and security receipt changes run their exact Node profiles and final security without an emulator',()=>fixture(async root=>{
 const securityChecks=['tests/security-delivery.test.mjs'];
 const scannerChecks=['tests/security-scanners.test.mjs','tests/security-policy.test.mjs',...securityChecks];
 const macChecks=['tests/impact-macos-delivery.test.mjs','tests/impact-macos-gui.test.mjs','tests/impact-bridge-delivery.test.mjs'];
 const windowsChecks=['tests/windows-installer.test.mjs'];
 const cases=[
  ['scripts/delivery.mjs',['release-delivery'],deliveryChecks],
  ['scripts/delivery-candidate.mjs',['release-delivery'],deliveryChecks],
  ['scripts/delivery-notes.mjs',['release-delivery'],deliveryChecks],
  ['scripts/delivery-bridge-compatibility.mjs',['release-delivery'],deliveryChecks],
  ['scripts/delivery-timeline.mjs',['release-delivery'],deliveryChecks],
  ['scripts/delivery-bridge.mjs',['release-delivery','windows-installer'],[...deliveryChecks,...windowsChecks]],
  ['scripts/delivery-macos.mjs',['macos-packaging','release-delivery'],[...deliveryChecks,...macChecks]],
  ['scripts/server-macos-package.mjs',['macos-packaging'],macChecks],
  ['scripts/security-delivery.mjs',['security-delivery'],securityChecks],
  ['scripts/security-scans.mjs',['security-scans'],scannerChecks],
 ];
 // Supply required test files in the synthetic repository's baseline, rather
 // than selecting unrelated tooling merely because its test file was added.
 for(const name of new Set(cases.flatMap(([, ,checks])=>checks)))await put(root,name,'synthetic');
 git(root,['add','.']);
 git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','profile test baseline']);
 const base=git(root,['rev-parse','HEAD']).trim();
 for(const [source,modules,checks] of cases){
  await put(root,source,'export const changed = true;');
  const plan=await createImpactPlan(root,{base});
  assert.deepEqual(plan.modules,modules,source);
  assert.deepEqual(plan.targets,{apk:false,server:false,client:false},source);
  assert.deepEqual(plan.checks.node,[...new Set(checks)].sort(),source);
  const stages=await impactStages(root,plan);
  assert.deepEqual(stages.filter(stage=>stage.kind==='node').flatMap(stage=>stage.files).sort(),[...new Set(checks)].sort(),source);
  assert(stages.some(stage=>stage.id==='security'&&stage.kind==='security'),source);
  assert(stages.every(stage=>['specs','node','security'].includes(stage.kind)),source);
  await rm(path.join(root,source));
 }
 await put(root,'tests/security-delivery.test.mjs','synthetic changed receipt test');
 const changedTest=await createImpactPlan(root,{base});
 assert.deepEqual(changedTest.modules,['security-delivery']);
 assert.deepEqual(changedTest.checks.node,securityChecks);
 assert.equal(changedTest.targets.client,false);
 await rm(path.join(root,'tests/security-delivery.test.mjs'));
 await put(root,'scripts/delivery.mjs','export const changed = true;');
 await assert.rejects(createImpactPlan(root,{base}),/Impact test pattern has no files: tests\/security-delivery\.test\.mjs/);
}));
test('reviewed delivery paths do not suppress conservative fallback or Android changes',()=>{
 const unknownScript=selectImpact(manifest,['scripts/delivery-future.mjs']);
 assert.deepEqual(unknownScript.modules,['tooling']);
 assert.equal(manifest.modules.tooling.smoke,true);
 for(const name of ['scripts/delivery-config.mjs','config/delivery.json','scripts/impact-immutable.mjs',
     'scripts/impact-validation.mjs','contracts/test-impact.json'])assert(selectImpact(manifest,[name]).modules.includes('tooling'),name);
 const mixed=selectImpact(manifest,['scripts/delivery.mjs',file,'new-runtime/unmapped.bin']);
 assert(mixed.modules.includes('release-delivery'));
 assert(mixed.modules.includes('status'));
 for(const module of ['android-common','server-common','tooling'])assert(mixed.modules.includes(module));
 assert.deepEqual(mixed.unknown,['new-runtime/unmapped.bin']);
});
test('Node selectors must name actual test entries instead of matching only helper files',()=>fixture(async(root,base)=>{
 const matrix=structuredClone(manifest);
 matrix.modules['release-delivery'].node=['tests/helper.mjs'];
 await put(root,'contracts/test-impact.json',JSON.stringify(matrix));
 await put(root,'tests/helper.mjs','export const helper = true;');
 await put(root,'scripts/delivery.mjs','export const changed = true;');
 await assert.rejects(createImpactPlan(root,{base}),/Impact test pattern has no files: tests\/helper\.mjs/);
}));
test('activity and history synchronization sources and localized strings select their owning APK features',()=>{
 const main='apps/android/app/src/main/';
 for(const name of ['java/dev/codex/mobile/ActivitySync.kt','res/values/activity-sync.xml','res/values-ru/activity-sync.xml'])
  assert.deepEqual(selectImpact(manifest,[main+name]).modules,['activity'],name);
 for(const name of ['java/dev/codex/mobile/history/LatestPrompt.kt','res/values/history-search.xml','res/values-ru/history-search.xml'])
  assert.deepEqual(selectImpact(manifest,[main+name]).modules,['history'],name);
});
test('acceptance harness changes run owned native cohorts without selecting a production release', () => {
 const selected = selectImpact(manifest, ['server/CodexMobile.AcceptanceHost/Program.cs', 'scripts/impact-acceptance-host.mjs']);
 assert.deepEqual(selected.modules, ['native-harness']);
 const harness = manifest.modules['native-harness'];
 assert.equal(harness.target, 'source');
 assert(harness.nativeDotnet.includes('QueueStorageRecoveryScenarioTest'));
 assert(harness.node.includes('tests/csharp-acceptance.test.mjs'));
 for(const file of ['scripts/android-source-peer.mjs','scripts/storage-recovery-source.ts','tests/native-storage-source.test.mjs'])
  assert.deepEqual(selectImpact(manifest,[file]).modules,['native-harness']);
});
test('stateful native journeys stay in the profiles that prepare their state',()=>fixture(async root=>{
 const recovery=['QueueStorageRecoveryScenarioTest','AttachmentAdmissionRecoveryScenarioTest','StorageCapacityRecoveryScenarioTest'];
 const composer=['ComposerScenarioTest','LaunchReadyScenarioTest'];
 const suites=[...recovery,...composer];
 for(const suite of suites)await put(root,'apps/android/app/src/androidTest/java/dev/codex/mobile/'+suite+'.kt',
     'class '+suite+' {\n@Test fun fixtureStep() {}\n}');
 const plan={targets:{client:true},modules:[],checks:{node:[],csharp:[],jvm:[],nativeDotnet:suites}};
 const stages=await impactStages(root,plan);
 const native=stages.filter(stage=>stage.kind==='legacy-ui'||stage.kind==='native');
 assert.equal(native.length,2);
 for(const [flag, expected] of [['--storage-recovery-only',recovery],['--composer-send-only',composer]]){
  const stage=native.find(stage=>stage.args?.includes(flag));
  assert.deepEqual(stage.args,[flag,'--csharp-server']);
  assert.deepEqual(stage.tests.map(test=>test.suite).sort(),[...expected].sort());
 }
}));
test('unknown paths expand instead of producing an empty plan',()=>{const p=selectImpact(manifest,['new-runtime/unknown.bin']);assert(p.unknown.length);assert(p.modules.includes('android-common'));assert(p.modules.includes('server-common'));});
test('explicit server and APK modes include their complete module sets',()=>{const p=selectImpact(manifest,[],['server']);assert(p.modules.includes('server-push'));assert(!p.modules.includes('history'));assert(selectImpact(manifest,[],['apk']).modules.includes('history'));});
test('unknown modules and dependency cycles fail closed',()=>{assert.throws(()=>selectImpact(manifest,[],['typo']),/Unknown module/);const m=structuredClone(manifest);m.modules.status.dependsOn=['push-ui'];m.modules['push-ui'].dependsOn=['status'];assert.throws(()=>validateImpactManifest(m),/Cyclic/);});
test('path matching treats dots literally and supports zero-depth globstar',()=>{assert(matches('scripts/*.mjs','scripts/test.mjs'));assert(!matches('scripts/*.mjs','scripts/testXmjs'));assert(matches('apps/**/file.kt','apps/file.kt'));});
test('accepted baseline includes clean committed changes and ignores local draft tags',()=>fixture(async(root,base)=>{
 await put(root,file,'val quota=2');git(root,['add',file]);git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','candidate']);git(root,['tag','v99-preview.1']);
 const plan=await createImpactPlan(root);assert.equal(plan.base,base);assert(plan.modules.includes('status'));assert(plan.changed.includes(file));
}));
test('a Bridge publication baseline follows its verified catalog companion while retaining the artifact source',()=>fixture(async(root,base)=>{
 await put(root,'compatibility/windows-shared.json','{"schema":1,"entries":[]}');
 git(root,['add','compatibility/windows-shared.json']);
 git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','catalog companion']);
 const publicSource=git(root,['rev-parse','HEAD']).trim();
 const delivered=JSON.stringify({schema:1,state:'published',passed:true,source:base,publicSource,apkSha256:'a'.repeat(64)});
 const delivery='.local/impact-validation/deliveries/'+hash(delivered)+'.json';
 await put(root,delivery,delivered);
 await put(root,'.local/impact-validation/published-baseline.json',JSON.stringify({schema:1,state:'published',source:publicSource,apkSha256:'a'.repeat(64),delivery:{file:delivery,sha256:hash(delivered)}}));
 assert.equal(resolveImpactBase(root),publicSource);
 assert.deepEqual((await createImpactPlan(root)).changed,[]);
}));
test('a legacy release baseline validates the full public tree until an exact local publication exists',()=>fixture(async(root,base)=>{
 await put(root,'contracts/validation-baseline.json',JSON.stringify({schema:1,state:'published',source:'b'.repeat(40),sourceHistory:'legacy',apkSha256:'c'.repeat(64),versionCode:51}));
 assert.equal((await createImpactPlan(root)).base,base);
 await rm(path.join(root,'.local/impact-validation/published-baseline.json'));
 const plan=await createImpactPlan(root);
 assert.equal(plan.base,git(root,['hash-object','-t','tree','--stdin'],{input:''}).trim());
 assert(plan.changed.includes(file));
 assert(plan.modules.includes('status'));
 assert.equal((await createImpactPlan(root,{base:plan.base})).id,plan.id);
 assert.equal((await createImpactPlan(root,{base})).base,base);
}));
test('committing the identical tested bytes does not change impact identity',()=>fixture(async(root)=>{await put(root,file,'val quota=2');const before=await createImpactPlan(root);git(root,['add',file]);git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','candidate']);const after=await createImpactPlan(root);assert.equal(before.id,after.id);}));
test('quota plus ordinary version bump does not expand to the full APK',()=>fixture(async(root)=>{
 const source=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90'),base=await gradleBaseline(root,source);
 await put(root,file,'val quota=2');
 await put(root,appGradle,source.replace('versionCode = 57','versionCode = 58').replace('"0.11.44"','"0.11.45"'));
 const plan=await createImpactPlan(root,{base});
 assert.deepEqual(plan.modules,['release-metadata','status']);
}));
test('a non-version Gradle edit still expands to all APK consumers',()=>fixture(async(root)=>{
 const source=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90'),base=await gradleBaseline(root,source);
 await put(root,appGradle,source.replace('versionCode = 57','versionCode = 58').replace('targetSdk = 36','targetSdk = 35'));
 assert((await createImpactPlan(root,{base})).modules.includes('history'));
}));
test('untracked changed test is selected, including its own execution',()=>fixture(async(root)=>{await put(root,'tests/new-feature.test.mjs','test code');const plan=await createImpactPlan(root);assert(plan.changed.includes('tests/new-feature.test.mjs'));assert(plan.checks.node.includes('tests/new-feature.test.mjs'));}));
test('deletions and both rename sides remain in the plan',()=>fixture(async(root)=>{await rm(path.join(root,file));await put(root,'apps/android/app/src/main/java/dev/codex/mobile/QuotaNew.kt','new');const p=await createImpactPlan(root);assert(p.changed.includes(file));assert(p.changed.some(x=>x.endsWith('QuotaNew.kt')));}));
test('matrix edits alter plan identity even when selected product bytes are unchanged',()=>fixture(async(root)=>{await put(root,file,'val quota=2');const first=await createImpactPlan(root);const next=structuredClone(manifest);next.modules.status.jvm.push('StateTest');await put(root,'contracts/test-impact.json',JSON.stringify(next));assert.notEqual((await createImpactPlan(root)).id,first.id);}));
test('build configuration selects performance tooling while an explicit APK recheck stays functional',()=>{const build=selectImpact(manifest,['apps/android/app/build.gradle.kts']);assert(build.modules.includes('performance'));const apk=selectImpact(manifest,[],['apk']);assert(!apk.modules.includes('performance'));});

test('affected performance tooling runs without making measurements mandatory',()=>fixture(async(root,base)=>{
 await put(root,'scripts/android-performance.mjs','export const producer = 1;');
 const normal=await createImpactPlan(root,{base});
 const diagnostic=await createImpactPlan(root,{base,modules:['performance']});
 assert(normal.modules.includes('performance'));
 assert(normal.checks.node.includes('tests/android-performance.test.mjs'));
 assert.equal(normal.checks.performance,false);
 assert.equal(diagnostic.checks.performance,true);
}));

const appGradle='apps/android/app/build.gradle.kts';
// The planner recognizes complete normalized Gradle shapes. Verify the original
// Git blob bytes so the cases have the same baselines in a clean public clone.
const gradleFixtures = new Map(await Promise.all([
 ['83b6694778214460a0752105700fea669db98333', './fixtures/impact-plan/pre-isolated-fixtures.gradle.kts'],
 ['707b3481288379a3e21ad792de38f93a43267d2a', './fixtures/impact-plan/isolated-fixtures.gradle.kts'],
 ['e11c052d2c0fd56ff30ff680a57d5dc893d07d90', './fixtures/impact-plan/without-test-rules.gradle.kts'],
 ['e8856c6feaab2a59d0d69e49fe16d433e0700116', './fixtures/impact-plan/native-build-inputs.gradle.kts'],
].map(async ([blob, file]) => {
 const bytes = await readFile(new URL(file, import.meta.url));
 const actual = createHash('sha1').update(`blob ${bytes.length}\0`).update(bytes).digest('hex');
 assert.equal(actual, blob, `${file} must match its original Git blob`);
 return [blob, bytes.toString('utf8')];
})));
const reviewedGradle = blob => gradleFixtures.get(blob);
async function gradleBaseline(root,source) {
 await put(root,appGradle,source);
 git(root,['add',appGradle]);
 git(root,['-c','user.name=Synthetic','-c','user.email=synthetic@example.invalid','commit','-qm','reviewed Gradle baseline']);
 return git(root,['rev-parse','HEAD']).trim();
}
test('the current production Gradle shape allows version-only bumps but its transition checks performance tooling',()=>fixture(async root=>{
 const previous=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90');
 const current=reviewedGradle('e8856c6feaab2a59d0d69e49fe16d433e0700116');
 const before=await gradleBaseline(root,previous);
 await put(root,appGradle,current);
 const transition=await createImpactPlan(root,{base:before});
 assert(transition.modules.includes('apk-build'));
 assert(transition.modules.includes('performance'));
 assert.equal(transition.checks.performance,false);
 const base=await gradleBaseline(root,current);
 await put(root,appGradle,current.replace('versionCode = 57','versionCode = 58').replace('"0.11.44"','"0.11.45"'));
 assert.deepEqual((await createImpactPlan(root,{base})).modules,['release-metadata']);
}));
test('version-like text in Gradle strings and comments keeps the full build plan',()=>fixture(async root=>{
 const source=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90');
 const versionText='versionCode = 100\nversionName = "1.0.0"\n';
 for(const embedded of ['\nval example = """\n'+versionText+'"""\n','\n/*\n'+versionText+'*/\n']) {
  const baseline=source+embedded,base=await gradleBaseline(root,baseline);
  await put(root,appGradle,baseline.replace('versionCode = 100','versionCode = 101'));
  const plan=await createImpactPlan(root,{base});
  assert(plan.modules.includes('apk-build'));
  assert(plan.modules.includes('performance'));
  assert.equal(plan.checks.performance,false);
  assert(!plan.modules.includes('release-metadata'));
 }
}));
test('unrecognized and ambiguous version layouts keep the full build plan',()=>fixture(async root=>{
 const source=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90');
 for(const baseline of ['\nval example = """\n'+source+'"""\n',source+'\n/*\n'+source+'*/\n',source+'\nprintln("unreviewed")\n']) {
  const base=await gradleBaseline(root,baseline);
  await put(root,appGradle,baseline.replace('versionCode = 57','versionCode = 58'));
  const plan=await createImpactPlan(root,{base});
  assert(plan.modules.includes('apk-build'));
  assert(plan.modules.includes('performance'));
  assert.equal(plan.checks.performance,false);
  assert(!plan.modules.includes('release-metadata'));
 }
}));
test('reviewed test fixture and dependency changes retain APK coverage without controlled benchmarks',()=>fixture(async root=>{
 const original=reviewedGradle('83b6694778214460a0752105700fea669db98333');
 const isolated=reviewedGradle('707b3481288379a3e21ad792de38f93a43267d2a');
 const cleaned=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90');
 const base=await gradleBaseline(root,original);
 const full=selectImpact(manifest,[appGradle]).modules;
 for(const candidate of [isolated,cleaned,cleaned.replace('versionCode = 57','versionCode = 58').replace('"0.11.44"','"0.11.45"')]) {
  await put(root,appGradle,candidate);
  const selected=await createImpactPlan(root,{base});
  const requested=await createImpactPlan(root,{base,modules:['performance']});
  assert.deepEqual(selected.modules,full.filter(id=>id!=='performance'));
  assert(selected.reasons['apk-build'].some(reason=>reason.startsWith('reviewed Android test fixture and dependency changes:')));
  assert.equal(selected.checks.performance,false);
  assert.equal(requested.checks.performance,true);
  assert.deepEqual(selected.targets,requested.targets);
  for(const layer of ['jvm','native','nativeDotnet','liveFcm'])assert.deepEqual(selected.checks[layer],requested.checks[layer]);
 }
 const isolatedBase=await gradleBaseline(root,isolated);
 await put(root,appGradle,cleaned);
 assert.equal((await createImpactPlan(root,{base:isolatedBase})).checks.performance,false);
}));
test('unreviewed Gradle changes keep the performance tooling checks',()=>fixture(async root=>{
 const isolated=reviewedGradle('707b3481288379a3e21ad792de38f93a43267d2a');
 const cleaned=reviewedGradle('e11c052d2c0fd56ff30ff680a57d5dc893d07d90');
 const base=await gradleBaseline(root,isolated);
 for(const candidate of [
  cleaned.replace('targetSdk = 36','targetSdk = 35'),
  cleaned.replace('androidx.test:runner:1.7.0','androidx.test:runner:1.8.0'),
  cleaned+'\nprintln("other build logic")\n',
 ]) {
  await put(root,appGradle,candidate);
  assert((await createImpactPlan(root,{base})).modules.includes('performance'));
 }
 const embedded=cleaned+'\nval example = """\n    androidTestImplementation("androidx.test:rules:1.7.0")\n"""\n';
 const embeddedBase=await gradleBaseline(root,embedded);
 await put(root,appGradle,embedded.replace('    androidTestImplementation("androidx.test:rules:1.7.0")\n',''));
 assert((await createImpactPlan(root,{base:embeddedBase})).modules.includes('performance'));
 const cleanedBase=await gradleBaseline(root,cleaned);
 await put(root,appGradle,isolated);
 assert((await createImpactPlan(root,{base:cleanedBase})).modules.includes('performance'));
}));
