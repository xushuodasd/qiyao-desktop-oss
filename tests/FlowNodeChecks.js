'use strict';
const assert=require('node:assert/strict');
globalThis.window=globalThis;
require('../web/dlcs/workflow/flow-nodes.js');
const nodes=QyFlowNodes;
function context(input,overrides={}){
  return {resolve:([id,key])=>id==='__incoming__'?input:undefined,render:t=>t,variables:{},...overrides};
}
const run=(type,input,settings={},extra={})=>nodes.run({...nodes.defaults(type),...settings},context(input,extra));
(async()=>{
  for(const entry of nodes.catalog){
    if(entry.type!=='http-request')assert.deepEqual(nodes.validate(nodes.defaults(entry.type)),[],entry.type);
    assert(nodes.has(entry.type));assert(nodes.outputs(nodes.defaults(entry.type)).length);
  }
  assert.deepEqual(nodes.handles(nodes.defaults('question-classifier')).map(p=>p.id),['general','action']);
  assert.equal((await run('question-classifier','帮我办理',{}, {model:async()=>({text:'{"class_id":"action"}'})})).handle,'action');
  await assert.rejects(run('question-classifier','x',{}, {model:async()=>({text:'{"class_id":"hallucination"}'})}),/类别/);
  assert.deepEqual((await run('parameter-extractor','编排',{}, {model:async()=>({text:'{"subject":"编排"}'})})).fields.result,{subject:'编排'});
  await assert.rejects(run('parameter-extractor','x',{}, {model:async()=>({text:'{"subject":2}'})}),/类型/);
  const group={groups:[{name:'sum',type:'number',selectors:[['inactive','n'],['active','n']]}]};
  assert.equal((await run('variable-aggregator','',group,{resolve:([id])=>id==='active'?0:undefined})).fields.sum,0);
  await assert.rejects(run('variable-aggregator','',group,{resolve:()=>5}),/2 个/);
  const vars={};
  await run('assigner',2,{operation:'add'},{variables:vars});
  await run('assigner',3,{operation:'add'},{variables:vars});assert.equal(vars.result,5);
  await assert.rejects(run('assigner',3,{operation:'extend'},{variables:vars}),/数组/);
  assert.deepEqual((await run('list-operator',[{v:9},{v:20},{v:1}],{order:'desc',sort_key:'v',limit:2})).fields.result,[{v:20},{v:9}]);
  assert.equal((await run('list-operator',[])).fields.first,null);
  const files=[{name:'一.md',text:'甲'},{name:'二.txt',text:'乙'}];
  assert.equal((await run('document-extractor',files,{}, {resolve:()=>files})).text,'甲\n\n乙');
  await assert.rejects(run('document-extractor',{}, {},{resolve:()=>({path:'D:/文档.pdf'})}),/文本/);
  const pattern='{{ a }} {{#__incoming__.text#}}';
  const tpl=nodes.renderTemplate({variables:[{variable:'a',value_selector:['s','k']}],template:pattern},
    context('',{resolve:()=>'{{ a }}',render:()=>'{{#other.x#}}'}));
  assert.equal(tpl,'{{ a }} {{#other.x#}}');
  let tracked;
  window.qy={call:async(method,args)=>{tracked={method,args};return {status:200,headers:{},body:'done'};}};
  const http=await run('http-request','',{url:'https://example.org/status'});
  assert.equal(tracked.method,'workflow.http');assert.equal(http.fields.status_code,200);
  assert.deepEqual(nodes.validate({...nodes.defaults('agent'),max_turns:0}),['模型轮数支持 1–8。']);
  let asked=false;
  window.qy.call=async(method,args)=>{
    if(method==='config.get')return {ai:{baseUrl:'https://test',model:'model'}};
    assert.equal(method,'ai.chat');asked=true;return {text:'真实分发',model:'model'};
  };
  window.QyStudio={enabled:()=>false};
  window.QyPi={run:async({ask,messages})=>ask(messages,[]),tool:()=>{throw Error('unexpected');}};
  assert.equal((await run('agent','问题')).text,'真实分发');assert(asked);
  await assert.rejects(run('agent','问题',{expert_id:'missing'}),/未启用/);
  console.log('PASS workflow node contracts, typed output, routing, model and HTTP adapters.');
})().catch(error=>{console.error(error);process.exitCode=1;});
