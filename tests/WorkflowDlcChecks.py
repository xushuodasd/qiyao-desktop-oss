"""Exercise the bundled Workflow DLC through the desktop's normal entry points."""

from datetime import datetime, timezone
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


SEED = """
if (!localStorage.workspace) {
  const flow={id:'legacy-flow',name:'已有流程',steps:[
    {type:'input'},{type:'template',pattern:'整理：{{输入}}'},{type:'draft'}]};
  const automations=[
    {id:'flow-plan',employeeId:flow.id,name:'流程定时计划',trigger:'daily',time:'09:00',
     enabled:true,missedPolicy:'latest',armedAt:Date.now(),input:'会议内容',runs:[]},
    {id:'assistant-plan',employeeId:'qy-schedule-assistant',name:'普通助理计划',
     trigger:'manual',enabled:true,input:'普通提醒',runs:[]}
  ];
  localStorage.workspace=JSON.stringify({threads:[],documents:[],settings:{},
    studio:{employees:[flow],automations,extensionPins:[]}});
  localStorage.config=JSON.stringify({ai:{model:'dlc-test-model',baseUrl:'http://localhost:1234/v1'}});
}
"""

with sync_playwright() as p:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    browser = p.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1440,'height':900},locale='zh-CN',timezone_id='UTC')
    page.set_default_timeout(5000)
    page.clock.install(time=datetime(2026,11,26,8,59,tzinfo=timezone.utc))
    page.add_init_script(SEED + NATIVE)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto((Path(__file__).resolve().parents[1]/'web/index.html').as_uri())

    def ready():
        expect(page.locator('body')).to_have_attribute('data-ready','true')

    def open_dlc():
        page.locator('#qy-rail').get_by_role('button',name='扩展中心',exact=True).click()
        page.get_by_role('button',name='DLC',exact=True).click()
        return page.get_by_role('region',name='已安装', exact=True)

    ready()
    assert page.evaluate("QyStudio.workflowHandles().some(flow=>flow.id==='legacy-flow')")
    active_result = page.evaluate("QyStudio.run('legacy-flow','会议内容')")
    assert not active_result['blocked'] and '整理：会议内容' in active_result['text']
    official = open_dlc()
    toggle = official.get_by_role('switch',name='工作流 DLC',exact=True)
    expect(toggle).to_have_attribute('aria-checked','true')
    expect(toggle).to_have_text('')
    expect(official.get_by_role('button')).to_have_count(0)
    page.evaluate("""async()=>{
      let rejectNextWrite=true;
      Object.defineProperty(fixture,'failWrites',{configurable:true,get(){
        const reject=rejectNextWrite;rejectNextWrite=false;return reject;
      }});
      try{
        document.querySelector('.dlc-module-toggle').click();
        await Promise.resolve();
        await QyStudio.toggleExpert(QyExpertCatalog[0].id,true);
      }finally{
        Object.defineProperty(fixture,'failWrites',{configurable:true,writable:true,value:false});
      }
    }""")
    expect(page.locator('.dlc-preview').get_by_role('status')).to_contain_text('测试磁盘错误')
    assert page.evaluate('QyStudio.workflowEnabled()')
    assert page.evaluate("""()=>{
      const studio=JSON.parse(localStorage.workspace).studio;
      return studio.workflowDlcEnabled!==false && studio.enabledExtensions.includes(QyExpertCatalog[0].id);
    }""")
    toggle.evaluate("""node=>node.addEventListener('transitionrun', event=>{
      if(event.propertyName==='transform' && event.pseudoElement==='::before')node.dataset.knobMoved='true';
    })""")
    toggle.press('Space')
    expect(toggle).to_have_attribute('aria-checked','false')
    expect(toggle).to_have_attribute('data-knob-moved','true')
    expect(toggle).to_be_focused()
    expect(page.get_by_role('button',name='工作流',exact=True)).to_have_count(0)
    assert page.evaluate("QyStudio.workflowHandles().length===0 && QyStudio.workflowCandidates('请生成简报')===null")
    assert (page.evaluate("QyStudio.run('legacy-flow','会议内容')"))['blocked']
    saved_flow = page.evaluate('JSON.parse(localStorage.workspace).studio.employees[0]')

    page.reload()
    ready()
    assert page.evaluate('''typeof QyFlowRuntime==='undefined' && !document.querySelector('script[src*="dlcs/workflow"]')''')
    page.locator('#qy-rail').get_by_role('button',name='定时任务',exact=True).click()
    plan = page.get_by_role('article').filter(has_text='流程定时计划')
    expect(plan.get_by_text('工作流已停用',exact=True)).to_be_visible()
    expect(plan.get_by_role('button',name='立即运行',exact=True)).to_be_disabled()
    page.clock.fast_forward(65_000)
    page.evaluate("window.dispatchEvent(new Event('qy:clock'))")
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.automations[0].runs.length===0")
    assistant = page.get_by_role('article').filter(has_text='普通助理计划')
    assistant.get_by_role('button',name='立即运行',exact=True).click()
    expect(page.locator('.at3-run-text')).to_contain_text('界面回归回复')
    assert page.evaluate('fixture.requests.length') == 1

    official = open_dlc()
    toggle = official.get_by_role('switch',name='工作流 DLC',exact=True)
    expect(toggle).to_have_attribute('aria-checked','false')
    toggle.click()
    expect(toggle).to_have_attribute('aria-checked','true')
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.employees[0]") == saved_flow
    page.evaluate("window.dispatchEvent(new Event('qy:clock'))")
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.automations[0].runs.length===0")
    page.get_by_role('navigation',name='扩展视图').get_by_role('button',name='工作流',exact=True).click()
    expect(page.get_by_role('button',name='编辑已有流程',exact=True)).to_be_visible()
    assert not errors,errors
    browser.close()

print('PASS bundled workflow lifecycle, legacy data, schedule pause, independent assistant and reload')
