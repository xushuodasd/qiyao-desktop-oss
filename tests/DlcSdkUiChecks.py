"""Open SDK packages and import a workflow through the shipping Qiyao UI."""

from contextlib import contextmanager
from functools import partial
from hashlib import sha256
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import base64
import json
import os
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from threading import Thread

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


root = Path(__file__).resolve().parents[1]
sdk = root / 'tools' / 'dlc-sdk'

CLOUD = """
      case 'cloud.session': return f.cloudSession || null;
      case 'cloud.releases':
        f.cloudCatalogLoads = (f.cloudCatalogLoads || 0) + 1;
        if (f.cloudReleaseError) throw Error(f.cloudReleaseError);
        return {items:f.cloudRelease ? [f.cloudRelease] : []};
      case 'cloud.package':
        (f.cloudDownloads || (f.cloudDownloads = [])).push({...a});
        if (f.holdCloudDownload) await new Promise(resolve => { f.finishCloudDownload = resolve; });
        if (f.cloudDownloadError) throw Error(f.cloudDownloadError);
        return f.cloudPackage;
      case 'web.openResult': f.openedWebsite = a.url; return true;
"""


class Assets(SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


@contextmanager
def serve_assets():
    with ThreadingHTTPServer(('127.0.0.1', 0), partial(Assets, directory=root / 'web')) as server:
        thread = Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield f'http://127.0.0.1:{server.server_port}/index.html'
        finally:
            server.shutdown()
            thread.join()


def assert_extension_tabs_aligned(page):
    tabs = page.get_by_role('navigation', name='扩展视图')
    expected = None
    names = ['已安装', '扩展市场', '工作流', 'DLC']
    expect(tabs.get_by_role('button')).to_have_text(names)
    for name in names:
        tab = tabs.get_by_role('button', name=name, exact=True)
        tab.click()
        expect(tab).to_have_attribute('aria-pressed', 'true')
        page.wait_for_function("""() => {
          const pane = document.getElementById('qy-page');
          return pane.getBoundingClientRect().width > 0 &&
            pane.getAnimations().every(animation => !animation.pending && animation.playState !== 'running');
        }""")
        bounds = tabs.evaluate("""nav => [nav, ...nav.querySelectorAll('button')].map(element => {
          const {x, y, width, height} = element.getBoundingClientRect();
          return {x, y, width, height};
        })""")
        if expected is None:
            expected = bounds
        else:
            assert bounds == expected, (name, expected, bounds)


with TemporaryDirectory(prefix='qiyao-dlc-ui-') as temporary:
    sandbox = Path(temporary)
    package = sandbox / 'briefing.qydlc'
    workflow = sandbox / 'briefing.json'
    subprocess.run(['node', str(sdk / 'cli.mjs'), 'pack', str(sdk / 'examples' / 'briefing'), str(package)], check=True)
    subprocess.run(['node', str(sdk / 'cli.mjs'), 'extract-workflow', str(package), 'briefing', str(workflow)], check=True)
    assert package.read_bytes() == (root / 'web' / 'extensions' / 'dlc-briefing.qydlc').read_bytes()

    altered = json.loads(package.read_text(encoding='utf-8'))
    page_file = next(item for item in altered['files'] if item['path'].endswith('.html'))
    html = b'<h1 style="display:none">Local page</h1><style>h1{display:none}</style><script>document.body.textContent="ran";</script><a href="/unwanted">Link</a>'
    page_file['sha256'] = sha256(html).hexdigest()
    page_file['data'] = base64.b64encode(html).decode('ascii')
    file = {'name': 'local.qydlc', 'text': json.dumps(altered)}
    page_file['sha256'] = '0' * 64
    broken = {'name': 'broken.qydlc', 'text': json.dumps(altered)}

    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    with serve_assets() as url, sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=chrome, timeout=15000)
        page = browser.new_page(viewport={'width': 1440, 'height': 900}, locale='zh-CN')
        page.set_default_timeout(5000)
        native = NATIVE.replace('switch(method) {', 'switch(method) {' + CLOUD, 1)
        page.add_init_script('if (window === top) { ' + native + ' }')
        errors = []
        page.on('pageerror', lambda error: errors.append(str(error)))
        page.goto(url)
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')
        page.locator('#qy-rail').get_by_role('button', name='扩展中心', exact=True).click()
        tabs = page.get_by_role('navigation', name='扩展视图')
        tabs.get_by_role('button',name='工作流',exact=True).click()
        workflow_header = page.locator('.ec-workflow .fx-toolbar').bounding_box()
        assert_extension_tabs_aligned(page)
        preview = page.locator('.dlc-preview')
        dlc_header = preview.locator('.dlc-head').bounding_box()
        assert all(abs(dlc_header[key]-workflow_header[key])<1 for key in ('x','y','width'))
        expect(preview.get_by_role('heading',name='DLC',exact=True)).to_be_visible()
        official = preview.get_by_role('region',name='已安装', exact=True)
        expect(official.get_by_role('switch',name='工作流 DLC',exact=True)).to_be_visible()
        expect(official.get_by_role('button')).to_have_count(0)
        expect(preview.get_by_role('button',name='导入工作流')).to_have_count(0)
        expect(preview.get_by_role('region',name='本地文件')).not_to_be_visible()
        open_local=preview.get_by_role('button',name='打开本地 DLC',exact=True)
        sample={'name':'briefing.qydlc','text':package.read_text(encoding='utf-8')}
        page.evaluate('(file) => { fixture.nextFile = file; }', sample)
        open_local.click()
        local=preview.get_by_role('region',name='本地文件')
        example=local.get_by_role('button',name='简报套件示例详情')
        expect(example).to_have_attribute('aria-expanded','false')
        example.click()
        expect(local.get_by_role('button',name='收起简报套件示例')).to_have_attribute('aria-expanded','true')
        expect(local.locator('.dlc-description-full')).to_be_visible()
        expect(local.get_by_text('无额外权限')).to_be_visible()
        local.locator('.dlc-manifest summary').click()
        expect(local.get_by_text('包标识 demo.briefing')).to_be_visible()
        local.locator('.dlc-manifest summary').click()
        local.get_by_role('button',name='查看页面',exact=True).click()
        expect(local.locator('.dlc-page').get_by_role('heading', name='整理一份简报')).to_be_visible()
        page.evaluate('(file) => { fixture.nextFile = file; }', file)
        open_local.click()
        expect(local.get_by_text('local.qydlc',exact=True)).to_be_visible()
        expect(official.locator('.dlc-row')).to_have_count(1)
        local.get_by_role('button',name='简报套件示例详情').click()
        expect(local.get_by_role('button',name='收起简报套件示例')).to_have_attribute('aria-expanded','true')
        local.get_by_role('button',name='查看页面',exact=True).click()
        local_page=local.locator('.dlc-page')
        expect(local_page.get_by_role('heading',name='Local page')).to_be_visible()
        expect(local_page.locator('script, a, [style]')).to_have_count(0)
        page.evaluate('(file) => { fixture.nextFile = file; }', broken)
        open_local.click()
        expect(preview.get_by_role('status')).to_contain_text('文件校验失败')
        expect(local.get_by_text('local.qydlc',exact=True)).to_be_visible()
        second_manifest=json.loads(file['text'])
        second_manifest['manifest'].update(id='local.notes',name='会议纪要模板')
        second={'name':'notes.qydlc','text':json.dumps(second_manifest)}
        page.evaluate('(file) => { fixture.nextFile = file; }', second)
        open_local.click()
        expect(local.locator('.dlc-row')).to_have_count(2)
        expect(local.get_by_text('notes.qydlc',exact=True)).to_be_visible()
        page.evaluate('(file) => { fixture.nextFile = file; }', second)
        open_local.click()
        expect(open_local).to_be_enabled()
        expect(local.locator('.dlc-row')).to_have_count(2)
        expect(local.locator('.dlc-row-action[aria-expanded=true]')).to_have_count(0)
        page.set_viewport_size({'width':375,'height':800})
        assert_extension_tabs_aligned(page)
        assert preview.evaluate('node=>node.scrollWidth<=node.clientWidth+1')
        expect(official.locator('.dlc-module-icon')).to_be_visible()
        page.set_viewport_size({'width':1440,'height':900})
        example.click()
        import_workflow = local.get_by_role('button', name='导入工作流')
        toggle = official.get_by_role('switch', name='工作流 DLC', exact=True)
        toggle.click()
        expect(import_workflow).to_be_disabled()
        expect(local.get_by_text('启用工作流 DLC 后可导入。',exact=True)).to_be_visible()
        toggle.click()
        expect(import_workflow).to_be_enabled()
        import_workflow.click()
        studio = page.locator('.fx-studio')
        expect(studio.locator('.fx-node')).to_have_count(2)
        studio.get_by_role('button', name='预览', exact=True).click()
        studio.get_by_label('试运行输入', exact=True).fill('本周完成桌面接入。')
        studio.get_by_role('button', name='开始试跑', exact=True).click()
        expect(studio.locator('.fx-result .fx-output').first).to_contain_text('本周完成桌面接入。')

        page.reload()
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')
        page.locator('#qy-rail').get_by_role('button', name='扩展中心', exact=True).click()
        cloud_bundle = json.loads(package.read_text(encoding='utf-8'))
        cloud_bundle['manifest']['entrypoints'] = ['briefing']
        cloud_bundle['manifest']['content'] = [
            item for item in cloud_bundle['manifest']['content'] if item['kind'] == 'workflow'
        ]
        cloud_bundle['files'] = [
            item for item in cloud_bundle['files'] if item['path'].endswith('.json')
        ]
        cloud_workflow = next(item for item in cloud_bundle['files'] if item['path'].endswith('.json'))
        workflow_document = json.loads(base64.b64decode(cloud_workflow['data']))
        workflow_document['workflow']['name'] = '官网简报工作流'
        workflow_bytes = json.dumps(workflow_document, ensure_ascii=False).encode()
        cloud_workflow.update(sha256=sha256(workflow_bytes).hexdigest(), data=base64.b64encode(workflow_bytes).decode())
        cloud_source = json.dumps(cloud_bundle, ensure_ascii=False)
        cloud_release = {'id':'demo.briefing', 'version':'0.1.0', 'kind':'dlc', 'name':'简报套件示例',
                         'description':'整理本周简报。',
                         'sha256':sha256(cloud_source.encode()).hexdigest()}
        set_cloud = """([release, source]) => {
            fixture.cloudSession = {endpoint:'https://work.example.test',
                user:{id:'fixture-user',orgId:'fixture-org',displayName:'测试组织成员',orgName:'测试组织',roles:['viewer']}};
            fixture.cloudRelease = release;
            fixture.cloudPackage = source;
        }"""
        page.evaluate(set_cloud, [cloud_release, cloud_source])
        page.evaluate("""() => {
            fixture.cloudReleaseError = '目录服务暂时不可用';
        }""")
        tabs.get_by_role('button', name='DLC', exact=True).click()
        views = preview.get_by_role('group', name='DLC 视图')
        installed_view = views.get_by_role('button', name='已安装', exact=True)
        catalog_view = views.get_by_role('button', name='可下载', exact=True)
        online = preview.get_by_role('region', name='官网 DLC', exact=True)
        expect(installed_view).to_have_attribute('aria-pressed', 'true')
        expect(online).to_be_hidden()
        expect(preview.get_by_role('switch', name='工作流 DLC')).to_be_visible()
        expect(preview.get_by_role('button', name='打开本地 DLC')).to_be_enabled()
        installed_row = official.locator('.dlc-module')
        installed_bounds = installed_row.bounding_box()
        installed_icon = installed_row.locator('.dlc-module-icon').bounding_box()
        installed_name = installed_row.get_by_role('heading').bounding_box()
        installed_switch_bounds = installed_row.get_by_role('switch').bounding_box()
        assert page.evaluate('fixture.cloudCatalogLoads || 0') == 0
        catalog_view.focus()
        page.keyboard.press('Enter')
        expect(catalog_view).to_have_attribute('aria-pressed', 'true')
        expect(official).to_be_hidden()
        expect(online.get_by_text('目录服务暂时不可用')).to_be_visible()
        header = preview.locator('.dlc-head')
        expect(header.get_by_role('button', name='打开本地 DLC')).to_be_hidden()
        header.get_by_role('button', name='打开官网 DLC').click()
        assert page.evaluate('fixture.openedWebsite') == 'https://work.example.test/dlc'
        page.evaluate('delete fixture.cloudReleaseError')
        refresh_directory = header.get_by_role('button', name='刷新目录')
        refresh_directory.click()
        expect(online.get_by_role('heading', name='简报套件示例')).to_be_visible()
        download = online.get_by_role('button', name='下载', exact=True)
        expect(online.get_by_role('heading', name='官网 DLC', exact=True)).to_have_count(0)
        catalog_row = online.locator('.dlc-module')
        catalog_bounds = catalog_row.bounding_box()
        catalog_icon = catalog_row.locator('.dlc-module-icon').bounding_box()
        catalog_name = catalog_row.get_by_role('heading').bounding_box()
        catalog_download = download.bounding_box()
        assert abs(catalog_bounds['height'] - installed_bounds['height']) < 1
        assert abs(catalog_bounds['y'] - installed_bounds['y']) < 1
        assert all(abs(catalog_icon[key] - installed_icon[key]) < 1 for key in ('x', 'y', 'width', 'height'))
        assert abs(catalog_name['x'] - installed_name['x']) < 1
        assert abs(catalog_download['x'] + catalog_download['width']
                   - installed_switch_bounds['x'] - installed_switch_bounds['width']) < 1
        expect(online.get_by_text('v0.1.0')).to_have_count(0)
        expect(download).to_have_attribute('title', '版本 0.1.0')
        page.set_viewport_size({'width':375,'height':800})
        assert online.evaluate('node=>node.scrollWidth<=node.clientWidth+1'), catalog_row.evaluate(
            'node=>({listWidth:node.closest("ul").clientWidth,rowWidth:node.clientWidth,rowScrollWidth:node.scrollWidth, viewport:window.innerWidth})')
        expect(download).to_be_visible()
        page.set_viewport_size({'width':1440,'height':900})
        page.evaluate("fixture.cloudDownloadError = '套件校验失败，请刷新版本列表。'")
        download.click()
        expect(online.get_by_text('套件校验失败')).to_be_visible()
        expect(preview.get_by_role('button', name='导入工作流')).to_have_count(0)
        page.evaluate("""() => {
            delete fixture.cloudDownloadError;
            const altered = JSON.parse(fixture.cloudPackage);
            altered.manifest.version = '0.1.1';
            fixture.cloudPackage = JSON.stringify(altered);
        }""")
        download.click()
        expect(online.get_by_text('套件清单与云端发布信息不一致，请刷新版本列表。')).to_be_visible()
        expect(preview.get_by_role('button', name='导入工作流')).to_have_count(0)
        original_drafts = page.evaluate('JSON.parse(localStorage.workspace).studio.employees')
        page.evaluate("""source => {
            fixture.cloudPackage = source;
            fixture.failWrites = true;
        }""", cloud_source)
        download.click()
        expect(online.get_by_text('测试磁盘错误', exact=True)).to_be_visible()
        expect(official.get_by_role('switch', name='简报套件示例 DLC')).to_have_count(0)
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc') == []
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.employees') == original_drafts
        page.evaluate("""(text) => {
            fixture.cloudPackage = text;
            fixture.failWrites = false;
            fixture.holdCloudDownload = true;
        }""", cloud_source)
        download.click()
        expect(online.get_by_text('正在下载…')).to_be_visible()
        expect(refresh_directory).to_be_disabled()
        tabs.get_by_role('button', name='工作流', exact=True).click()
        tabs.get_by_role('button', name='DLC', exact=True).click()
        expect(installed_view).to_have_attribute('aria-pressed', 'true')
        catalog_view.click()
        expect(online.get_by_role('heading', name='简报套件示例')).to_be_visible()
        expect(download).to_be_disabled()
        installed_view.click()
        expect(online).to_be_hidden()
        catalog_view.click()
        expect(download).to_be_disabled()
        page.evaluate("""() => {
            delete fixture.holdCloudDownload;
            fixture.finishCloudDownload();
        }""")
        installed_switch = official.get_by_role('switch', name='简报套件示例 DLC', exact=True)
        expect(preview.get_by_text('当前组织暂无可下载的 DLC。')).to_be_visible()
        expect(catalog_view).to_have_attribute('aria-pressed', 'true')
        expect(official).to_be_hidden()
        expect(refresh_directory).to_be_enabled()
        expect(online.get_by_role('heading', name='简报套件示例')).to_have_count(0)
        expect(preview.get_by_role('button', name='导入工作流')).to_have_count(0)
        expected_download = {key:cloud_release[key] for key in ('id', 'version', 'sha256')}
        assert page.evaluate('fixture.cloudDownloads') == [expected_download] * 4
        receipt = page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc[0]')
        assert receipt['id'] == cloud_release['id'] and receipt['version'] == cloud_release['version']
        drafts = page.evaluate('JSON.parse(localStorage.workspace).studio.employees')
        assert len(drafts) == len(original_drafts) + 1
        installed_flow = next(d for d in drafts if d['id'] == receipt['workflows'][0]['id'])
        assert installed_flow['name'] == '官网简报工作流' and installed_flow['releases'] == []
        refresh_directory.click()
        expect(online.get_by_text('当前组织暂无可下载的 DLC。')).to_be_visible()
        expect(download).to_have_count(0)
        installed_view.click()
        expect(installed_switch).to_have_attribute('aria-checked', 'true')
        expect(installed_switch).to_have_count(1)
        expect(official.get_by_role('listitem').filter(has_text='简报套件示例').get_by_role('button')).to_have_count(0)
        installed_switch.click()
        expect(installed_switch).to_have_attribute('aria-checked', 'false')
        result = page.evaluate('(id) => QyStudio.run(id,"测试")', installed_flow['id'])
        assert result['blocked'] and '所属 DLC 已停用' in result['text']
        result = page.evaluate('(employee) => runStudioEmployee(employee,"测试")', installed_flow)
        assert result['blocked'] and '所属 DLC 已停用' in result['text']
        page.evaluate('(id) => QyStudio.open("extensions", {flowId:id})', installed_flow['id'])
        studio_dialog = page.locator('#qy-studio-dialog')
        expect(studio_dialog.get_by_role('region', name='我的工作流', exact=True)).to_be_visible()
        expect(studio_dialog.get_by_role('button', name='编辑官网简报工作流')).to_have_count(0)
        studio_dialog.get_by_role('button', name='关闭工作室', exact=True).click()
        tabs.get_by_role('button', name='工作流', exact=True).click()
        expect(studio.get_by_role('button', name='编辑官网简报工作流')).to_have_count(0)
        page.reload()
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')
        page.locator('#qy-rail').get_by_role('button', name='扩展中心', exact=True).click()
        tabs.get_by_role('button', name='DLC', exact=True).click()
        expect(installed_switch).to_have_attribute('aria-checked', 'false')
        installed_switch.click()
        expect(installed_switch).to_have_attribute('aria-checked', 'true')
        tabs.get_by_role('button', name='工作流', exact=True).click()
        expect(studio.get_by_role('button', name='编辑官网简报工作流')).to_be_visible()
        page.evaluate(set_cloud, [cloud_release, cloud_source])
        tabs.get_by_role('button', name='DLC', exact=True).click()
        catalog_view.click()
        expect(online.get_by_text('当前组织暂无可下载的 DLC。')).to_be_visible()
        expect(online.get_by_role('heading', name='简报套件示例')).to_have_count(0)
        assert not page.evaluate('fixture.cloudDownloads')
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.employees') == drafts

        assert page.evaluate("""() => {
            const newer = QyDlcPreview.isNewerVersion;
            return newer('0.1.0', '0.1.0-rc.2') && newer('0.1.0-rc.10', '0.1.0-rc.2') &&
                !newer('0.1.0-beta', '0.1.0-rc.2') && !newer('0.1.0', '0.1.0');
        }""")
        # A legacy installation has no per-workflow digest. Keep its edited draft and release.
        old_workflow = page.evaluate("""(id) => {
            const workspace = JSON.parse(localStorage.workspace);
            const receipt = workspace.studio.installedDlc[0];
            delete receipt.workflows[0].sha256;
            receipt.enabled = false;
            const workflow = workspace.studio.employees.find(item=>item.id===id);
            const release = QyFlowVersions.publish(workflow, workspace.studio);
            workflow.name = '我编辑的简报草稿';
            workspace.studio.automations.push({id:'upgrade-fixture-plan', name:'原计划', employeeId:id,
                enabled:false, runs:[{id:'upgrade-fixture-run', status:'complete',
                    snapshot:{employee:release.snapshot}}]});
            localStorage.workspace = JSON.stringify(workspace);
            return workflow;
        }""", installed_flow['id'])
        page.reload()
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')
        page.locator('#qy-rail').get_by_role('button', name='扩展中心', exact=True).click()
        tabs.get_by_role('button', name='DLC', exact=True).click()

        upgrade_bundle = json.loads(cloud_source)
        upgrade_bundle['manifest'].update(version='0.1.10', name='简报套件新版')
        workflow_document['workflow']['description'] = '最新版的简报定义'
        workflow_bytes = json.dumps(workflow_document, ensure_ascii=False).encode()
        upgrade_bundle['files'][0].update(sha256=sha256(workflow_bytes).hexdigest(),
                                          data=base64.b64encode(workflow_bytes).decode())
        upgrade_source = json.dumps(upgrade_bundle, ensure_ascii=False)
        upgrade_release = {**cloud_release, 'version':'0.1.10', 'name':'简报套件新版',
                           'sha256':sha256(upgrade_source.encode()).hexdigest()}
        before_upgrade = page.evaluate('JSON.parse(localStorage.workspace).studio')
        page.evaluate(set_cloud, [upgrade_release, upgrade_source])
        catalog_view.click()
        update = online.get_by_role('button', name='更新', exact=True)
        expect(update).to_have_attribute('title', '版本 0.1.10')

        page.evaluate('fixture.failWrites = true')
        update.click()
        expect(online.get_by_text('测试磁盘错误', exact=True)).to_be_visible()
        assert page.evaluate('JSON.parse(localStorage.workspace).studio') == before_upgrade
        page.evaluate('fixture.failWrites = false')
        update.click()
        expect(preview.get_by_text('已更新「简报套件新版」。', exact=True)).to_be_visible()
        expect(update).to_have_count(0)
        after_upgrade = page.evaluate('JSON.parse(localStorage.workspace).studio')
        assert len(after_upgrade['installedDlc']) == 1
        updated = after_upgrade['installedDlc'][0]
        assert updated['version'] == '0.1.10' and updated['enabled'] is False
        assert after_upgrade['automations'] == before_upgrade['automations']
        assert next(item for item in after_upgrade['employees'] if item['id'] == old_workflow['id']) == old_workflow
        added = [item for item in after_upgrade['employees'] if item['name'] == '官网简报工作流（DLC 0.1.10）']
        assert len(added) == 1 and added[0]['releases'] == [] and added[0]['description'] == '最新版的简报定义'
        assert updated['workflows'][-1]['sha256'] == sha256(workflow_bytes).hexdigest()
        for workflow_id in (old_workflow['id'], added[0]['id']):
            assert '所属 DLC 已停用' in page.evaluate('(id)=>QyStudio.workflowBlockReason(id)', workflow_id)
        installed_view.click()
        upgraded_switch = official.get_by_role('switch', name='简报套件新版 DLC', exact=True)
        expect(upgraded_switch).to_have_attribute('aria-checked', 'false')
        expect(installed_switch).to_have_count(0)

        page.reload()
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')
        page.locator('#qy-rail').get_by_role('button', name='扩展中心', exact=True).click()
        tabs.get_by_role('button', name='DLC', exact=True).click()
        expect(upgraded_switch).to_have_attribute('aria-checked', 'false')
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc[0]') == updated

        # An older publication cannot downgrade the receipt.
        page.evaluate(set_cloud, [{**cloud_release, 'version':'0.1.2'}, cloud_source])
        catalog_view.click()
        refresh_directory.click()
        expect(online.get_by_text('当前组织暂无可下载的 DLC。')).to_be_visible()
        expect(update).to_have_count(0)
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc[0].version') == '0.1.10'

        # A metadata-only catalog update does not add a second copy of a workflow.
        upgrade_bundle['manifest']['version'] = '0.1.11'
        upgrade_source = json.dumps(upgrade_bundle, ensure_ascii=False)
        upgrade_release.update(version='0.1.11', sha256=sha256(upgrade_source.encode()).hexdigest())
        page.evaluate(set_cloud, [upgrade_release, upgrade_source])
        refresh_directory.click()
        update.click()
        expect(preview.get_by_text('已更新「简报套件新版」。', exact=True)).to_be_visible()
        final_upgrade = page.evaluate('JSON.parse(localStorage.workspace).studio')
        assert len(final_upgrade['installedDlc']) == 1 and final_upgrade['installedDlc'][0]['version'] == '0.1.11'
        assert final_upgrade['installedDlc'][0]['enabled'] is False
        assert final_upgrade['employees'] == after_upgrade['employees']
        installed_view.click()
        expect(upgraded_switch).to_have_attribute('aria-checked', 'false')

        page_bundle = json.loads(package.read_text(encoding='utf-8'))
        page_manifest = page_bundle['manifest']
        page_manifest.update(id='demo.page-preview', name='网页套件示例')
        page_manifest['content'] = [item for item in page_manifest['content'] if item['kind'] == 'page']
        page_manifest['entrypoints'] = [item['id'] for item in page_manifest['content']]
        page_bundle['files'] = [item for item in page_bundle['files'] if item['path'].endswith('.html')]
        page_source = json.dumps(page_bundle, ensure_ascii=False)
        page_release = {**cloud_release, 'id':page_manifest['id'], 'name':page_manifest['name'],
                        'sha256':sha256(page_source.encode()).hexdigest()}
        page.evaluate(set_cloud, [page_release, page_source])
        workflow_switch = official.get_by_role('switch', name='工作流 DLC', exact=True)
        workflow_switch.click()
        expect(workflow_switch).to_have_attribute('aria-checked', 'false')
        catalog_view.click()
        refresh_directory.click()
        page_row = online.get_by_role('listitem').filter(has_text='网页套件示例')
        page_row.get_by_role('button', name='下载', exact=True).click()
        expect(page_row.get_by_role('button', name='收起预览')).to_have_attribute('aria-expanded', 'true')
        page_row.get_by_role('button', name='查看页面', exact=True).click()
        expect(page_row.locator('.dlc-page').get_by_role('heading', name='整理一份简报')).to_be_visible()
        page_row.get_by_role('button', name='收起预览').click()
        expect(page_row.get_by_role('button', name='预览', exact=True)).to_have_attribute('aria-expanded', 'false')
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc.length') == 1

        mixed_bundle = json.loads(package.read_text(encoding='utf-8'))
        mixed_bundle['manifest'].update(id='demo.cloud-preview', name='云端简报套件')
        workflow_item = next(item for item in mixed_bundle['manifest']['content'] if item['kind'] == 'workflow')
        workflow_file = next(item for item in mixed_bundle['files'] if item['path'] == workflow_item['path'])
        followup_item = {**workflow_item, 'id':'briefing-followup', 'path':'followup.json'}
        mixed_bundle['manifest']['content'].append(followup_item)
        mixed_bundle['manifest']['entrypoints'].append(followup_item['id'])
        mixed_bundle['files'].append({**workflow_file, 'path':followup_item['path']})
        mixed_source = json.dumps(mixed_bundle, ensure_ascii=False)
        mixed_release = {**cloud_release, 'id':'demo.cloud-preview', 'name':'云端简报套件',
                         'sha256':sha256(mixed_source.encode()).hexdigest()}
        page.evaluate(set_cloud, [mixed_release, mixed_source])

        catalog_view.click()
        refresh_directory.click()
        mixed_row = online.get_by_role('listitem').filter(has_text='云端简报套件')
        mixed_download = mixed_row.get_by_role('button', name='下载', exact=True)
        mixed_page = mixed_row.locator('.dlc-page').get_by_role('heading', name='整理一份简报')
        mixed_download.click()
        expect(mixed_row.get_by_text('启用工作流 DLC 后可安装。')).to_be_visible()
        expect(mixed_download).to_be_enabled()
        mixed_row.get_by_role('button', name='查看页面', exact=True).click()
        expect(mixed_page).to_be_visible()
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc.length') == 1

        installed_view.click()
        workflow_switch.click()
        expect(workflow_switch).to_have_attribute('aria-checked', 'true')
        catalog_view.click()
        page.evaluate('fixture.failWrites = true')
        mixed_download.click()
        expect(mixed_row.get_by_text('测试磁盘错误', exact=True)).to_be_visible()
        expect(mixed_page).to_be_visible()
        expect(mixed_download).to_be_enabled()
        page.evaluate('fixture.failWrites = false')
        mixed_download.click()
        expect(preview.get_by_text('已安装「云端简报套件」。', exact=True)).to_be_visible()
        expect(mixed_download).to_have_count(0)
        expect(mixed_page).to_be_visible()
        expect(catalog_view).to_have_attribute('aria-pressed', 'true')
        installed_view.click()
        expect(official.get_by_role('switch', name='云端简报套件 DLC', exact=True)).to_have_attribute('aria-checked','true')
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc.length') == 2
        assert page.evaluate("""JSON.parse(localStorage.workspace).studio.installedDlc
            .find(pkg=>pkg.id==='demo.cloud-preview').workflows.length""") == 2

        # A remount can still fetch and show the installed version's page from the DLC catalog.
        tabs.get_by_role('button', name='工作流', exact=True).click()
        tabs.get_by_role('button', name='DLC', exact=True).click()
        catalog_view.click()
        mixed_row.get_by_role('button', name='预览', exact=True).click()
        mixed_row.get_by_role('button', name='查看页面', exact=True).click()
        expect(mixed_row.locator('.dlc-page').get_by_role('heading', name='整理一份简报')).to_be_visible()
        expect(mixed_row.get_by_role('button', name='导入工作流', exact=True)).to_have_count(0)
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc.length') == 2
        # Extension releases are also accessible here and retain their manual import behavior.
        extension_bundle = json.loads(package.read_text(encoding='utf-8'))
        extension_bundle['manifest'].update(id='demo.org-extension', name='组织扩展套件')
        extension_source = json.dumps(extension_bundle, ensure_ascii=False)
        extension_release = {**cloud_release, 'id':'demo.org-extension', 'name':'组织扩展套件',
                             'kind':'extension', 'sha256':sha256(extension_source.encode()).hexdigest()}
        page.evaluate(set_cloud, [extension_release, extension_source])
        refresh_directory.click()
        extension_row = online.get_by_role('listitem').filter(has_text='组织扩展套件')
        extension_row.get_by_role('button', name='下载', exact=True).click()
        extension_row.get_by_role('button', name='查看页面', exact=True).click()
        expect(extension_row.locator('.dlc-page').get_by_role('heading', name='整理一份简报')).to_be_visible()
        employee_count = page.evaluate('JSON.parse(localStorage.workspace).studio.employees.length')
        extension_row.get_by_role('button', name='导入工作流', exact=True).click()
        editor = page.get_by_role('region', name='工作流编辑器', exact=True)
        expect(editor.get_by_role('heading', name='简报草稿', exact=True)).to_be_visible()
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.employees.length') == employee_count + 1
        assert page.evaluate('JSON.parse(localStorage.workspace).studio.installedDlc.length') == 2
        assert not errors, errors
        browser.close()

print('PASS: DLC catalog installation and upgrades, installed switches, local and catalog previews')
