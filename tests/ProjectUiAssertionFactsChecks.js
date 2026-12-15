'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const http = require('node:http');
const path = require('node:path');
const {audit} = require('../tools/automation/project-ui-audit.cjs');
const history = require('../web/ui-audit-history.js');

async function main() {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'qy-museum-'));
  const html = `<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1">
    <input type="file" id="manifest"><output id="status"></output>
    <button id="clear">清空借展清单</button><section id="collection"><p class="object">画作</p><p class="object">雕塑</p></section>
    <div id="note"><input type="password" value="NEVER_SNAPSHOT"><textarea>PRIVATE_EDIT</textarea>
      <span hidden>HIDDEN_FACT</span><span style="opacity:0">INVISIBLE_FACT</span>仅供馆内查阅</div>
    <script>manifest.onchange=()=>statusNode.textContent='借展清单已登记';
      const statusNode=document.querySelector('#status'); clear.onclick=()=>statusNode.replaceChildren();</script>`;
  const server=http.createServer((req,res)=>res.writeHead(200,{'content-type':'text/html;charset=utf-8'}).end(html));
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const url='http://127.0.0.1:'+server.address().port+'/museum';
  const steps=[{action:'selectFile',selector:'#manifest',value:'fixtures/art.csv'},
    {action:'assertText',selector:'#status',value:'清单有误',viewport:'desktop'},
    {action:'click',selector:'#clear',viewport:'mobile'},
    {action:'assertText',selector:'#status',value:'清单已登记',viewport:'mobile'}];
  const inspect=(plan,name)=>audit({url,artifactDir:path.join(root,name),steps:plan,
    fixtures:{'fixtures/art.csv':Buffer.from('inventory,artist').toString('base64')}});
  try {
    const first=await inspect(steps,'first'), second=await inspect(steps,'repeat');
    for(const result of [first,second])for(const run of result.runs){
      assert.equal(run.passed,false);
      const fact=run.steps.at(-1).observation;
      if(run.viewport==='desktop'){
        assert.deepEqual(fact.visibleText,['借展清单已登记']);
        assert.equal(fact.visibleCount,1);
        assert.equal(fact.lastAction.fixture,'art.csv');
      }else{
        assert.equal(fact.state,'empty');
        assert.equal(fact.lastAction.selector,'#clear');
      }
    }
    const opts={root,url,steps};
    const pending=history.apply([],{...first,auditId:'first',sourceVersion:'version-a'},opts).pending;
    for(const [version,same] of [['version-a',true],['version-b',null],['',false]]){
      const result=history.apply(pending,{...second,auditId:'second',sourceVersion:version},opts);
      assert.equal(result.passed,false);
      assert.equal(result.pending.length,4);
      for(const row of result.pending){
        if(same===null)assert.equal(row.previousFailure,undefined);
        else {assert.equal(row.previousFailure.sameSource,same);assert.equal(row.previousFailure.auditId,'first');}
      }
    }
    const other=await inspect([{action:'assertVisible',selector:'.object',viewport:'desktop'},
      {action:'assertVisible',selector:'#missing',viewport:'mobile'}],'counts');
    for(const run of other.runs){
      const fact=run.steps.at(-1).observation;
      assert.equal(fact.state,run.viewport==='desktop'?'multiple':'missing');
      assert.equal(fact.matchCount,run.viewport==='desktop'?2:0);
    }
    const privacy=await inspect([{action:'assertText',selector:'#note',value:'错',viewport:'desktop'},
      {action:'assertText',selector:'body',value:'错',viewport:'mobile'}],'privacy');
    for(const run of privacy.runs){
      const fact=run.steps.at(-1).observation;
      if(run.viewport==='desktop')assert.deepEqual(fact.visibleText,['仅供馆内查阅']);
      else assert.equal(fact.textWithheld,true);
      assert.doesNotMatch(JSON.stringify(fact),/NEVER_SNAPSHOT|PRIVATE_EDIT|HIDDEN_FACT|INVISIBLE_FACT/);
    }
    console.log('PASS real browser museum cases: selection, clear, absent, ambiguous, restricted text, repeated failure history');
  } finally {
    server.close();fs.rmSync(root,{recursive:true,force:true});
  }
}
main().catch(error=>{console.error(error);process.exitCode=1;});
