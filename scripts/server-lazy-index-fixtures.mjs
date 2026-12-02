import {writeFile} from 'node:fs/promises';
import path from 'node:path';

// Exercise the unchanged public TS use cases, including cache reuse and fallback.
// These synthetic pages never open a profile, run a model or reach a live server.
export async function writeLegacyLazyIndexFixtures(directory){
  const {LazyHistory}=await import('../dist/legacy/services/bff/lazy-history.js');
  const {revision}=await import('../dist/legacy/services/bff/domain.js');
  const original=Date.now,base=1767225600000;
  const message=(id,role='assistant',text='Published',extra={})=>({id,kind:'message',message:{id,role,text,truncated:false,...extra}});
  const tool=(id,status='completed')=>({id,kind:'activity',activity:{id,kind:'tool',title:'Terminal',text:'Published tool body',status,truncated:false}});
  const turn=(id='turn',status='completed')=>({id,status,startedAt:base,messages:[message(id+'-u','user','Request').message,message(id+'-a').message],truncated:false,activity:[],activityTruncated:false});
  const history=(turns,nextCursor=null)=>({schemaVersion:1,threadId:'chat',turns,nextCursor,revision:revision({id:'chat',turns,nextCursor}),observedAt:base,truncated:false});
  const events=(turnId,rows,olderCursor=null,extra={})=>({schemaVersion:1,threadId:'chat',turnId,events:rows,olderCursor,truncated:false,revision:'projected-source',observedAt:base,...extra});
  const normal=[message('u','user','Request'),message('commentary'),tool('c1'),tool('c2'),message('final')];
  const read={op:'history'},outline={op:'outline',turnId:'turn'},group={op:'group',turnId:'turn',group:0},nested={...group,group:1};
  const inputs=[
    {name:'completed-history-disclosure-and-cache',pages:[history([turn()])],eventPages:{turn:[events('turn',normal)]},steps:[read,outline,group,nested,outline]},
    {name:'active-desktop-view',pages:[history([turn('turn','inProgress')])],eventPages:{turn:[events('turn',[message('u','user'),tool('failed','failed'),tool('running','running'),message('progress')])]},steps:[read,outline,group]},
    {name:'persistent-questions-and-replies',pages:[history([turn()])],eventPages:{turn:[events('turn',[message('u','user'),tool('c1'),message('q','assistant','Question',{questions:[{id:'q',question:'Which?',options:['A','B'],truncated:false}]}),message('reply','assistant','Answer',{questionReplies:[{questionId:'q',question:'Which?',answer:'A',truncated:false}]}),tool('c2'),message('final')])]},steps:[read,group]},
    {name:'empty-history-and-unknown-turn',pages:[history([])],eventPages:{},steps:[read,outline]},
    {name:'older-turn-lookup-and-pagination',pages:[history([turn('new')],'older'),history([turn('turn')])],eventPages:{new:[events('new',[message('new-u','user'),message('new-a')])],turn:[events('turn',normal)]},steps:[outline,{...read,cursor:'older'},group]},
    {name:'overlapping-event-pages-keep-newest-copy',pages:[history([turn()])],eventPages:{turn:[events('turn',[tool('same'),message('final')],'p1'),events('turn',[message('u','user'),tool('same','failed'),tool('other')])]},steps:[read,group]},
    {name:'cyclic-events-have-readable-retry-outline',pages:[history([turn()])],eventPages:{turn:[events('turn',[tool('c1')],'p1'),events('turn',[tool('c2')],'p1')]},steps:[read,outline]},
    {name:'foreign-events-have-readable-retry-outline',pages:[history([turn()])],eventPages:{turn:[events('turn',normal,null,{turnId:'foreign'})]},steps:[read,outline]},
    {name:'oversized-events-have-readable-retry-outline',pages:[history([turn()])],eventPages:{turn:[events('turn',[message('large','user','x'.repeat(132000))])]},steps:[read,outline]},
    {name:'source-error-has-readable-retry-outline',pages:[history([turn()])],eventPages:{},failEvents:true,steps:[read,outline]},
    {name:'foreign-history-is-refused',pages:[{...history([turn()]),threadId:'foreign'}],eventPages:{},steps:[read,outline]},
    {name:'many-turn-envelope-clips-shared-message-copies',pages:[history([turn('one'),turn('two')])],eventPages:{one:[events('one',[message('one-u','user','Ж'.repeat(40000))])],two:[events('two',[message('two-u','user','語'.repeat(25000))])]},steps:[read,{op:'outline',turnId:'one'}]},
    {name:'completed-entry-ttl-rebuilds',pages:[history([turn()])],eventPages:{turn:[events('turn',normal)]},steps:[read,{...outline,advance:599999},{...outline,advance:1},group]},
    {name:'live-entry-ttl-rebuilds',pages:[history([turn('turn','inProgress')])],eventPages:{turn:[events('turn',[message('u','user'),tool('c1'),tool('c2')])]},steps:[read,{...outline,advance:1999},{...outline,advance:1},group]},
    {name:'account-change-invalidates-old-group',pages:[history([turn()])],eventPages:{turn:[events('turn',normal)]},steps:[read,{...group,changeEpoch:true},read,group]},
  ];
  const cases=[];
  try{for(const input of inputs){
    let now=base,epoch='synthetic-source';Date.now=()=>now;const calls=[],steps=[];
    const adapter={history:async(id,cursor,options)=>{calls.push({method:'history',id,cursor:cursor||null,summaryOnly:!!options?.summaryOnly});return structuredClone(input.pages[cursor==='older'?1:0]);},events:async(id,turnId,cursor)=>{calls.push({method:'events',id,turnId,cursor:cursor||null});if(input.failEvents){const {HttpError}=await import('../dist/legacy/services/bff/domain.js');throw new HttpError(502,'synthetic_source_failure','Synthetic source failed.');}return structuredClone(input.eventPages[turnId]?.[cursor==='p1'?1:0]);}};
    const subject=new LazyHistory(adapter,()=>epoch,{now:()=>now});let selectedGroups=[];
    for(const instruction of input.steps){const step={...instruction,...(instruction.op==='group'?{groupId:selectedGroups[instruction.group]||'a'.repeat(64)}:{})};now+=step.advance||0;if(step.changeEpoch){epoch='changed-source';subject.clear();}const start=calls.length;
      try{let value;
        if(step.op==='history')value=await subject.history('chat',step.cursor,true);
        else if(step.op==='outline')value=await subject.outline('chat',step.turnId,step.cursor,true);
        else value=await subject.group('chat',step.turnId,step.groupId,step.cursor);
        if(step.op==='history'||step.op==='outline'){
          const roots=step.op==='history'?value.turns.flatMap(t=>t.outline?.events||[]):value.events;
          selectedGroups=roots.filter(e=>e.kind==='group').map(e=>e.id);
          for(const entry of subject.entries.values())for(const key of entry.groups.keys())if(!selectedGroups.includes(key))selectedGroups.push(key);
        }
        steps.push({...step,epoch,now,expectedJson:JSON.stringify(value),calls:calls.slice(start)});
      }catch(error){if(!error.code)throw error;steps.push({...step,epoch,now,error:{code:error.code,status:error.status},calls:calls.slice(start)});}
    }
    cases.push({...input,steps});
  }}finally{Date.now=original;}
  await writeFile(path.join(directory,'lazy-index-cases.json'),JSON.stringify(cases));
  await writeLegacyTailFixtures(directory);
}

export async function writeLegacyTailFixtures(directory){
  const {TailCache}=await import('../dist/legacy/services/bff/cache.js');
  const row=(id,phase='running',queued=false)=>({id,title:'Chat',updatedAt:0,phase,queued,project:null});
  const read=id=>({op:'read',id}),wait=ms=>({op:'advance',ms}),maintain=rows=>({op:'maintain',rows});
  const active=Array.from({length:32},(_,n)=>row('chat'+n));
  const cases=[
    {name:'foreground-two-second-ttl',steps:[read('one'),read('one'),wait(1999),read('one'),wait(1),read('one')]},
    {name:'active-pins-and-idle-grace',steps:[maintain([row('one'),row('two','waiting')]),wait(600000),maintain([row('one'),row('two','waiting')]),maintain([]),wait(599999),maintain([]),wait(1),maintain([])]},
    {name:'queued-unknown-is-active',steps:[maintain([row('queued','unknown',true),row('idle','idle'),row('unknown','unknown')]),wait(600000),maintain([row('queued','unknown',true)])]},
    {name:'inactive-evicts-oldest',steps:[...active.map(x=>read(x.id)),read('extra')]},
    {name:'fresh-touch-protects-from-lru-eviction',steps:[...active.map(x=>read(x.id)),wait(10),read('chat0'),read('extra')]},
    {name:'all-active-rejects-extra-without-unwatch',steps:[maintain(active),read('extra'),maintain([]),read('extra')]},
    {name:'failed-warm-up-does-not-hide-other-chat',oversized:'bad',steps:[maintain([row('bad'),row('good')]),read('bad'),maintain([]),wait(600000),maintain([])]}
  ];
  const result=[];
  for(const input of cases){
    let now=1767225600000;const calls=[],unwatched=[],steps=[];
    const page=id=>({schemaVersion:1,threadId:id,turns:id===input.oversized?[{id:'turn',status:'completed',startedAt:null,messages:[{id:'message',role:'assistant',text:'x'.repeat(131072),truncated:false}],truncated:false}]:[],nextCursor:null,revision:'source',observedAt:1767225600000,truncated:false});
    const adapter={history:async id=>{calls.push(id);return page(id);},unwatch:id=>unwatched.push(id)};
    const cache=new TailCache(adapter,()=>now);
    for(const step of input.steps){let error=null;
      try{if(step.op==='read')await cache.get(step.id);else if(step.op==='advance')now+=step.ms;else await cache.maintain(step.rows);}catch(e){if(!e.code)throw e;error={code:e.code,status:e.status};}
      steps.push({...step,error,entries:cache.size,bytes:cache.totalBytes,calls:[...calls],unwatched:[...unwatched]});
    }
    result.push({...input,pages:Object.fromEntries([...new Set(calls)].map(id=>[id,page(id)])),steps});
  }
  await writeFile(path.join(directory,'tail-cache-cases.json'),JSON.stringify(result));
  let release;const unwatch=[];
  const pressurePage=id=>({schemaVersion:1,threadId:id,turns:[],nextCursor:null,revision:'source',observedAt:1767225600000,truncated:false});
  const pressure=new TailCache({history:async id=>id==='held'?new Promise(resolve=>{release=()=>resolve(pressurePage(id));}):pressurePage(id),unwatch:id=>unwatch.push(id)},()=>1767225600000);
  const held=pressure.get('held');for(let n=0;n<32;n++)await pressure.get('other'+n);release();
  await writeFile(path.join(directory,'tail-cache-pressure.json'),JSON.stringify({page:await held,entries:pressure.size,unwatched:unwatch}));
}
