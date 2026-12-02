import {writeFile} from 'node:fs/promises';
import path from 'node:path';

export async function writeLegacyNativeHistoryFixtures(directory){
  const {DesktopCodex}=await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const original=Date.now,fixed=1767225600000;Date.now=()=>fixed;
  const user=(id,text='Request')=>({id,type:'userMessage',content:[{type:'text',text}]}),assistant=(id,text='Published')=>({id,type:'agentMessage',text});
  const turn=(id,items=[],status='completed')=>({id,status,startedAt:1767225500,items}),wrap=item=>({turnId:'turn',item});
  const roots={uploads:path.resolve(directory,'history-uploads'),cwd:path.resolve(directory,'history-workspace')},file=path.join(roots.uploads,'00000000-0000-4000-8000-000000000001-known.txt');
  const attached=user('file');attached.content=[{type:'mention',path:file,name:'known.txt'},{type:'text',text:'Attached file: known.txt\n'+file}];
  const specifications=[
    {name:'ordered-summary-only',summaryOnly:true,response:{data:[turn('turn',[user('new'),assistant('a')],'inProgress'),turn('older',[user('old'),assistant('b')])],nextCursor:'more'}},
    {name:'latest-tail-followups',response:{data:[turn('turn',[user('first'),assistant('old')],'inProgress'),turn('older',[user('earlier')])]},tail:{data:[assistant('latest'),user('follow','Follow-up'),assistant('middle')].map(wrap)}},
    {name:'canonical-steer-followup',response:{data:[turn('turn',[user('first')],'inProgress')]},tail:{data:[assistant('latest'),user('canonical','Canonical'),{id:'optimistic',type:'steeringUserMessage',status:'accepted',serverUserMessageId:'canonical',input:[{type:'text',text:'Optimistic'}]},assistant('middle')].map(wrap)}},
    {name:'latest-tail-replaces-summary-item',response:{data:[turn('turn',[user('first'),assistant('same','Old summary')])]},tail:{data:[assistant('same','Fresh tail')].map(wrap)}},
    {name:'tail-has-older-items',response:{data:[turn('turn',[user('first')])]},tail:{data:[wrap(assistant('latest'))],nextCursor:'older-items'}},
    {name:'tail-error-keeps-summary',response:{data:[turn('turn',[user('first'),assistant('summary')])]},tailError:true},
    {name:'tail-missing-array-keeps-summary',response:{data:[turn('turn',[user('first')])]},tail:{data:null}},
    {name:'tail-budget-keeps-summary',response:{data:[turn('turn',[user('first')])]},tail:{data:[],privateNative:'x'.repeat(4*1024*1024)}},
    {name:'empty',response:{data:[],nextCursor:null}},
    {name:'empty-tail',response:{data:[turn('turn',[user('first'),assistant('summary')])]},tail:{data:[],nextCursor:null}},
    {name:'older-page-never-reads-tail',cursor:'native-older',response:{data:[turn('old',[user('first')])],nextCursor:null}},
    {name:'utf16-native-cursor',cursor:'native-Ω\ud800',response:{data:[turn('old',[user('first')])],nextCursor:'more-\udfff'}},
    {name:'astral-native-cursor-boundary',cursor:'🌍'.repeat(4096),response:{data:[turn('old',[user('first')])],nextCursor:'🌍'.repeat(4096)}},
    {name:'ten-turn-page',summaryOnly:true,response:{data:Array.from({length:10},(_,index)=>turn('t'+index,[user('u'+index),assistant('a'+index)])),nextCursor:'next'}},
    {name:'ignored-turn-limit-remains-ten',summaryOnly:true,response:{data:Array.from({length:11},(_,index)=>turn('t'+index,[user('u'+index)])),nextCursor:'next'}},
    {name:'ignored-tail-limit-stays-bounded-by-projection',response:{data:[turn('turn',[user('first')])]},tail:{data:Array.from({length:21},(_,index)=>wrap(index%2?user('u'+index):assistant('a'+index)))}},
    {name:'summary-file-retention',summaryOnly:true,response:{data:[turn('turn',[attached])]}},
    {name:'tail-file-retention',response:{data:[turn('turn',[user('first')])]},tail:{data:[wrap(attached)]}},
    {name:'workspace-context',summaryOnly:true,response:{data:[turn('turn',[assistant('report','[result](docs/report.txt)')])]},metadata:{id:'chat',cwd:roots.cwd}},
    {name:'missing-workspace-context',summaryOnly:true,response:{data:[turn('turn',[assistant('report','[result](docs/report.txt)')])]}},
    {name:'published-reasoning-and-tool-summary',summaryOnly:true,response:{data:[turn('turn',[user('first'),{id:'r',type:'reasoning',summary:['Published'],content:['private-native-only']},{id:'cmd',type:'commandExecution',command:'echo synthetic',aggregatedOutput:'Published result',exitCode:0,status:'completed'},assistant('answer')])]}},
    {name:'utf16-and-long-summary',summaryOnly:true,response:{data:[turn('turn',[user('first','Request\ud800'),assistant('answer','Ω'.repeat(5000)+'\udfff')])]}},
    {name:'latest-tail-message-retention',response:{data:[turn('turn',[user('first','Original request')])]},tail:{data:[assistant('a3'),user('u3','Latest user'),assistant('a2'),user('u2','Middle user'),assistant('a1')].map(wrap)}},
  ];
  const cases=[];
  try{for(const specification of specifications){
    const source=new DesktopCodex('synthetic-not-started');source.start=async()=>{};source.epoch='synthetic-source';source.configureUploads(roots.uploads);
    const calls=[],retained=[];source.setAttachmentObserver(async(_epoch,paths)=>retained.push(paths));
    source.rpc.request=async(method,params)=>{calls.push({method,params});if(method==='thread/turns/list')return specification.response;if(method==='thread/items/list'){if(specification.tailError)throw Error('private-native-only tail unavailable');return specification.tail||{data:[]};}if(method==='thread/read'&&specification.metadata)return {thread:specification.metadata};throw Error('private-native-only missing metadata');};
    let expectedJson;try{expectedJson=JSON.stringify(await source.history('chat',specification.cursor,{summaryOnly:!!specification.summaryOnly}));}finally{await source.close();await source.sessions.close();}
    cases.push({...specification,roots,expectedJson,calls,retained});
  }}finally{Date.now=original;}
  await writeFile(path.join(directory,'native-history-cases.json'),JSON.stringify(cases));
  const {default:Ajv}=await import('ajv');const validate=new Ajv().compile({type:'string',minLength:1,maxLength:4096});
  const cursors=['a'.repeat(4096),'a'.repeat(4097),'🌍'.repeat(4096),'🌍'.repeat(4097),'\ud800'.repeat(4096),'a🌍'.repeat(2048),''];
  await writeFile(path.join(directory,'history-cursor-cases.json'),JSON.stringify(cursors.map(cursor=>({cursor,accepted:validate(cursor)}))));
}
