import {readFile,lstat,readdir} from 'node:fs/promises';
import path from 'node:path';
import ts from 'typescript-ast';
import {hash,stable,matches,sourceFiles,git} from './impact-util.mjs';
import {environment} from './bootstrap.mjs';
import {assertReleasePath} from './release-paths.mjs';
import {pushConfigPath} from './push-config.mjs';
import {nodeGroupInputs} from './impact-node-groups.mjs';
export const executionSchema=2;
export const handlers={specs:'specs',node:'node',server:'server',desktop:'desktop',jvm:'jvm',build:'build',native:'native','legacy-ui':'native',live:'native','neutral-push':'neutral-push',performance:'performance','performance-check':'performance-admission',security:'security'};
export function handlerFile(stage){const kind=handlers[stage.kind];if(!kind)throw Error('Unknown execution kind '+stage.kind);return 'scripts/impact-executors/'+kind+'.mjs';}
const parsedLiterals=new Map();
const common=['package.json','package-lock.json','tsconfig.json','.node-version','.nvmrc','.npmrc','contracts/legacy-reference.json'];
const androidBuild=file=>file.startsWith('apps/android/')&&!/\/src\/|\/performance\/src\//.test(file)&&!file.endsWith('.md');
const compiled=file=>androidBuild(file)||/^apps\/android\/app\/src\/(?:main|androidTest)\//.test(file)||file==='contracts/performance-policy.json'||/^scripts\/java\//.test(file);
const tsSource=file=>/^scripts\/.*\.ts$|^contracts\/.*\.ts$|^services\/.*\.ts$/.test(file);
const frozenOracle=file=>file.startsWith('test-oracles/legacy-reference/');
const serverSource=file=>file.startsWith('server/')||['global.json','NuGet.Config','nuget.config'].includes(file)||/^Directory\.(?:Build|Packages)\.(?:props|targets)$/.test(file);
// The C# host launches the peer by path. Keep it outside the shared literal closure.
const csharpSourcePeer=path.posix.join('scripts','android-source-peer.mjs');
async function rows(root, files) {
 const ordered = [...new Set(files)].sort(), result = [];
 const protectedState = [path.join(root, '.local/bff')];
 // Keep disk operations bounded while preserving the exact sorted identity.
 const batchSize = 16;
 for (let start = 0; start < ordered.length; start += batchSize) {
  const batch = await Promise.all(ordered.slice(start, start + batchSize).map(async file => {
   const target = path.join(root, file);
   await assertReleasePath(target, protectedState);
   try {
    const info = await lstat(target);
    if (!info.isFile() || info.isSymbolicLink()) throw Error('Execution input must be an ordinary file: ' + file);
    return { file, sha256: hash(await readFile(target)) };
   } catch (error) {
    if (error.code !== 'ENOENT') throw error;
    return { file, sha256: null };
   }
  }));
  result.push(...batch);
 }
 return result;
}
/** Follow repository literal imports, local URL/file references and child entry paths.
 * Computed fixture entrypoints and Gradle/Java inputs are declared below explicitly. */
export async function scriptClosure(root,entries,inventory=undefined){const files=new Set(inventory??await sourceFiles(root)),seen=new Set(),queue=[...entries];while(queue.length){const file=queue.pop();if(seen.has(file))continue;seen.add(file);let text;try{text=await readFile(path.join(root,file),'utf8');}catch(e){if(e.code==='ENOENT')continue;throw e;}if(!/\.(?:mjs|js|ts)$/.test(file))continue;
 const digest=hash(text);let literals=parsedLiterals.get(digest);if(!literals){literals=[];const ast=ts.createSourceFile(file,text,ts.ScriptTarget.Latest,true);function visit(node){if(ts.isStringLiteralLike(node))literals.push(node.text);ts.forEachChild(node,visit);}visit(ast);parsedLiterals.set(digest,literals);}
 for(const value of literals){let candidate;if(value.startsWith('./')||value.startsWith('../'))candidate=path.posix.normalize(path.posix.join(path.posix.dirname(file),value));else if(/^(?:scripts|contracts|config|services|server|apps)\//.test(value))candidate=value;else if(value.startsWith('dist/')&&!value.startsWith('dist/legacy/'))candidate=value.slice(5).replace(/\.js$/,'.ts');if(candidate&&!candidate.startsWith('../')){if(!files.has(candidate)&&candidate.endsWith('.js'))candidate=candidate.replace(/\.js$/,'.ts');if(files.has(candidate))queue.push(candidate);}}
 }return [...seen].sort();}
export const androidFixtureDirectory = 'artifacts/feature-fixtures/android';
async function generatedFixtures(root){let names;try{names=await readdir(path.join(root,androidFixtureDirectory));}catch(e){if(e.code==='ENOENT')return [];throw e;}return names.map(name=>androidFixtureDirectory+'/'+name);}
async function buildConfiguration(root, includePushFixture = false) {
 const channel = process.env.CODEX_MOBILE_DELIVERY_CONFIG ?? path.join(root, 'config/delivery.json');
 if (!path.isAbsolute(channel)) throw Error('Delivery configuration override must be an absolute file path.');
 const protectedState = [path.join(root, '.local/bff')];
 await assertReleasePath(channel, protectedState);

 const optionalDigest = async target => readFile(target).then(hash, error => {
  if (error.code === 'ENOENT' && !process.env.CODEX_MOBILE_DELIVERY_CONFIG) return null;
  throw error;
 });
 const distribution = {channel: await optionalDigest(channel)};
 return includePushFixture ? {...distribution, push: await optionalDigest(await pushConfigPath(root))} : distribution;
}
export async function fixtureSourceInputs(root){const files=await sourceFiles(root);return rows(root,[...common,...files.filter(f=>tsSource(f)||frozenOracle(f)),'scripts/legacy-reference.mjs','scripts/impact-fixtures.mjs']);}
export async function compileInputs(root){const files=await sourceFiles(root),closure=await scriptClosure(root,['scripts/impact-executors/build.mjs','scripts/instrumentation-keeps.mjs'],files);const inputs=await rows(root,[...common,...closure,...files.filter(f=>compiled(f)||tsSource(f)||frozenOracle(f)),...await generatedFixtures(root),'.local/signing/debug.keystore']);
 const env=await environment();let java=null;if(env.JAVA_HOME)java=hash(await readFile(path.join(env.JAVA_HOME,'release')));
 const configuration=await buildConfiguration(root);
 return {schema:2,scope:'impact-compile',sha256:hash(stable({inputs,java,configuration,node:process.versions.node,platform:process.platform,arch:process.arch})),inputs,java,configuration};}
export async function stageInputs(root,stage,plan){const files=await sourceFiles(root),entry=handlerFile(stage);let chosen=[...common,...files.filter(frozenOracle),...plan.unknown??[],'scripts/impact-executor.mjs',entry];
 if(stage.kind==='specs')chosen.push('contracts/test-impact.json','contracts/server-migration.json','contracts/feature-baseline.json',...files.filter(f=>f.startsWith('openspec/')));
 else if(stage.kind==='node') {
  const scoped=nodeGroupInputs(stage,files);
  const dependencies=scoped??plan.inputs.filter(x=>!x.file.endsWith('.md')&&!x.file.startsWith('openspec/')&&!x.file.startsWith('apps/android/')).map(x=>x.file);
  chosen.push(...stage.files,...dependencies,'scripts/impact-node-reporter.mjs');
  if(stage.files.includes('tests/impact-dev-deps.test.mjs'))chosen.push(...files.filter(f=>f.endsWith('.csproj')||f.endsWith('packages.lock.json')||f.endsWith('.gradle.kts')||f==='renovate.json'));
  if(stage.csharpClasses)chosen.push(...files.filter(f=>serverSource(f)||tsSource(f)||f.startsWith('contracts/fixtures/')));
  if(stage.files.includes('tests/desktop-host.test.mjs')||stage.files.includes('tests/csharp-hosted-runtime.test.mjs')){
   chosen.push('scripts/desktop-tools.lock.json',...files.filter(f=>f.startsWith('apps/desktop/')||f==='compatibility/windows-shared.json'||serverSource(f)&&!f.startsWith('server/')));
   if(stage.files.includes('tests/csharp-hosted-runtime.test.mjs'))chosen.push(...files.filter(serverSource));
  }
 }
 else if(stage.kind==='jvm')chosen.push(...files.filter(f=>compiled(f)||tsSource(f)||f.startsWith('apps/android/app/src/test/')||f.startsWith('contracts/fixtures/')),...await generatedFixtures(root));
 else if(stage.kind==='server'||stage.kind==='desktop')chosen.push(...files.filter(f=>serverSource(f)||tsSource(f)||f.startsWith('contracts/fixtures/')||stage.kind==='desktop'&&(f.startsWith('apps/desktop/')||f==='compatibility/windows-shared.json')));
 else if(['native','legacy-ui','live','performance','performance-check'].includes(stage.kind)){chosen.push(...files.filter(f=>tsSource(f)||f.startsWith('contracts/fixtures/')));if(stage.dotnet||stage.kind==='live')chosen.push(csharpSourcePeer,...files.filter(serverSource));if(stage.kind.startsWith('performance'))chosen.push(...files.filter(f=>f.startsWith('apps/android/performance/')||f==='contracts/performance-policy.json'));}
 // Node tests legitimately inspect their tooling dependencies, while other layers
 // never inherit the planner's union of unrelated scripts.
 const closure=await scriptClosure(root,chosen.filter(f=>/\.(?:mjs|js|ts)$/.test(f)),files);const inputs=[...chosen,...closure];
 return rows(root,stage.kind==='jvm'?inputs.filter(file=>file!=='config/push-public.json'):inputs);}
export async function executionIdentity(root,stage,plan){const definition={kind:stage.kind,files:stage.files,classes:stage.classes,csharpClasses:stage.csharpClasses,tests:stage.tests?.map(x=>x.id),args:stage.args,dotnet:stage.dotnet,mode:stage.mode};const identity={schema:executionSchema,definition,inputs:await stageInputs(root,stage,plan),node:process.versions.node,platform:process.platform,arch:process.arch};if(stage.kind==='jvm'){const env=await environment();identity.java=env.JAVA_HOME?hash(await readFile(path.join(env.JAVA_HOME,'release'))):null;identity.configuration=await buildConfiguration(root);}if(stage.kind==='build')identity.compile=await compileInputs(root);if(['desktop','live','neutral-push','security'].includes(stage.kind))identity.configuration=await buildConfiguration(root,true);return identity;}
