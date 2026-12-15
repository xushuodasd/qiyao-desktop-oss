const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const path=require('node:path');

async function run(){
  let active=false,connected=false,denied=false;
  const calls=[],context={window:{
    QyStudio:{installed:()=>active,enabled:()=>active},
    qy:{async call(method,args){
      calls.push({method,args});
      if(method==='feishu.agent.status')return {connected};
      if(method==='feishu.agent.read')return {url:args.document,title:'技术例会',text:'已完成测试'};
      if(denied)return {denied:true};
      return {status:'appended',url:args.document,title:'项目周报'};
    }}},
    QyPi:{tool:(name,description,parameters,execute)=>({name,description,parameters,execute})}
  };
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../web/feishu-agent.js'),'utf8'),context);
  const adapter=context.window.QyFeishuAgent;
  const req={id:'run-1',controller:new AbortController(),hits:[]};
  assert.equal((await adapter.tools('chat-1',req)).length,0);
  assert.equal(calls.length,0);
  active=true;
  assert.equal((await adapter.tools('chat-1',req)).length,0);
  connected=true;
  const [read,write]=await adapter.tools('chat-1',req);
  assert.equal(read.name,'read_feishu_meeting_document');
  assert.equal(write.mutation,true);
  const source='https://demo.feishu.cn/docx/meeting123';
  const target='https://demo.feishu.cn/docx/weekly123';
  const material=await read.execute({document:source});
  assert.equal(material.text,'已完成测试');
  const args={document:target,text:'本周完成了测试。'};
  denied=true;
  await assert.rejects(write.execute(args),error=>error.confirmedToolFailure&&error.message.includes('取消'));
  assert.equal(req.hits.length,1);
  denied=false;
  const receipt=await write.execute(args);
  assert.equal(receipt.status,'appended');
  assert.deepEqual(Object.keys(calls.at(-1).args).sort(),['chat','document','requestId','text']);
  assert.equal(req.hits.at(-1).url,target);
  req.controller.abort();
  const count=calls.length;
  await assert.rejects(write.execute(args),{name:'AbortError'});
  assert.equal(calls.length,count);
  console.log('PASS Feishu tool exposure, result links, cancellation and Pi write mutation metadata');
}

run().catch(error=>{console.error(error);process.exitCode=1;});
