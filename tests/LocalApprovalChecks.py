"""Exercise compact composer approval for a Pi text-file write."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


transport = NATIVE.replace("case 'ai.chat':", r"""
      case 'local.run': {
        if (a.operation !== 'write' || !a.requestId) throw Error('Expected a tracked text write');
        const id=crypto.randomUUID(),chat=a.chat;
        const allowed=await new Promise(resolve=>{
          f.localApproval={id,chat,request:a.requestId,resolve};
          listener({data:{event:'workbook-approval-request',id,chat,title:'修改文件',confirmLabel:'修改文件',
            compact:true,body:'C:\\验收\\notes.txt\n\n将写入 3 个字符。'}});
        });
        delete f.localApproval;
        listener({data:{event:'workbook-approval-resolved',id,chat}});
        if(!allowed)return {denied:true};
        f.files.push(a.parameters);
        return {name:'notes.txt',path:'C:/验收/notes.txt',change:'modified'};
      }
      case 'workbook.approval.respond':
        if(a.id!==f.localApproval?.id||a.chat!==f.localApproval?.chat)return false;
        if(f.failApproval){f.failApproval=false;throw Error('审批连接暂时不可用');}
        if(f.holdApproval)await new Promise(resolve=>f.finishApproval=resolve);
        f.localApproval.resolve(a.allow);return true;
      case 'ai.chat':
        if(a.piTurn){
          const last=a.messages.at(-1);
          if(last.role==='user')return {model:'fixture',toolCalls:[{id:'save',function:{
            name:'write_text_file',arguments:JSON.stringify({path:'notes.txt',text:'新正文'})}}]};
          if(last.tool_call_id==='save')return {model:'fixture',text:'已修改测试文本。'};
        }
""")

def check_card_size(approval, *, target_height, max_height):
    geometry = approval.evaluate("""bar=>{
      const outer=bar.getBoundingClientRect();
      return {
        height:outer.height,
        controls:[...bar.querySelectorAll('summary,button')].map(control=>{
          const rect=control.getBoundingClientRect();
          return {height:rect.height, width:rect.width, fits:rect.left>=outer.left && rect.right<=outer.right};
        }),
      };
    }""")
    assert geometry['height'] <= max_height, geometry
    assert all(item['height'] >= target_height and item['width'] > 0 and item['fits']
               for item in geometry['controls']), geometry
    return geometry['height']


with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1280, 'height': 800}, locale='zh-CN', reduced_motion='reduce')
    page.add_init_script("localStorage.config = JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    web = Path(os.environ.get('QIYAO_APPROVAL_WEB', Path(__file__).resolve().parents[1] / 'web'))
    page.goto((web / 'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')

    def propose(page):
        page.locator('#qy-prompt').fill('请修改 notes.txt。')
        page.locator('#qy-send').click()
        approval = page.get_by_role('region', name='待确认的操作', exact=True)
        summary = approval.locator('summary')
        expect(summary.locator('strong')).to_have_text('notes.txt')
        expect(summary.locator('.qy-approval-operation')).to_have_text('修改文件')
        expect(approval.locator('pre')).not_to_be_visible()
        assert page.evaluate("document.querySelector('.qy-composer').previousElementSibling.id") == 'qy-workbook-approval'
        assert page.evaluate('fixture.files.length') == 0
        return approval

    approval = propose(page)
    assert approval.evaluate("""bar=>{
      const [cancel,agree]=bar.querySelectorAll('button');
      return Math.abs(cancel.getBoundingClientRect().top-agree.getBoundingClientRect().top)<1;
    }""")
    desktop_height = check_card_size(approval, target_height=36, max_height=50)
    shots = os.environ.get('QIYAO_APPROVAL_SHOTS')
    if shots:
        Path(shots).mkdir(parents=True, exist_ok=True)
        page.screenshot(path=str(Path(shots) / 'approval-desktop.png'), animations='disabled')
    page.locator('#qy-rail').get_by_role('button',name='收起侧栏',exact=True).click()
    page.set_viewport_size({'width':375,'height':700})
    narrow_height = check_card_size(approval, target_height=36, max_height=50)
    light_background = approval.evaluate('(bar)=>getComputedStyle(bar).backgroundColor')
    page.evaluate("document.documentElement.dataset.theme='dark'")
    dark_height = check_card_size(approval, target_height=36, max_height=50)
    assert light_background != approval.evaluate('(bar)=>getComputedStyle(bar).backgroundColor')
    if shots:
        page.screenshot(path=str(Path(shots) / 'approval-dark-mobile.png'), animations='disabled')
    page.evaluate("document.documentElement.dataset.theme='light'")
    approval.locator('summary').click()
    expect(approval.locator('pre')).to_contain_text(r'C:\验收\notes.txt')
    assert approval.bounding_box()['height'] > narrow_height
    assert approval.evaluate("""bar=>{
      const name=bar.querySelector('summary strong'), original=name.textContent;
      const before=name.offsetHeight;
      name.textContent='neimeng-travel-updated-itinerary-and-another-version.html';
      const wraps=name.offsetHeight>before&&name.scrollWidth<=name.clientWidth;
      name.textContent=original;
      return wraps;
    }""")
    if shots:
        page.screenshot(path=str(Path(shots) / 'approval-mobile.png'), animations='disabled')
    page.set_viewport_size({'width':1280,'height':800})
    approval.get_by_role('button', name='取消', exact=True).click()
    expect(approval).not_to_be_visible()
    page.wait_for_function('!QyApp.busy()')
    assert page.evaluate('fixture.files.length') == 0

    approval = propose(page)
    approve = approval.get_by_role('button', name='同意', exact=True)
    page.evaluate('fixture.failApproval=true')
    approve.click()
    expect(approval.get_by_text('未能提交审批，请重试。')).to_be_visible()
    expect(approve).to_be_enabled()
    assert page.evaluate('fixture.files.length') == 0
    page.evaluate('fixture.holdApproval=true')
    approve.focus()
    approve.press('Enter')
    expect(approve).to_be_disabled()
    expect(approve).to_have_attribute('aria-busy','true')
    page.wait_for_function('typeof fixture.finishApproval==="function"')
    page.evaluate('fixture.finishApproval()')
    expect(approval).not_to_be_visible()
    expect(page.locator('#qy-feed article').last).to_contain_text('已修改测试文本。')
    assert page.evaluate('fixture.files') == [{'path': 'notes.txt', 'text': '新正文'}]
    assert page.evaluate('fixture.confirmations.length') == 0

    touch = browser.new_page(viewport={'width':375,'height':700}, locale='zh-CN', has_touch=True, reduced_motion='reduce')
    touch.add_init_script("localStorage.config = JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    touch.goto((web / 'index.html').resolve().as_uri())
    expect(touch.locator('body')).to_have_attribute('data-ready','true')
    assert touch.evaluate("matchMedia('(pointer:coarse)').matches")
    touch_approval = propose(touch)
    touch_height = check_card_size(touch_approval, target_height=44, max_height=58)
    touch_approval.get_by_role('button', name='取消', exact=True).click()
    expect(touch_approval).not_to_be_visible()
    browser.close()

print(f'Approval heights: desktop={desktop_height:g}, narrow={narrow_height:g}, dark={dark_height:g}, touch={touch_height:g} CSS px')
print('PASS: compact composer approval, cancel without mutation, and one confirmed text write')
