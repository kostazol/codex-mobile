import {writeFile} from 'node:fs/promises';
import path from 'node:path';

// Native requests are synthetic; all projections, cache overlays and cursor work
// are executed by the unchanged legacy source rather than a rewritten oracle.
export async function writeLegacySubagentFixtures(directory) {
  const projection = await import('../dist/legacy/services/bff/codex/subagents.js');
  const {DesktopCodex} = await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const fixed = 1767225600000, originalNow = Date.now;
  const child = (id='child', parent='parent', extra={}) => ({ id, parentThreadId:parent, source:{subAgent:{thread_spawn:{parent_thread_id:parent, agent_path:`/root/${id}`, agent_nickname:'Синтетический Ω🙂', agent_role:'Review'}}}, name:null, preview:'Preview', updatedAt:1700000000, status:{type:'notLoaded'}, ...extra });
  const parent = {id:'parent', source:'vscode', privateNative:'private-native-only'};
  const cases = [], topology = [], cursors = [], pages = [];
  const capture = run => { try { return {expected:run()}; } catch(error) { if (!error.code) throw error; return {error:{code:error.code,status:error.status}}; } };
  const add = (name, rows=[child()], options={}) => { const input={id:'parent',parent:options.parent??parent,source:{data:rows,...options.source},observed:options.observed??[]}; cases.push({name,input,...capture(()=>projection.projectSubagents(input.id,input.parent,input.source,input.observed))}); };
  Date.now = () => fixed;
  try {
    add('basic'); add('empty',[]); add('observed-waiting',[child()],{observed:[{id:'child',phase:'waiting'}]});
    for(const type of ['idle','notLoaded','active','future']) add('phase-'+type,[child('child','parent',{status:{type}})],{observed:[{id:'child',phase:'unknown'}]});
    for(const flag of ['waitingOnApproval','waitingOnUserInput','future']) add('active-'+flag,[child('child','parent',{status:{type:'active',activeFlags:[flag]}})]);
    add('explicit-names',[child('child','parent',{name:' Named ',agentNickname:'Nickname',agentRole:'Role',updatedAt:1700000000.125})]);
    add('nullish-fallback',[child('child','parent',{agentNickname:null,agentRole:null})]);
    add('falsy-names',[child('child','parent',{name:'',agentNickname:'',agentRole:false})]);
    add('whitespace-title',[child('child','parent',{name:'\ufeff  \n',agentNickname:'A nickname'})]);
    add('unknown-title-type',[child('child','parent',{name:{unexpected:'object'},agentNickname:0})]);
    add('clipped',[child('child','parent',{name:'🙂'.repeat(80),agentNickname:'Ω'.repeat(100),agentRole:'x'.repeat(161),source:{subAgent:{thread_spawn:{parent_thread_id:'parent',agent_path:'/root/'+ '🙂'.repeat(160)}}}})]);
    add('preview',[child('child','parent',{source:{subAgent:{thread_spawn:{parent_thread_id:'parent'}}}})]);
    add('untitled',[child('child','parent',{preview:'',source:{subAgent:{thread_spawn:{parent_thread_id:'parent'}}}})]);
    add('duplicate',[child(),child()]); add('duplicate-malformed',[child(),child('child','other')]);
    add('fallback-parent',[child('child','parent',{parentThreadId:null})]);
    add('ancestor-parent',[child()],{parent:child('parent','ancestor')});
    add('ordinary-chat',[{id:'ordinary',updatedAt:1,source:'appServer',forkedFrom:'parent'}]);
    add('wrong-parent',[child('child','other')]); add('self',[child('parent')]); add('invalid-child-id',[child('invalid.id')]);
    add('conflicting-parent',[child('child','parent',{source:{subAgent:{thread_spawn:{parent_thread_id:'other'}}}})]);
    add('missing-time',[child('child','parent',{updatedAt:null})]); add('negative-time',[child('child','parent',{updatedAt:-1.25})]);
    add('bad-parent',[],{parent:{id:'other'}}); add('bad-data',[],{source:{data:null}});
    add('too-many',Array.from({length:21},(_,i)=>child('child_'+i)));
    add('too-large-source',[child('child','parent',{privateNative:'x'.repeat(1048576)})]);
    add('large-mobile-page',Array.from({length:20},(_,i)=>child('child_'+i,'parent',{name:'\u0001'.repeat(201),agentNickname:'\u0001'.repeat(161),agentRole:'\u0001'.repeat(161),source:{subAgent:{thread_spawn:{parent_thread_id:'parent',agent_path:'\u0001'.repeat(513)}}}})));
    for(const next of ['next','x'.repeat(2800),'🙂'.repeat(700),'🙂'.repeat(800),'',false,1,{},'x'.repeat(2801)]) add('cursor-'+cases.length,[child()],{source:{nextCursor:next}});
    const encode=value=>Buffer.from(JSON.stringify(value)).toString('base64url');
    for(const cursor of [null,encode({threadId:'parent',cursor:'next'}),encode({threadId:'other',cursor:'next'}),encode({threadId:'parent',cursor:''}),encode({threadId:'parent',cursor:7}),encode({threadId:'parent',cursor:'x'.repeat(2801)}),'invalid']) cursors.push({cursor,...capture(()=>projection.decodeSubagentCursor('parent',cursor)??null)});
    for(const input of [{},parent,child(),{parentThreadId:'parent'},{source:{subAgent:null}},{source:{subAgent:{}}},{source:{subAgent:{thread_spawn:{parent_thread_id:'parent'}}}},{forkedFrom:'parent',source:'appServer'},{parentThreadId:false},{parentThreadId:'bad.id'},{parentThreadId:'parent',source:{subAgent:{thread_spawn:{parent_thread_id:'other'}}}}]) {
      topology.push({input,...capture(()=>{const parent=projection.parentThreadId(input),isSubagent=projection.isSubagent(input),writable=capture(()=>{projection.refuseSubagent(input);return true;});return {parent,isSubagent,writable};})});
    }
    const adapter = new DesktopCodex('unused-synthetic-codex'); let now=fixed, observed=[]; const reads=[];
    adapter.start=async()=>{}; adapter.epoch='synthetic'; adapter.status.observed=()=>structuredClone(observed);
    adapter.status.track=()=>{throw Error('Discovery may not follow child transcripts.');};
    adapter.rpc.request=async(method,params)=>{ reads.push({method,params}); if(method==='thread/read') return {thread:{...parent,id:params.threadId}}; if(method!=='thread/list') throw Error('Unexpected discovery operation');return {data:[child(params.cursor?'child-next':'child',params.parentThreadId,{name:now===fixed?'Initial':'Changed',status:{type:'idle'}})],nextCursor:params.cursor?null:'next'}; };
    Date.now=()=>now;
    const actions=[{}, {advanceMs:1000,observed:[{id:'child',phase:'running'}]}, {observed:[{id:'child',phase:'unknown'}]}, {nextFrom:0}, {id:'other',nextFrom:0}, {advanceMs:4001}, {advanceMs:1}];
    try {
      for(const input of actions) { const action={...input};if(action.advanceMs)now+=action.advanceMs;if(action.observed)observed=action.observed;if(action.nextFrom!==undefined)action.cursor=pages[action.nextFrom].expected.nextCursor;try { pages.push({action,expected:structuredClone(await adapter.subagents(action.id??'parent',action.cursor))}); } catch(error) { if(!error.code)throw error;pages.push({action,error:{code:error.code,status:error.status}}); } }
    } finally {await adapter.close();await adapter.sessions.close();}
    await writeFile(path.join(directory,'subagent-cases.json'),JSON.stringify({cases,cursors,topology,pages,reads}));
  } finally { Date.now=originalNow; }
}
