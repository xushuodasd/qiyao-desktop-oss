'use strict';
const assert=require('node:assert/strict');
const path=require('node:path');
const {spawn}=require('node:child_process');
const {createInterface}=require('node:readline');

async function main(){
  const script=path.resolve(__dirname,'../tools/automation/browser.cjs');
  const child=spawn(process.execPath,[script],{stdio:['pipe','pipe','inherit'],windowsHide:true});
  const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  const deadline=setTimeout(()=>child.kill(),40000);
  async function ask(request){
    child.stdin.write(JSON.stringify(request)+'\n');
    const line=await lines.next();
    assert(!line.done,'browser worker exited before responding');
    return JSON.parse(line.value);
  }
  try{
    const bad=await ask({operation:'open',url:'https://127.0.0.1/'});
    assert(!bad.ok,'the browser must reject a localhost URL');
    const preview=await ask({operation:'preview',source:'check.html',html:'<title>预览验证</title><main><h1>预览验证</h1><label>金额<input id="amount"></label><button id="button">可见按钮</button><script>document.body.replaceChildren()</script></main>'});
    assert(preview.ok,preview.error);
    assert.equal(preview.result.title,'预览验证');
    assert.equal(preview.result.extraction,'snapshot');
    assert.match(preview.result.text,/可见按钮/);
    const again=await ask({operation:'snapshot'});
    assert(again.ok,again.error);
    for(const {result} of [preview,again]){
      assert.equal(result.readOnly,true);
      assert.deepEqual(result.controls,[]);
      assert.deepEqual(result.visibleControls,[{kind:'field',name:'金额'},{kind:'button',name:'可见按钮'}]);
    }
    for(const action of ['click','fill']){
      const denied=await ask({operation:'inspect',id:'previous-control-id',action});
      assert.deepEqual(denied,{ok:false,error:'文件预览只读。'});
    }
    if(process.env.QIYAO_BROWSER_PUBLIC_CHECK){
      const publicPage=await ask({operation:'open',url:'https://www.iana.org/help/example-domains'});
      assert(publicPage.ok,publicPage.error);
      assert.match(publicPage.result.text,/example\.com/i);
      assert.equal(publicPage.result.url,'https://www.iana.org/help/example-domains');
      assert(['article','snapshot'].includes(publicPage.result.extraction));
      assert.notEqual(publicPage.result.readOnly,true);
      assert(publicPage.result.controls.length>0);
      const publicAgain=await ask({operation:'snapshot'});
      assert(publicAgain.ok,publicAgain.error);
      assert(publicPage.result.controls.every(control=>control.id&&publicAgain.result.controls.some(next=>next.id===control.id)));
      const control=publicAgain.result.controls.find(candidate=>candidate.kind==='link'&&new URL(candidate.link).origin===new URL(publicAgain.result.url).origin);
      assert(control,'expected an actionable same-origin public link');
      const inspected=await ask({operation:'inspect',id:control.id,action:'click'});
      assert(inspected.ok,inspected.error);
      console.log('PASS live IANA page over the scoped browser proxy');
    }
    console.log('PASS isolated Playwright browser, private URL denial, and read-only local preview without action IDs');
  }finally{
    clearTimeout(deadline);
    child.stdin.end();
    await new Promise(resolve=>{if(child.exitCode!==null)resolve();else child.once('exit',resolve);});
  }
}
main().catch(error=>{console.error(error);process.exitCode=1;});
