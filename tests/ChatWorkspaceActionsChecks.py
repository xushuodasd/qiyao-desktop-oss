"""Check the conversation menu, isolated forks, and persistence through reload."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


ROOT = Path(__file__).resolve().parents[1]
WEB = Path(os.environ.get('QIYAO_CHECK_WEB', str(ROOT / 'web'))).resolve()
SOURCE = '旧版项目会话'
RENAMED = '重新命名的项目会话'
FORK = RENAMED + '（分叉）'

SEED = r"""(() => {
  if (!localStorage.getItem('workspace')) {
    const source={
      id:'source',title:'旧版项目会话',profile:'coding',mode:{kind:'chat'},updatedAt:'2026-11-28T12:00:00Z',
      draft:'原会话未发送的草稿',worktree:'C:/Original/task-worktree',codingIntake:{phase:'clarify'},
      refs:[{kind:'file',name:'未发送的附件.txt',text:'仅存在原会话的草稿资料'}],proposal:{docId:'private-edit'},
      messages:[
        {id:'source-user',role:'user',content:'原始提问',refs:[{kind:'pdf',name:'需求附件.pdf',pdfId:'fixture-pdf',originalName:'raw.pdf'}],
          payload:'原始提问\n\n密钥：合成测试资料',cloud:true,target:'fixture'},
        {id:'source-reply',role:'assistant',content:'**原始回答** [项目链接](https://example.com)',by:'七曜',projectTask:'original-review',
          retry:{text:'原会话执行指令',refs:[]},localFiles:[{name:'私有文件.md',path:'C:/Original/task-worktree/私有文件.md',change:'modified'}],
          cloud:true,target:'fixture'},
        {id:'source-safe',role:'user',content:'可继续的提问',payload:'可继续的提问\n\n合成公开资料',cloud:true,target:'fixture'},
        {id:'source-safe-reply',role:'assistant',content:'可继续的回复',cloud:true,target:'fixture'}
      ]
    };
    const other={id:'other',title:'另一个项目',profile:'coding',mode:{kind:'chat'},updatedAt:'2026-11-28T10:00:00Z',
      messages:[{id:'other-user',role:'user',content:'另一个项目的提问'}]};
    const assistant={id:'assistant',title:'助理历史记录',profile:'general',mode:{kind:'agent',id:'workspace',name:'七曜助理'},
      messages:[{id:'assistant-user',role:'user',content:'这段消息可以从归档找回'}]};
    const assistantExtra={id:'assistant-extra',title:'助理备选记录',profile:'general',mode:{kind:'agent',id:'workspace',name:'七曜助理'},
      updatedAt:'2026-11-28T09:00:00Z',messages:[{id:'assistant-extra-user',role:'user',content:'另一段助理记录'}]};
    const expert={id:'expert',title:'专家会话',mode:{kind:'expert',id:'expert-academic-anthropologist',name:'人类学家'},
      messages:[{id:'expert-user',role:'user',content:'分析两份访谈'}]};
    const workflow={id:'workflow',title:'工作流会话',mode:{kind:'employee',id:'workflow-fixture',name:'执行流程',hasInputForm:true},
      messages:[{id:'workflow-user',role:'user',content:'提交后的工作流为已完成状态'}]};
    localStorage.setItem('workspace',JSON.stringify({schemaVersion:1,revision:0,threads:[source,other,assistant,assistantExtra,expert,workflow],documents:[],
      studio:{},settings:{workbenchMode:'coding'}}));
  }
  Object.defineProperty(navigator,'clipboard',{configurable:true,value:{async writeText(value){
    if(window.fixture.noClipboard)throw Error('剪贴板被拒绝');
    window.fixture.clipboard=value;
  }}});
})();"""


def run(page):
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.add_init_script(SEED + '\n' + NATIVE)
    page.goto((WEB / 'index.html').as_uri())
    title = page.locator('#qy-title h1')
    rail = page.locator('#qy-rail')
    recent = rail.locator('.nv-recents')
    menu = page.locator('#nv-task-menu')
    tools = page.get_by_role('button', name='会话操作', exact=True)
    dialog = page.locator('#qy-dialog')
    alert = page.locator('#qy-alert')

    def ready():
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')

    def pick(label):
        tools.click()
        menu.get_by_role('menuitem', name=label, exact=True).click()

    def stored():
        return page.evaluate("JSON.parse(localStorage.getItem('workspace')).threads")

    ready()
    expect(title).to_have_text(SOURCE)
    expect(tools).to_have_text('')
    tools.focus()
    tools.press('Enter')
    expect(menu.get_by_role('menuitem', name='重命名')).to_be_focused()
    page.keyboard.press('ArrowDown')
    expect(menu.get_by_role('menuitem', name='置顶会话')).to_be_focused()
    page.keyboard.press('Escape')
    expect(menu).to_be_hidden()
    expect(tools).to_be_focused()

    pick('重命名')
    dialog.get_by_role('textbox', name='对话名称').fill(RENAMED)
    dialog.get_by_role('textbox', name='对话名称').press('Enter')
    expect(dialog).to_be_hidden()
    expect(title).to_have_text(RENAMED)
    pick('置顶会话')
    expect(recent.locator('[data-pinned] .nv-thread')).to_have_text(RENAMED)
    pick('归档')
    expect(recent.get_by_role('button', name=RENAMED, exact=True)).to_have_count(0)
    source = next(thread for thread in stored() if thread['id'] == 'source')
    assert source['pinned'] is True and source['archived'] is True
    pick('取消归档')
    expect(recent.locator('[data-pinned] .nv-thread')).to_have_text(RENAMED)

    page.reload()
    ready()
    expect(title).to_have_text(RENAMED)
    expect(recent.locator('[data-pinned] .nv-thread')).to_have_text(RENAMED)
    pick('取消置顶')
    expect(recent.locator('[data-pinned]')).to_have_count(0)

    tools.click()
    copy = menu.get_by_role('menuitem', name='复制', exact=True)
    copy.focus()
    copy.press('ArrowRight')
    copy_title = menu.get_by_role('menuitem', name='复制标题', exact=True)
    expect(copy_title).to_be_focused()
    copy_title.press('Enter')
    expect(alert).to_have_text('已复制标题。')
    assert page.evaluate('fixture.clipboard') == RENAMED
    page.evaluate('fixture.noClipboard=true')
    pick('复制')
    menu.get_by_role('menuitem', name='复制会话内容', exact=True).click()
    textbox = dialog.get_by_role('textbox', name='剪贴板暂时不可用，可手动复制')
    contents = textbox.input_value()
    assert all(value in contents for value in (RENAMED, '原始提问', '原始回答', '需求附件.pdf'))
    assert '原会话未发送的草稿' not in contents
    assert '合成测试资料' not in contents
    assert textbox.get_attribute('readonly') is not None
    page.keyboard.press('Escape')

    pick('在阅读视图打开')
    expect(dialog).to_be_visible()
    expect(dialog.locator('.qy-reading strong')).to_have_text('原始回答')
    expect(dialog.locator('.qy-reading')).to_contain_text('需求附件.pdf')
    expect(dialog.get_by_role('link')).to_have_count(0)
    expect(dialog.get_by_role('textbox')).to_have_count(0)
    page.keyboard.press('Escape')

    pick('分叉会话')
    expect(title).to_have_text(FORK)
    expect(page.locator('#qy-prompt')).to_have_value('')
    expect(page.locator('#qy-feed')).to_contain_text('原始提问')
    expect(page.locator('#qy-feed')).to_contain_text('原始回答')
    expect(page.locator('#qy-feed').get_by_role('button', name='需求附件.pdf')).to_be_visible()
    expect(page.locator('#qy-feed').get_by_role('button', name='审查项目变更')).to_have_count(0)
    fork = next(thread for thread in stored() if thread['title'] == FORK)
    assert fork['id'] != source['id']
    assert {message['id'] for message in fork['messages']}.isdisjoint(message['id'] for message in source['messages'])
    assert not any(fork.get(key) for key in ('worktree', 'codingIntake', 'proposal', 'refs', 'pinned', 'archived'))
    assert not any(key in fork['messages'][1] for key in ('projectTask', 'retry', 'localFiles'))
    original_history, fork_history = page.evaluate(
        """threads => threads.map(t => QyHarness.history(QyMemory.contextMessages(t),
          {id:'next-user',content:'接着说',target:'fixture'}).map(message => message.content))""",
        [source, fork]
    )
    assert original_history == fork_history == ['可继续的提问\n\n合成公开资料', '可继续的回复']

    page.evaluate('fixture.nextConfirmation=false')
    pick('删除任务')
    expect(title).to_have_text(FORK)
    page.wait_for_function("fixture.confirmations.at(-1)?.danger===true")
    pick('删除任务')
    expect(recent.get_by_role('button', name=FORK, exact=True)).to_have_count(0)
    expect(recent.get_by_role('button', name=RENAMED, exact=True)).to_be_visible()
    assert any(thread['id'] == 'source' for thread in stored())

    recent.get_by_role('button', name='归档 '+RENAMED, exact=True).click()
    expect(recent.get_by_role('button', name=RENAMED, exact=True)).to_have_count(0)
    rail.get_by_role('button', name='设置', exact=True).click()
    settings = page.locator('#qy-settings')
    settings.get_by_role('button', name='已归档').click()
    expect(settings.get_by_role('heading', name='已归档')).to_be_visible()
    archived_row = settings.locator('.qs-archive-row').filter(has_text=RENAMED)
    expect(archived_row).to_be_visible()
    settings.get_by_role('button', name='恢复', exact=True).click()
    expect(settings.locator('.qs-archive-row')).to_have_count(0)
    page.keyboard.press('Escape')
    expect(recent.get_by_role('button', name=RENAMED, exact=True)).to_be_visible()

    rail.get_by_role('button', name='助理', exact=True).click()
    tools.click()
    expect(menu.get_by_role('menuitem', name='归档', exact=True)).to_have_count(0)
    expect(menu.get_by_role('menuitem', name='取消归档', exact=True)).to_have_count(0)
    page.keyboard.press('Escape')
    expect(menu).to_be_hidden()
    pick('助理对话记录')
    dialog.get_by_role('button', name='助理历史记录', exact=False).click()
    expect(page.locator('#qy-feed')).to_contain_text('这段消息可以从归档找回')

    rail.get_by_role('button', name='通用', exact=True).click()
    recent.get_by_role('button', name='专家会话', exact=True).click(button='right')
    menu.get_by_role('menuitem', name='分叉会话', exact=True).click()
    expect(title).to_have_text('专家会话（分叉）')
    expert_fork = next(thread for thread in stored() if thread['title'] == '专家会话（分叉）')
    assert expert_fork['mode'] == {'kind':'expert', 'id':'expert-academic-anthropologist', 'name':'人类学家'}
    recent.get_by_role('button', name='工作流会话', exact=True).click()
    pick('分叉会话')
    expect(title).to_have_text('工作流会话（分叉）')
    workflow_fork = next(thread for thread in stored() if thread['title'] == '工作流会话（分叉）')
    assert workflow_fork['mode']['kind'] == 'chat'

    page.set_viewport_size({'width': 320, 'height': 640})
    tools.click()
    expect(menu).to_be_in_viewport()
    menu.get_by_role('menuitem', name='复制', exact=True).click()
    expect(menu).to_be_in_viewport()
    assert menu.evaluate('(el) => el.scrollWidth <= el.clientWidth + 1')
    assert not errors, errors


if __name__ == '__main__':
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    with sync_playwright() as pw:
        browser = pw.chromium.launch(executable_path=chrome)
        page = browser.new_page(viewport={'width': 1280, 'height': 850}, locale='zh-CN')
        run(page)
        browser.close()
    print('PASS: conversation menu, rename, pin, archive, reload, copy, reading view, fork and confirmed deletion')
