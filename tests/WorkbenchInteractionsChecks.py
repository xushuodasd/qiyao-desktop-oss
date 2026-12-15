"""Test recovered sidebar, scroll rail, settings, and right-panel interactions."""
import json
import os
import sys
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


web = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / 'web'
fixture = {
    'threads': [{'id': 'scroll-test', 'title': '滚动验收对话', 'mode': {'kind': 'chat', 'name': '通用对话'},
                 'messages': [{'id': str(i), 'role': 'user' if i % 2 == 0 else 'assistant',
                               'content': f'第 {i + 1} 条消息\n' + '用于验证对话滚动位置。' * 12}
                              for i in range(30)]}],
    'documents': [], 'studio': {}, 'settings': {}
}
settings = {'ai': {'baseUrl': 'https://example.com/v1', 'model': 'fixture', 'hasKey': True},
            'activeProviderId': 'test',
            'modelProviders': [{'id': 'test', 'name': '验收模型', 'models': [{'id': 'fixture'}]}]}
transport = NATIVE.replace("case 'workspace.load':", "case 'preview.layout': return true; case 'workspace.load':", 1)
initial = (f'localStorage.workspace={json.dumps(json.dumps(fixture))};'
           f'localStorage.config={json.dumps(json.dumps(settings))};' + transport)

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1380, 'height': 850}, locale='zh-CN')
    page.set_default_timeout(6000)
    page.add_init_script(initial)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto((web / 'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    modes = page.get_by_role('group', name='工作模式')
    expect(modes).to_have_attribute('data-active', 'general')
    assert page.locator('#qy-new').bounding_box()['height'] <= 34
    modes.get_by_role('button', name='编程').click()
    expect(modes).to_have_attribute('data-active', 'coding')
    expect(page.get_by_role('button', name='滚动验收对话', exact=True)).to_have_count(0)
    modes.get_by_role('button', name='通用').click()
    page.get_by_role('button', name='滚动验收对话', exact=True).click()

    rail = page.get_by_role('scrollbar', name='对话滚动位置')
    expect(rail).to_be_visible()
    rail.focus()
    rail.press('Home')
    expect(rail).to_have_attribute('aria-valuenow', '0')
    rail.press('PageDown')
    expect(rail).not_to_have_attribute('aria-valuenow', '0')
    rail.press('End')
    expect(rail).to_have_attribute('aria-valuenow', '100')
    rect = rail.bounding_box()
    page.mouse.move(rect['x'] + 10, rect['y'] + 10)
    page.mouse.down()
    page.mouse.move(rect['x'] + 10, rect['y'] + 50, steps=3)
    page.mouse.up()
    expect(rail).not_to_have_attribute('aria-valuenow', '100')
    assert rail.evaluate("rail=>parseFloat(rail.style.getPropertyValue('--qy-highlight-start')) % 8===0")

    model = page.get_by_role('button', name='选择模型')
    model.click()
    assert model.evaluate("b=>getComputedStyle(b).outlineStyle==='none' && getComputedStyle(b.parentElement).outlineStyle==='none'")
    page.keyboard.press('Escape')
    page.keyboard.press('Tab')
    model.focus()
    assert model.evaluate("b=>getComputedStyle(b).outlineStyle==='solid'")

    layout = page.locator('#qy-layout')
    panel = page.get_by_role('region', name='右侧预览')
    open_panel = page.get_by_role('button', name='打开右侧面板', exact=True)
    close_panel = page.get_by_role('button', name='关闭右侧面板', exact=True)
    animated = open_panel.evaluate('''async button => {
      const layout=document.querySelector('#qy-layout');
      getComputedStyle(layout).getPropertyValue('--qp-reveal');
      button.click();
      await new Promise(done=>requestAnimationFrame(()=>requestAnimationFrame(done)));
      return layout.getAnimations().some(animation=>animation.transitionProperty==='--qp-reveal');
    }''')
    assert animated, 'Right preview never started its opening transition'
    expect(layout).to_have_attribute('data-preview-open', '')
    expect(layout).not_to_have_attribute('data-preview-moving', '')
    expect(panel.get_by_role('button', name='扩大侧栏')).to_be_visible()
    expect(panel.get_by_role('button', name='关闭侧栏')).to_have_count(0)
    assert close_panel.bounding_box()['x'] > panel.get_by_role('button', name='扩大侧栏').bounding_box()['x']
    close_panel.click()
    expect(panel).to_be_hidden()
    expect(open_panel).to_be_visible()
    page.emulate_media(reduced_motion='reduce')
    page.keyboard.press('Control+Shift+B')
    expect(panel).to_be_visible()
    expect(layout).not_to_have_attribute('data-preview-moving', '')
    page.keyboard.press('Control+Shift+B')
    expect(panel).to_be_hidden()

    # Editor notifications may repeat while a tab is dirty; chat interaction state must survive.
    assert page.evaluate("""() => {
      QyPreview.openFile('scroll-test',{id:'mock-office',kind:'native',name:'样例.docx',officeFormat:'docx'});
      function markDirty(){dispatchEvent(new CustomEvent('qy:office-state',{detail:{id:'mock-office',dirty:true}}));}
      markDirty();
      const transcript=document.querySelector('.qy-transcript');
      markDirty();
      return transcript===document.querySelector('.qy-transcript');
    }""")
    page.keyboard.press('Control+Shift+B')
    expect(panel).to_be_hidden()

    page.get_by_role('button', name='设置', exact=True).click()
    dialog = page.locator('#qy-settings')
    expect(dialog.get_by_role('heading', name='常用设置')).to_be_visible()
    dialog.get_by_role('button', name='本机数据 数据目录、备份与恢复').click()
    expect(dialog.get_by_role('heading', name='资料库文件夹')).to_be_visible()
    expect(dialog.get_by_role('button', name='导出备份')).to_be_visible()
    dialog.get_by_role('button', name='上下文', exact=True).click()
    dialog.get_by_role('button', name='查看权限').click()
    expect(page.get_by_role('menu', name='文件访问选项')).to_be_visible()
    assert not errors, errors
    browser.close()

print('PASS: workbench mode, scroll rail, model focus, panel and settings interactions')
