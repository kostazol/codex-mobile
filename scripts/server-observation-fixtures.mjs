import {mkdir,writeFile} from 'node:fs/promises';
import {randomUUID} from 'node:crypto';
import path from 'node:path';

export async function writeLegacyObservationFixtures(directory){
  const {projectGoal}=await import('../dist/legacy/services/bff/codex/goal.js');
  const {projectQuestions,questionId,answerText}=await import('../dist/legacy/services/bff/codex/questions.js');
  const {pendingConfirmation}=await import('../dist/legacy/services/bff/codex/pending-inputs.js');
  const {RealCodex}=await import('../dist/legacy/services/bff/codex/adapter.js');
  const {ServerCodex}=await import('../dist/legacy/services/bff/codex/session-adapter.js');
  const {DesktopCodex}=await import('../dist/legacy/services/bff/codex/desktop-adapter.js');
  const {revision,HttpError}=await import('../dist/legacy/services/bff/domain.js');
  const {createBff}=await import('../dist/legacy/services/bff/server.js'),{MockCodex}=await import('../dist/legacy/services/bff/mock.js');
  const original=Date.now,now=1767225600000;Date.now=()=>now;
  const form=(id='form',question='Which?',options=['A','B'])=>({id,type:'agentMessage',questions:[{title:question,options}]}),turn=(items=[],status='inProgress',id='turn')=>({id,status,items});
  const reply=(id='reply',item='form',answer='A',extra='')=>({id,type:'userMessage',content:[{type:'text',text:extra+answerText({id:questionId(item,0),turnId:'turn',question:'Which?',options:['A','B'],answer:null},answer)}]});
  const confirmation=()=>({id:'request',method:'mcpServer/elicitation/request',params:{threadId:'chat',turnId:'turn',mode:'form',serverName:'server',message:'Allow this tool?',requestedSchema:{type:'object',properties:{},required:[],additionalProperties:false},_meta:{codex_approval_kind:'mcp_tool_call',connector_name:'Connector',tool_name:'tool',tool_title:'Tool title',riskLevel:'low',tool_params_display:[{display_name:'File',value:'synthetic.txt'}]}}});
  const projections=[];const add=(kind,name,input,read)=>{try{projections.push({kind,name,input,expectedJson:JSON.stringify(read()??null)});}catch(error){if(!error.code)throw error;projections.push({kind,name,input,error:{code:error.code,status:error.status}});}};
  const goal={threadId:'chat',objective:'Synthetic goal',status:'active',tokensUsed:123,tokenBudget:null,timeUsedSeconds:5};
  try{
    const goals=[{},null,{goal:null},...['active','paused','blocked','usageLimited','budgetLimited','complete','future'].map(status=>({goal:{...goal,status}})),...[
      {threadId:'other'},{objective:3},{tokensUsed:-1},{tokensUsed:1.5},{tokensUsed:9007199254740992},{timeUsedSeconds:-1},{timeUsedSeconds:null},{tokenBudget:0},{tokenBudget:4},{tokenBudget:-1},{tokenBudget:1.2},{objective:'Ω'.repeat(9000)},{objective:'\ud800'.repeat(2049)},{objective:'\u0001'.repeat(2049)}
    ].map(change=>({goal:{...goal,...change}}))];
    for(const [index,source] of goals.entries())add('goal','goal-'+index,{source},()=>projectGoal('chat',source));
    const questionInputs=[[],[turn([form()])],[turn([form(),reply()])],[turn([reply(),form()])],[turn([form(),reply('r','form','Free text','Ambient context\n## My request:\n')])],[turn([form(),{...reply(),type:'steeringUserMessage',status:'accepted',input:reply().content}])],[turn([form(),{...reply(),type:'steeringUserMessage',status:'rejected',input:reply().content}])],[turn([form()],'completed')],[turn([form('old')]),turn([form('latest')])],[turn([{...form(),questions:[{title:'Missing options'}]}])],[turn([{...form(),questions:[{title:3},{title:'Valid',options:[]}]}])],[turn([form('x'.repeat(520))])],[turn([form('form','Ω'.repeat(1100),['x'.repeat(513)])])],[turn([form('form','Which?',Array.from({length:13},(_,i)=>'c'+i))])],[turn([{...form(),questions:Array.from({length:13},(_,i)=>({title:'Q'+i,options:[]}))}])],[turn([form('form','UTF16\ud800',['A\udfff'])])],[turn([form(),reply('r','form','\ud800'.repeat(6000))])],[turn(Array.from({length:12},(_,i)=>form('f'+i)).concat(Array.from({length:12},(_,i)=>reply('r'+i,'f'+i,'x'.repeat(16000)))))]];
    for(const [index,turns] of questionInputs.entries())for(const [canAnswer,scanTruncated] of [[true,false],[false,true]])add('questions','questions-'+index+'-'+canAnswer,{turns,canAnswer,reason:canAnswer?null:'Read only',scanTruncated},()=>projectQuestions('chat',turns,canAnswer,canAnswer?null:'Read only',scanTruncated));
    const confirmations=[confirmation()];
    for(const change of [r=>r.method='other',r=>r.params.threadId='other',r=>r.params.turnId='bad.id',r=>r.params.mode='url',r=>r.params._meta.codex_approval_kind='user_verification',r=>r.params.requestedSchema.properties={requiredField:{}},r=>r.params.requestedSchema.required=['x'],r=>r.params.requestedSchema.additionalProperties=true,r=>r.params.requestedSchema.extra=true,r=>r.params.message=' ',r=>r.params._meta.tool_params_display=[],r=>r.params._meta.tool_params_display=Array.from({length:9},()=>({name:'F',value:'x'})),r=>r.params._meta.tool_params_display[0].value='x'.repeat(513),r=>r.params.message='x'.repeat(2049),r=>r.params._meta.tool_params_display[0]={name:'Name',display_name:null,value:'Value'},r=>r.params.message='UTF16\ud800',r=>r.params._meta.riskLevel='high',r=>delete r.params.requestedSchema.required,r=>r.params.requestedSchema.required=null]){const request=confirmation();change(request);confirmations.push(request);}
    for(const [index,request] of confirmations.entries())add('confirmation','confirmation-'+index,{request},()=>pendingConfirmation('chat','epoch','owner',request));
    await writeFile(path.join(directory,'observation-projection-cases.json'),JSON.stringify(projections));

    const tool=(id,status='completed')=>({turnId:'turn',item:{id,type:'commandExecution',command:'synthetic-command',aggregatedOutput:'Published output',exitCode:status==='failed'?1:0,status}});
    const activityInputs=[
      {name:'desktop-empty',mode:'desktop',phase:'idle',latest:{data:[]}},
      {name:'desktop-running',mode:'desktop',phase:'running'},
      {name:'desktop-waiting',mode:'desktop',phase:'waiting'},
      {name:'desktop-capacity-retry',mode:'desktop',phase:'idle',latest:{data:[{id:'turn',status:'failed',error:{codexErrorInfo:'serverOverloaded'}}]}},
      {name:'desktop-running-capacity-no-retry',mode:'desktop',phase:'running',latest:{data:[{id:'turn',status:'failed',error:{codexErrorInfo:'serverOverloaded'}}]}},
      {name:'desktop-usage-failure',mode:'desktop',phase:'idle',latest:{data:[{id:'turn',status:'failed',error:{codexErrorInfo:'usageLimitExceeded'}}]}},
      {name:'desktop-goal-unknown',mode:'desktop',phase:'unknown',goalError:true},
      {name:'desktop-goal-active',mode:'desktop',phase:'running',goalSource:{goal}},
      {name:'desktop-progress-utf16',mode:'desktop',phase:'running',items:{data:[{turnId:'turn',item:{id:'r',type:'reasoning',summary:['**Published\ud800**'],content:['private-native-only']}}]}},
      {name:'desktop-cursor-truncated',mode:'desktop',phase:'idle',items:{data:[tool('c')],nextCursor:'older'}},
      {name:'desktop-output-envelope',mode:'desktop',phase:'running',items:{data:Array.from({length:30},(_,i)=>({turnId:'turn',item:{id:'c'+i,type:'commandExecution',command:'\u0001'.repeat(2050),status:'completed'}}))}},
      {name:'desktop-participant',mode:'desktop',phase:'running',items:{data:[{turnId:'turn',item:{id:'spawn',type:'subAgentActivity',agentThreadId:'child',kind:'started'}}]},children:{agents:[{id:'child',parentThreadId:'chat',title:'Child',nickname:'Nickname',role:'Check',agentPath:'/root/test',phase:'idle',updatedAt:0,readOnly:true}],truncated:false}},
      {name:'desktop-missing-participant',mode:'desktop',phase:'running',items:{data:[{turnId:'turn',item:{id:'spawn',type:'subAgentActivity',agentThreadId:'missing',kind:'started'}}]},childrenError:true},
      {name:'desktop-source-budget',mode:'desktop',phase:'idle',latest:{data:[],padding:'x'.repeat(4*1024*1024)}},
      ...['idle','running','waiting','unknown'].map(phase=>({name:'session-'+phase,mode:'session',phase})),
      {name:'session-capacity-no-owner-retry',mode:'session',phase:'idle',latest:{data:[{id:'turn',status:'failed',error:{codexErrorInfo:'serverOverloaded'}}]}},
      {name:'routed-desktop-without-owner-uses-session-idle',mode:'fallback',phase:'waiting',metadataPhase:'idle'},
      {name:'routed-desktop-without-owner-uses-session-active',mode:'fallback',phase:'unknown',metadataPhase:'running'},
    ];
    const activities=[];
    for(const input of activityInputs){const source=input.mode==='desktop'?new RealCodex('synthetic-not-started'):input.mode==='fallback'?new DesktopCodex('synthetic-not-started',path.join(directory,'unused-projects.json')):new ServerCodex('synthetic-not-started');source.start=async()=>{};source.epoch='synthetic-source';const calls=[];
      const phase=input.metadataPhase||input.phase,metadata={id:'chat',name:'Synthetic',status:phase==='idle'?{type:'idle'}:['running','waiting'].includes(phase)?{type:'active',activeFlags:phase==='waiting'?['waitingForInput']:[]}: {type:'unknown'}};
      if(input.mode!=='session')source.status.observed=()=>[{id:'chat',phase:input.phase}];
      const latest=input.latest||{data:[{id:'turn',status:input.phase==='running'||input.phase==='waiting'?'inProgress':'completed'}]},items=input.items||{data:[tool('tool')]},goalSource=input.goalSource||{goal:null};
      source.rpc.request=async(method,params)=>{calls.push({method,params});if(method==='thread/read')return {thread:metadata};if(method==='thread/turns/list')return latest;if(method==='thread/items/list')return items;if(method==='thread/goal/get'){if(input.goalError)throw Error('private-native-only goal failure');return goalSource;}throw Error('Unexpected activity operation');};
      if(input.mode==='fallback'){source.currentOwner=async()=>{throw new HttpError(409,'desktop_owner_unavailable','Synthetic owner unavailable.');};source.sessions.start=async()=>{};source.sessions.epoch='synthetic-source';source.sessions.rpc.request=source.rpc.request;}
      source.subagents=async()=>{calls.push({method:'subagents'});if(input.childrenError)throw Error('Synthetic child unavailable');return input.children||{agents:[],truncated:false};};
      let result,value;try{value=await source.activity('chat');result={expectedJson:JSON.stringify(value)};}catch(error){if(!error.code)throw error;result={error:{code:error.code,status:error.status}};}finally{await source.close();}
      if(value){const stateDir=path.join(directory,'observation-api-'+activities.length);await mkdir(stateDir,{recursive:true});const adapter=new MockCodex(false);adapter.identity=async()=>'synthetic-source';adapter.activity=async()=>value;
        const bff=await createBff({adapter,stateDir,adminToken:'synthetic-local-admin',maintenance:false,now:()=>now});
        try{const enrollment=await bff.auth.enrollment(),session=await bff.auth.pair(enrollment.secret,'Synthetic phone',randomUUID(),bff.identity());const response=await bff.app.inject({method:'GET',url:'/v1/threads/chat/activity?view=compact',headers:{authorization:'Bearer '+session.accessToken}});if(response.statusCode!==200)throw Error('Legacy compact HTTP oracle failed.');result.expectedCompactJson=response.body;}finally{await bff.app.close();}
      }
      activities.push({...input,metadata,latest,items,goalSource,...result,calls});
    }
    await writeFile(path.join(directory,'native-activity-cases.json'),JSON.stringify(activities));

    const epoch=revision({type:'chatgpt',id:'workspace-one',email:'same@example.invalid'});
    const questionInputsNative=[
      {name:'desktop-current-form',mode:'desktop'},
      {name:'desktop-summary-before-persisted-form',mode:'desktop',latest:{data:[turn([form('old')],'completed','older'),turn([],'interrupted')]}},
      {name:'desktop-tail-overlap-receipt',mode:'desktop',head:{data:[{item:form()}],nextCursor:'middle'},tail:{data:[{item:reply()},{item:form()}]}},
      {name:'desktop-tail-gap-hides-leading-form',mode:'desktop',head:{data:[{item:form('leading')}],nextCursor:'middle'},tail:{data:[{item:form('tail')}]}},
      {name:'desktop-gap-keeps-replies-before-form',mode:'desktop',head:{data:[{item:form('leading')}],nextCursor:'middle'},tail:{data:[{item:form('tail')},{item:reply('r','tail','Done')}]}},
      {name:'desktop-idle-no-active-question',mode:'desktop',phase:'idle',ownerTurnId:null},
      {name:'desktop-paused-owner',mode:'desktop',resumeState:'paused'},
      {name:'desktop-owner-turn-missing',mode:'desktop',ownerTurnId:'missing'},
      {name:'desktop-child-read-only',mode:'desktop',child:true,ownerTurnId:'missing'},
      {name:'desktop-waiting-saved-interrupted',mode:'desktop',ownerTurnId:null,latest:{data:[turn([],'interrupted')]}},
      {name:'desktop-live-confirmation-before-large-history',mode:'desktop',pending:[confirmation()],latest:{data:[],padding:'x'.repeat(4*1024*1024)}},
      {name:'desktop-live-confirmation-overflow',mode:'desktop',pending:Array.from({length:13},(_,i)=>({...confirmation(),id:'r'+i}))},
      {name:'desktop-unsupported-pending-falls-back',mode:'desktop',pending:[confirmations[1]]},
      {name:'desktop-utf16-pending',mode:'desktop',pending:[confirmations[16]]},
      {name:'desktop-utf16-form-and-reply',mode:'desktop',head:{data:[{item:form('f\ud800','Q\udfff')},{item:reply('r','f\ud800','A\ud800')}] }},
      {name:'desktop-source-budget',mode:'desktop',latest:{data:[],padding:'x'.repeat(4*1024*1024)}},
      ...['idle','running','waiting','unknown'].map(phase=>({name:'session-'+phase,mode:'session',phase})),
      {name:'session-child-read-only',mode:'session',child:true,phase:'running'},
      {name:'session-changed-active-turn',mode:'session',phase:'running',latest:{data:[turn([],'completed')]}},
      {name:'session-reply-and-paging',mode:'session',phase:'running',tail:{data:[{item:reply()},{item:form()}],nextCursor:'older'}},
      {name:'routed-desktop-without-owner-uses-session-idle',mode:'fallback',phase:'waiting',metadataPhase:'idle'},
      {name:'routed-desktop-without-owner-uses-session-active',mode:'fallback',phase:'unknown',metadataPhase:'running'},
    ];
    const questions=[];
    for(const input of questionInputsNative){const source=input.mode==='desktop'?new RealCodex('synthetic-not-started'):input.mode==='fallback'?new DesktopCodex('synthetic-not-started',path.join(directory,'unused-projects.json')):new ServerCodex('synthetic-not-started');source.start=async()=>{};source.epoch=epoch;const calls=[],phase=input.phase||'waiting',ownerTurnId=input.ownerTurnId===undefined?'turn':input.ownerTurnId,resumeState=input.resumeState||'resumed';
      const metadataPhase=input.metadataPhase||phase,metadata={id:'chat',name:'Synthetic',...(input.child?{parentThreadId:'parent'}:{}),status:metadataPhase==='idle'?{type:'idle'}:['running','waiting'].includes(metadataPhase)?{type:'active',activeFlags:metadataPhase==='waiting'?['waitingForInput']:[]}: {type:'unknown'}},latest=input.latest||{data:[turn()]},head=input.head||{data:[{item:form()}]},tail=input.tail||{data:[{item:form()}]},pending=input.pending||[];
      if(input.mode==='desktop'){source.status.observed=()=>[{id:'chat',phase}];source.status.ownerSettings=async()=>({owner:'owner',activeTurnId:ownerTurnId,settings:{resumeState}});source.status.pendingInputs=async()=>({owner:'owner',requests:pending});}
      source.rpc.request=async(method,params)=>{calls.push({method,params});if(method==='thread/read')return {thread:metadata};if(method==='thread/turns/list')return latest;if(method==='thread/items/list')return params.sortDirection==='asc'?head:tail;throw Error('Unexpected question operation');};
      if(input.mode==='fallback'){source.currentOwner=async()=>{throw new HttpError(409,'desktop_owner_unavailable','Synthetic owner unavailable.');};source.sessions.start=async()=>{};source.sessions.epoch=epoch;source.sessions.rpc.request=source.rpc.request;}
      let result;try{result={expectedJson:JSON.stringify(await source.questions('chat'))};}catch(error){if(!error.code)throw error;result={error:{code:error.code,status:error.status}};}finally{await source.close();}
      questions.push({...input,phase,ownerTurnId,resumeState,metadata,latest,head,tail,pending,epoch,...result,calls});
    }
    await writeFile(path.join(directory,'native-question-cases.json'),JSON.stringify(questions));
  }finally{Date.now=original;}
}
