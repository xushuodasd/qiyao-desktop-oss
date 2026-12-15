"""Check model selection, image input, and live expandable tool activity."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


root = Path(__file__).resolve().parents[1]
web = Path(os.environ.get('QIYAO_CHECK_WEB', str(root / 'web'))).resolve()
injected = NATIVE.replace("case 'ai.chat':", r"""
      case 'image.store':
        if(!a.dataUrl.startsWith('data:image/jpeg;base64,'))throw Error('image not normalized');
        f.picture=a.dataUrl;return {id:'a'.repeat(64)};
      case 'image.load':return {url:f.picture};
      case 'web.image.search':
        (f.imageSearches??=[]).push(a.query);
        return {provider:'Commons',results:[{sourceId:'File:Fixture.jpg',revision:'r1',title:'阿尔山示例'}]};
      case 'web.image.save':
        (f.imageSaves??=[]).push(a);
        return {path:'C:/测试/补图.jpg',name:'补图.jpg'};
      case 'web.search':
        await new Promise(resolve=>window.finishSearch=resolve);
        return {results:[]};
      case 'ai.chat':
        if(Array.isArray(a.messages.at(-1).content)){
          f.requests.push(structuredClone(a));
          return {...(f.visionReply||{text:'图片中是红色方块。'}),model:cfg.ai.model};
        }
""")

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1280,'height':850},locale='zh-CN')
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.add_init_script(injected)
    page.goto((web / 'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    rail = page.locator('#qy-rail')
    settings = page.locator('#qy-settings')
    rail.get_by_role('button',name='设置',exact=True).click()
    settings.get_by_role('button',name='模型',exact=True).click()

    def verify_frame(panel):
        page.wait_for_function('''panel => {
          const rect=panel.getBoundingClientRect(), style=getComputedStyle(panel);
          return innerWidth-rect.right>=8 && innerHeight-rect.bottom>=8 &&
            [style.borderTopLeftRadius,style.borderTopRightRadius,style.borderBottomRightRadius,
             style.borderBottomLeftRadius].every(value=>parseFloat(value)>0);
        }''', arg=panel.element_handle())

    def verify_flush(panel):
        page.wait_for_function('''panel => {
          const rect=panel.getBoundingClientRect(), style=getComputedStyle(panel);
          return rect.top<=1 && innerWidth-rect.right<=1 && innerHeight-rect.bottom<=1 &&
            parseFloat(style.borderTopLeftRadius)===0;
        }''', arg=panel.element_handle())

    verify_frame(settings.locator('.qs-surface'))

    def add_provider(name, model, vision):
        settings.get_by_role('button',name='＋ 添加模型',exact=True).click()
        settings.get_by_label('提供商名称').fill(name)
        settings.get_by_label('手动添加模型 ID').fill(model)
        settings.get_by_label('服务根地址').fill('http://localhost:1234/v1')
        if vision:
            settings.get_by_role('button',name='加入',exact=True).click()
            settings.get_by_label('支持图片输入').check()
        settings.get_by_role('button',name='保存',exact=True).click()
        expect(settings.locator('.qs-provider').filter(has_text=name)).to_be_visible()

    add_provider('本机文本','text-fixture',False)
    add_provider('视觉服务','vision-fixture',True)
    expect(settings.locator('.qs-provider').filter(has_text='本机文本')).to_contain_text('默认')
    settings.locator('.qs-provider').filter(has_text='视觉服务').get_by_role('button',name='设为默认').click()
    expect(settings.locator('.qs-provider').filter(has_text='视觉服务')).to_contain_text('默认')
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        out = Path(os.environ['QIYAO_CHECK_SHOTS'])
        out.mkdir(parents=True,exist_ok=True)

    settings.get_by_role('button',name='＋ 添加模型',exact=True).click()
    settings.get_by_label('供应商').select_option(label='视觉服务')
    settings.get_by_role('button',name='获取模型列表').click()
    expect(settings.get_by_text('找到 2 个模型',exact=False)).to_be_visible()
    settings.get_by_label('全选筛选结果').check()
    expect(settings.get_by_label('上下文窗口 · 2',exact=True)).to_have_value('16384')
    settings.get_by_label('上下文窗口 · 3',exact=True).fill('24576')
    settings.get_by_label('显示名称 · 3',exact=True).fill('图片分析')
    settings.get_by_label('实际请求模型 · 2',exact=True).fill('discard-this-id')
    settings.get_by_role('button',name='从列表选择模型 · 2',exact=True).click()
    settings.get_by_label('筛选模型').fill('不存在的模型')
    settings.get_by_label('筛选模型').press('Enter')
    expect(settings.get_by_text('没有匹配的模型。')).to_be_visible()
    settings.get_by_label('筛选模型').fill('text-from-catalog')
    settings.get_by_role('button',name='目录文本 · text-from-catalog',exact=True).click()
    expect(settings.get_by_label('实际请求模型 · 2',exact=True)).to_have_value('text-from-catalog')
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        page.screenshot(path=str(out/'添加模型.png'),animations='disabled')
    settings.get_by_role('button',name='保存',exact=True).click()
    expect(settings.locator('.qs-provider').filter(has_text='视觉服务')).to_contain_text('3 个模型')
    expect(settings.locator('.qs-provider').filter(has_text='视觉服务')).to_contain_text('24,576')
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        settings.screenshot(path=str(out/'模型提供商.png'),animations='disabled')
    settings.get_by_role('button',name='外观',exact=True).click()
    settings.get_by_role('button',name='七曜经典',exact=False).click()
    expect(page.locator('html')).to_have_attribute('data-theme','classic')
    page.evaluate('QyApp.flush()')
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    expect(page.locator('html')).to_have_attribute('data-theme','classic')
    rail.get_by_role('button',name='设置',exact=True).click()
    settings.get_by_role('button',name='外观',exact=True).click()
    settings.get_by_role('button',name='晨雾',exact=False).click()
    expect(page.locator('html')).to_have_attribute('data-theme','mist')
    settings.get_by_role('button',name='关闭设置').click()
    rail.get_by_role('button',name='助理',exact=True).click()
    switch=page.get_by_role('button',name='选择模型',exact=True)
    switch.press('ArrowDown')
    variants=page.get_by_role('listbox',name='选择模型',exact=True)
    expect(variants.get_by_text(' · 图片',exact=False)).to_have_count(0)
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        page.screenshot(path=str(out/'聊天模型菜单.png'),animations='disabled')
    variants.get_by_role('option',name='text-from-catalog',exact=True).click()
    expect(page.locator('#qy-model-name')).to_have_text('text-from-catalog')
    switch.click()
    variants.get_by_role('option',name='图片分析',exact=True).click()
    expect(switch).to_have_attribute('title','视觉服务 · vision-from-catalog')
    expect(page.locator('#qy-model-name')).to_have_text('图片分析')
    verify_flush(page.locator('#qy-layout'))
    desktop_viewport = page.viewport_size
    page.set_viewport_size({'width':440,'height':800})
    expect(page.locator('#qy-model-name')).to_be_visible()
    verify_flush(page.locator('#qy-layout'))
    page.set_viewport_size(desktop_viewport)
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        page.screenshot(path=str(out/'晨雾工作区.png'),animations='disabled')
    prompt = page.locator('#qy-prompt')
    def paste_image(name):
        page.evaluate("""async name => {
      const canvas=document.createElement('canvas');canvas.width=canvas.height=24;
      const ctx=canvas.getContext('2d');ctx.fillStyle='red';ctx.fillRect(0,0,24,24);
      const png=await new Promise(resolve=>canvas.toBlob(resolve));
      const clip=new DataTransfer();clip.items.add(new File([png],name,{type:'image/png'}));
      document.querySelector('#qy-prompt').dispatchEvent(new ClipboardEvent('paste',{clipboardData:clip,bubbles:true}));
    }""", name)
    paste_image('测试图.png')
    expect(page.locator('#qy-refs').get_by_role('button',name='查看图片 测试图.png')).to_be_visible()
    prompt.fill('截图里打开了什么网页？')
    page.locator('#qy-send').click()
    expect(page.locator('#qy-feed article').get_by_text('图片中是红色方块。')).to_be_visible()

    def verify_chat_width():
        page.wait_for_function("""() => {
          const bounds = selector => [...document.querySelectorAll(selector)].at(-1).getBoundingClientRect();
          const chat = bounds('#qy-chat'), composer = bounds('.qy-composer');
          const reply = bounds('#qy-feed article .qy-msg'), question = bounds('#qy-feed .qy-user');
          return Math.abs(reply.left-composer.left)<1 && Math.abs(question.right-composer.right)<1 &&
            composer.left-chat.left>=16 && composer.width>=Math.min(chat.width,1040)-66;
        }""")

    verify_chat_width()
    page.set_viewport_size({'width':440,'height':800})
    verify_chat_width()
    page.set_viewport_size(desktop_viewport)
    page.get_by_role('button',name='打开右侧面板',exact=True).click()
    page.wait_for_function("document.querySelector('#qy-layout').hasAttribute('data-preview-open') && !document.querySelector('#qy-layout').hasAttribute('data-preview-moving')")
    verify_chat_width()
    page.get_by_role('button',name='关闭右侧面板',exact=True).click()

    request = page.evaluate('fixture.requests.at(-1)')
    assert request['expectedModel'] == 'vision-from-catalog'
    assert request['messages'][-1]['content'][1] == {'type':'image','id':'a'*64}
    assert not request.get('piTurn')
    assert not page.evaluate("localStorage.workspace.includes('blob:')")
    page.evaluate("""() => {
      fixture.visionReply={text:'阿尔山所在图片位置为空。'};
      const tool=(id,name,args)=>({text:'',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
      fixture.answerAgent=args=>{
        const last=args.messages.at(-1);
        if(last.tool_call_id==='save-image')return {text:'已保存示例配图。'};
        if(last.tool_call_id==='search-image')return tool('save-image','download_web_image',{title:'File:Fixture.jpg',revision:'r1',path:'补图.jpg'});
        return tool('search-image','search_web_images',{query:'阿尔山'});
      };
    }""")
    paste_image('缺图截图.png')
    expect(page.locator('#qy-refs').get_by_role('button',name='查看图片 缺图截图.png')).to_be_visible()
    prompt.fill('补充好图片')
    page.locator('#qy-send').click()
    completed = page.locator('#qy-feed article').last
    expect(completed.get_by_text('已保存示例配图。')).to_be_visible()
    staged, tool_turn, *_ = page.evaluate('fixture.requests.slice(-4)')
    assert not staged.get('piTurn') and not staged.get('tools') and not staged['stream']
    assert staged['messages'][-1]['content'][1]['type'] == 'image'
    assert tool_turn['piTurn'] and '阿尔山所在图片位置为空' in tool_turn['messages'][-1]['content']
    assert any(tool['name'] == 'download_web_image' for tool in tool_turn['tools'])
    assert page.evaluate('fixture.imageSearches') == ['阿尔山']
    assert len(page.evaluate('fixture.imageSaves')) == 1
    completed.locator('.qy-activity > summary').click()
    expect(completed.get_by_text('已分析 1 张图片')).to_be_visible()
    expect(completed.get_by_text('保存配图和署名')).to_be_visible()

    page.evaluate("fixture.visionReply={text:'',finish:'tool_protocol_error'}")
    paste_image('异常响应截图.png')
    expect(page.locator('#qy-refs').get_by_role('button',name='查看图片 异常响应截图.png')).to_be_visible()
    prompt.fill('补充好图片')
    page.locator('#qy-send').click()
    incomplete = page.locator('#qy-feed article').last
    expect(incomplete.get_by_text('未完成',exact=True)).to_be_visible()
    expect(incomplete.get_by_text('模型服务返回了无法执行的工具调用，任务已暂停。')).to_be_visible()
    expect(incomplete.get_by_text('放回输入框',exact=True)).to_be_visible()
    assert len(page.evaluate('fixture.imageSaves')) == 1
    page.evaluate("""() => {
      fixture.answerAgent=args=>args.messages.at(-1).role==='tool'
        ? {text:'已完成检索。'}
        : {text:'',toolCalls:[{id:'search-1',function:{name:'web_search',arguments:JSON.stringify({query:'公开资料',kind:'web'})}}]};
    }""")
    prompt.fill('帮我联网查找公开资料')
    page.locator('#qy-send').click()
    live = page.locator('#qy-feed > .qy-transcript > .qy-activity')
    live_title = live.locator(':scope > summary')
    expect(live_title).to_have_text('搜索网页')
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        page.locator('#qy-chat').screenshot(path=str(out/'简洁执行状态.png'),animations='disabled')
    live_title.press('Enter')
    expect(live.locator('li').filter(has_text='搜索网页')).to_contain_text('进行中')
    expect(live.locator('.qy-activity-preview')).to_have_text('公开资料')
    live_step = live.locator('.qy-activity-step > summary')
    live_step.press('Enter')
    expect(live.locator('.qy-activity-evidence')).to_be_visible()
    if os.environ.get('QIYAO_CHECK_SHOTS'):
        page.locator('#qy-chat').screenshot(path=str(out/'实时执行过程.png'),animations='disabled')
    page.evaluate('finishSearch()')
    done = page.locator('#qy-feed article').last
    expect(done.get_by_text('已完成检索。')).to_be_visible()
    expect(done.locator('.qy-activity > summary')).to_contain_text('用时')
    expect(done.locator('.qy-activity li').filter(has_text='搜索网页')).to_have_attribute('data-status','done')
    expect(done.locator('.qy-activity li').filter(has_text='搜索网页')).not_to_contain_text('已完成')
    expect(done.locator('.qy-activity-step > summary')).to_be_focused()
    expect(done.locator('.qy-activity-evidence')).to_be_visible()
    page.evaluate('QyApp.flush()')
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    rail.get_by_role('button',name='助理',exact=True).click()
    expect(page.locator('#qy-feed').get_by_role('button',name='查看图片 测试图.png')).to_be_visible()
    saved = page.locator('#qy-feed article').last.locator('.qy-activity')
    expect(saved.locator(':scope > summary')).to_contain_text('用时')
    saved.locator(':scope > summary').click()
    expect(saved.locator('li').filter(has_text='搜索网页')).to_have_attribute('data-status','done')
    rail.get_by_role('button',name='设置',exact=True).click()
    settings.get_by_role('button',name='模型',exact=True).click()
    settings.get_by_role('button',name='编辑 视觉服务',exact=True).click()
    settings.get_by_label('实际请求模型 · 3',exact=True).fill('visual-renamed')
    settings.get_by_role('button',name='保存',exact=True).click()
    settings.get_by_role('button',name='关闭设置').click()
    expect(page.locator('#qy-model-name')).to_have_text('图片分析')
    expect(switch).to_have_attribute('title','视觉服务 · visual-renamed')
    page.evaluate("""() => {
      const items=[];
      QyChatActivity.tool(items,{type:'tool_execution_start',toolCallId:'custom-1',
        toolName:'custom_fixture_tool',args:{path:'docs/notes.md'}});
      const activity=QyChatActivity.view(items);
      activity.id='fixture-custom-activity';
      document.getElementById('qy-feed').append(activity);
    }""")
    unknown = page.locator('#fixture-custom-activity')
    expect(unknown.locator(':scope > summary')).to_have_text('调用工具')
    unknown.locator(':scope > summary').press('Enter')
    expect(unknown.locator('.qy-activity-preview')).to_have_text('docs/notes.md')
    unknown.locator('.qy-activity-step > summary').press('Enter')
    expect(unknown.locator('.qy-activity-evidence')).to_contain_text('custom_fixture_tool')
    expect(unknown.locator('.qy-activity-evidence')).to_contain_text('docs/notes.md')

    command = 'Get-Content -LiteralPath ' + '/'.join(['nested-folder'] * 6) + '/README.md'
    page.evaluate("""command => {
      const activity = [
        {kind:'phase',label:'模型正在生成工具参数…',status:'done'},
        {kind:'tool',label:'查看目录',detail:'src',status:'done'},
        {kind:'phase',label:'模型正在分析…',status:'done'},
        {kind:'tool',label:'运行本机命令',detail:command,exitCode:7,status:'failed'},
        {kind:'node',label:'确认范围',status:'waiting'},
        {kind:'phase',label:'正在生成回复…',status:'cancelled'}
      ];
      const view=QyChatActivity.view(activity);
      view.id='fixture-legacy-activity';
      document.querySelector('#qy-feed article').lastElementChild.after(view);
    }""", command)
    legacy = page.locator('#fixture-legacy-activity')
    expect(legacy.locator(':scope > summary')).to_contain_text('执行过程 · 4 步')
    expect(legacy.locator(':scope > summary')).to_contain_text('失败')
    expect(legacy.locator(':scope > summary')).not_to_contain_text('用时')
    legacy.locator(':scope > summary').press('Enter')
    expect(legacy.locator('li')).to_have_count(4)
    expect(legacy).to_contain_text('等待确认')
    expect(legacy).to_contain_text('已停止')
    assert '模型正在生成工具参数' not in legacy.inner_text()
    page.set_viewport_size({'width':450,'height':800})
    assert legacy.get_by_text('查看目录',exact=True).evaluate('node=>node.scrollWidth===node.clientWidth')
    assert legacy.get_by_text('src',exact=True).first.evaluate('node=>node.scrollWidth===node.clientWidth')
    failed = legacy.locator('li[data-status=failed]')
    assert failed.locator('.qy-activity-preview').evaluate('node=>node.scrollWidth>node.clientWidth')
    failed.locator('summary').press('Enter')
    expect(failed.locator('.qy-activity-evidence')).to_contain_text(command)
    expect(failed.locator('.qy-activity-evidence')).to_contain_text('退出码 7')
    assert legacy.evaluate("node=>node.scrollWidth===node.clientWidth")
    assert not errors, errors
    browser.close()

print('PASS model providers, image attachment and transport, live activity expansion and completion')
