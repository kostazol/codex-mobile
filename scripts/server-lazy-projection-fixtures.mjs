import {writeFile} from 'node:fs/promises';
import path from 'node:path';

export async function writeLegacyLazyProjectionFixtures(directory){
  const {LazyHistory}=await import('../dist/legacy/services/bff/lazy-history.js'),{revision,bytes}=await import('../dist/legacy/services/bff/domain.js');
  const original=Date.now,now=1767225600000,epoch='synthetic-source';Date.now=()=>now;
  const message=(id,role='assistant',text='Published',extra={})=>({id,kind:'message',message:{id,role,text,truncated:false,...extra}});
  const tool=(id,title='Terminal',status='completed',extra={})=>({id,kind:'activity',activity:{id,kind:'tool',title,text:'Published result',status,truncated:false,...extra}});
  const reasoning=id=>({id,kind:'activity',activity:{id,kind:'reasoning',title:'Published headline',text:'Published',status:'completed',truncated:false}});
  const image={id:'a'.repeat(64),itemId:'image',name:'Image',kind:'image',mimeType:'image/png',canOpen:true,unavailableReason:null,size:null};
  const inputs=[
    {name:'empty',events:[]},
    {name:'request-and-final',events:[message('u','user','Request'),message('a')]},
    {name:'completed-nested-groups',events:[message('u','user'),message('commentary'),tool('command'),tool('edit','File changes'),tool('web','Web search'),message('final')]},
    {name:'completed-persistent-followups',events:[message('u','user'),message('commentary'),tool('command'),message('follow','user'),message('q','assistant','Question',{questions:[{id:'question',question:'Which?',options:['A','B'],truncated:false}]}),message('reply','assistant','Answer',{questionReplies:[{questionId:'question',question:'Which?',answer:'A',truncated:false}]}),tool('edit','File changes'),message('final')]},
    {name:'completed-failed-tool',events:[message('u','user'),tool('failed','Terminal','failed'),tool('ok'),message('final')]},
    {name:'completed-singleton-without-final',events:[tool('one')]},
    {name:'active-adjacent-outcomes',live:true,events:[message('u','user'),reasoning('r'),tool('failed','Terminal','failed'),reasoning('r2'),tool('unknown','Terminal','unknown'),tool('edit','File changes'),message('commentary'),tool('running','Web search','running')]},
    {name:'active-completed-singleton',live:true,events:[tool('one')]},
    {name:'active-running-singleton',live:true,events:[tool('one','Terminal','running')]},
    {name:'active-custom-tool',live:true,events:[tool('custom','MCP tool','failed',{groupable:true}),tool('other','Other tool','unknown',{groupable:true})]},
    {name:'image-breaks-tool-group',live:true,events:[tool('before'),tool('image','Viewed image','completed',{image}),tool('after')]},
    {name:'completed-last-user-is-persistent',events:[tool('one'),tool('two'),message('last','user','Follow-up')]},
    {name:'partial-groups',partial:true,events:[message('u','user'),tool('one'),tool('two'),message('final')]},
    {name:'root-top-pagination',events:Array.from({length:130},(_,i)=>message('u'+i,'user','Request '+i))},
    {name:'large-action-group-top-pagination',events:[message('u','user'),...Array.from({length:650},(_,i)=>tool('c'+i)),message('final')]},
    {name:'large-persistent-message',events:[message('u','user','x'.repeat(125000))]},
    {name:'unshrinkable-activity',events:[tool('custom','Custom','completed',{text:'x'.repeat(125000)})]},
  ];
  const cases=[];
  try{for(const input of inputs){
    const turn={id:'turn',status:input.live?'inProgress':'completed',startedAt:now,messages:[],truncated:false,activity:[],activityTruncated:false};
    const adapter={events:async(_id,_turn,cursor)=>{const index=cursor?Number(cursor.slice(1)):0,end=input.events.length-index*30,start=Math.max(0,end-30);return {schemaVersion:1,threadId:'chat',turnId:'turn',events:input.events.slice(start,end),olderCursor:start?'p'+(index+1):null,truncated:!!input.partial,revision:'source',observedAt:now};}};
    const subject=new LazyHistory(adapter,()=>epoch,{now:()=>now});const fingerprint=revision(turn),entry=await subject.build('chat',turn,fingerprint),responses=[];
    const selectors=[null,...entry.groups.keys()];for(const groupId of selectors){let cursor;
      for(let index=0;index<20;index++){
        try{const value=subject.response(entry,groupId?entry.groups.get(groupId):entry.root,cursor,groupId||undefined);responses.push({groupId,cursor:cursor||null,expectedJson:JSON.stringify(value)});if(!value.olderCursor)break;cursor=value.olderCursor;}
        catch(error){if(!error.code)throw error;responses.push({groupId,cursor:cursor||null,error:{code:error.code,status:error.status}});break;}
      }
    }
    const badCursor=Buffer.from(JSON.stringify({epoch:'wrong',thread:'chat',turn:'turn',group:'',revision:revision(entry.root),end:1})).toString('base64url');
    try{subject.response(entry,entry.root,badCursor);throw Error('Expected scoped cursor refusal');}catch(error){if(error.code!=='group_changed')throw error;responses.push({groupId:null,cursor:badCursor,error:{code:error.code,status:error.status}});}
    cases.push({...input,epoch,now,turn,fingerprint,entry:{root:entry.root,groups:[...entry.groups],size:entry.size,partial:entry.partial},responses});
  }}finally{Date.now=original;}
  await writeFile(path.join(directory,'lazy-projection-cases.json'),JSON.stringify(cases));
}
