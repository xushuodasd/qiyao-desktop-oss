'use strict';
const assert=require('node:assert/strict');
global.window=global;
global.QyApp={searchWorkflowDocs:q=>q==='交付'?['《交付说明》\n等待签收']:[]};
require('../web/dlcs/workflow/flow-runtime.js');
require('../web/dlcs/workflow/studio-flow.js');
require('../web/schedule-timing.js');
async function check(){
  const flow={steps:[
    {type:'input',key:'start',variable:'原文'},
    {type:'replace',key:'rename',find:'abc',replacement:'提交',variable:'改写'},
    {type:'confirm',key:'review'},
    {type:'each',key:'number',pattern:'{{序号}} · {{条目}}'},
    {type:'template',key:'layout',pattern:'{{上一步}}\n原文：{{原文}}\n改写：{{改写}}'},
    {type:'draft',key:'end'}
  ]};
  const text='abc\n下一步';
  const paused=await runStudioEmployee(flow,text);
  assert.equal(paused.needsConfirmation,true);
  const resumed=await runStudioEmployee(flow,text,{checkpoint:JSON.parse(JSON.stringify(paused.checkpoint)),approvedThrough:paused.confirmIndex});
  assert.equal(resumed.text,'1 · 提交\n2 · 下一步\n原文：abc\n下一步\n改写：提交\n下一步');
  const search={steps:[{type:'knowledge',query:'交付'},{type:'draft'}]};
  assert.match((await runStudioEmployee(search,'请搜索')).text,/等待签收/);
  search.steps[0].query='无匹配';assert.equal((await runStudioEmployee(search,'请搜索')).blocked,true);
  const cycle={steps:[{type:'input',key:'a',next:'a'}]};
  assert.equal((await runStudioEmployee(cycle,'test')).blocked,true);
  const graph={nodes:[
    {id:'start',position:{x:0,y:0},data:{type:'start',title:'接收输入',variables:[{variable:'user_input',label:'用户输入',type:'paragraph',required:true}]}},
    {id:'gate',position:{x:200,y:0},data:{type:'if-else',title:'条件判断',cases:[{case_id:'true',logical_operator:'and',conditions:[{variable_selector:['sys','query'],comparison_operator:'contains',value:'验收'}]}]}},
    {id:'keep',position:{x:400,y:0},data:{type:'template-transform',title:'按句整理',method:'extract',format:'first'}},
    {id:'note',position:{x:400,y:120},data:{type:'template-transform',title:'文本模板',method:'template',template:'待审核：{{#start.text#}}'}},
    {id:'end',position:{x:640,y:0},data:{type:'end',title:'生成草稿',layout:'body',outputs:[{variable:'result',value_selector:[]}]}}
  ],edges:[
    {id:'e1',source:'start',target:'gate',sourceHandle:'source',targetHandle:'target'},
    {id:'e2',source:'gate',target:'keep',sourceHandle:'true',targetHandle:'target'},
    {id:'e3',source:'gate',target:'note',sourceHandle:'false',targetHandle:'target'},
    {id:'e4',source:'keep',target:'end',sourceHandle:'source',targetHandle:'target'},
    {id:'e5',source:'note',target:'end',sourceHandle:'source',targetHandle:'target'}
  ]};
  assert.equal((await runStudioEmployee({graph},'验收界面。整理纪要。')).text,'验收界面');
  assert.equal((await runStudioEmployee({graph},'其他')).text,'待审核：其他');
  const previous=await runStudioEmployee({graph},'验收界面。');
  const other=await runStudioEmployee({graph},'其他',{sampleOutputs:previous.values});
  assert.ok(!Object.hasOwn(other.values,'keep'));
  assert.equal(other.text,'待审核：其他');
  const back={nodes:[
    {id:'end',position:{x:0,y:0},data:{type:'end',title:'生成草稿',layout:'body',outputs:[{variable:'result',value_selector:['note','text']}]}},
    {id:'note',position:{x:0,y:0},data:{type:'template-transform',title:'文本模板',method:'template',template:'{{上一步}}'}},
    {id:'start',position:{x:0,y:0},data:{type:'start',title:'接收输入',variables:[{variable:'user_input',type:'paragraph',required:true}]}}
  ],edges:[
    {id:'a',source:'start',target:'note',sourceHandle:'source',targetHandle:'target'},
    {id:'b',source:'note',target:'end',sourceHandle:'source',targetHandle:'target'}
  ]};
  assert.equal((await runStudioEmployee({graph:back},'原样')).text,'原样');
  // Following edges in a different order must still pause at each review.
  const reviews={graph:{nodes:[
    {id:'s',data:{type:'start'}},{id:'second',data:{type:'human-input'}},
    {id:'first',data:{type:'human-input',variable:'已确认'}},
    {id:'out',data:{type:'template-transform',method:'template',template:'{{已确认}}/{{#second.text#}}'}}
  ],edges:[['s','first'],['first','second'],['second','out']].map(([source,target])=>({source,target,sourceHandle:'source'}))}};
  const first=await runStudioEmployee(reviews,'原文');
  const second=await runStudioEmployee(reviews,'原文',{checkpoint:first.checkpoint,approvedThrough:first.confirmIndex});
  assert.equal(second.checkpoint?.nodeId,'second');
  assert.equal((await runStudioEmployee(reviews,'原文',{checkpoint:second.checkpoint,approvedThrough:second.confirmIndex})).text,'原文/原文');
  assert.equal((await runStudioEmployee({graph},'{{未绑定}}')).text,'待审核：{{未绑定}}');
  const oldCheckpoint={index:2,text:'已整理',variables:{},trace:[],employee:{steps:[
    {type:'input'},{type:'extract'},{type:'confirm',variable:'已读'},{type:'template',pattern:'{{已读}}'}]}};
  assert.equal((await runStudioEmployee(oldCheckpoint.employee,'原文',{checkpoint:oldCheckpoint,approvedThrough:2})).text,'已整理');
  const n=(id,type,props={})=>({id,data:{type,...props}});
  const picture=(nodes,routes)=>({nodes,edges:routes.map(([source,target,handle='source'])=>({source,target,sourceHandle:handle}))});
  const both=picture([n('s','start'),n('a','template-transform',{template:'A'}),n('b','template-transform',{template:'B'}),n('join','template-transform',{template:'{{#a.text#}} / {{#b.text#}}'}),n('e','end',{outputs:[{variable:'summary',value_selector:['join','text']}]})],[['s','a'],['s','b'],['b','join'],['a','join'],['join','e']]);
  for(const [type,value] of [['object',{ready:true}],['number',3],['boolean',false],['array',[1,2]],['file',{name:'会议.txt',text:'原文'}]]){
    const typed=picture([n('s','start',{variables:[{type,variable:'value'}]}),n('e','end',{layout:'body',outputs:[{variable:'result',value_selector:['s','value']}]})],[['s','e']]);
    assert.deepEqual((await runStudioEmployee({graph:typed},'',{inputs:{value}})).outputs.result,value);
  }
  const events=[];
  const merged=await runStudioEmployee({graph:both},'x',{onEvent:event=>events.push(event)});
  assert.equal(merged.outputs.summary,'A / B');
  assert.equal(events.filter(event=>event.nodeId==='join'&&event.status==='success').length,1);
  const legacyJoin=picture([n('s','start'),n('a','template-transform',{template:'A'}),n('b','template-transform',{template:'B'}),n('join','template-transform',{template:'{{上一步}} / {{#__incoming__.text#}}'}),n('e','end',{outputs:[{variable:'summary',value_selector:[]}]})],[['s','a'],['s','b'],['b','join'],['a','join'],['join','e']]);
  const reopenedGraph=JSON.parse(JSON.stringify(legacyJoin));
  assert.equal((await runStudioEmployee({graph:reopenedGraph},'x')).outputs.summary,'B / B');
  const sample=await runStudioEmployee({graph:both},'x',{nodeId:'join',sampleOutputs:{a:{text:'一'},b:{text:'二'}}});
  assert.equal(sample.text,'一 / 二');
  const loopBody=picture([n('entry','iteration-start'),n('fmt','template-transform',{template:'{{#many.index#}}={{#many.item#}}'}),n('return','end')],[['entry','fmt'],['fmt','return']]);
  const iteration=picture([n('s','start',{variables:[{variable:'rows',type:'array',required:true}]}),n('many','iteration',{iterator_selector:['s','rows'],parallel_nums:3,graph:loopBody}),n('e','end',{outputs:[{variable:'rows',value_selector:['many','output']}]})],[['s','many'],['many','e']]);
  assert.deepEqual((await runStudioEmployee({graph:iteration},'',{inputs:{rows:['甲','乙','丙']}})).outputs.rows,['0=甲','1=乙','2=丙']);
  const mixed=picture([n('s','start'),n('gate','human-input'),n('job','tool',{provider_id:'counter'}),n('end','end')],[['s','gate'],['s','job'],['gate','end'],['job','end']]);
  let executions=0;
  global.studioExtensionCatalog={counter:{type:'插件',name:'计数器'}};
  global.runStudioCapability=async()=>({ok:true,text:String(++executions)});
  const review=await runStudioEmployee({graph:mixed},'test');
  const after=await runStudioEmployee({graph:mixed},'test',{checkpoint:JSON.parse(JSON.stringify(review.checkpoint)),approvedThrough:review.confirmIndex});
  assert.equal(after.blocked,false);
  assert.equal(executions,1);
  const loop=picture([n('s','start'),n('repeat','loop',{loop_count:4,graph:picture([n('entry','loop-start'),n('x','template-transform',{template:'{{#repeat.index#}}'}),n('e','end')],[['entry','x'],['x','e']]),break_conditions:[{variable_selector:['repeat','index'],comparison_operator:'=',value:1}]}),n('e','end',{outputs:[{variable:'rounds',value_selector:['repeat','rounds']}]})],[['s','repeat'],['repeat','e']]);
  assert.equal((await runStudioEmployee({graph:loop},'测试')).outputs.rounds,2);
  const nested=structuredClone(iteration);
  nested.nodes[1].data.graph=picture([n('s','iteration-start'),n('human','human-input'),n('out','end')],[['s','human'],['human','out']]);
  const one=await runStudioEmployee({graph:nested},'',{inputs:{rows:['一','二']}});
  assert.equal(one.checkpoint.nodeId,'many');
  const two=await runStudioEmployee({},'',{checkpoint:JSON.parse(JSON.stringify(one.checkpoint))});
  assert.equal(two.checkpoint.paused.many.nested.index,1);
  const done=await runStudioEmployee({},'',{checkpoint:JSON.parse(JSON.stringify(two.checkpoint))});
  assert.deepEqual(done.outputs.rows,['一','二']);
  const chat=picture([n('start','start'),n('llm','llm'),n('reply','answer',{answer:'{{#llm.text#}}'})],[['start','llm'],['llm','reply']]);
  const bus=new EventTarget(),tokens=[],paint=[];
  global.addEventListener=bus.addEventListener.bind(bus);
  global.removeEventListener=bus.removeEventListener.bind(bus);
  global.qy={call:async(method,args)=>{
    if(method==='config.get')return {ai:{model:'test',baseUrl:'test'}};
    if(method==='ai.chat'){
      assert.equal(args.stream,true);
      bus.dispatchEvent(new CustomEvent('qy:ai-delta',{detail:{requestId:'other',text:'错误请求'}}));
      for(const text of ['你','好']){
        bus.dispatchEvent(new CustomEvent('qy:ai-delta',{detail:{requestId:args.requestId,text}}));
        await Promise.resolve();
      }
      return {text:'你好',model:'test'};
    }
  }};
  const chatResult=await runStudioEmployee({graph:chat},'在吗',{onEvent:e=>paint.push(e),onDelta:(s,id)=>tokens.push([s,id])});
  assert.equal(chatResult.text,'你好');assert.deepEqual(tokens,[['你','llm'],['好','llm']]);
  assert.equal(paint.findIndex(e=>e.status==='streaming')<paint.findIndex(e=>e.nodeId==='llm'&&e.status==='success'),true);
  chat.nodes[2].data.answer='答复：{{#llm.text#}}';
  tokens.length=0;
  const composed=await runStudioEmployee({graph:chat},'测试',{onDelta:s=>tokens.push(s)});
  assert.equal(composed.text,'答复：你好');
  assert.equal(tokens.join(''),composed.text);
  const recover=picture([n('start','start'),n('bad','template-transform',{template:'{{#missing.text#}}',error_strategy:'fail-branch'}),n('ok','end'),n('fix','template-transform',{template:'回退'}),n('end','end')],[['start','bad'],['bad','ok'],['bad','fix','fail-branch'],['fix','end']]);
  const recovered=await runStudioEmployee({graph:recover},'x');
  assert.equal(recovered.text,'回退');
  assert.equal(recovered.nodeRuns.find(r=>r.nodeId==='ok').status,'skipped');
  const now='2026-11-26T12:00:00+08:00';
  const triggered=picture([n('trigger','trigger-schedule'),n('answer','end',{outputs:[{variable:'at',value_selector:['trigger','trigger_time']}]})],[['trigger','answer']]);
  assert.equal((await runStudioEmployee({graph:triggered},'',{entryId:'trigger',inputs:{trigger_time:now}})).outputs.at,now);
  chat.nodes[1].data.structured_output_enabled=true;
  chat.nodes[1].data.structured_output={schema:{type:'object',required:['count'],properties:{count:{type:'integer'}}}};
  chat.nodes[1].data.model={completion_params:{temperature:0.4}};
  let content='{"count":3}';
  global.qy.call=async(method,args)=>{
    if(method==='config.get')return {ai:{baseUrl:'test',model:'test'}};
    assert.equal(args.completionParams.temperature,0.4);
    assert.equal(args.outputSchema.properties.count.type,'integer');
    return {text:content};
  };
  const typed=await runStudioEmployee({graph:chat},'算一算');
  assert.equal(typed.values.llm.structured_output.count,3);
  content='{"count":"无效"}';
  assert.equal((await runStudioEmployee({graph:chat},'算一算')).failedNodeId,'llm');
  const stop=new AbortController();stop.abort();
  assert.equal((await runStudioEmployee({graph:chat},'测试',{signal:stop.signal})).cancelled,true);
  const fs=require('node:fs'),path=require('node:path'),os=require('node:os');
  const temporary=fs.mkdtempSync(path.join(os.tmpdir(),'qiyao-schedule-check-'));
  const output=path.join(temporary,'result.txt');
  const scheduled=picture([n('start','start'),n('write','tool',{provider_id:'fixture',title:'生成文件'}),n('finish','end')],[['start','write'],['write','finish']]);
  const runScheduled=QyFlowRuntime.create({graph:p=>p.graph,supportsTool:id=>id==='fixture',toolName:id=>id});
  const stopAfterWrite=new AbortController();
  let saved,started;
  const persist=(checkpoint,pending)=>{saved=JSON.parse(JSON.stringify({checkpoint,pending}));};
  try{
    global.runStudioCapability=async()=>{fs.appendFileSync(output,'完成\n');return {ok:true,text:'文件已生成'};};
    const shutdown=await runScheduled({graph:scheduled},'检查持久化',{signal:stopAfterWrite.signal,onProgressCheckpoint(cp,pending){
      persist(cp,pending);
      if(pending?.nodeId==='write')started=saved;
      if(!pending&&cp.states.write==='success')stopAfterWrite.abort();
    }});
    assert.equal(shutdown.cancelled,true);
    assert.equal(started.pending.title,'生成文件');
    assert.equal(started.checkpoint.states.write,undefined);
    assert.equal(saved.pending,null);
    const resumed=await runScheduled({graph:scheduled},'检查持久化',{checkpoint:saved.checkpoint,onProgressCheckpoint:persist});
    assert.equal(resumed.text,'文件已生成');
    assert.equal(fs.readFileSync(output,'utf8'),'完成\n');
    const storageFailure=await runScheduled({graph:scheduled},'测试保存错误',{onProgressCheckpoint(cp,pending){if(pending)throw Error('测试磁盘错误');}});
    assert.equal(storageFailure.checkpointError,true);
    assert.equal(fs.readFileSync(output,'utf8'),'完成\n');
    const body=picture([n('entry','loop-start'),n('optional-write','tool',{provider_id:'fixture'}),n('request','http-request',{method:'POST'})],
      [['entry','optional-write'],['optional-write','request']]);
    const nestedWrite=picture([n('start','start'),n('outer','loop',{graph:body}),n('finish','end')],[['start','outer'],['outer','finish']]);
    const requireWindow=await runScheduled({graph:nestedWrite},'核对后台写入',{isForeground:async()=>false,onProgressCheckpoint:persist});
    assert.equal(requireWindow.foregroundRequired,true);
    assert.equal(saved.pending,null);
    assert.equal(saved.checkpoint.states.outer,undefined);
    assert.equal(fs.readFileSync(output,'utf8'),'完成\n');
  }finally{delete global.runStudioCapability;fs.rmSync(temporary,{recursive:true,force:true});}
  const monday=(h,m)=>new Date(2026,10,30,h,m);
  const plan={enabled:true,trigger:'daily',time:'09:00'};
  const onTime=QyScheduleTiming.due(plan,monday(9,1),monday(8,59).getTime());
  assert.equal(onTime.at,monday(9,0).getTime());
  assert.equal(QyScheduleTiming.due(plan,monday(9,1),monday(9,1).getTime()),null);
  assert.equal(QyScheduleTiming.due(plan,monday(9,10),monday(8,59).getTime()),null);
  const catchUp={...plan,missedPolicy:'latest'};
  assert.equal(QyScheduleTiming.due(catchUp,monday(9,10),monday(9,9).getTime()).key,onTime.key);
  assert.equal(QyScheduleTiming.due({...catchUp,lastSlotAt:onTime.at},monday(9,10),0),null);
  assert.equal(QyScheduleTiming.due({...catchUp,trigger:'weekdays'},monday(7,0),0).at,new Date(2026,10,27,9,0).getTime());
  console.log('PASS: legacy checkpoints, parallel joins, typed outputs, single steps, iteration, nested review, loops, scoped streaming and cancellation');
}
check().catch(error=>{console.error(error);process.exitCode=1});
