"""Exercise persisted chat Markdown, native preview routing and message copy."""
import os
import re
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


CHAT_ID = 'message-preview'
QUESTION = '请把网页和署名文件发给我。'
LOCAL_PATH = r'C:\Fixture\周报 纪要.md'
ANSWER = """## 网页已更新

页面：[`周报 纪要.md`](file:///C:/Fixture/%E5%91%A8%E6%8A%A5%20%E7%BA%AA%E8%A6%81.md)
来源：[示例域名](https://example.org/guide_(readme))
网址：https://example.org/quick-start

| 位置 | 文件 | 状态 |
| :--- | :--- | ---: |
| 首页 | `neimeng-travel.html` | 完成 |
| 页脚 | 署名.md | 已核对 |

- 添加了 **两条署名**。
  - 图片均使用相对路径。
- 移除了临时占位。

> 行动项已核查。

```text
https://example.org/should-stay-in-code
check_the_full_preview_area_before_claiming_that_the_output_contains_no_placeholders_and_all_files_are_available
```

<em>原始标签</em>
![远程配图](https://example.org/unrequested-image.png)
[不可打开](javascript:void(0))
[网络共享](file://host/share/test.md)
[越权文件](file:///C:/Private/Notes.md)
参考 [S2]"""

native = NATIVE.replace("case 'workspace.load': return ws;", r"""
      case 'preview.layout': (f.layouts??=[]).push(a);return true;
      case 'preview.closeWeb': case 'preview.release': return true;
      case 'preview.taskFile':
        (f.openedFiles??=[]).push(a);
        if(a.path!=='C:\\Fixture\\周报 纪要.md')throw Error('该文件不在本次对话可访问的范围内。');
        return {kind:'markdown',name:'周报 纪要.md',body:{text:'# 已核对署名'}};
      case 'workspace.load': return ws;
""")


def run(page, web):
    page.add_init_script(native)
    page.add_init_script("""Object.defineProperty(navigator,'clipboard',{
      value:{writeText:async text=>{(fixture.messageCopies??=[]).push(text)}}});""")
    page.goto((web/'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.evaluate("""async ({id,question,answer})=>{
      const at=new Date().toISOString();
      await qy.call('workspace.update',{section:'threads',value:[{id,title:'聊天正文验收',updatedAt:at,
        mode:{kind:'agent',name:'七曜助理'},messages:[
          {id:'message-question',role:'user',at,content:question},
          {id:'message-answer',role:'assistant',at,content:answer,agentReport:true}
        ]}]});
    }""", {'id':CHAT_ID,'question':QUESTION,'answer':ANSWER})
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.locator('#qy-rail').get_by_role('button',name='助理',exact=True).click()
    reply = page.locator('[data-message="message-answer"]')
    question = page.locator('[data-message="message-question"]')
    body = reply.locator('.qy-msg')
    expect(body.get_by_role('heading',name='网页已更新')).to_be_visible()
    table = body.get_by_role('table')
    expect(table.get_by_role('columnheader',name='状态')).to_be_visible()
    expect(table.get_by_role('cell',name='已核对')).to_be_visible()
    expect(body.get_by_role('list')).to_have_count(2)
    expect(body.locator('blockquote')).to_contain_text('行动项已核查。')
    expect(body.locator('pre')).to_contain_text('https://example.org/should-stay-in-code')
    expect(body.locator('pre').get_by_role('link')).to_have_count(0)
    expect(body.get_by_text('<em>原始标签</em>')).to_be_visible()
    expect(body.locator('em, img')).to_have_count(0)
    for unsafe in ['不可打开','网络共享']:
        expect(body.get_by_role('link',name=unsafe)).to_have_count(0)
    expect(body).not_to_contain_text('[S2]')

    local = body.get_by_role('link',name='周报 纪要.md')
    expect(local).to_be_visible()
    color = local.evaluate("""link => {
      const [,r,g,b]=getComputedStyle(link).color.match(/(\\d+), (\\d+), (\\d+)/).map(Number);
      return b>g && g>r;
    }""")
    assert color, 'File link must use a visible blue foreground'
    expect(local).not_to_have_attribute('href',re.compile(r'^file:',re.I))
    expect(body.get_by_role('link',name='https://example.org/quick-start')).to_be_visible()

    button = question.get_by_role('button',name='复制提问',exact=True)
    button.focus()
    button.press('Enter')
    expect(page.get_by_role('status',name='',exact=True).filter(has_text='已复制提问。')).to_be_visible()
    assert page.evaluate('fixture.messageCopies.at(-1)') == QUESTION
    reply.get_by_role('button',name='复制回复',exact=True).click()
    assert page.evaluate('fixture.messageCopies.at(-1)') == ANSWER.replace(' [S2]', '')

    page.locator('body').click(position={'x':2,'y':2})
    page.keyboard.press('Control+Alt+Shift+C')
    assert page.evaluate('fixture.messageCopies.at(-1)') == QUESTION
    page.keyboard.press('Control+Alt+C')
    assert page.evaluate('fixture.messageCopies.at(-1)') == ANSWER.replace(' [S2]', '')
    before = page.evaluate('fixture.messageCopies.length')
    page.locator('#qy-prompt').press('Control+Alt+Shift+C')
    assert page.evaluate('fixture.messageCopies.length') == before
    page.evaluate("""() => {
      document.activeElement.blur();
      getSelection().selectAllChildren(document.querySelector('[data-message="message-question"] .qy-msg'));
    }""")
    page.keyboard.press('Control+Alt+C')
    assert page.evaluate('fixture.messageCopies.length') == before
    page.evaluate('getSelection().removeAllRanges()')

    panel = page.get_by_role('region',name='右侧预览')
    page.evaluate("document.activeElement.blur()")
    body.get_by_role('link',name='越权文件').click()
    expect(page.get_by_text('该文件不在本次对话可访问的范围内。',exact=True)).to_be_visible()
    expect(panel).not_to_be_visible()
    local.press('Enter')
    expect(panel.get_by_role('heading',name='已核对署名')).to_be_visible()
    native_call = page.evaluate('fixture.openedFiles.at(-1)')
    assert native_call == {'chat':CHAT_ID,'version':'v1','path':LOCAL_PATH,'scoped':True}
    body.get_by_role('link',name='示例域名').click()
    expect(panel.get_by_role('textbox',name='网址')).to_have_value('https://example.org/guide_(readme)')
    assert page.locator('#qy-feed').evaluate('feed=>feed.scrollWidth<=feed.clientWidth+1')

    page.get_by_role('button',name='关闭右侧面板',exact=True).click()
    page.set_viewport_size({'width':440,'height':820})
    expect(table).to_be_visible()
    assert body.locator('pre').evaluate('pre=>pre.scrollWidth>pre.clientWidth')
    assert page.locator('#qy-feed').evaluate('feed=>feed.scrollWidth<=feed.clientWidth+1')
    if directory := os.environ.get('QIYAO_CHAT_MESSAGE_SHOTS'):
        out = Path(directory)
        out.mkdir(parents=True,exist_ok=True)
        page.screenshot(path=str(out/'narrow.png'),animations='disabled')
        page.set_viewport_size({'width':1280,'height':940})
        reply.get_by_role('button',name='复制回复',exact=True).focus()
        page.screenshot(path=str(out/'chat.png'),animations='disabled')


if __name__ == '__main__':
    root = Path(__file__).resolve().parents[1]
    web = Path(os.environ.get('QIYAO_CHECK_WEB',str(root/'web')))
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    with sync_playwright() as p:
        browser = p.chromium.launch(executable_path=chrome)
        page = browser.new_page(viewport={'width':1280,'height':940},locale='zh-CN')
        errors = []
        page.on('pageerror',lambda error:errors.append(str(error)))
        run(page,web)
        assert not errors, errors
        browser.close()
    print('PASS chat Markdown, native permissions, preview and message copy')
