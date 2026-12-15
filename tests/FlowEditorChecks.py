"""Check the production workflow editor through its normal desktop route."""
import os
import sys
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from AppUiChecks import NATIVE

with sync_playwright() as p:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    browser = p.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1440,'height':900},locale='zh-CN')
    page.set_default_timeout(5000)
    out=Path(os.environ['QIYAO_CHECK_SHOTS']) if os.environ.get('QIYAO_CHECK_SHOTS') else None
    if out: out.mkdir(parents=True,exist_ok=True)
    page.add_init_script(NATIVE)
    errors = []
    page.on('pageerror',lambda err: errors.append(str(err)))
    web=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parents[1]/'web'
    page.goto((web/'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    def open_gallery():
        page.locator('#qy-rail').get_by_role('button',name='扩展中心',exact=True).click()
        page.get_by_role('button',name='工作流',exact=True).click()
    open_gallery()
    studio = page.locator('.fx-studio')
    def click(name):
        studio.get_by_role('button',name=name,exact=True).click()
    click('创建工作流')
    studio.get_by_label('名称',exact=True).fill('提醒助手')
    click('创建并编辑节点')
    expect(studio.locator('.fx-node')).to_have_count(3)
    expect(studio.get_by_role('textbox',name='系统提示词',exact=True)).to_be_visible()
    model=studio.get_by_role('button',name='选择节点模型',exact=True)
    expect(model).to_have_text('未配置模型')
    expect(model).to_be_disabled()
    canvas=studio.locator('.fx-viewport')
    click('适应画布')
    start=canvas.locator('.fx-node').first
    end=canvas.locator('.fx-node').last
    start_id,end_id=start.get_attribute('data-id'),end.get_attribute('data-id')
    wires=canvas.locator('.fx-wire')
    def connect(port, target):
        origin,dest=port.bounding_box(),target.bounding_box()
        page.mouse.move(origin['x']+origin['width']/2,origin['y']+origin['height']/2)
        page.mouse.down()
        page.mouse.move(dest['x']+dest['width']/2,dest['y']+dest['height']/2,steps=8)
        page.mouse.up()
    start_out=canvas.locator(f'.fx-socket[data-node="{start_id}"]')
    end_in=canvas.locator(f'.fx-inlet[data-node="{end_id}"]')
    connect(start_out,end_in)
    expect(wires).to_have_count(3)
    connect(start_out,end_in)
    expect(wires).to_have_count(3)
    click('撤销')
    expect(wires).to_have_count(2)
    start_out.press('Enter')
    click('连接已有节点')
    click('连接直接回复')
    expect(wires).to_have_count(3)
    click('撤销')
    expect(wires).to_have_count(2)
    page.evaluate('''async () => {
      await qy.call('config.set',{provider:{action:'save',name:'默认厂商',baseUrl:'http://localhost:1234/v1',models:[{id:'default-model'}]}});
      await qy.call('config.set',{provider:{action:'save',name:'工作流厂商',baseUrl:'http://localhost:4321/v1',models:[{id:'flow-model',label:'流程模型',vision:true}]}});
      await QyApp.refreshSettings();
    }''')
    click('编辑节点 LLM')
    model.click()
    studio.get_by_role('option',name='流程模型',exact=True).click()
    expect(model).to_have_text('流程模型')
    click('运行此节点')
    studio.get_by_label('试运行输入',exact=True).fill('测试工作流模型')
    click('运行节点')
    expect(studio.locator('.fx-result > strong')).not_to_have_text('正在运行…')
    assert studio.locator('.fx-result > strong').inner_text()=='运行结果', studio.locator('.fx-result').inner_text()
    request=page.evaluate('fixture.requests.at(-1)')
    assert request['expectedModel']=='flow-model' and request['expectedBaseUrl']=='http://localhost:4321/v1', request
    assert request['workflowModel']['modelId']=='flow-model'
    assert page.evaluate('QyApp.modelConfig().ai.model')=='default-model'
    click('小地图')
    click('抓手')
    canvas=studio.locator('.fx-viewport')
    box=canvas.bounding_box();x,y=box['x']+box['width']*.4,box['y']+box['height']*.6
    old=canvas.evaluate('el => el.camera()')
    page.mouse.move(x,y);page.mouse.down();page.mouse.move(x+95,y+70,steps=4);page.mouse.up()
    moved=canvas.evaluate('el => el.camera()')
    assert abs(moved['x']-old['x']-95)<2 and abs(moved['y']-old['y']-70)<2
    canvas.focus();canvas.press('ArrowLeft');canvas.press('ArrowUp')
    assert canvas.evaluate('el => el.camera().x')>moved['x']
    assert canvas.evaluate('el => el.camera().y')>moved['y']
    click('抓手')
    click('定位LLM')
    expect(studio.get_by_role('textbox',name='系统提示词',exact=True)).to_be_visible()
    if out: page.screenshot(path=str(out/'节点模型与画布.png'),animations='disabled')
    page.set_viewport_size({'width':425,'height':840})
    step=studio.get_by_role('button',name='运行此节点',exact=True)
    step.click(trial=True)
    page.set_viewport_size({'width':1440,'height':900})
    click('适应画布')
    start=studio.locator('.fx-node').first
    before=start.bounding_box();bounds=canvas.bounding_box()
    sx,sy=before['x']+before['width']*.55,before['y']+before['height']*.5
    page.mouse.move(sx,sy);page.mouse.down();page.mouse.move(bounds['x']+16,bounds['y']+95,steps=8);page.mouse.up()
    page.evaluate('QyStudio.flush()')
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.employees.find(p=>p.name==='提醒助手').graph.nodes[0].position.y<0")
    click('自动布局')
    studio.locator('.fx-more > summary').click()
    click('工作流变量')
    click('添加流程常量')
    studio.get_by_label('变量名',exact=True).fill('team')
    studio.get_by_label('初始值',exact=True).fill('七曜')
    click('保存变量')
    click('在LLM之后插入节点')
    studio.get_by_role('searchbox',name='查找节点').fill('模板')
    click('添加模板转换')
    expect(studio.locator('.fx-node')).to_have_count(4)
    body=studio.get_by_label('文本模板',exact=True)
    body.fill('提醒：')
    body.focus()
    body.press('End')
    click('插入变量 · 文本模板')
    variables=studio.get_by_role('listbox',name='插入变量 · 文本模板',exact=True)
    expect(variables.get_by_role('option',name='流程常量 / team · string')).to_be_visible()
    variables.get_by_role('option',name='LLM / text · string',exact=True).click()
    expect(body.locator('.fx-ref')).to_have_count(1)
    cleaner="el=>el.textContent.replaceAll('\\u200b','')"
    assert body.evaluate(cleaner)=='提醒：LLM / text'
    body.press('a')
    assert body.evaluate(cleaner)=='提醒：LLM / texta'
    body.press('Control+z')
    assert body.evaluate(cleaner)=='提醒：LLM / text'
    body.press('Control+z')
    expect(body.locator('.fx-ref')).to_have_count(0)
    body.press('Control+y')
    expect(body.locator('.fx-ref')).to_have_count(1)
    body.press('End')
    body.press('Shift+Enter')
    body.press_sequentially('B')
    if out: page.screenshot(path=str(out/'蓝色变量引用.png'),animations='disabled')
    body.blur()
    page.evaluate('QyStudio.flush()')
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.employees.find(p=>p.name==='提醒助手').graph.nodes.some(n=>n.data.template?.startsWith('提醒：{{#') && n.data.template.endsWith('#}}\\nB'))")
    click('删除节点')
    expect(studio.locator('.fx-node')).to_have_count(3)
    click('撤销')
    expect(studio.locator('.fx-node')).to_have_count(4)
    click('重做')
    expect(studio.locator('.fx-node')).to_have_count(3)
    click('在LLM之后插入节点')
    click('工具')
    studio.get_by_role('searchbox',name='查找节点').fill('表格体检')
    click('添加表格体检')
    expect(studio.get_by_label('使用能力')).to_have_value('csv-audit')
    expect(studio.locator('.fx-node')).to_have_count(4)
    click('撤销')
    expect(studio.locator('.fx-node')).to_have_count(3)
    page.evaluate('QyStudio.flush()')
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.enabledExtensions.includes('csv-audit')")
    page.reload()
    open_gallery()
    click('编辑提醒助手')
    expect(studio.locator('.fx-node')).to_have_count(3)
    click('返回我的工作流')
    page.evaluate('''() => { fixture.nextFile={name:'dify-workflow.yml',text:`app: {name: Dify 变量校验, mode: advanced-chat}
kind: app
workflow:
  environment_variables:
  - {id: api, name: connectorCredential, value_type: secret, value: ''}
  graph:
    nodes:
    - {id: s, position: {x: 20, y: 100}, data: {type: start, variables: []}}
    - {id: a, position: {x: 300, y: 100}, data: {type: answer, answer: '就绪'}}
    edges:
    - {id: edge, source: s, target: a}
`}; }''')
    click('导入')
    expect(studio.get_by_role('heading',name='Dify 变量校验')).to_be_visible()
    studio.locator('.fx-more > summary').click()
    click('工作流变量')
    credential=studio.get_by_label('初始值',exact=True)
    expect(credential).to_have_attribute('type','password')
    expect(credential).to_have_value('')
    expect(credential).to_be_disabled()
    studio.get_by_label('变量名',exact=True).fill('renamedCredential')
    click('保存变量')
    click('撤销')
    click('重做')
    for label in ('导出工作流','导出 Dify'):
        studio.locator('.fx-more > summary').click()
        click(label)
        assert page.evaluate('fixture.files.at(-1).text.includes("renamedCredential")')
        assert page.evaluate("""name => {
          const round=QyFlowVersions.importDraft(fixture.files.at(-1).text);
          return round.variableTypes.environmentVariables[name]==='secret' && round.environmentVariables[name]==='';
        }""",'renamedCredential')
    click('返回我的工作流')
    click('创建工作流')
    studio.get_by_label('名称',exact=True).fill('离线清单')
    studio.get_by_label('起始流程').select_option('extract')
    click('创建并编辑节点')
    click('预览')
    field=studio.get_by_label('试运行输入')
    if not field.count():
        field=studio.get_by_label('用户输入',exact=True)
    field.fill('明早十点演示；下午发出纪要')
    click('开始试跑')
    expect(studio.locator('.fx-result .fx-output').first).to_contain_text('明早十点演示')
    click('在按句整理之后插入节点')
    click('添加人工介入')
    click('＋ 添加表单字段')
    studio.get_by_label('显示名称').fill('核对数量')
    studio.get_by_label('字段类型').select_option('number')
    click('保存设置')
    click('预览')
    studio.get_by_label('用户输入',exact=True).fill('明早十点演示')
    click('开始试跑')
    review=studio.get_by_role('form',name='人工审核')
    expect(review.get_by_label('核对数量')).to_have_attribute('type','number')
    review.get_by_role('button',name='确认并继续').click()
    expect(review).to_be_visible()
    review.get_by_label('核对数量').fill('3')
    review.get_by_role('button',name='确认并继续').click()
    expect(studio.locator('.fx-result > strong')).to_have_text('运行结果')
    click('发布')
    expect(studio.locator('.fx-editor')).to_contain_text('检查通过')
    click('发布当前草稿')
    expect(studio.locator('.fx-editor')).to_contain_text('版本 1')
    studio.locator('.fx-more > summary').click()
    click('在对话中使用')
    expect(page.locator('#qy-prompt')).to_be_visible()
    expect(page.locator('.fx-studio-editing')).to_have_count(0)
    # An already published two-field task, independent of the chat model.
    page.evaluate("""async () => {
        await QyStudio.flush();await QyApp.flush();
        const ws=JSON.parse(localStorage.workspace),p={id:'handover',name:'值班交接',flowMode:'task',graph:{
          nodes:[{id:'s',data:{type:'start',title:'输入',variables:[{variable:'site',label:'站点',type:'text',required:true},{variable:'count',label:'人数',type:'number',required:true}]}},
                 {id:'format',data:{type:'template-transform',title:'汇总',template:'{{#s.site#}} / {{#s.count#}}'}},
                 {id:'out',data:{type:'end',title:'输出',outputs:[{variable:'result',value_selector:['format','text']}]}}],
          edges:[{id:'a',source:'s',target:'format'},{id:'b',source:'format',target:'out'}]}};
        QyFlowVersions.publish(p,ws.studio);ws.studio.employees.push(p);localStorage.workspace=JSON.stringify(ws);
    }""")
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.locator('#qy-rail').get_by_role('button',name='定时任务',exact=True).click()
    auto=page.locator('.at3-root')
    def plan_click(label):
        auto.get_by_role('button',name=label,exact=True).click()
    plan_click('手动新建')
    auto.get_by_label('自动化名称').fill('值班安排')
    auto.get_by_label('数字员工',exact=True).select_option('handover')
    auto.get_by_label('站点',exact=True).fill('浦东')
    auto.get_by_label('人数',exact=True).fill('3')
    page.clock.install()
    slot=page.evaluate("new Date(Date.now()+120000).toTimeString().slice(0,5)")
    auto.get_by_label('触发方式').select_option('daily')
    auto.get_by_label('执行时间').fill(slot)
    plan_click('保存计划')
    plan_click('编辑')
    expect(auto.get_by_label('站点',exact=True)).to_have_value('浦东')
    expect(auto.get_by_label('人数',exact=True)).to_have_value('3')
    auto.get_by_label('人数',exact=True).fill('4')
    page.evaluate('fixture.failWrites=true')
    plan_click('保存计划')
    expect(auto.get_by_role('alert')).to_contain_text('测试磁盘错误')
    page.evaluate('fixture.failWrites=false')
    plan_click('取消')
    plan_click('立即运行')
    expect(auto.locator('.at3-run-text').first).to_contain_text('浦东 / 3')
    page.clock.fast_forward(125000)
    page.evaluate("window.dispatchEvent(new Event('qy:clock'))")
    page.wait_for_function("""JSON.parse(localStorage.workspace).studio.automations.find(p=>p.name==='值班安排').runs
        .some(r=>r.origin==='schedule'&&r.status==='complete'&&r.text.includes('浦东 / 3'))""")
    assert not errors,errors
    browser.close()
    print('PASS editor, Dify import and redacted exports, typed review, publish, chat launch, saved task parameters, rollback, manual and scheduled runs')
