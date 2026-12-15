"""Verify recovery and artifacts through the shipping automation page."""
import os
from datetime import datetime, timezone
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


SEED = """(() => {
  if (localStorage.getItem('workspace')) return;
  const employee={name:'计划测试助手',graph:{nodes:[
    {id:'start',data:{type:'start'}},{id:'done',data:{type:'llm'}},{id:'end',data:{type:'end'}}
  ],edges:[{id:'a',source:'start',target:'done'},{id:'b',source:'done',target:'end'}]}};
  const finished={snapshot:{employee,input:'恢复测试',inputs:{},markdownArtifact:true},
    checkpoint:{version:2,resumeKind:'durable',entryId:'start',raw:'恢复测试',inputs:{},
      states:{start:'success'},routes:{start:'source'},values:{start:{text:'保存的上游输入'}},trace:['材料 · 完成']}};
  const automations=[];
  for(const [name,pending] of [['恢复安全进度',null],['待核对外部写入',{nodeId:'tool',title:'更新外部记录'}]]){
    const id=crypto.randomUUID();
    localStorage.setItem('scheduled-run-'+id,JSON.stringify({...finished,pending}));
    automations.push({id:crypto.randomUUID(),name,trigger:'manual',enabled:true,runs:[
      {id,origin:'schedule',date:new Date().toISOString(),employee:employee.name,durable:true,status:'running',trace:[],text:''}
    ]});
  }
  localStorage.setItem('config',JSON.stringify({ai:{model:'schedule-model',baseUrl:'http://localhost:1234/v1'}}));
  localStorage.setItem('workspace',JSON.stringify({threads:[],documents:[],settings:{},studio:{employees:[],automations,extensionPins:[]},revision:0}));
})();"""

with sync_playwright() as p:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    browser = p.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1440,'height':900}, locale='zh-CN')
    page.set_default_timeout(5000)
    page.add_init_script(SEED + NATIVE)
    web = Path(__file__).resolve().parents[1]/'web'
    page.goto((web/'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.locator('#qy-rail').get_by_role('button', name='定时任务', exact=True).click()
    expect(page.get_by_role('button', name='最近运行 · 已完成')).to_be_visible()
    expect(page.get_by_role('button', name='最近运行 · 待核对结果')).to_be_visible()
    assert page.evaluate('fixture.requests.length') == 1
    assert page.evaluate('fixture.requests[0].messages.at(-1).content') == '保存的上游输入'
    page.get_by_role('button', name='最近运行 · 已完成').click()
    page.get_by_role('button', name='在右侧查看产物').click()
    expect(page.get_by_text('定时任务结果.md', exact=True).first).to_be_visible()
    expect(page.get_by_text('界面回归回复 1', exact=True)).to_be_visible()
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.locator('#qy-rail').get_by_role('button', name='定时任务', exact=True).click()
    expect(page.get_by_role('button', name='最近运行 · 已完成')).to_be_visible()
    assert page.evaluate('fixture.requests.length') == 0
    assert page.evaluate("Object.keys(localStorage).filter(k=>k.startsWith('scheduled-artifact-')).length") == 1
    print('PASS safe scheduled recovery, uncertain write held, asset preview and restart without replay')

    slow = browser.new_page(viewport={'width':1440,'height':900}, locale='zh-CN', timezone_id='UTC')
    slow.set_default_timeout(5000)
    slow.clock.install(time=datetime(2026,11,26,8,59,tzinfo=timezone.utc))
    slow.add_init_script("""(() => {
      if (localStorage.workspace) return;
      const automations=[['slow','慢计划','09:00','latest'],['next','后续计划','09:01','skip']]
        .map(([id,name,time,missedPolicy])=>({id,name,time,missedPolicy,employeeId:'qy-schedule-assistant',input:name,
          trigger:'daily',enabled:true,armedAt:Date.now(),runs:[]}));
      localStorage.config=JSON.stringify({ai:{model:'schedule-model',baseUrl:'http://localhost:1234/v1'}});
      localStorage.workspace=JSON.stringify({threads:[],documents:[],settings:{},studio:{employees:[],automations,extensionPins:[]},revision:0});
      localStorage.oldWorkspace=localStorage.workspace;
    })();""" + NATIVE)
    slow.goto((web/'index.html').as_uri())
    expect(slow.locator('body')).to_have_attribute('data-ready', 'true')
    slow.evaluate("""() => {
      const send=chrome.webview.postMessage.bind(chrome.webview);
      let hold=true;
      chrome.webview.postMessage=message=>{
        if(hold&&message.method==='ai.chat'){hold=false;window.releaseScheduledRun=()=>send(message);}
        else send(message);
      };
    }""")
    slow.clock.fast_forward(65_000)
    slow.evaluate("window.dispatchEvent(new Event('qy:clock'))")
    slow.wait_for_function('typeof window.releaseScheduledRun === "function"')
    slow.clock.fast_forward(60_000)
    slow.evaluate("window.dispatchEvent(new Event('qy:clock'))")
    slow.clock.fast_forward(4*60_000)
    assert slow.evaluate('fixture.requests.length')==0
    slow.evaluate('window.releaseScheduledRun()')
    slow.wait_for_function("JSON.parse(localStorage.workspace).studio.automations.every(a=>a.runs[0]?.status==='complete')")
    assert slow.evaluate('fixture.requests.length')==2
    slow.evaluate('localStorage.workspace=localStorage.oldWorkspace')
    slow.reload()
    expect(slow.locator('body')).to_have_attribute('data-ready','true')
    slow.wait_for_function("JSON.parse(localStorage.workspace).studio.automations[0].runs[0]?.status==='skipped'")
    assert slow.evaluate('fixture.requests.length')==0
    print('PASS slow run preserves unrelated due slot and older backup cannot replay same slot')
