import {lstat,readFile,unlink} from 'node:fs/promises';
import path from 'node:path';
import {requireFeatureEvidence} from './feature-inventory.mjs';
export {prepareNodeSources} from './impact-node-source.mjs';
export function nodeExecutionRecords(root,files,events,baseline) {
 const sources=new Map(files.map(f=>[path.resolve(root,f.endsWith('.ts')?'dist/'+f.replace(/\.ts$/,'.js'):f),f]));
 const global=events.at(-1);if(global?.type!=='test:summary'||global.data.file||global.data.success!==true)throw Error('Missing terminal Node execution summary');
 const terminal=events.filter(x=>['test:pass','test:fail'].includes(x.type));
 if(terminal.some(x=>x.type==='test:fail'||x.data.skip||x.data.todo))throw Error('Failed, skipped or todo Node execution');
 const leaf=terminal.filter(x=>x.data.details?.type!=='suite');const counts=global.data.counts;if(!counts||counts.tests!==leaf.length||counts.passed!==counts.tests||['failed','cancelled','skipped','todo'].some(x=>counts[x]!==0))throw Error('Incomplete Node execution counters');
 for(const source of sources.keys()){const sums=events.filter(x=>x.type==='test:summary'&&x.data.file&&path.resolve(x.data.file)===source);if(sums.length!==1||sums[0].data.success!==true||sums[0].data.counts.tests!==leaf.filter(x=>path.resolve(x.data.file??'')===source).length)throw Error('Missing or inconsistent Node file summary');}
 const records=terminal.filter(x=>x.data.details?.type!=='suite'&&sources.has(path.resolve(x.data.file??''))&&path.resolve(root,x.data.name??'')!==path.resolve(x.data.file??'')).map(x=>({id:sources.get(path.resolve(x.data.file)),suite:path.basename(sources.get(path.resolve(x.data.file))).replace(/\.ts$/,'.js'),test:x.data.name,status:'passed'}));
 for(const file of files)if(!records.some(x=>x.id===file))throw Error('No named Node checks executed: '+file);
 const chosen=new Set(records.map(x=>x.suite));
 const selected={...baseline,features:baseline.features.map(f=>({...f,checks:f.checks.filter(c=>c.layer==='node'&&chosen.has(c.suite))})).filter(f=>f.checks.length)};
 if(selected.features.length)requireFeatureEvidence(selected,'node',records);
 return records;
}
export async function readNodeEvents(file){return (await readFile(file,'utf8')).split(/\r?\n/).filter(Boolean).map(line=>JSON.parse(line));}
