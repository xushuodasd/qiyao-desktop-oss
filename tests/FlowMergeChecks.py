"""Exercise reverse canvas wires, container publication and batch review in the editor."""
import os
import sys
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from AppUiChecks import NATIVE


FIXTURE = """(() => {
  const n=(id,type,x,y,data={})=>({id,position:{x,y},data:{type,...data}});
  const e=(source,target)=>({id:source+'-'+target,source,target,sourceHandle:'source',targetHandle:'target'});
  const batch={id:'batch-review',name:'批量审核样例',flowMode:'task',graph:{nodes:[
    n('s','start',425,105,{title:'批量输入',variables:[{variable:'item',label:'待办',type:'text-input',required:true},
      {variable:'team',label:'团队',type:'text',required:true},{variable:'file',label:'附件',type:'file',required:false}]}),
    n('t','template-transform',50,105,{title:'生成标题',template:'{{#s.team#}} / {{#s.item#}}'}),
    n('r','human-input',350,245,{title:'核对',fields:[],actions:[{id:'source',title:'确认本行'}]}),
    n('o','end',640,245,{title:'输出',outputs:[{variable:'result',value_selector:['r','text']}]}),
    n('aside','template-transform',240,24,{title:'相邻节点'})
  ],edges:[e('s','t'),e('t','r'),e('r','o')]}};
  if(!localStorage.workspace)localStorage.workspace=JSON.stringify({threads:[],documents:[],settings:{},studio:{automations:[],employees:[batch]}});
  window.containerDraft={name:'发布容器',flowMode:'task',graph:{nodes:[
    n('start','start',0,0,{variables:[{variable:'rows',type:'array'}]}),
    n('each','iteration',200,0,{iterator_selector:['start','rows'],graph:{nodes:[
      n('entry','iteration-start',0,0),n('line','template-transform',200,0,{template:'{{#each.item#}}'})
    ],edges:[e('entry','line')]}}),
    n('again','loop',400,0,{loop_count:2,loop_variables:[{variable:'quality',value:'通过'}],graph:{nodes:[
      n('begin','loop-start',0,0),n('inspect','template-transform',200,0,{template:'{{#each.output.0#}}'})
    ],edges:[e('begin','inspect')]}}),
    n('done','end',600,0,{outputs:[
      {variable:'items',value_selector:['each','output']},
      {variable:'rounds',value_selector:['again','rounds']},
      {variable:'reason',value_selector:['again','reason']},
      {variable:'quality',value_selector:['again','quality']}
    ]})
  ],edges:[e('start','each'),e('each','again'),e('again','done')]}};
})();"""


with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1440, 'height': 900})
    page.set_default_timeout(5000)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.add_init_script(FIXTURE + '\n' + NATIVE)
    web = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / 'web'
    page.goto((web / 'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    studio = page.locator('.fx-studio')
    page.locator('#qy-rail').get_by_role('button', name='扩展中心', exact=True).click()
    for name in ('工作流', '编辑批量审核样例'):
        page.get_by_role('button', name=name, exact=True).click()

    wire = studio.locator('.fx-wire').first
    assert not any(command in wire.get_attribute('d').split() for command in ('L','H','V','Q')), 'Reverse wire has orthogonal segments'
    assert wire.evaluate('wire => {\n'
        ' const length=wire.getTotalLength();\n'
        ' for(let offset=2;offset<length-2;offset+=2){\n'
        '   const {x,y}=wire.getPointAtLength(offset);\n'
        '   if(y>106&&y<176&&((x>51&&x<265)||(x>426&&x<640)))return false;\n'
        '   if(y>24&&y<96&&x>240&&x<456)return false;\n'
        ' } return true;\n'
        '}'), 'Same-row reverse connection crosses a node card'
    insert = studio.get_by_role('button', name='在批量输入之后插入节点', exact=True)
    anchor = insert.evaluate("""button => {
      const wire=button.closest('.fx-scene').querySelector('.fx-wire');
      const x=parseFloat(button.style.left),y=parseFloat(button.style.top);
      let distance=Infinity;
      for(let i=0,length=wire.getTotalLength();i<=length;i++){
        const pt=wire.getPointAtLength(i);
        distance=Math.min(distance,Math.hypot(pt.x-x,pt.y-y));
      }
      return distance;
    }""")
    assert anchor<1, 'Insert button is off the wire'
    insert.click()
    picker = studio.get_by_role('searchbox', name='查找节点')
    expect(picker).to_be_visible()
    picker.press('Escape')
    studio.get_by_role('button', name='预览', exact=True).click()
    assert not errors, errors
    assert studio.get_by_label('团队', exact=True).count() == 1, studio.locator('.fx-editor').all_inner_texts()

    studio.get_by_label('团队', exact=True).fill('产品组')
    page.evaluate('''() => {
      const run=window.runStudioEmployee;
      window.completedUpstream=[];
      window.runStudioEmployee=(workflow,text,options)=>run(workflow,text,{
        ...options,onEvent:event=>{
          if(event.nodeId==='t'&&event.status==='success')completedUpstream.push(text);
          options.onEvent?.(event);
        }
      });
    }''')
    studio.get_by_text('批量试跑', exact=True).click()
    studio.get_by_label('批量试跑', exact=True).fill('首项\n\n次项')
    studio.get_by_role('button', name='开始试跑', exact=True).click()
    expect(studio.get_by_text('等待确认 · 首项', exact=True)).to_be_visible()
    expect(studio.get_by_text('等待确认 · 次项', exact=True)).to_be_visible()
    first = studio.get_by_role('form', name='审核批量输入 首项')
    first.get_by_role('button', name='确认本行', exact=True).click()
    expect(studio.get_by_text('成功 · 首项', exact=True)).to_be_visible()
    expect(studio.get_by_text('产品组 / 首项', exact=True)).to_be_visible()
    expect(studio.get_by_text('等待确认 · 次项', exact=True)).to_be_visible()
    assert page.evaluate('completedUpstream') == ['首项', '次项']
    second = studio.get_by_role('form', name='审核批量输入 次项')
    second.get_by_role('button', name='停止流程', exact=True).click()
    expect(studio.get_by_text('已停止 · 次项', exact=True)).to_be_visible()

    studio.get_by_label('批量试跑', exact=True).fill('仅此一行')
    studio.get_by_label('附件', exact=True).set_input_files({'name': 'note.txt', 'mimeType': 'text/plain', 'buffer': b'sample'})
    page.evaluate('''() => {
      const nodes=window.QyFlowNodes;
      window.previewFileReads=[];
      window.QyFlowNodes={...nodes,readInputFile:file=>new Promise(resolve=>{
        previewFileReads.push(async()=>resolve(await nodes.readInputFile(file)));
      })};
      const form=document.querySelector('.fx-editor > .fx-form');
      form.requestSubmit();
      form.requestSubmit();
    }''')
    assert page.evaluate('previewFileReads.length') == 1
    page.evaluate('previewFileReads[0]()')
    expect(studio.get_by_text('等待确认 · 仅此一行', exact=True)).to_be_visible()
    assert page.evaluate('completedUpstream') == ['首项', '次项', '仅此一行']

    checked = page.evaluate("""async () => {
      const state={enabledExtensions:[]}, draft=window.containerDraft;
      const problems=QyFlowVersions.issues(draft,state);
      const published=QyFlowVersions.publish(draft,state);
      const result=await runStudioEmployee(published.snapshot,'',{inputs:{rows:['事项']}});
      return {problems, blocked:result.blocked, outputs:result.outputs};
    }""")
    assert checked == {'problems': [], 'blocked': False,
                       'outputs': {'items': ['事项'], 'rounds': 2, 'reason': '达到次数上限', 'quality': '通过'}}, checked

    # Complete a diamond graph entirely through the canvas, then reload and run it.
    click = lambda name: studio.get_by_role('button', name=name, exact=True).click()
    click('返回我的工作流')
    page.evaluate("""() => {
      const n=(id,type,x,y,data)=>({id,position:{x,y},data:{type,...data}});
      const graph={nodes:[
        n('start','start',40,230,{title:'接收材料',variables:[{variable:'query',label:'材料',type:'text',required:true}]}),
        n('facts','template-transform',336,90,{title:'摘要',template:'摘要：{{#start.query#}}'}),
        n('risks','template-transform',336,350,{title:'风险',template:'风险：暂无'}),
        n('join','template-transform',632,230,{title:'汇总',template:'{{#facts.text#}} / {{#risks.text#}}'}),
        n('end','end',520,480,{title:'输出',outputs:[{variable:'result',value_selector:['join','text']}]})
      ],edges:[
        {id:'start-facts',source:'start',target:'facts'},
        {id:'facts-join',source:'facts',target:'join'},
        {id:'join-end',source:'join',target:'end'}
      ]};
      fixture.nextFile={name:'diamond.json',text:QyFlowVersions.exportDraft({name:'双分支汇总',flowMode:'task',graph})};
    }""")
    click('导入')
    click('适应画布')
    canvas=studio.locator('.fx-viewport')
    def draw_link(source, target):
        a,b=(canvas.locator(selector).bounding_box() for selector in
             (f'.fx-socket[data-node="{source}"]',f'.fx-inlet[data-node="{target}"]'))
        page.mouse.move(a['x']+a['width']/2,a['y']+a['height']/2)
        page.mouse.down()
        page.mouse.move(b['x']+b['width']/2,b['y']+b['height']/2,steps=8)
        expect(canvas.locator(f'.fx-inlet[data-node="{target}"]')).to_have_attribute('data-receiving','true')
        page.mouse.up()
    draw_link('start','risks')
    draw_link('risks','join')
    expect(canvas.locator('.fx-wire')).to_have_count(5)
    page.evaluate('QyStudio.flush()')
    page.reload()
    page.locator('#qy-rail').get_by_role('button',name='扩展中心',exact=True).click()
    page.get_by_role('button',name='工作流',exact=True).click()
    click('编辑双分支汇总')
    expect(canvas.locator('.fx-wire')).to_have_count(5)
    reverse=canvas.locator('.fx-link[data-edge="join-end"] .fx-wire')
    assert reverse.evaluate("""wire => {
      const rects=[...wire.closest('.fx-scene').querySelectorAll('.fx-node')].map(node=>({
        x:parseFloat(node.style.left),y:parseFloat(node.style.top),width:node.offsetWidth,height:node.offsetHeight
      }));
      for(let i=2,length=wire.getTotalLength();i<length-2;i+=2){
        const {x,y}=wire.getPointAtLength(i);
        if(rects.some(r=>x>r.x&&x<r.x+r.width&&y>r.y&&y<r.y+r.height))return false;
      }
      return !/[LHVQ]/.test(wire.getAttribute('d'));
    }"""), 'Reverse curve across rows crosses a node or contains a corner'
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        canvas.screenshot(path=str(Path(os.environ['QIYAO_CHECK_SHOTS'])/'工作流曲线.png'),animations='disabled')
    click('编辑节点 汇总')
    expect(studio.get_by_role('heading',name='上游节点')).to_be_visible()
    expect(studio.get_by_role('button',name='摘要',exact=True)).to_be_visible()
    expect(studio.get_by_role('button',name='风险',exact=True)).to_be_visible()
    click('预览')
    studio.get_by_label('材料',exact=True).fill('试点完成')
    click('开始试跑')
    expect(studio.locator('.fx-result')).to_contain_text('摘要：试点完成 / 风险：暂无')
    browser.close()
print('PASS: reverse wires, iteration and loop publication, independent batch review, and a saved diamond graph')
