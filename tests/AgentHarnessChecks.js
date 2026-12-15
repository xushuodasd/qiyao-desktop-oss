'use strict';
const assert=require('node:assert/strict');
require('../web/agent-harness.js');
const {retrieve,history,flags,taskIntent,strategy}=global.QyHarness;
global.window=global;
require('../web/memory.js');
require('../web/experts/catalog.js');
require('../web/experts.js');
assert.equal(QyHarness.needsWorkspace('把会上定下的分工列成两行，林青验收，田方发版。'),false);
assert.equal(QyHarness.needsWorkspace('北辰项目验收是几号？'),true);
assert.equal(QyHarness.needsWorkspace('北辰'),true);
const db='expert-engineering-database-optimizer',meeting='expert-project-management-meeting-notes-specialist';
assert.equal(QyExperts.choose('复盘慢查询并给出索引优化建议',[db,meeting])?.id,db);
assert.equal(QyExperts.choose('碰头讨论的分工怎么记录？',[db,meeting])?.id,meeting);
assert.equal(QyExperts.choose('复盘慢查询并给出索引优化建议',[meeting]),null);
function thread(id,title,content,extra={}){
  return {id,title,updatedAt:'2026-11-25T01:00:00Z',messages:[{id:id+'-m',role:'user',at:'2026-11-25T01:00:00Z',content,...extra}]};
}
const docs=[thread('old','会议','无关'.repeat(1300)+'采购甲方代号 XZ-481。'),thread('other','旅行','不要混入报告。',{payload:'XZ-481'}),thread('result','报告','XZ-481',{agentReport:true})];
const old=thread('prior','周报','记住：发送日：周五');
old.messages.push({role:'assistant',content:'原来的安排是周五'});
const fresh=thread('now','周报','记住：发送日：周四');
QyMemory.supersede([old],fresh,null,'发送日：周四','指定记住');
assert.equal(QyMemory.contextMessages(old).length,0);
assert.deepEqual(QyMemory.recall([old,fresh],{content:'发送日是哪天'},fresh),['发送日：周四']);
assert.deepEqual(QyMemory.recall([fresh],{content:'咖啡烘焙'},fresh),[]);
assert.deepEqual(QyMemory.notes(thread('hi','问候','你好，谢谢你')),[]);
assert.deepEqual(QyMemory.notes(thread('oldtask','旧任务','下一步确认验收',{at:'2020-01-01'})),[]);
const candidate=thread('pref','偏好','我习惯周报先写风险');
assert.equal(QyMemory.notes(candidate)[0].confirmed,false);
assert.deepEqual(QyMemory.recall([candidate],{content:'周报风险'},fresh),['我习惯周报先写风险']);
assert.deepEqual(QyMemory.recall([candidate],{content:'咖啡豆'},fresh),[]);
const erased=thread('erased','偏好','我习惯周报先写风险');
assert.equal(QyMemory.notes(erased).length,1);
erased.memorySince='2027-01-01T00:00:00Z';
assert.deepEqual(QyMemory.notes(erased),[]);
erased.messages.push({id:'erased-m2',role:'user',at:'2027-01-02T00:00:00Z',content:'记住：发送日：周五'});
assert.deepEqual(QyMemory.notes(erased).map(note=>note.text),['发送日：周五']);
assert.deepEqual(retrieve([candidate,thread('hello','哈喽','哈喽')],'哈喽！'),[]);
assert.deepEqual(retrieve([thread('hello','哈喽','哈喽！有什么我可以帮你的吗？')],'所有对话总览'),[]);
candidate.memoryEdits={[candidate.messages[0].id]:{text:'我习惯周报先写风险',kind:'长期记忆',confirmed:true}};
assert.deepEqual(QyMemory.recall([candidate],{content:'周报风险'},fresh),[]);
assert.deepEqual(retrieve([thread('other','咖啡豆','帮我写一个咖啡豆评测')],'帮我写一个周报'),[]);
const hits=retrieve(docs,'XZ-481');
assert.deepEqual(hits.map(s=>s.threadId),['old']);
assert.ok(hits[0].text.includes('XZ-481')&&hits[0].text.length<=640);
assert.equal(retrieve(docs,'夸克磁场').length,0);
const many=Array.from({length:17},(_,i)=>thread('t'+i,'会议'+i,'业务情况'+i));
assert.equal(new Set(retrieve(many,'所有对话总览').map(s=>s.threadId)).size,8);
assert.deepEqual(flags({...docs[0],draft:'草稿',proposal:{changes:[{}]}}),['文档待核对','有未发送草稿']);
assert.equal(taskIntent('请更新文档'),'doc');assert.equal(taskIntent('上次更新文档是什么时候？'),'');
assert.equal(taskIntent('每天上午提醒我开会'),'schedule');assert.equal(strategy('拟个排期方案'),'规划');
const messages=[];
for(let i=0;i<50;i++){
  const text=i===1?'特殊报销项目':i===49?'终'.repeat(18000):'一般对话'+i;
  messages.push({id:'u'+i,role:'user',content:text,target:'B',cloud:true},{id:'a'+i,role:'assistant',content:'答'+i,target:'B',cloud:true});
}
messages.push({id:'x',role:'user',content:'A端点专属',target:'A',cloud:true},{id:'y',role:'assistant',content:'不得发送',target:'A',cloud:true});
const context=history(messages,{id:'q',target:'B',content:'特殊报销项目'});
assert.ok(context.some(m=>m.content.includes('特殊报销')));assert.ok(!JSON.stringify(context).includes('A端点专属'));
assert.ok(context.length<=20&&context.reduce((a,m)=>a+m.content.length,0)<=32000);
assert.equal(context.at(-1).content,'答49');

const original={id:'paint',role:'user',cloud:true,target:'B',content:'原定红色主题'};
const steer=(id,owner,content,extra={})=>({role:'user',local:true,steer:true,steerId:id,steerOwner:owner,content,...extra});
const done={id:'paint-reply',role:'assistant',cloud:true,target:'B',status:'done',content:'已按要求调整。'};
const next={id:'next',role:'user',target:'B',content:'再用一次刚才的主题'};
const paintThread={messages:[
  original,
  steer('skip','another','其他任务配色'),
  steer('legacy',undefined,'旧补充未归属'),
  steer('s1','paint','改用蓝色',{steerWire:'改用蓝色\n引用原文：深海蓝'}),
  {id:'partial',role:'assistant',local:true,split:true,content:'正在准备调整。'},
  steer('s2','paint','改用青色'),
  steer('s2','paint','重复补充'),
  done,
  steer('late','paint','不在完成回合内'),
  {id:'stale',role:'user',cloud:true,target:'B',content:'一个未完成的任务'},
  steer('stale-s','stale','未完成任务的补充'),
  {role:'assistant',cloud:true,target:'B',status:'incomplete',content:'此处中断'},
  next
],steerQueue:[{id:'queued',owner:'paint',text:'排队待处理'}]};
const afterRestart=JSON.parse(JSON.stringify(paintThread));
const paintedContext=history(QyMemory.contextMessages(afterRestart),next);
assert.deepEqual(paintedContext.map(message=>message.role),['user','assistant']);
assert.match(paintedContext[0].content,/原定红色主题[\s\S]*改用蓝色\n引用原文：深海蓝[\s\S]*改用青色/);
assert.doesNotMatch(JSON.stringify(paintedContext),/其他任务配色|旧补充未归属|重复补充|不在完成回合内|未完成任务的补充|排队待处理/);
assert.deepEqual(history(QyMemory.contextMessages(afterRestart),{...next,target:'A'}),[]);

const privateSteering={messages:[original,
  steer('private','paint','以下是原格式',{steerWire:'以下是原格式\nAPI key: fixture-secret'}),
  steer('later','paint','继续'),done,next]};
assert.deepEqual(history(QyMemory.contextMessages(privateSteering),next),[]);
const privateOriginal={messages:[{...original,content:'记住：用红色'},
  steer('public','paint','用蓝色'),done,next]};
assert.deepEqual(history(QyMemory.contextMessages(privateOriginal),next),[]);

const longSteer={messages:[
  {...original,payload:original.content+'原资料'.repeat(3000)},
  steer('s1','paint','最新更正：最终采用青色',{steerWire:'最新更正：最终采用青色\n引用：'+'规格信息'.repeat(3000)}),
  done,next]};
const boundedSteer=history(QyMemory.contextMessages(longSteer),next);
assert.ok(boundedSteer[0].content.length<=6000);
assert.match(boundedSteer[0].content,/原定红色主题[\s\S]*最新更正：最终采用青色/);
console.log('PASS: private workspace retrieval, expert routing, memory and bounded conversation history');
