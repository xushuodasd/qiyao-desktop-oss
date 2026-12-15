"""Exercise workflow approval in a real chat, including cancellation and reload."""
import os
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from AppUiChecks import NATIVE

with sync_playwright() as p:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    browser = p.chromium.launch(executable_path=chrome)
    page = browser.new_page(locale='zh-CN')
    page.set_default_timeout(6000)
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.add_init_script(NATIVE)
    page.goto((Path(__file__).resolve().parents[1]/'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.evaluate("""() => {
      const node=(id,type,config={})=>({id,data:{type,...config}});
      const graph={nodes:[node('start','start'),node('review','human-input',{
        fields:[{type:'number',variable:'score',label:'评分',required:true}],prompt:'请核对评分',
        actions:[{id:'approve',title:'提交审核'},{id:'revise',title:'退回修改'}]}),
        node('model','llm',{instruction:'整理输入'}),node('revise','template-transform',{template:'退回评分 {{#review.score#}}'}),node('end','end')],
        edges:[['start','review'],['review','model','approve'],['review','revise','revise'],['model','end'],['revise','end']].map(([source,target,sourceHandle='source'])=>({source,target,sourceHandle}))};
      const fields=[
        {type:'number',variable:'limit',label:'数量',required:true},
        {type:'boolean',variable:'include',label:'包含附件',required:true,default_value:false},
        {type:'select',variable:'area',label:'地区',options:['上海','北京'],default:'上海'},
        {type:'file-list',variable:'attachments',label:'资料',required:true}
      ];
      const taskGraph={nodes:[node('start','start',{variables:fields}),node('out','template-transform',{template:'数量={{#start.limit#}} · 包含={{#start.include#}} · 地区={{#start.area#}} · 文件={{#start.attachments#}}'}),node('end','end')],
        edges:[{source:'start',target:'out'},{source:'out',target:'end'}]};
      const task={id:'typed',name:'附件检查',flowMode:'task',graph:{nodes:[],edges:[]},activeReleaseId:'v1',
        releases:[{id:'v1',number:1,snapshot:{id:'typed',name:'附件检查',flowMode:'task',graph:taskGraph}}]};
      const ws={revision:0,threads:[],documents:[],settings:{},studio:{automations:[],employees:[{id:'human-test',name:'审核流程',graph},task]}};
      localStorage.setItem('workspace',JSON.stringify(ws));
      localStorage.setItem('config',JSON.stringify({ai:{baseUrl:'https://example.com',model:'fixture',hasKey:true}}));
    }""")
    def ready():
        expect(page.locator('body')).to_have_attribute('data-ready','true')
        page.evaluate('QyStudio.ready')
    page.reload()
    ready()
    page.evaluate("QyApp.useEmployee('human-test','审核流程')")
    feed = page.locator('#qy-feed')
    approval = feed.get_by_role('form', name='人工审核')
    def send(subject):
        page.locator('#qy-prompt').fill(subject)
        page.locator('#qy-send').click()
        expect(approval).to_be_visible()
        expect(approval).to_contain_text('请核对评分')
    send('第一份材料')
    approval.get_by_role('button',name='退回修改').click()
    expect(approval).to_be_visible()
    approval.get_by_label('评分').fill('7')
    page.evaluate('QyApp.flush()')
    page.reload()
    ready()
    expect(approval.get_by_label('评分')).to_have_value('7')
    approval.get_by_role('button',name='退回修改').click()
    expect(feed).to_contain_text('退回评分 7')
    expect(approval).to_have_count(0)
    send('第二份材料')
    approval.get_by_role('button',name='停止流程').click()
    expect(feed).to_contain_text('已停止这条流程。')
    expect(approval).to_have_count(0)
    send('第三份材料')
    page.evaluate('fixture.hold=true')
    approval.get_by_label('评分').fill('4')
    approval.get_by_role('button',name='提交审核').click()
    page.wait_for_function('fixture.requests.length>0')
    page.get_by_role('button',name='停止回复',exact=True).click()
    page.wait_for_function("""() => {
      const ws=JSON.parse(localStorage.getItem('workspace'));
      return ws.threads[0].messages.filter(m=>m.status==='cancelled').length===2;
    }""")
    page.reload()
    ready()
    expect(approval).to_have_count(0)
    page.evaluate("QyApp.useEmployee('typed','附件检查')")
    fields=page.get_by_role('form',name='工作流输入')
    expect(fields).to_be_visible()
    expect(fields.get_by_label('数量')).to_be_visible()
    expect(fields.get_by_label('包含附件')).not_to_be_visible()
    fields.get_by_role('button',name='运行工作流').click()
    expect(fields).to_be_visible()
    fields.get_by_label('数量').fill('13')
    fields.get_by_label('资料').set_input_files([
        {'name':'甲.txt','mimeType':'text/plain','buffer':'甲材料'.encode()},
        {'name':'乙.txt','mimeType':'text/plain','buffer':'乙材料'.encode()}
    ])
    fields.get_by_role('button',name='运行工作流').click()
    expect(feed).to_contain_text('数量=13 · 包含=false · 地区=上海 · 文件=')
    expect(feed).to_contain_text('甲材料')
    expect(feed).to_contain_text('乙材料')
    # A repeated run can start with an empty text composer, like the initial invocation.
    page.locator('#qy-send').click()
    expect(fields).to_be_visible()
    fields.get_by_text('更多参数',exact=True).click()
    fields.get_by_label('包含附件').select_option('true')
    fields.get_by_label('地区').select_option('北京')
    fields.get_by_label('数量').fill('0')
    fields.get_by_label('资料').set_input_files({'name':'丙.md','mimeType':'text/markdown','buffer':b'ok'})
    fields.get_by_role('button',name='运行工作流').click()
    expect(feed).to_contain_text('数量=0 · 包含=true · 地区=北京')
    assert not errors,errors
    browser.close()
    print('PASS chat review, checkpoint recovery, cancellation, published task inputs, defaults and file lists')
