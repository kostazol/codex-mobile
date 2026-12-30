import {readFile} from 'node:fs/promises';import path from 'node:path';import {nativeSelection} from './impact-selectors.mjs';import {executionIdentity} from './impact-inputs.mjs';import {hash,stable} from './impact-util.mjs';import {distributionPaths} from './distribution.mjs';import {gitInputFiles,securityInputDigest,gitHistoryIdentity} from './security-scans.mjs';import {validationInputs} from './validation-inputs.mjs';
import {nodeGroups} from './impact-node-groups.mjs';
export async function stageExecutionKey(root,stage){const identity=await executionIdentity(root,stage,stage._plan??{inputs:[]});if(stage.kind==='security')identity.security={source:await securityInputDigest(root,await gitInputFiles(root)),history:gitHistoryIdentity(root)};
 if(['native','legacy-ui','live','performance','performance-check'].includes(stage.kind)){identity.apk=hash(await readFile(path.join(root,distributionPaths.apk)));identity.tests=hash(await readFile(path.join(root,distributionPaths.testApk)));for(const [name,file]of Object.entries(stage._upgrade??{}))if(file)identity[name]=hash(await readFile(file));}
 if(stage.kind==='neutral-push')identity.apk=hash(await readFile(path.join(root,distributionPaths.apk)));
 if(stage.kind==='performance')identity.performance=await validationInputs(root,'performance');
 if(stage.kind==='performance-check'){
  const ids=stage.performanceExecutionIds;
  if(!/^[a-f0-9]{64}$/.test(ids?.before??'')||!/^[a-f0-9]{64}$/.test(ids?.measure??'')||ids.before===ids.measure)
   throw Error('Performance admission requires both original cohort execution IDs');
  identity.performanceExecutionIds=ids;
 }
 // Explanations use only section digests. The entire identity remains the
 // sole cache key and no path, key material or report body enters the stamp.
 stage.sections=Object.fromEntries(Object.entries(identity).filter(([,v])=>v!==undefined)
  .map(([name,value])=>[name,hash(stable(value))]));
 return hash(stable(identity));}
// Scanner fixtures own private snapshots. Delivery tests only use synthetic
// repositories. Never overlap two Gradle invocations, two security scanners,
// startup supervision, or two workers writing the same generated fixtures.
export function parallelPeer(first, next, {ci=false}={}) {
 if(ci||!next)return false;
 if(next.id==='jvm-lint')return first.kind==='server'||first.id==='node-csharp'&&first.files.length===1;
 return first.id==='node-scanners'&&next.id==='apk-build'||
   first.id==='node-delivery'&&next.id==='security';
}

export async function impactStages(root,plan,{ci=false,upgradeFrom,baselineTests}={}) {
 const stages=[],push=(id,kind,data={})=>stages.push({id,kind,...data});
 push('specs','specs');
 const csharpClasses=plan.broadServer?['*']:plan.checks.csharp;
 const foundation='tests/server-migration.test.mjs';
 const portable='tests/desktop-host.test.mjs';
 const selectedNode=plan.checks.node.includes('tests/csharp-hosted-runtime.test.mjs')&&!plan.checks.node.includes(portable)?[...plan.checks.node,portable].sort():plan.checks.node;
 const startupSuites=['tests/desktop-cli.test.mjs','tests/desktop-supervision.test.mjs','tests/service-lifecycle.test.mjs'];
 const startupFiles=process.platform==='win32'?selectedNode.filter(file=>startupSuites.includes(file)):[];
 if(startupFiles.length)push('node-windows-startup','node',{files:startupFiles});
 const groups=nodeGroups(selectedNode.filter(file=>!startupFiles.includes(file)));
 const nodeFiles=groups.get('node')??[];
 const addGroup=id=>{if(groups.has(id))push(id,'node',{files:groups.get(id)});};
 addGroup('node-security');
 addGroup('node-performance');
 if(!plan.targets.client)addGroup('node-scanners');
 const hasFoundation=nodeFiles.includes(foundation);
 const hasJvm=plan.targets.apk&&plan.checks.jvm.length>0;
 const jvmClasses=plan.broadApk?['*']:plan.checks.jvm;
 const localJvm=hasJvm&&!ci;
 const pairFoundation=localJvm&&hasFoundation&&!plan.checks.desktop;
 const pairServer=localJvm&&!hasFoundation&&plan.checks.csharp.length>0;
 if(hasFoundation) {
  // The migration suite launches every C# case even when a narrow plan requests
  // proof for only a few classes. Avoid competing local Windows fixture writers.
  const isolateFoundation=pairFoundation||process.platform==='win32'&&(!ci||plan.broadServer);
  push('node-csharp','node',{files:isolateFoundation?[foundation]:nodeFiles,csharpClasses:csharpClasses.length?csharpClasses:['*']});
  if(pairFoundation)push('jvm-lint','jvm',{classes:jvmClasses});
  if(isolateFoundation){
   const other=nodeFiles.filter(file=>file!==foundation);
   if(other.length)push('node','node',{files:other});
  }
 } else {
  if(nodeFiles.length)push('node','node',{files:nodeFiles});
  if(plan.checks.csharp.length)push('server','server',{classes:csharpClasses});
  if(pairServer)push('jvm-lint','jvm',{classes:jvmClasses});
 }
 if(plan.checks.desktop&&!selectedNode.includes(portable))push('desktop','desktop');
 if(plan.targets.client) {
  if(hasJvm&&!pairFoundation&&!pairServer)push('jvm-lint','jvm',{classes:jvmClasses});
  addGroup('node-scanners');
  push('apk-build','build');
 }
 const common=['DistributionScenarioTest','ProcessRestoreTest'];
 const broad=plan.targets.apk&&plan.broadApk;
 const apkSelected=plan.targets.apk&&!broad;
 const smoke=plan.targets.client&&!plan.targets.apk&&plan.modules.includes('tooling');
 const selected=[...new Set([...(apkSelected?plan.checks.native:[]),...plan.checks.nativeDotnet])];
 const profiles=[
  {id:'composer',flag:'--composer-send-only',folder:'composer-send',suites:['ComposerScenarioTest','LaunchReadyScenarioTest']},
  {id:'queue',flag:'--queue-layout-only',folder:'queue-layout',suites:['QueueScenarioTest']},
  {id:'storage-recovery',flag:'--storage-recovery-only',folder:'storage-recovery',suites:['QueueStorageRecoveryScenarioTest','AttachmentAdmissionRecoveryScenarioTest','StorageCapacityRecoveryScenarioTest']},
  {id:'lazy',flag:'--lazy-history-only',folder:'lazy-history',suites:['LazyHistoryScenarioTest','TimelineOwnershipScenarioTest']},
  {id:'confirmations',flag:'--pending-confirmation-only',folder:'pending-confirmation',suites:['PendingConfirmationScenarioTest']},
  {id:'questions',flag:'--question-answer-only',folder:'question-answer',suites:['QuestionScenarioTest','QuestionAnswerFixtureTest','QuestionAnswerScenarioTest','QuestionHistoryScenarioTest']},
 ];
 const bySuite=new Map(profiles.flatMap(profile=>profile.suites.map(suite=>[suite,profile.id])));
 const selectedProfiles=new Set(selected.map(selection=>bySuite.get(selection.split('#')[0])));
 const ordinary=selected.filter(selection=>!bySuite.has(selection.split('#')[0]));
 if(plan.checks.neutralPush)ordinary.push('DistributionScenarioTest#installedDistributionDeclaresItsPushConfiguration');
 const nativeProfile=(id,flags,folder,tests)=>push(id,'legacy-ui',{args:[...flags,'--csharp-server'],folder:'csharp-ui'+folder,dotnet:true,tests});
 if(broad){
  nativeProfile('native-full',[],'');
  nativeProfile('native-projects',['--project-create-only'],'-project-create');
  selectedProfiles.add('lazy').add('confirmations');
 }
 const upgradeSmoke=broad&&Boolean(upgradeFrom);
 if(apkSelected||smoke||upgradeSmoke||ordinary.length)push(apkSelected?'native-apk':smoke||upgradeSmoke?'native-smoke':'native-server','native',{
  tests:await nativeSelection(root,[...(apkSelected||smoke||upgradeSmoke?common:[]),...ordinary]),dotnet:true
 });
 const profilePrefix=plan.targets.apk?'native-':'native-server-';
 for(const {id,flag,folder,suites} of profiles)if(selectedProfiles.has(id)){
  const tests=id==='lazy'||id==='confirmations'?undefined:await nativeSelection(root,suites);
  nativeProfile(profilePrefix+id,[flag],'-'+folder,tests);
 }
 if(plan.checks.neutralPush)push('neutral-push','neutral-push');
 else if(plan.checks.liveFcm)push('live-fcm',ci?'manual':'live');
 if(plan.checks.performance&&ci)push('controlled-performance','manual');
 if(plan.checks.performance&&!ci){for(const mode of ['before','measure'])push('performance-'+mode,'performance',{mode});push('performance-admission','performance-check');}
 addGroup('node-delivery');
 push('security','security');
 // Execution and admission hash fresh inputs at the point of use. Planning only
 // needs the selected workers and can run before the candidate APKs exist.
 for(const stage of stages){stage._plan=plan;stage._upgrade={upgradeFrom,baselineTests};}
 return stages;
}
