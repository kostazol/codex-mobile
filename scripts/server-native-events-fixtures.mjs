import {writeFile} from 'node:fs/promises';
import path from 'node:path';

// Native acquisition oracles use the unchanged adapter with a synthetic RPC peer.
// They never open a real Codex profile, Desktop connection or conversation.
export async function writeLegacyNativeEventsFixtures(directory){
  const {DesktopCodex}=await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const original=Date.now,fixed=1767225600000;let elapsed=0;Date.now=()=>fixed+elapsed;
  const wrap=item=>({turnId:'turn',item}),message=(id,text='Published')=>({id,type:'agentMessage',text}),command=(id='cmd')=>({id,type:'commandExecution',status:'completed',command:'echo synthetic',aggregatedOutput:'Published result',exitCode:0});
  const child=(id,parent='chat',extra={})=>({id,name:'Synthetic child',parentThreadId:parent,updatedAt:1767225600,source:{subAgent:{thread_spawn:{parent_thread_id:parent,agent_path:'/root/check_io',agent_role:'Reviewer'}}},...extra});
  const participant=(id,children)=>wrap({id,type:'collabAgentToolCall',tool:'spawnAgent',receiverThreadIds:children});
  const cursor=(threadId='chat',turnId='turn',value='native-cursor')=>Buffer.from(JSON.stringify({threadId,turnId,cursor:value})).toString('base64url');
  const roots={uploads:path.resolve(directory,'event-uploads'),cwd:path.resolve(directory,'event-workspace')};
  const uploaded=path.join(roots.uploads,'00000000-0000-4000-8000-000000000001-synthetic.txt');
  const specifications=[
    {name:'ordered-cache-expiry',response:{data:[wrap(message('answer')),wrap(command()),wrap({id:'user',type:'userMessage',content:[{type:'text',text:'Request'}]})],nextCursor:'native-more'},actions:[{}, {},{advance:2000}]},
    {name:'native-cursor',cursor:cursor('chat','turn','Ω/native\ud800'),response:{data:[wrap(command())],nextCursor:'Ω/native\ud800'}},
    {name:'native-message-utf16',response:{data:[wrap(message('unicode','Published \ud800 tail'))]}},
    {name:'child-metadata-utf16',response:{data:[participant('spawn',['child'])]},children:{child:child('child','chat',{agentNickname:'Nickname\udfff'})}},
    {name:'child-nickname-fallback-utf16',response:{data:[participant('spawn',['child'])]},children:{child:child('child','chat',{name:'',agentNickname:'N\udfff',source:{subAgent:{thread_spawn:{parent_thread_id:'chat',agent_path:null}}}})}},
    {name:'child-path-label-utf16',response:{data:[participant('spawn',['child'])]},children:{child:child('child','chat',{source:{subAgent:{thread_spawn:{parent_thread_id:'chat',agent_path:'/root/t\ud800'}}}})}},
    {name:'bounded-deep-child-metadata',response:{data:[participant('spawn',['child'])]},children:{child:child('child','chat',{privateNative:Array.from({length:70}).reduce(value=>[value],'ignored')})}},
    {name:'empty',response:{data:[],nextCursor:null}},
    {name:'wrong-turn',response:{data:[{turnId:'other',item:command()}]}},
    {name:'missing-array',response:{data:null}},
    {name:'too-many-items',response:{data:Array.from({length:31},(_,i)=>wrap(command('c'+i)))}},
    {name:'oversized-source',response:{data:[wrap(command())],privateNative:'x'.repeat(4*1024*1024)}},
    {name:'oversized-native-cursor',response:{data:[],nextCursor:'x'.repeat(2401)}},
    {name:'wrong-cursor-scope',cursor:cursor('other'),response:{data:[]}},
    {name:'linked-and-missing-child',response:{data:[participant('spawn',['child','missing'])]},children:{child:child('child')},actions:[{}, {advance:2100},{advance:3000}]},
    {name:'wrong-child-parent',response:{data:[participant('spawn',['child'])]},children:{child:child('child','other')}},
    {name:'wrong-child-id',response:{data:[participant('spawn',['child'])]},children:{child:child('different')}},
    {name:'metadata-byte-budget',response:{data:[participant('spawn',['child1','child2','child3'])]},children:Object.fromEntries(['child1','child2','child3'].map(id=>[id,child(id,'chat',{privateNative:'x'.repeat(600000)})]))},
    {name:'child-read-limit',response:{data:[participant('spawn',Array.from({length:23},(_,i)=>'child'+i))]},children:Object.fromEntries(Array.from({length:23},(_,i)=>['child'+i,child('child'+i)]))},
    {name:'invalid-and-self-child',response:{data:[participant('spawn',['chat','bad/child','child'])]},children:{child:child('child')}},
    {name:'observed-child-phase',response:{data:[participant('spawn',['child'])]},children:{child:child('child')},observed:[{id:'child',title:'Observed',updatedAt:0,phase:'running',queued:false,project:null}]},
    {name:'uploaded-file-observation',response:{data:[wrap({id:'user',type:'userMessage',content:[{type:'mention',name:'synthetic.txt',path:uploaded},{type:'text',text:'Attached file: synthetic.txt\n'+uploaded}]})]}},
    {name:'workspace-link-context-cache',response:{data:[wrap(message('file','[result](docs/result.txt)'))]},children:{chat:{id:'chat',cwd:roots.cwd}},actions:[{}, {advance:2100}]},
    {name:'missing-workspace-context',response:{data:[wrap(message('file','[result](docs/result.txt)'))]},actions:[{}, {advance:2100}]},
  ];
  const cases=[];
  try{for(const specification of specifications){
    elapsed=0;const source=new DesktopCodex('synthetic-not-started');source.start=async()=>{};source.epoch='synthetic-source';source.configureUploads(roots.uploads);source.status.observed=()=>specification.observed||[];
    const calls=[],retained=[],steps=[];source.setAttachmentObserver(async(_epoch,paths)=>retained.push(paths));
    source.rpc.request=async(method,params)=>{calls.push({method,params});if(method==='thread/items/list')return specification.response;if(method==='thread/read'&&specification.children?.[params.threadId])return {thread:specification.children[params.threadId]};throw Error('Synthetic private-native-only missing child');};
    try{for(const action of specification.actions||[{}]){elapsed+=action.advance||0;let expectedJson,error;
      try{expectedJson=JSON.stringify(await source.events('chat','turn',specification.cursor));}catch(failure){if(!failure.code)throw failure;error={status:failure.status,code:failure.code};}
      steps.push({elapsed,...(error?{error}:{expectedJson}),calls:structuredClone(calls),retained:structuredClone(retained)});
    }}finally{await source.close();await source.sessions.close();}
    cases.push({name:specification.name,response:specification.response,cursor:specification.cursor,children:specification.children||{},observed:specification.observed||[],roots,steps});
  }}finally{Date.now=original;}
  await writeFile(path.join(directory,'native-events-cases.json'),JSON.stringify(cases));
}
