'use strict';
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const path=require('node:path');
for(const file of ['library.js','agent-harness.js','vendor/pi/pi-core.js','pi-context.js','pi-engine.js','pi-workspace.js','task-access.js','vendor/superpowers/skills.js','vendor/superpowers/resources.js','coding-profile.js','coding-guidance.js','coding-work.js']){
  vm.runInThisContext(fs.readFileSync(path.join(__dirname,'../web',file),'utf8'),{filename:file});
}
const document={id:'doc1',kind:'local',title:'测试说明',blocks:[{id:'a',editable:true,text:'交付日期为周五。'}]};
const controller=new AbortController();
const base={messages:[{role:'user',content:'更新日期'}],signal:controller.signal,model:'fixture'};
function call(name,args,id='call-1'){
  return {text:'',toolCalls:[{id,type:'function',function:{name,arguments:JSON.stringify(args)}}]};
}
async function main(){
  let enabled=true;
  const workspace=QyPiWorkspace.create({allowed:()=>enabled,existingProposal:()=>false,canPropose:true,
    documents:()=>[document],searchHistory:()=>[{text:'会议定在周四'}]});
  const tools=workspace.tools;
  let turns=0,shown='';
  const result=await QyPi.run({...base,tools,onChunk:text=>shown+=text,ask:async(messages,declarations,chunk)=>{
    assert.equal(declarations.length,4);
    const last=messages.at(-1),reply=last.role==='tool'?last.content:'';
    switch(++turns){
      case 1:return call('read_document',{id:'doc1',offset:'0'});
      case 2:assert.match(reply,/先检索/);return call('search_documents',{query:'测试'},'find');
      case 3:assert.equal(JSON.parse(reply)[0].id,'doc1');return call('read_document',{id:'doc1',offset:'0'},'read');
      case 4:assert.match(reply,/周五/);return call('propose_edit',{id:'doc1',block:'a',oldText:'周五',newText:'周四'},'edit');
      case 5:assert.match(reply,/待用户核对/);chunk('请核对');return {text:'请核对'};
      default:throw Error('unexpected extra round');
    }
  }});
  assert.equal(result.text,shown);
  assert.equal(document.blocks[0].text,'交付日期为周五。');
  assert.equal(workspace.proposal().changes[0].text,'交付日期为周四。');
  enabled=false;assert.throws(()=>workspace.proposal(),/已变化/);enabled=true;
  document.blocks[0].text='其他更新';assert.throws(()=>workspace.proposal(),/已变化/);
  let count=0;
  await assert.rejects(QyPi.run({...base,tools,ask:async()=>call('unknown',{},String(++count))}),/步骤上限/);
  assert.equal(count,8);
  let writes=0,saved;
  const root='C:\\test';
  const write=QyPi.tool('write_text_file','test write',{path:'filename',text:'content'},async()=>({path:'C:/test/result.md',serial:++writes}));
  const args={path:'result.md',text:'complete task'};
  const persist=async state=>{saved=JSON.parse(JSON.stringify(state));};
  const cutoff=await QyPi.run({...base,tools:[write],onCheckpoint:persist,ask:async()=>({...call(write.name,args),text:'半截',finish:'length'})});
  assert.deepEqual(cutoff,{text:'半截',model:'fixture',finish:'length'});
  assert.equal(writes,0,'a truncated tool call cannot write');
  const filtered=await QyPi.run({...base,tools:[write],onCheckpoint:persist,ask:async()=>({...call(write.name,args),text:'片段',finish:'content_filter'})});
  assert.equal(filtered.finish,'content_filter');
  assert.equal(writes,0,'a filtered tool call cannot write');
  await assert.rejects(QyPi.run({...base,tools:[write],onCheckpoint:persist,root,ask:async batch=>{
    if(batch.at(-1).role==='tool')throw Error('network disconnected');
    return call(write.name,args);
  }}),/network disconnected/);
  assert.equal(writes,1);
  let resumed=0;
  const recovery=await QyPi.run({...base,tools:[write],checkpoint:saved,onCheckpoint:persist,root,ask:async batch=>{
    assert.equal(JSON.parse(batch.at(-1).content).serial,1);
    return ++resumed===1?call(write.name,{text:args.text,path:' C:/test/./RESULT.md '},'duplicate'):{text:'文件已写入'};
  }});
  assert.equal(recovery.text,'文件已写入');
  assert.equal(writes,1,'even a new tool ID cannot replay a completed write');
  for(const [name,first,duplicate,firstRoot,secondRoot] of [
    ['call_approved_mcp',{tool:'fixture/update',json_arguments:'{"z":2,"a":{"r":4,"b":6}}'},
      {json_arguments:'{"a":{"b":6,"r":4},"z":2}',tool:'fixture/update'},root,root],
    ['mcp_update_fixture',{path:{z:2,a:['Alpha','Beta']},amount:4},{amount:4,path:{a:['Alpha','Beta'],z:2}},root,root],
    ['apply_project_patch',{edits:[{path:'SRC/a.js',before:'Old',after:'New'}],previewId:'abc'},
      {previewId:'abc',edits:[{after:'New',path:'src\\A.js',before:'Old'}]},root,'c:/test/']
  ]){
    let dispatched=0, checkpoint;
    const native=QyPi.tool(name,'fixture',{},async()=>({structuredContent:{dispatched:++dispatched}}));
    native.parameters={type:'object'};
    native.mutation=true;
    const save=async state=>{checkpoint=structuredClone(state);};
    await assert.rejects(QyPi.run({...base,tools:[native],root:firstRoot,onCheckpoint:save,ask:async batch=>{
      if(batch.at(-1).role==='tool')throw Error('saved after dispatch');
      return call(name,first);
    }}),/saved after dispatch/);
    if(name==='call_approved_mcp')assert.equal(checkpoint.receipts[0].key,
      JSON.stringify([name,[['json_arguments','{"a":{"b":6,"r":4},"z":2}'],['tool','fixture/update']]]));
    const run=async (retry,scope)=>{
      let turn=0;
      return QyPi.run({...base,tools:[native],root:scope,checkpoint,onCheckpoint:save,ask:async batch=>{
        if(!turn++)return call(name,retry,'retry');
        assert.equal(JSON.parse(batch.at(-1).content).structuredContent.dispatched,dispatched);
        return {text:'已确认回执'};
      }});
    };
    await run(duplicate,secondRoot);
    assert.equal(dispatched,1,name+' retries reuse the original structured receipt');
    if(name==='mcp_update_fixture'){
      await run({...duplicate,path:{...duplicate.path,a:['alpha','Beta']}},secondRoot);
      assert.equal(dispatched,2,'typed MCP arguments retain remote casing');
    }
    if(name==='apply_project_patch'){
      await run(duplicate,'C:\\different-project');
      assert.equal(dispatched,2,'a patch receipt belongs to its own project');
    }
  }
  let cutDuringWrite;
  const interrupted=QyPi.tool(write.name,'test write', {path:'filename',text:'content'},async()=>{cutDuringWrite=saved;throw Error('tool transport lost');});
  await assert.rejects(QyPi.run({...base,tools:[interrupted],onCheckpoint:persist,ask:async batch=>{
    if(batch.at(-1).role==='tool')throw Error('network disconnected');
    return call(write.name,args);
  }}),/network disconnected/);
  const checked=await QyPi.run({...base,tools:[write],checkpoint:cutDuringWrite,onCheckpoint:persist,ask:async batch=>{
    const last=batch.at(-1);
    if(last.content.includes('没有收到执行回执'))return call(write.name,{...args,text:'other text'},'ambiguous');
    assert.match(last.content,/尚未确认/);return {text:'请核对文件状态'};
  }});
  assert.equal(checked.text,'请核对文件状态');
  assert.equal(writes,1);
  const recoverableWrite=QyPi.tool(write.name,'test write',{path:'filename',text:'content'},async ({path})=>{
    if(path==='invalid')throw Object.assign(new Error('路径不存在'),{confirmedToolFailure:true});
    return {serial:++writes};
  });
  let corrected=0;
  await QyPi.run({...base,tools:[recoverableWrite],onCheckpoint:persist,ask:async batch=>{
    switch(++corrected){
      case 1:return call(write.name,{...args,path:'invalid'});
      case 2:assert.match(batch.at(-1).content,/路径不存在/);return call(write.name,args,'corrected');
      default:assert.equal(JSON.parse(batch.at(-1).content).serial,2);return {text:'已修正路径'};
    }
  }});
  let dynamicLimit=1, dynamicTurn=0;
  const extended=await QyPi.run({...base,tools,maxTurns:()=>dynamicLimit,onToolEvent:event=>{
    if(event.type==='tool_execution_start')dynamicLimit=3;
  },ask:async()=>++dynamicTurn===1?call('search_workspace',{query:'会议'}):{text:'后续步骤已完成'}});
  assert.equal(extended.text,'后续步骤已完成');
  const continuedPaths=[],boundaries=[];
  let automaticRound=0;
  const writeForReview=QyPi.tool('write_text_file','write',{path:'name',text:'content'},async ({path})=>{
    continuedPaths.push(path);return {path,change:'created'};
  });
  const automatic=await QyPi.run({...base,tools:[writeForReview],onCheckpoint:persist,maxTurns:2,extraWindows:2,
    onTurn:stage=>{if(stage?.continued)boundaries.push(automaticRound);},ask:async batch=>{
      switch(++automaticRound){
        case 1:return call(writeForReview.name,{path:'prepare.md',text:'prepare'},'prepare');
        case 2:return call(writeForReview.name,{path:'output.md',text:'output'},'output');
        case 3:
          assert.equal(JSON.parse(batch.at(-1).content).path,'output.md');
          return call(writeForReview.name,{path:'output.md',text:'output'},'repeat');
        case 4:return call(writeForReview.name,{path:'checked.md',text:'checked'},'check');
        default:
          assert.equal(JSON.parse(batch.at(-1).content).path,'checked.md');
          return {text:'已完成核对'};
      }
    }});
  assert.equal(automatic.text,'已完成核对');
  assert.deepEqual(continuedPaths,['prepare.md','output.md','checked.md']);
  assert.deepEqual(boundaries,[2,4]);
  const read=QyPi.tool('read_text_file','read',{path:'path'},async ({path})=>({path,text:'checked'}));
  let repeats=0;
  await assert.rejects(QyPi.run({...base,tools:[read],onCheckpoint:persist,maxTurns:4,extraWindows:2,
    ask:async()=>call(read.name,{path:'unchanged.md'},String(++repeats))}),/没有取得新的工具结果/);
  assert.equal(repeats,4,'same operation with new tool IDs cannot extend the run');
  let unique=0;
  await assert.rejects(QyPi.run({...base,tools:[read],onCheckpoint:persist,maxTurns:2,extraWindows:2,
    ask:async()=>call(read.name,{path:`evidence-${++unique}.md`},String(unique))}),/用完自动执行/);
  assert.equal(unique,6,'new results cannot bypass the total execution budget');
  let checkedUncertain=0;
  await assert.rejects(QyPi.run({...base,tools:[read],checkpoint:cutDuringWrite,onCheckpoint:persist,maxTurns:1,extraWindows:2,
    ask:async()=>call(read.name,{path:'output.md'},String(++checkedUncertain))}),/结果尚未确认/);
  assert.equal(checkedUncertain,1);
  await compactionChecks();
  await compactedSteeringHistory();
  await retryChecks();
  await steeringChecks();
  await cancellationReceipts();
  await localAdapterCancellation();
  await questionPauses();
  await pauseWritesAtToolBoundary();
  await pauseChildWrites();
  await assert.rejects(QyPi.run({...base,tools,ask:async()=>{controller.abort();return call('search_workspace',{query:'会议'});}}),/abort/i);
  console.log('PASS: Pi multi-turn transport, tool feedback, permissions, document staging, streaming, cancellation, steering and turn limit');
}

async function pauseChildWrites(){
  const savedWindow=globalThis.window,savedActivity=globalThis.QyChatActivity,savedFoundation=globalThis.QyFoundation;
  const req={controller:new AbortController(),id:'parent',activity:[]};
  req.canMutate=()=>!req.mutationsPaused;
  const writes=[];
  let checkpoint;
  const job={id:'child',label:'Child fixture',prompt:'Update two files.',paths:['started.txt','pending.txt']};
  globalThis.QyChatActivity={work(){}};
  globalThis.QyFoundation={instructions:()=>''};
  globalThis.window={qy:{async call(method,args){
    switch(method){
      case 'local.status':return {folder:'C:/fixture',version:'fixture'};
      case 'coding.start':return {id:'batch',jobs:[job]};
      case 'coding.checkpoint':checkpoint=JSON.parse(args.checkpoint).checkpoint;return true;
      case 'coding.file':
        if(args.operation==='rule')return {rule:null};
        writes.push(args.parameters.path);
        req.mutationsPaused=true;
        return {path:args.parameters.path};
      case 'ai.chat':return {toolCalls:[
        ...call('write_text_file',{path:'started.txt',text:'fixture'},'started').toolCalls,
        ...call('write_text_file',{path:'pending.txt',text:'fixture'},'pending').toolCalls
      ]};
      case 'coding.finish':return {status:args.status};
      case 'coding.close':return true;
      default:throw Error('Unexpected child bridge request: '+method);
    }
  }}};
  try{
    const tool=QyCodingWork.tool('chat',req,{expectedModel:'fixture'});
    const result=await tool.execute('delegate',{jobs:JSON.stringify([job])},req.controller.signal);
    assert.deepEqual(writes,['started.txt']);
    assert.equal(JSON.parse(result.content[0].text).jobs[0].status,'paused');
    assert.equal(checkpoint.receipts.find(receipt=>receipt.id==='started').result.content[0].text,'{"path":"started.txt"}');
    assert.match(checkpoint.messages.at(-1).content[0].text,/未派发/);
  }finally{
    globalThis.window=savedWindow;
    globalThis.QyChatActivity=savedActivity;
    globalThis.QyFoundation=savedFoundation;
  }
}

async function pauseWritesAtToolBoundary(){
  let paused=false,saved;
  const writes=[];
  const write=QyPi.tool('write_text_file','fixture write',{path:'path'},async({path})=>{
    writes.push(path);
    paused=true;
    return {path};
  });
  await assert.rejects(QyPi.run({...base,tools:[write],pauseRequested:()=>paused,
    onCheckpoint:state=>{saved=structuredClone(state);},ask:async()=>{
      if(writes.length)assert.fail('A paused run must stop before the next model request');
      return {toolCalls:[...call(write.name,{path:'started.txt'},'started').toolCalls,
        ...call(write.name,{path:'pending.txt'},'pending').toolCalls]};
    }
  }),/暂停/);
  assert.deepEqual(writes,['started.txt']);
  assert.deepEqual(saved.messages.filter(message=>message.role==='toolResult').map(message=>message.toolCallId),['started','pending']);
  assert.match(saved.messages.at(-1).content[0].text,/未派发/);
  assert.ok(saved.receipts.some(receipt=>receipt.id==='started'&&receipt.result));

  paused=false;
  await assert.rejects(QyPi.run({...base,tools:[write],pauseRequested:()=>paused,
    onCheckpoint:state=>{
      saved=structuredClone(state);
      if(state.receipts.some(receipt=>receipt.id==='intent'))paused=true;
    },ask:async()=>call(write.name,{path:'awaited-checkpoint.txt'},'intent')
  }),/暂停/);
  assert.deepEqual(writes,['started.txt']);
  assert.match(saved.receipts.find(receipt=>receipt.id==='intent').error,/未派发/);
}

async function compactedSteeringHistory(){
  const latest='最后更正：主题采用青色';
  const original={id:'previous',role:'user',target:'fixture',cloud:true,content:'主题采用红色，资料：'+'历史内容'.repeat(1200)};
  const amendment={role:'user',steer:true,steerId:'first',steerOwner:original.id,content:latest};
  const reply={role:'assistant',target:'fixture',cloud:true,content:'已完成'};
  const current={id:'current',role:'user',target:'fixture',content:'沿用刚才的主题。'};
  const messages=[{role:'system',content:'你是编程助理。'},
    ...QyHarness.history([original,amendment,reply,current],current),{role:'user',content:current.content}];
  const summary='更早回合完成了一次修改。';
  let saved,compactions=0,requests=0;
  const read=QyPi.tool('read_text_file','test read',{},async()=>({text:'测试资料'.repeat(840)}));
  const options={...base,messages,tools:[read],limits:{contextWindow:4096,maxOutputTokens:256},
    onCheckpoint:checkpoint=>{saved=JSON.parse(JSON.stringify(checkpoint));}};
  await QyPi.run({...options,ask:async(batch,tools,chunk,compact,key,currentTaskStart)=>{
    if(compact){compactions++;return {text:summary};}
    const prior=batch.filter(message=>typeof message.content==='string'&&message.content.includes(latest));
    assert.equal(prior.length,1,'the prior correction survives even when the model summary omits it');
    assert.match(prior[0].content,/历史.*以本轮.*为准/);
    assert.ok(batch.indexOf(prior[0])>=currentTaskStart,'native budget trimming starts before the protected correction');
    if(++requests===1)return call(read.name,{},'more-context');
    return {text:'延续上轮采用的主题。'};
  }});
  assert.equal(compactions,2);
  await QyPi.run({...options,checkpoint:saved,ask:async(batch,tools,chunk,compact)=>{
    assert.equal(compact,undefined);
    assert.equal(batch.filter(message=>message.content?.includes(latest)).length,1);
    return {text:'重启后仍能继续。'};
  }});
}

async function cancellationReceipts(){
  const toolsUsed=[],controller=new AbortController();
  let saved;
  const write=QyPi.tool('write_text_file','write',{path:'name',text:'content'},async ({path})=>{
    toolsUsed.push(path);
    return {path};
  });
  const options={...base,tools:[write],signal:controller.signal};
  const args={path:'original.txt',text:'fixture'};
  const save=checkpoint=>{saved=JSON.parse(JSON.stringify(checkpoint));};
  await assert.rejects(QyPi.run({...options,onCheckpoint:async checkpoint=>{
    save(checkpoint);
    if(checkpoint.receipts.length)controller.abort();
  },ask:async()=>call(write.name,args)}),/abort/i);
  assert.deepEqual(toolsUsed,[]);
  assert.ok(saved.receipts[0].error,'the saved intent records definitive non-dispatch');
  let turn=0;
  await QyPi.run({...options,signal:new AbortController().signal,checkpoint:saved,onCheckpoint:async()=>{},ask:async batch=>{
    if(++turn===1){
      assert.match(batch.at(-1).content,/未派发/);
      return call(write.name,args,'retry');
    }
    assert.equal(JSON.parse(batch.at(-1).content).path,args.path);
    return {text:'已完成'};
  }});
  assert.deepEqual(toolsUsed,[args.path]);

  for(const settled of [false,true]){
    const abort=new AbortController(),path=settled?'confirmed.txt':'uncertain.txt';
    const host=QyPi.tool(write.name,'write',{path:'name',text:'content'},async ({path})=>{
      toolsUsed.push(path);
      abort.abort();
      if(!settled)throw Error('The host result is unknown');
      return {path};
    });
    await assert.rejects(QyPi.run({...options,tools:[host],signal:abort.signal,onCheckpoint:save,
      ask:async()=>call(host.name,{...args,path})}),/abort/i);
    let turn=0;
    await QyPi.run({...options,signal:new AbortController().signal,checkpoint:saved,onCheckpoint:async()=>{},ask:async batch=>{
      const receipt=batch.at(-1).content;
      if(settled)assert.equal(JSON.parse(receipt).path,path);
      else assert.match(receipt,turn===0?/没有收到执行回执/:/尚未确认/);
      if(++turn===1)return call(write.name,{...args,path},'retry-after-stop');
      return {text:'已核对'};
    }});
    assert.equal(toolsUsed.filter(operation=>operation===path).length,1);
  }
}

async function localAdapterCancellation(){
  const previousWindow=globalThis.window;
  const options={...base,root:'C:/fixture'};
  const grant={version:'fixture',needsTask:true};
  const args={path:'result.txt',text:'fixture'};
  let dispatch,hostWrite,writeCalls=0,prepareCalls=0,checkpoint;
  function defer(method,chat){
    return new Promise(resolve=>{dispatch={method,chat,resolve};});
  }
  const callBridge=(method,{chat})=>{
    if(method==='local.status')return defer(method,chat);
    if(method==='local.run'){
      writeCalls++;
      if(hostWrite)return hostWrite;
      return {path:args.path,name:args.path,change:'created'};
    }
    if(method==='project.taskPrepare'){prepareCalls++;return grant;}
    throw Error('Unexpected bridge request: '+method);
  };
  globalThis.window={qy:{call:callBridge}};
  const save=state=>{checkpoint=structuredClone(state);};
  const writeTool=(chat,controller)=>QyTaskAccess.tools(chat,{id:chat,controller}).tools.find(tool=>tool.name==='write_text_file');
  async function until(predicate){
    for(let attempt=0;attempt<50;attempt++){
      if(predicate())return;
      await new Promise(resolve=>setImmediate(resolve));
    }
    assert.fail('Expected mock bridge request did not start');
  }
  try{
    const stopped=new AbortController(),chat='cancel-before-local-run';
    const write=writeTool(chat,stopped);
    const run=QyPi.run({...options,signal:stopped.signal,tools:[write],onCheckpoint:save,ask:async()=>call(write.name,args)});
    const stoppedRun=assert.rejects(run,/abort/i);
    await until(()=>dispatch?.chat===chat);
    assert.equal(dispatch.method,'local.status');
    stopped.abort();
    dispatch.resolve(grant);
    await stoppedRun;
    assert.equal(writeCalls,0);
    assert.match(checkpoint.receipts[0]?.error||'',/未派发/);
    assert.equal(stopped.signal.reason.confirmedToolFailure,undefined,'the shared abort reason must not be marked as confirmed');

    const active=new AbortController(),nextWrite=writeTool(chat,active);
    let turn=0;
    await QyPi.run({...options,signal:active.signal,tools:[nextWrite],checkpoint,onCheckpoint:save,ask:async batch=>{
      if(++turn===1){assert.match(batch.at(-1).content,/未派发/);return call(nextWrite.name,args,'new-write');}
      assert.equal(JSON.parse(batch.at(-1).content).change,'created');
      return {text:'已写入'};
    }});
    assert.equal(writeCalls,1);

    const afterDispatch=new AbortController(),uncertainWrite=writeTool(chat,afterDispatch);
    let rejectWrite;
    hostWrite=new Promise((resolve,reject)=>{rejectWrite=reject;});
    const dispatched=assert.rejects(QyPi.run({...options,signal:afterDispatch.signal,tools:[uncertainWrite],onCheckpoint:save,
      ask:async()=>call(uncertainWrite.name,args)}),/abort/i);
    await until(()=>writeCalls===2);
    afterDispatch.abort();
    rejectWrite(Error('Native response was lost'));
    await dispatched;
    assert.ok(checkpoint.receipts[0].key&&!checkpoint.receipts[0].result&&!checkpoint.receipts[0].error);

    const beforePrepare=new AbortController(),prepareChat='cancel-before-task-prepare';
    const prepare=QyTaskAccess.prepare(prepareChat,{path:'C:/fixture',requestId:'prep',signal:beforePrepare.signal});
    const stoppedPrepare=assert.rejects(prepare,/未派发/);
    await until(()=>dispatch?.chat===prepareChat);
    beforePrepare.abort();
    dispatch.resolve(grant);
    await stoppedPrepare;
    assert.equal(prepareCalls,0);
  }finally{globalThis.window=previousWindow;}
}

async function questionPauses(){
  const waiting={question:'是否更新使用说明？',options:['更新','保持原样']};
  const answer={role:'user',content:'保持原样',steerId:'answer-1'};
  let saved,requests=0,reads=0,writes=0,integrations=0;
  const read=QyPi.tool('read_text_file','read',{},async()=>({summary:'已读取',count:++reads}));
  const write=QyPi.tool('write_text_file','write',{path:'name',text:'content'},async()=>({count:++writes}));
  const integrate=Object.assign(QyPi.tool('integrate_coding_task','integration fixture',{},async()=>({count:++integrations})),
    {mutation:true});
  const ask=QyPi.tool('ask_coding_question','ask',{},async()=>{});
  ask.execute=async()=>({content:[{type:'text',text:waiting.question}],details:{waitForUser:waiting},terminate:true});
  const options={...base,tools:[read,ask,write,integrate],onCheckpoint:checkpoint=>{saved=JSON.parse(JSON.stringify(checkpoint));}};
  const paused=await QyPi.run({...options,ask:async()=>{
    assert.equal(++requests,1,'asking a question ends the current run before another request');
    return {toolCalls:[
      ...call(read.name,{},'read-before').toolCalls,
      ...call(integrate.name,{},'merge-before').toolCalls,
      ...call(ask.name,{},'question').toolCalls,
      ...call(write.name,{path:'update.md',text:'fixture'},'write-after').toolCalls,
      ...call(integrate.name,{},'merge-after').toolCalls
    ]};
  }});
  assert.deepEqual(paused.waitForUser,waiting);
  assert.deepEqual(saved.waitForUser,waiting);
  assert.equal(reads,1);
  assert.equal(writes,0);
  assert.equal(integrations,0,'a merge approval must not run before the question even if ordered first');
  const resumed=await QyPi.run({...options,checkpoint:saved,resumeSteering:[answer],ask:async batch=>{
    const toolReplies=batch.filter(message=>message.role==='tool');
    assert.deepEqual(toolReplies.map(message=>message.tool_call_id),['read-before','merge-before','question','write-after','merge-after']);
    assert.equal(toolReplies[2].content,waiting.question);
    for(const index of [1,3,4])assert.match(toolReplies[index].content,/等待.*答复/);
    assert.equal(batch.at(-1).content,answer.content);
    return {text:'保留原样处理'};
  }});
  assert.equal(resumed.text,'保留原样处理');
  assert.ok(!saved.waitForUser);
  assert.equal(writes,0);

  const queue=[];
  let legacyTurns=0;
  const legacy=await QyPi.run({...options,steering:()=>queue.splice(0),pauseWhen:text=>text===waiting.question?waiting:null,ask:async()=>{
    if(++legacyTurns===1){
      queue.push({role:'user',content:'沿用原文档策略',steerId:'extra'});
      return {text:'这个早期回答无需被持久化成等待'};
    }
    return {text:waiting.question};
  }});
  assert.deepEqual(legacy.waitForUser,waiting);
  assert.equal(saved.messages.at(-1).content[0].text,waiting.question);
  assert.deepEqual(saved.waitForUser,waiting);
  await QyPi.run({...options,checkpoint:saved,resumeSteering:[answer],ask:async batch=>{
    assert.equal(batch.at(-2).content,waiting.question);
    assert.equal(batch.at(-1).content,answer.content);
    return {text:'已核对'};
  }});
  const truncated=await QyPi.run({...options,pauseWhen:()=>assert.fail('incomplete output is never classified'),
    ask:async()=>({text:waiting.question,finish:'length'})});
  assert.equal(truncated.finish,'length');
}

async function compactionChecks(){
  const request='核对项目材料，更新已授权的周报';
  const original=[{role:'system',content:'所有写入使用批准后的工具。'},{role:'user',content:request}];
  const limits={contextWindow:4096,maxOutputTokens:512};
  const args={path:'weekly.md',text:'周报草稿'};
  let writes=0,normal=0,summaries=0,saved;
  const write=QyPi.tool('write_text_file','write',{path:'file',text:'body'},async()=>{
    writes++;
    return {path:args.path,text:'详细记录'.repeat(1450)};
  });
  const options={...base,messages:original,tools:[write],limits,onCheckpoint:async state=>{saved=structuredClone(state);}};
  const summary='weekly.md 已写入。下一步核对保存结果。';
  await assert.rejects(QyPi.run({...options,ask:async(batch,tools,_,compact)=>{
    if(compact){
      summaries++;
      assert.deepEqual(tools,[]);
      assert.ok(compact.maxTokens<=limits.maxOutputTokens);
      assert.match(batch[0].content,/context summarization assistant/);
      assert.match(batch[1].content,/weekly\.md/);
      return {text:summary,finish:'stop'};
    }
    if(++normal===1)return call(write.name,args,'write');
    assert.equal(batch[0].content,original[0].content);
    assert.ok(batch.some(message=>message.content===request));
    assert.ok(batch.some(message=>message.content.includes(summary)));
    assert.ok(!batch.some(message=>message.role==='tool'));
    throw Error('连接中断');
  }}),/连接中断/);
  assert.equal(summaries,1);
  assert.equal(writes,1);
  assert.equal(saved.compaction.summary,summary);
  assert.equal(saved.messages.at(-1).toolCallId,'write');
  assert.equal(saved.receipts.find(receipt=>receipt.id==='write').turn,3);

  normal=0;
  const resumed=await QyPi.run({...options,checkpoint:saved,ask: async(batch,tools,_,compact)=>{
    if(compact){
      assert.equal(normal,1,'a persisted summary is reused until new results need compaction');
      assert.match(batch[1].content,/previous-summary/);
      return {text:summary,finish:'stop'};
    }
    assert.ok(batch.some(message=>message.content.includes(summary)));
    if(++normal===1)return call(write.name,args,'retry-write');
    return {text:'已核对'};
  }});
  assert.equal(resumed.text,'已核对');
  assert.equal(writes,1,'compaction and restart never replay the write');

  normal=0;
  await QyPi.run({...options,ask:async(batch,tools,_,compact)=>{
    if(compact)return {text:'剩余步骤为核对资料。',finish:'stop'};
    if(++normal<=2)return call(write.name,args,'same-phase-'+normal);
    return {text:'本轮完成'};
  }});
  assert.equal(writes,2,'a hidden write within the same uninterrupted phase is reused');

  const older='旧资料'.repeat(1900);
  const messages=[{role:'user',content:older},{role:'assistant',content:'上一次已经讨论过。'},...original];
  await assert.rejects(QyPi.run({...options,messages,ask:async(batch,tools,_,compact)=>{
    assert.ok(compact);
    return {text:'半截摘要',finish:'length'};
  }}),/上下文压缩没有完成/);
  assert.equal(saved.compaction,undefined);
  assert.equal(saved.messages[0].content,older);
  await assert.rejects(QyPi.run({...options,messages,ask:async()=>({text:'上游只返回局部摘要',finish:'error'})}),
    /上下文压缩没有完成/);
  assert.equal(saved.compaction,undefined);

  const exact='需保留的历史'.repeat(350);
  const image=[{type:'text',text:request},{type:'image',mimeType:'image/png',data:'dGVzdA=='}];
  const team={role:'user',content:'协作记录'};
  const soft=[{role:'user',content:exact},{role:'assistant',content:'已经收到。'},{role:'user',content:image},team];
  let attempted=false;
  const uncompressed=await QyPi.run({...options,messages:soft,ask:async(batch,tools,_,compact)=>{
    if(compact){attempted=true;return {text:'摘要被截断',finish:'length'};}
    assert.ok(attempted);
    assert.equal(batch[0].content,exact);
    assert.deepEqual(batch.at(-2).content,image);
    assert.deepEqual(batch.at(-1),team);
    return {text:'保留上下文并完成'};
  }});
  assert.equal(uncompressed.text,'保留上下文并完成');
  await QyPi.run({...options,messages:soft,ask:async(batch,tools,_,compact)=>{
    if(compact)return {text:'先前的资料已阅读。',finish:'stop'};
    assert.deepEqual(batch.at(-2).content,image);
    assert.deepEqual(batch.at(-1),team);
    assert.ok(!batch.some(message=>message.content===exact));
    return {text:'压缩后完成'};
  }});

  // A checkpoint saved before any output can already have compacted older turns.
  const legacyInitial={
    messages:[original[0],{role:'user',content:'旧历史'.repeat(3000)},{role:'assistant',content:'之前的回答'},original[1]],
    receipts:[],compaction:{through:3,summary}
  };
  await QyPi.run({...options,checkpoint:legacyInitial,limits:{contextWindow:2048},
    ask:async(batch,tools,chunk,summaryRequest,key,currentTaskStart)=>{
      assert.equal(summaryRequest,undefined);
      assert.equal(batch[currentTaskStart]?.content,request);
      assert.ok(!batch.some(message=>message.content.includes('旧历史')));
      return {text:'继续原任务'};
    }});

  const first={role:'user',content:'保留原始要求，未核对前不要写入。',timestamp:1};
  const amendments=['先核对来源','再按日期整理'].map((content,i)=>({role:'user',content,timestamp:i+2,steerId:'amendment-'+i}));
  let next=[],requests=0;
  await QyPi.run({...options,messages:[original[0],first],steering:()=>next.splice(0),
    ask:async(batch,tools,_,compact,idempotencyKey,currentTaskStart)=>{
      if(compact){
        assert.equal(currentTaskStart,undefined,'summary requests are not tagged as active task context');
        return {text:summary,finish:'stop'};
      }
      if(requests<2){
        next.push(amendments[requests]);
        return call(write.name,{...args,path:'report-'+requests++},'compacted-tool-'+requests);
      }
      assert.ok(batch[currentTaskStart]?.content.includes(summary),'bridge budget preserves the active tool summary');
      assert.equal(batch[currentTaskStart+1].content,first.content);
      assert.deepEqual(batch.slice(currentTaskStart+1).filter(message=>message.role==='user'),
        [first,...amendments].map(({role,content})=>({role,content})));
      return {text:'完整遵循指令'};
    }});
}

async function retryChecks(){
  let requests=0,retries=0;
  const failure='远程服务返回 HTTP 503。请稍后重试。';
  const result=await QyPi.run({...base,tools:[],onRetry:()=>retries++,ask:async()=>{
    if(++requests===1)throw Error(failure);
    return {text:'模型已恢复'};
  }});
  assert.equal(result.text,'模型已恢复');
  assert.equal(requests,2);
  assert.equal(retries,1);
  await assert.rejects(QyPi.run({...base,tools:[],onRetry:()=>assert.fail('partial output must survive'),
    ask:async(batch,tools,chunk)=>{chunk('部分回复');throw Error(failure);}}),/HTTP 503/);
  const reset=Object.assign(Error('模型服务连接意外中断'),{code:'connection_interrupted'});
  const write=QyPi.tool('write_text_file','write',{path:'path'},async()=>({writes:++writes}));
  let writes=0,state,failures=0;
  const keys=[];
  const completed=await QyPi.run({...base,tools:[write],onCheckpoint:s=>{state=structuredClone(s);},
    ask:async(batch,tools,chunk,summary,key)=>{
      keys.push(key);
      if(batch.at(-1).role!=='tool')return call(write.name,{path:'note.txt'});
      if(!failures++)throw reset;
      return {text:'已完成'};
    }});
  assert.equal(writes,1);
  assert.equal(completed.text,'已完成');
  assert(keys.length===3 && keys[0] && keys[0]!==keys[1] && keys[1]===keys[2]);
  assert.equal(state.receipts.filter(row=>row.key&&row.result).length,1);
  let tries=0;
  writes=0;
  const persist=checkpoint=>{state=structuredClone(checkpoint);};
  await assert.rejects(QyPi.run({...base,tools:[write],onCheckpoint:persist,ask:async batch=>{
    if(batch.at(-1).role!=='tool')return call(write.name,{path:'note.txt'});
    tries++;throw reset;
  }}),/连接意外中断/);
  assert.equal(tries,2);
  assert.equal(writes,1);
  const resumed=await QyPi.run({...base,tools:[write],checkpoint:state,onCheckpoint:persist,ask:async batch=>{
    assert.equal(batch.at(-1).role,'tool');return {text:'已有文件回执'};
  }});
  assert.equal(resumed.text,'已有文件回执');
  assert.equal(writes,1);
  for(const permanent of [Error('未能连接到服务。请检查地址、网络和 TLS 证书，再重试。'),
    Error('远程服务返回 HTTP 401'),Object.assign(Error('回复传输中断'),{code:'partial_response'}),
    Object.assign(Error('回复传输中断'),{code:'cancelled_or_timeout'})]){
    await assert.rejects(QyPi.run({...base,tools:[],onRetry:()=>assert.fail('unexpected retry'),ask:async()=>{throw permanent;}}));
  }
}
async function steeringChecks(){
  const read=QyPi.tool('read_text_file','read',{path:'path'},async ({path})=>({path,text:'contents'}));
  // A message queued during a turn is injected at the next turn boundary only.
  let queued=[],batches=[],steerCalls=0,turns=0;
  const out=await QyPi.run({...base,tools:[read],onCheckpoint:async()=>{},
    steering:()=>{steerCalls++;const list=queued;queued=[];return list;},
    ask:async batch=>{
      batches.push(JSON.parse(JSON.stringify(batch)));
      if(++turns===1){
        queued=[{role:'user',content:'改用周四',timestamp:Date.now()}];
        return call(read.name,{path:'a.md'},'steer-1');
      }
      assert.ok(batch.some(m=>m.role==='user'&&m.content==='改用周四'));
      return {text:'已按补充要求调整'};
    }});
  assert.equal(out.text,'已按补充要求调整');
  assert.ok(!batches[0].some(m=>m.content==='改用周四'),'steering must not rewrite the in-flight request');
  assert.ok(steerCalls>=2,'steering is polled at every turn boundary');

  // The injected message survives in the checkpoint and comes back on resume.
  let saved;
  const persist=async state=>{saved=JSON.parse(JSON.stringify(state));};
  let pending2=[],turns2=0;
  await QyPi.run({...base,tools:[read],onCheckpoint:persist,
    steering:()=>{const list=pending2;pending2=[];return list;},
    ask:async()=>{
      if(++turns2===1){pending2=[{role:'user',content:'先只读',timestamp:Date.now()}];return call(read.name,{path:'b.md'},'steer-2');}
      return {text:'调整完成'};
    }});
  assert.ok(saved.messages.some(m=>m.role==='user'&&m.content==='先只读'),'checkpoint keeps the steering message');
  let resumedSaw=false;
  const resumed=await QyPi.run({...base,tools:[read],checkpoint:saved,onCheckpoint:persist,
    ask:async batch=>{resumedSaw=batch.some(m=>m.role==='user'&&m.content==='先只读');return {text:'已恢复'};}});
  assert.equal(resumed.text,'已恢复');
  assert.ok(resumedSaw,'checkpoint recovery replays the steering message');

  // A follow-up message keeps the agent loop alive after it would otherwise end.
  let followCalls=0,turns3=0,sawFollow=false;
  const followed=await QyPi.run({...base,tools:[],
    steering:()=>[],
    followUp:()=>++followCalls===1?[{role:'user',content:'再补一句',timestamp:Date.now()}]:[],
    ask:async batch=>{
      if(++turns3===2)sawFollow=batch.some(m=>m.content==='再补一句');
      return turns3===1?{text:'第一轮'}:{text:'第二轮'};
    }});
  assert.equal(turns3,2,'follow-up continues the loop');
  assert.ok(sawFollow,'follow-up message reaches the next request');
  assert.equal(followed.text,'第二轮');

  // A steering message that lands on the last budgeted turn pauses with saved progress.
  let pending4=[],turns4=0;
  const amendment={role:'user',content:'预算边界插话',timestamp:1,steerId:'amendment-1'};
  await assert.rejects(QyPi.run({...base,tools:[read],maxTurns:1,onCheckpoint:persist,
    steering:()=>{const list=pending4;pending4=[];return list;},
    ask:async()=>{
      if(++turns4===1){pending4=[amendment];return call(read.name,{path:'c.md'},'steer-4');}
      return {text:'不应执行'};
    }}),/已用完自动执行的步骤/);
  assert.equal(turns4,1);
  assert.deepEqual(saved.messages.slice(-3).map(m=>m.role),['assistant','toolResult','user']);
  assert.equal(saved.messages.at(-1).steerId,'amendment-1');

  // Old checkpoints may end at the tool call even when storage has the receipt.
  const previousHistory=[{role:'user',content:'更早的问题'},{role:'assistant',content:'更早的回答'}];
  const legacyMessages=[...previousHistory,...saved.messages.slice(0,-2)].map(({currentTask,...message})=>message);
  const legacy={...saved,messages:legacyMessages,receipts:saved.receipts.map(receipt=>({...receipt,turn:receipt.turn+previousHistory.length}))};
  const repeated={...amendment,steerId:'amendment-2'};
  for(const checkpoint of [saved,legacy]){
    await QyPi.run({...base,tools:[read],checkpoint,resumeSteering:[amendment,repeated],ask:async (batch,tools,chunk,summary,key,currentTaskStart)=>{
      assert.equal(batch[currentTaskStart]?.content,base.messages[0].content);
      assert.deepEqual(batch.slice(-4).map(m=>m.role),['assistant','tool','user','user']);
      assert.equal(batch.at(-3).tool_call_id,'steer-4');
      assert.equal(JSON.parse(batch.at(-3).content).path,'c.md');
      assert.deepEqual(batch.slice(-2),Array(2).fill({role:'user',content:'预算边界插话'}));
      return {text:'按补充要求继续'};
    }});
  }
  // An older failed resume could store an assistant/tool-call followed directly by a user message.
  const originalTool=legacy.messages.at(-1);
  const nextTool={...originalTool,content:originalTool.content.map(part=>({...part,id:'legacy-next'}))};
  const previousAmendment={role:'user',content:'旧版本已保存的补充'};
  const legacyGap={...legacy,messages:[...legacy.messages,previousAmendment,nextTool],
    receipts:[...legacy.receipts,{...legacy.receipts[0],id:'legacy-next',turn:legacy.messages.length+2}],
    compaction:{through:legacy.messages.length+2,summary:'两个工具都已完成'}};
  await QyPi.run({...base,tools:[read],checkpoint:legacyGap,onCheckpoint:persist,ask:async(batch,tools,_,compact)=>{
    assert.equal(compact,undefined);
    assert.ok(!batch.some(m=>m.tool_calls||m.role==='tool'),'the existing summary remains aligned with both restored tool exchanges');
    assert.ok(batch.some(m=>m.content===previousAmendment.content));
    return {text:'已继续历史任务'};
  }});
  const nextReceipt=saved.receipts.find(receipt=>receipt.id==='legacy-next');
  assert.equal(nextReceipt.turn,saved.messages.findIndex(message=>Array.isArray(message.content)&&message.content.some(part=>part.id==='legacy-next'))+1);
  assert.equal(saved.compaction.through,saved.messages.length);
}

main().catch(error=>{console.error(error);process.exitCode=1;});
