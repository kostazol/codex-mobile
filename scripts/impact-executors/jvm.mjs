import {readdir} from 'node:fs/promises';
import path from 'node:path';
import {gradle} from '../impact-command.mjs';
import {ensureFixtureAssets} from '../impact-fixtures.mjs';
import {distributionPaths} from '../distribution.mjs';

export async function run(root, plan, stage, directory, {fixturesPrepared=false,workerEnvironment}={}) {
 const log=path.join(directory,stage.id+'.log');
 await ensureFixtureAssets(root,log,{reuseOnly:fixturesPrepared});
 const startedAt=Date.now();
 await gradle(root,['testPreviewUnitTest','--rerun',...stage.classes.flatMap(x=>['--tests',x==='*'?'dev.codex.mobile.*':'dev.codex.mobile.'+x]),'lintPreview'],log,workerEnvironment);
 const results=(await readdir(path.join(root,distributionPaths.unitResults))).filter(x=>x.endsWith('.xml'));
 return {startedAt,outputs:[path.relative(root,log).replaceAll('\\','/'),...results.map(x=>distributionPaths.unitResults+'/'+x),'apps/android/app/build/reports/lint-results-preview.xml']};
}
