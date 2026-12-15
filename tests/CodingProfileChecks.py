"""Exercise coding and general through the real Pi and browser UI entry points."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


transport = NATIVE.replace("case 'ai.chat':", r"""
      case 'local.run':
        if(a.operation==='write'){
          f.files.push(a.parameters);
          return {path:'C:/fixture/'+a.parameters.path,name:a.parameters.path};
        }
        throw Error('Unexpected local operation');
      case 'automation.browser':
        if(a.operation==='preview'&&a.path==='resume.html')f.localPreviewRead=true;
        else if(a.operation!=='snapshot'||!f.localPreviewRead)throw Error('Unexpected preview');
        return {readOnly:true,title:'集成恢复验收',text:'可见正文',controls:[],visibleControls:[{kind:'field',name:'金额'}]};
      case 'automation.desktop':
        (f.desktopRequests??=[]).push(structuredClone(a));
        if(a.operation==='release')return {released:true};
        if(a.operation==='snapshot'&&a.window==='测试记事本')return {text:'测试窗口正文'};
        throw Error('Unexpected desktop request');
      case 'ai.chat':
        if(a.messages[0].content.startsWith('你是七曜的编程模式')){
          f.requests.push(structuredClone(a));
          const makeTool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
          const last=a.messages.at(-1);
          if(a.messages.findLast(m=>m.role==='user')?.content==='跨阶段验收：逐个生成文件，再核对。'){
            const previous=last.tool_call_id?Number(last.tool_call_id.split('-').at(-1)):0;
            if(previous===17){
              if(JSON.parse(last.content).path!=='C:/fixture/stage-16.md')throw Error('未复用阶段边界的写入回执');
              return {model:'fixture',text:'已自动继续并完成核对。'};
            }
            return makeTool('stage-'+(previous+1),'write_text_file',{path:'stage-'+Math.min(16,previous+1)+'.md',text:'已完成'});
          }
          if(last.role==='user'&&last.content==='请读测试记事本窗口。')
            return makeTool('desktop-read','desktop_snapshot',{window:'测试记事本'});
          if(last.tool_call_id==='desktop-read')return {model:'fixture',text:JSON.parse(last.content).text};
          if(last.role==='user'&&last.content==='请撤销桌面授权。')
            return makeTool('desktop-release','desktop_release',{});
          if(last.tool_call_id==='desktop-release')return {model:'fixture',text:JSON.parse(last.content).released?'已撤销授权。':'撤销失败。'};
          if(last.role==='user'&&last.content==='请把 notes.txt 写成「已更新」。')
            return makeTool('simple-write','write_text_file',{path:'notes.txt',text:'已更新'});
          if(last.tool_call_id==='simple-write')return {model:'fixture',text:'已更新 notes.txt。'};
          const recovery=a.messages.some(m=>m.role==='user'&&typeof m.content==='string'&&m.content.includes('集成恢复验收任务'));
          if(recovery){
            if(last.role==='user')return makeTool('resume-write','write_text_file',{path:'resume.html',text:'<h1>可见正文</h1>'});
            if(last.tool_call_id==='resume-write'){
              if(!sessionStorage.getItem('codingAutomationInterrupted')){
                sessionStorage.setItem('codingAutomationInterrupted','true');throw Error('模拟写入成功后断线');
              }
              return makeTool('resume-replay','write_text_file',{path:'./resume.html',text:'<h1>可见正文</h1>'});
            }
            if(last.tool_call_id==='resume-replay'){
              if(JSON.parse(last.content).path!=='C:/fixture/resume.html')throw Error('未复用先前的写入回执');
              return makeTool('resume-preview','browser_preview_html',{path:'resume.html'});
            }
            if(['resume-preview','resume-snapshot'].includes(last.tool_call_id)){
              const snapshot=JSON.parse(last.content),field=snapshot.visibleControls[0];
              if(snapshot.readOnly!==true||snapshot.controls.length||field.name!=='金额'||Object.hasOwn(field,'id'))
                throw Error('本机预览应只返回只读控件描述');
              if(last.tool_call_id==='resume-preview')return makeTool('resume-snapshot','browser_snapshot',{});
              return {model:'fixture',text:snapshot.text+'已核对。'};
            }
          }
          if(last.role==='user')return makeTool('skill','read_coding_skill',{name:'verification-before-completion'});
          if(last.tool_call_id==='skill'){
            const loaded=JSON.parse(last.content);
            if(loaded.version!=='7.0.2'||!loaded.guide.includes('Evidence before claims'))throw Error('Upstream skill missing');
            return makeTool('write','write_text_file',{path:'sum.js',text:'module.exports = (a, b) => a + b;'});
          }
          if(last.tool_call_id==='write')return {model:'fixture',text:'已写入 sum.js，等待运行测试。'};
        }
""")

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1250, 'height': 860}, locale='zh-CN')
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    profiles = page.get_by_role('group', name='工作模式')
    general = profiles.get_by_role('button', name='通用')
    coding = profiles.get_by_role('button', name='编程')
    prompt = page.locator('#qy-prompt')
    expect(general).to_have_attribute('aria-pressed', 'true')
    prompt.fill('这是通用模式的草稿')
    page.evaluate('QyApp.flush()')
    page.evaluate('fixture.failWrites=true')
    coding.click()
    expect(coding).to_have_attribute('aria-pressed', 'true')
    expect(page.get_by_role('heading', name='今天要开发什么？')).to_be_visible()
    expect(page.locator('#qy-task-access > button:visible')).to_have_count(2)
    expect(page.locator('#qy-window')).to_have_count(0)
    expect(prompt).to_have_value('')
    expect(page.locator('#qy-alert')).to_contain_text('模式偏好未保存')
    page.evaluate('fixture.failWrites=false')
    coding.click()
    page.wait_for_function("JSON.parse(localStorage.workspace).settings.workbenchMode==='coding'")
    expect(page.get_by_role('button', name='Superpowers', exact=True)).to_have_count(0)
    expect(page.get_by_role('button', name='选择项目文件夹', exact=True)).to_be_visible()
    expect(page.locator('#qy-folder')).to_be_visible()
    expect(page.locator('#qy-access')).to_be_hidden()
    prompt.fill('帮我实现 sum.js 的两数相加函数。')
    page.locator('#qy-send').click()
    expect(page.locator('#qy-feed article').last).to_contain_text('已写入 sum.js')
    expect(page.locator('#qy-task-access')).to_be_hidden()
    requests = page.evaluate('fixture.requests')
    assert len(requests) == 3
    initial = requests[0]
    assert initial['piTurn']
    system = initial['messages'][0]['content']
    tools = {tool['name']: tool for tool in initial['tools']}
    assert tools.keys() >= {'read_coding_skill', 'read_text_file', 'write_text_file'}
    description = tools['read_coding_skill']['description']
    assert 'undefined' not in description
    for name, guide in page.evaluate('QySuperpowers.skills').items():
        assert name + '（' in description
        assert guide not in system and guide not in description
    assert '这是通用模式的草稿' not in str(requests)
    assert page.evaluate('fixture.files[0].path') == 'sum.js'
    general.click()
    expect(prompt).to_have_value('这是通用模式的草稿')
    page.locator('#qy-send').click()
    expect(page.locator('#qy-feed article').last).to_contain_text('界面回归回复')
    request = page.evaluate('fixture.requests.at(-1)')
    assert 'Superpowers' not in request['messages'][0]['content']
    assert all(t['name'] != 'read_coding_skill' for t in request['tools'])
    coding.click()
    expect(page.locator('#qy-feed article').last).to_contain_text('已写入 sum.js')
    page.evaluate('QyApp.flush()')
    page.reload()
    expect(coding).to_have_attribute('aria-pressed', 'true')
    expect(page.locator('#qy-feed article').last).to_contain_text('已写入 sum.js')
    general.click()
    expect(page.locator('#qy-feed article').last).to_contain_text('界面回归回复')
    coding.click()
    prompt.fill('集成恢复验收任务，请创建并核对 resume.html。')
    page.locator('#qy-send').click()
    expect(page.get_by_text('未完成', exact=True)).to_be_visible()
    assert page.evaluate('fixture.files.map(file=>file.path)') == ['resume.html']
    page.evaluate('QyApp.flush()')
    page.reload()
    expect(coding).to_have_attribute('aria-pressed', 'true')
    page.locator('#qy-feed').get_by_role('button', name='继续任务', exact=True).click()
    expect(page.locator('#qy-feed article').last).to_contain_text('可见正文已核对。')
    assert page.evaluate('fixture.files.length') == 0
    available = {tool['name']: tool['description'] for tool in page.evaluate('fixture.requests[0].tools')}
    assert {'read_coding_skill','browser_preview_html','browser_open_url','desktop_snapshot','desktop_release','browser_close_session'} <= available.keys()
    for name in ('browser_preview_html','browser_snapshot'):
        assert '只读' in available[name] and 'readOnly' in available[name] and '不含' in available[name]
    for name in ('browser_click','browser_fill'):
        assert '已授权' in available[name] and 'HTTPS' in available[name]
    for ask, reply in (('请读测试记事本窗口。','测试窗口正文'), ('请撤销桌面授权。','已撤销授权。')):
        prompt.fill(ask)
        page.locator('#qy-send').click()
        expect(page.locator('#qy-feed article').last).to_contain_text(reply)
    desktop = page.evaluate('fixture.desktopRequests')
    assert [request['operation'] for request in desktop] == ['snapshot','release']
    assert desktop[0]['window'] == '测试记事本' and desktop[0]['chat'] == desktop[1]['chat']
    prompt.fill('跨阶段验收：逐个生成文件，再核对。')
    page.locator('#qy-send').click()
    last_reply=page.locator('#qy-feed article').last
    expect(last_reply).to_contain_text('已自动继续并完成核对。')
    expect(last_reply.get_by_role('button',name='继续任务',exact=True)).to_have_count(0)
    writes=page.evaluate("fixture.files.map(file=>file.path).filter(path=>path.startsWith('stage-'))")
    assert len(writes)==len(set(writes))==16
    request_count = page.evaluate('fixture.requests.length')
    prompt.fill('请把 notes.txt 写成「已更新」。')
    page.locator('#qy-send').click()
    expect(last_reply).to_contain_text('已更新 notes.txt。')
    simple_requests = page.evaluate('start=>fixture.requests.slice(start)', request_count)
    assert len(simple_requests) == 2
    tool_calls = [call['function']['name'] for message in simple_requests[-1]['messages']
                  for call in message.get('tool_calls', [])]
    assert tool_calls == ['write_text_file']
    assert not errors, errors
    browser.close()

print('PASS separate profiles, optional coding skills, direct small edits, checkpoint replay, and preview')
