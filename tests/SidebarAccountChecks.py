"""Check the signed-in sidebar account entry using a native transport fixture."""

import argparse
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


ACCOUNT_CASES = """
      case 'account.status': return f.account;
      case 'account.devices':
      case 'account.switch':
      case 'account.signOut': f.accountActions.push(method); return true;
"""
ACCOUNT_FIXTURE = """
  f.account = {displayName:'管理员',orgName:'七曜工作室',offline:false};
  f.accountActions = [];
  f.updateAccount = account => {f.account=account;listener({data:{event:'account-status',account}});};
"""
NATIVE_ACCOUNT = NATIVE.replace('switch(method) {', 'switch(method) {' + ACCOUNT_CASES, 1).replace(
    '  const f=window.fixture;', '  const f=window.fixture;' + ACCOUNT_FIXTURE, 1).replace(
    "case 'native.navigation': f.chrome=a;return false;", "case 'native.navigation': f.chrome=a;return true;", 1)


def check(page, web, screenshots):
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.add_init_script(NATIVE_ACCOUNT)
    page.goto((web / 'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    rail = page.locator('#qy-rail')
    trigger = rail.get_by_role('button', name='账号菜单，管理员，七曜工作室', exact=True)
    panel = rail.get_by_role('dialog', name='账户菜单', exact=True)
    devices = panel.get_by_role('button', name='管理已登录设备')
    switch_account = panel.get_by_role('button', name='切换账号')
    sign_out = panel.get_by_role('button', name='退出登录')
    expect(trigger).to_be_visible()
    settings_button = rail.get_by_role('button', name='设置', exact=True)
    expect(settings_button).to_be_visible()
    assert trigger.evaluate("element => getComputedStyle(element).borderTopWidth === '0px'")
    assert rail.locator('.nv-foot').evaluate("element => getComputedStyle(element).borderTopWidth === '0px'")
    if screenshots:
        screenshots.mkdir(parents=True, exist_ok=True)
        page.screenshot(path=screenshots / 'sidebar-account-resting.png')
    trigger.press('Enter')
    expect(trigger).to_have_attribute('aria-expanded', 'true')
    expect(devices).to_be_focused()
    expect(panel.get_by_role('button', name='设置', exact=True)).to_have_count(0)
    expect(panel.get_by_role('status')).to_have_text('已连接')
    assert_placement(page, panel, trigger, rail)
    page.keyboard.press('Escape')
    expect(trigger).to_have_attribute('aria-expanded', 'false')
    expect(trigger).to_be_focused()
    trigger.click()
    if screenshots:
        page.mouse.move(500, 100)
        page.screenshot(path=screenshots / 'sidebar-account-mist.png')
    page.mouse.click(500, 100)
    expect(panel).not_to_be_visible()

    for action in (devices, switch_account, sign_out):
        trigger.click()
        action.click()
        expect(panel).not_to_be_visible()
    assert page.evaluate('fixture.accountActions') == ['account.devices', 'account.switch', 'account.signOut']

    settings_button.click()
    settings = page.locator('#qy-settings')
    expect(settings).to_be_visible()
    settings.get_by_role('button', name='关闭设置').click()
    expect(settings_button).to_be_focused()

    # A profile update can wrap in the panel and truncate visually in the footer.
    trigger.click()
    expect(devices).to_be_focused()
    full_name = '李' + '特别长的账户显示名称' * 3
    full_org = '七曜桌面产品跨组织协作组' * 3
    page.evaluate('account => fixture.updateAccount(account)',
                  {'displayName': full_name, 'orgName': full_org, 'offline': True})
    trigger = rail.get_by_role('button', name=f'账号菜单，{full_name}，{full_org}，离线', exact=True)
    expect(panel.get_by_text(full_name, exact=True)).to_be_visible()
    expect(panel.get_by_text(full_org, exact=True)).to_be_visible()
    expect(panel.get_by_role('status')).to_have_text('离线')
    expect(panel.get_by_text('联网后可管理设备')).to_be_visible()
    expect(devices).to_be_disabled()
    expect(switch_account).to_be_focused()
    expect(sign_out).to_be_enabled()

    page.set_viewport_size({'width': 500, 'height': 380})
    expect(panel).not_to_be_visible()
    page.keyboard.press('Control+b')
    trigger.click()
    assert_placement(page, panel, trigger, rail)
    expect(switch_account).to_be_focused()
    # Esc can start at the invoker while the popover is still open.
    trigger.press('Escape')
    expect(panel).not_to_be_visible()
    expect(rail).to_be_visible()
    expect(trigger).to_be_focused()
    page.keyboard.press('Escape')
    expect(rail).to_be_hidden()
    page.keyboard.press('Control+b')
    trigger.click()
    page.keyboard.press('Control+b')
    expect(panel).not_to_be_visible()
    expect(rail).to_be_hidden()
    page.keyboard.press('Control+b')
    page.evaluate("document.documentElement.dataset.theme='classic'")
    trigger.click()
    assert_placement(page, panel, trigger, rail)
    if screenshots:
        page.screenshot(path=screenshots / 'sidebar-account-classic-narrow.png')
    assert not errors, errors


def assert_placement(page, panel, trigger, rail):
    box, anchor, sidebar = panel.bounding_box(), trigger.bounding_box(), rail.bounding_box()
    assert box['y'] >= 6 and box['y'] + box['height'] <= anchor['y'] - 5, (box, anchor)
    assert sidebar['x'] <= box['x'] and box['x'] + box['width'] <= sidebar['x'] + sidebar['width']
    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--web', type=Path, default=Path(__file__).resolve().parents[1] / 'web')
    parser.add_argument('--chrome', default=os.environ.get('QIYAO_TEST_CHROME'))
    parser.add_argument('--screenshots', type=Path)
    args = parser.parse_args()
    chrome = args.chrome or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=chrome, headless=True)
        page = browser.new_page(viewport={'width': 1140, 'height': 700}, locale='zh-CN', reduced_motion='reduce')
        page.set_default_timeout(5000)
        check(page, args.web.resolve(), args.screenshots)
    print('Sidebar account UI checks passed.')
