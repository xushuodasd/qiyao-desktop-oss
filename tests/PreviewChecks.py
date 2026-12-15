"""Exercise the shared chat/preview layout and safe file and URL handoffs."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


native = NATIVE.replace("case 'workspace.load': return ws;", r"""
      case 'preview.layout': (f.layouts??=[]).push(a);return true;
      case 'preview.history': (f.history??=[]).push(a);return true;
      case 'preview.closeWeb': return true;
      case 'preview.release': return true;
      case 'preview.pickFile': return f.previewFile;
      case 'preview.taskFile': (f.openedFiles??=[]).push(a);return f.previewFile;
      case 'preview.listFiles': return {path:a.path==='.'?'C:\\Fixture':'C:\\Fixture\\'+a.path,
        entries:a.path==='.'?[{name:'报告',directory:true}]:[{name:'核对稿.md',directory:false}]};
      case 'preview.command': f.command=a.command;return {stdout:'右侧命令输出',exitCode:0};
      case 'workspace.load': return ws;
""").replace("case 'local.status':return ", r"""case 'local.status':
        if(a.chat==='files-preview')return {root:'C:\\Fixture',mode:'review',version:'v1'};
        return """)

with sync_playwright() as p:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    browser = p.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1450,'height':900},locale='zh-CN')
    errors=[]
    page.on('pageerror',lambda error:errors.append(str(error)))
    page.add_init_script(native)
    page.goto((Path(__file__).resolve().parents[1]/'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.get_by_role('button',name='打开右侧面板',exact=True).click()
    panel=page.get_by_role('region',name='右侧预览')
    expect(panel).to_be_visible()
    expect(panel.get_by_role('tab',name='新标签页')).to_be_visible()
    expect(panel.get_by_role('button',name='查看变更')).to_be_visible()
    fixture={'kind':'markdown','name':'核对稿.md','body':{'text':'# 会议记录\n\n|事项|状态|\n|---|---|\n|任务|完成|\n\n[资料](https://www.iana.org/help/example-domains)\n\n<script>alert(1)</script>'}}
    page.evaluate('(file)=>fixture.previewFile=file',fixture)
    panel.get_by_role('button',name='查看文件夹',exact=True).click()
    panel.get_by_role('button',name='报告',exact=True).click()
    panel.get_by_role('button',name='核对稿.md',exact=True).click()
    assert page.evaluate(r"fixture.openedFiles.at(-1).path==='C:\\Fixture\\报告\\核对稿.md'&&fixture.openedFiles.at(-1).scoped")
    expect(panel.get_by_role('heading',name='会议记录')).to_be_visible()
    expect(panel.get_by_role('table')).to_contain_text('完成')
    expect(panel.get_by_text('<script>alert(1)</script>',exact=True)).to_be_visible()
    panel.get_by_role('button',name='资料',exact=True).click()
    expect(panel.get_by_role('textbox',name='网址')).to_have_value('https://www.iana.org/help/example-domains')
    page.wait_for_function("fixture.layouts.at(-1).mode==='web'&&fixture.layouts.at(-1).width>300")
    page.evaluate("""() => {
      const current=fixture.layouts.at(-1);
      dispatchEvent(new CustomEvent('qy:preview-state',{detail:{id:current.id,navigation:current.navigation,
        url:'https://www.iana.org/help/example-domains',title:'IANA 示例域名',back:true}}));
    }""")
    expect(panel.get_by_role('tab',name='IANA 示例域名')).to_be_visible()
    panel.get_by_role('button',name='返回',exact=True).click()
    assert page.evaluate("fixture.history.at(-1).action")=='back'
    page.locator('#qy-prompt').fill('对话与预览并排')
    expect(page.locator('#qy-prompt')).to_have_value('对话与预览并排')
    panel.get_by_role('tab',name='核对稿.md').click()
    page.wait_for_function("fixture.layouts.at(-1).mode==='hidden'")
    expect(panel.get_by_role('heading',name='会议记录')).to_be_visible()
    panel.get_by_role('tab',name='IANA 示例域名').click()
    page.wait_for_function("fixture.layouts.at(-1).mode==='web'")
    initial_tab=page.evaluate('fixture.layouts.at(-1).id')
    panel.get_by_role('button',name='新建预览标签').click()
    panel.get_by_role('button',name='打开浏览器',exact=True).click()
    address=panel.get_by_role('textbox',name='网址')
    address.fill('https://example.com');address.press('Enter')
    page.wait_for_function("id=>fixture.layouts.at(-1).mode==='web'&&fixture.layouts.at(-1).id!==id",arg=initial_tab)
    panel.get_by_role('tab',name='IANA 示例域名').click()
    page.wait_for_function("id=>fixture.layouts.at(-1).id===id",arg=initial_tab)
    previous_width=page.evaluate('fixture.layouts.at(-1).width')
    page.set_viewport_size({'width':1200,'height':800})
    page.wait_for_function('width=>fixture.layouts.at(-1).width<width',arg=previous_width)
    panel.get_by_role('tab',name='新标签页').click()
    panel.get_by_role('button',name='打开终端',exact=True).click()
    panel.get_by_role('textbox',name='PowerShell 命令').fill("Write-Output '右侧命令输出'")
    panel.get_by_role('button',name='运行',exact=True).click()
    expect(panel.get_by_role('log')).to_contain_text('退出代码 0')
    page.keyboard.press('Control+Shift+B')
    expect(panel).not_to_be_visible()
    page.keyboard.press('Control+Shift+B')
    expect(panel.get_by_role('tab',name='PowerShell 命令')).to_be_visible()

    page.add_init_script("Object.defineProperty(navigator,'clipboard',{value:{writeText:async path=>{fixture.copiedPath=path}}});")
    page.evaluate(r"""async()=>{
      const chat='files-preview',at=new Date().toISOString(),root='C:\\Fixture\\';
      const localFiles=['parse_check.html','js_probe.html','run.bat','README.md','invoice_flow.py'].map(name=>({
        path:root+name,name,change:'created'}));
      localFiles.unshift({path:root+'old.bat',name:'old.bat',change:'created'});
      localFiles[3].previousPath=root+'old.bat';
      await qy.call('workspace.update',{section:'threads',value:[{id:chat,title:'发票识别工作流',updatedAt:at,draft:'',refs:[],
        mode:{kind:'agent',name:'七曜助理'},messages:[{id:'files-message',role:'assistant',at,
          status:'incomplete',content:'识别流程和说明已写入，正在核对校验样例。',localFiles}]}]});
    }""")
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.locator('#qy-rail').get_by_role('button',name='助理',exact=True).click()
    files=page.get_by_role('region',name='本轮文件（5）')
    expect(files.get_by_role('button',name='打开 invoice_flow.py',exact=True)).to_be_visible()
    expect(files.get_by_role('button',name='打开 README.md',exact=True)).to_be_visible()
    expect(files.get_by_role('button',name='打开 parse_check.html',exact=True)).to_be_hidden()
    expect(files.get_by_text('old.bat',exact=True)).to_have_count(0)
    expect(files.get_by_role('button',name='复制绝对路径',exact=True)).to_be_hidden()
    page.evaluate("fixture.previewFile={kind:'markdown',name:'README.md',body:{text:'# 发票识别工作流\\n\\n导入发票并核对字段，再导出汇总。'}}")
    readme=files.get_by_role('button',name='打开 README.md',exact=True)
    readme.click()
    expect(readme).to_have_attribute('aria-current','true')
    expect(panel.get_by_role('heading',name='发票识别工作流')).to_be_visible()
    if os.environ.get('QIYAO_CHAT_FILES_SHOTS'):
        out=Path(os.environ['QIYAO_CHAT_FILES_SHOTS'])
        out.mkdir(parents=True,exist_ok=True)
        page.mouse.move(0,0)
        page.screenshot(path=str(out/'七曜-本轮文件.png'),animations='disabled')
    files.get_by_text('另外 3 个文件',exact=True).click()
    files.get_by_role('button',name='parse_check.html 的更多操作',exact=True).click()
    menu=files.get_by_role('group',name='parse_check.html 的文件操作')
    expect(menu.get_by_role('button',name='复制相对路径',exact=True)).to_be_visible()
    menu.get_by_role('button',name='复制相对路径',exact=True).click()
    expect(files.get_by_role('status')).to_have_text('路径已复制。')
    assert page.evaluate('fixture.copiedPath')=='parse_check.html'
    page.evaluate("fixture.previewFile={id:'local-html',kind:'native',name:'parse_check.html',interactiveHtml:true}")
    files.get_by_role('button',name='打开 parse_check.html',exact=True).click()
    expect(panel.get_by_role('tab',name='parse_check.html')).to_have_attribute('aria-selected','true')
    page.wait_for_function("fixture.layouts.at(-1).mode==='native'&&fixture.layouts.at(-1).id==='local-html'")
    expect(panel.locator('.qp-browserbar')).to_have_count(0)
    page.evaluate("""dispatchEvent(new CustomEvent('qy:preview-file-state',{
      detail:{id:'local-html',title:'可交互的本地页面',ready:true}
    }))""")
    expect(panel.locator('.qp-native')).to_have_attribute('data-title','可交互的本地页面')
    panel.get_by_role('tab',name='README.md').click()
    panel.get_by_role('tab',name='parse_check.html').click()
    expect(panel.locator('.qp-native')).to_have_attribute('data-ready','')

    page.evaluate("fixture.previewFile={kind:'text',name:'run.bat',body:{text:'@echo off'}}")
    run=files.get_by_role('button',name='打开 run.bat',exact=True)
    run.press('Enter')
    expect(run).to_have_attribute('aria-current','true')
    expect(files.get_by_text('收起 3 个文件',exact=True)).to_be_visible()
    expect(panel.get_by_text('@echo off',exact=True)).to_be_visible()
    page.get_by_role('button',name='关闭右侧面板',exact=True).click()
    expect(run).not_to_have_attribute('aria-current','true')
    page.set_viewport_size({'width':390,'height':780})
    assert files.evaluate('element=>element.scrollWidth<=element.clientWidth+1')

    assert not errors,errors
    browser.close()

print('PASS preview tabs, Markdown/CSV safety, split layout, browser actions and native-surface cleanup')
