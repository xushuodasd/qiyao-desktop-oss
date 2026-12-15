"""Native Windows regression for Office previews and draft production.

Build 七曜.exe and pass its absolute path as QIYAO_TEST_APP_PATH.
The test creates an isolated workspace and a synthetic DOCX.
"""

import ctypes
from ctypes import wintypes
from io import BytesIO
import os
from pathlib import Path
import subprocess
import tempfile
import time
from zipfile import ZipFile

from playwright.sync_api import expect, sync_playwright
from PIL import Image


def write_document(path):
    content_types = """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
      <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
      <Default Extension="xml" ContentType="application/xml"/>
      <Override PartName="/word/document.xml"
        ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
      <Override PartName="/word/header1.xml"
        ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml"/>
    </Types>"""
    package_relationships = """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"
        Target="word/document.xml"/>
    </Relationships>"""
    document_relationships = """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
      <Relationship Id="header" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/header"
        Target="header1.xml"/>
    </Relationships>"""
    word_xml = 'http://schemas.openxmlformats.org/wordprocessingml/2006/main'
    header = f'<w:hdr xmlns:w="{word_xml}"><w:p><w:r><w:t>Word 验收页眉</w:t></w:r></w:p></w:hdr>'
    long_body = ''.join(f'<w:p><w:r><w:t>需滚动查看的正文 {i}</w:t></w:r></w:p>' for i in range(80))
    document = f"""<w:document xmlns:w="{word_xml}"
       xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
      <w:body>
        <w:p><w:pPr><w:jc w:val="center"/></w:pPr>
          <w:r><w:rPr><w:b/><w:i/><w:color w:val="264C6D"/><w:sz w:val="52"/></w:rPr><w:t>版式校对</w:t></w:r>
        </w:p>
        <w:tbl><w:tr>
          <w:tc><w:tcPr><w:shd w:fill="EAEFF4"/></w:tcPr><w:p><w:r><w:t>事项</w:t></w:r></w:p></w:tc>
          <w:tc><w:p><w:r><w:t>负责人</w:t></w:r></w:p></w:tc>
        </w:tr></w:tbl>
        <w:p><w:r><w:br w:type="page"/></w:r></w:p>
        {long_body}
        <w:p><w:r><w:t>最后一段：验收锚点</w:t></w:r></w:p>
        <w:sectPr><w:headerReference w:type="default" r:id="header"/>
          <w:pgSz w:w="12240" w:h="15840"/>
          <w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="720" w:footer="720"/>
        </w:sectPr>
      </w:body>
    </w:document>"""
    with ZipFile(path, 'w') as archive:
        for name, xml in {
            '[Content_Types].xml': content_types,
            '_rels/.rels': package_relationships,
            'word/_rels/document.xml.rels': document_relationships,
            'word/document.xml': document,
            'word/header1.xml': header,
        }.items():
            archive.writestr(name, xml)


def connect(runtime, chromium, process):
    port_file = runtime / 'EBWebView' / 'DevToolsActivePort'
    deadline = time.monotonic() + 35
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError(f'七曜 exited early with status {process.returncode}')
        try:
            port = int(port_file.read_text(encoding='ascii').splitlines()[0])
            return chromium.connect_over_cdp(f'http://127.0.0.1:{port}', timeout=2000)
        except (OSError, IndexError, ValueError):
            time.sleep(.2)
    raise RuntimeError(f'WebView2 debugging port unavailable for {runtime.name}')


def close(process):
    if process.poll() is not None:
        return
    user32 = ctypes.WinDLL('user32')
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user32.EnumWindows.argtypes = [callback, wintypes.LPARAM]
    user32.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user32.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]

    @callback
    def window(hwnd, _):
        owner = wintypes.DWORD()
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
        if owner.value == process.pid:
            user32.PostMessageW(hwnd, 0x0010, 0, 0)
        return True

    user32.EnumWindows(window, 0)
    try:
        process.wait(timeout=15)
    except subprocess.TimeoutExpired:
        process.terminate()
        process.wait(timeout=5)


def main():
    app = Path(os.environ['QIYAO_TEST_APP_PATH']).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix='Qiyao-word-check-', ignore_cleanup_errors=True) as temporary, sync_playwright() as p:
        profile = Path(temporary)
        (profile / 'library-root.txt').write_text(str(profile / 'library'), encoding='utf8')
        env = dict(os.environ, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS='--remote-debugging-port=0 --remote-debugging-address=127.0.0.1')
        process = subprocess.Popen([str(app), '--data-dir', str(profile)], env=env)
        try:
            shell = connect(profile / 'WebView', p.chromium, process)
            page = shell.contexts[0].pages[0]
            page.wait_for_function('window.QY_APP_READY')
            seed = page.evaluate("""async()=>{const chat=crypto.randomUUID(),access=await qy.call('local.status',{chat});
                return {chat,root:access.root};}""")
            folder = Path(seed['root'])
            folder.mkdir(parents=True, exist_ok=True)
            fixture = folder / '版式校对.docx'
            write_document(fixture)
            page.evaluate("""async ({chat,path,name})=>{
              const at=new Date().toISOString();
              await qy.call('workspace.update',{section:'threads',value:[{id:chat,title:'Word 版式验收',updatedAt:at,draft:'',refs:[],
                mode:{kind:'chat',name:'通用对话'},messages:[{id:crypto.randomUUID(),role:'assistant',at,content:'长文档测试',
                  localFiles:[{path,name,change:'created'}]}]}]});
            }""", {**seed, 'path': str(fixture), 'name': fixture.name})
            page.reload()
            page.wait_for_function('window.QY_APP_READY')
            page.get_by_role('button', name='打开 版式校对.docx').click()
            preview = page.get_by_role('region', name='右侧预览').locator('.qp-native')
            expect(preview).to_have_attribute('data-ready', '', timeout=25000)
            expect(preview).to_have_attribute('data-title', 'Word 文档已加载')
            isolated = connect(profile / 'PreviewWebView', p.chromium, process)
            word = isolated.contexts[0].pages[0]
            expect(word.locator('section.qya-word')).to_have_count(2)
            expect(word.locator('header').get_by_text('Word 验收页眉').first).to_be_visible()
            heading = word.locator('article').get_by_text('版式校对', exact=True)
            style = heading.evaluate("""element=>({color:getComputedStyle(element).color,
                size:parseFloat(getComputedStyle(element).fontSize),weight:getComputedStyle(element).fontWeight,
                emphasis:getComputedStyle(element).fontStyle,align:getComputedStyle(element.closest('p')).textAlign})""")
            assert style['color'] == 'rgb(38, 76, 109)' and style['size'] > 34 and style['weight'] == '700' and style['emphasis'] == 'italic' and style['align'] == 'center', style
            expect(word.get_by_role('cell', name='事项')).to_have_css('background-color', 'rgb(234, 239, 244)')
            sizes = word.evaluate("""()=>({height:innerHeight,content:document.scrollingElement.scrollHeight,
                width:innerWidth,contentWidth:document.scrollingElement.scrollWidth})""")
            assert sizes['content'] > sizes['height'], sizes
            assert sizes['contentWidth'] <= sizes['width'] + 2, sizes
            word.get_by_role('button', name='实际大小').click()
            expect(word.locator('#scale')).to_have_text('Word · 100%')
            word.get_by_role('button', name='适应宽度').click()
            word.mouse.move(sizes['width'] / 2, sizes['height'] / 2)
            word.mouse.wheel(0, sizes['content'])
            word.wait_for_function("""()=>{const marker=[...document.querySelectorAll('article p')]
                .find(element=>element.innerText.includes('最后一段：验收锚点'));
                const rect=marker?.getBoundingClientRect();
                return document.scrollingElement.scrollTop>0 && rect?.bottom<=innerHeight && rect.top>=0;
            }""")
            print('PASS native DOCX formatting, header, table, page breaks, zoom and wheel scrolling')

            page.get_by_role('button', name='资料库', exact=True).click()
            page.get_by_role('button', name='新建文档', exact=True).click()
            editor=page.locator('#qy-dialog')
            editor.get_by_label('文档名称').fill('会议交付稿')
            editor.get_by_label('正文').fill(
                '## 本周进展\n已经完成 **交付核对**。\n- 确认负责人\n\n'
                '| 负责人 | 事项 |\n| --- | --- |\n| 小林 | 复核报告 |\n\n'
                '## 下周安排\n- 提交新版本')
            editor.get_by_role('button', name='保存文档').click()
            doc=page.locator('.lib-reader')
            preview_menu=doc.locator('.lib-format-menu').filter(has_text='右侧预览')
            preview_menu.locator('summary').click()
            preview_menu.get_by_role('button',name='Word (.docx)',exact=True).click()
            expect(preview).to_have_attribute('data-title','Word 文档已加载',timeout=25000)
            expect(word.locator('#pages').get_by_text('会议交付稿',exact=True)).to_be_visible()
            expect(word.locator('#pages').get_by_text('交付核对',exact=True)).to_have_css('font-weight','700')
            expect(word.locator('#pages').get_by_role('cell',name='小林')).to_be_visible()

            page.get_by_role('button', name='资料库', exact=True).click()
            page.get_by_role('button', name='会议交付稿.md', exact=True).click()
            preview_menu.locator('summary').click()
            preview_menu.get_by_role('button',name='PowerPoint (.pptx)',exact=True).click()
            expect(preview).to_have_attribute('data-title','PowerPoint 文档已加载',timeout=25000)
            image=word.get_by_role('img',name='幻灯片 1')
            expect(image).to_be_visible()
            expect(word.get_by_label('选择幻灯片')).to_have_value('0')
            slide_one=image.screenshot()
            with Image.open(BytesIO(slide_one)) as pixels:
                colors={color:count for count,color in pixels.convert('RGB').getcolors(pixels.width*pixels.height)}
                assert colors.get((247,246,240),0) > pixels.width*pixels.height*.5
                assert colors.get((37,115,99),0) > 12, 'PowerPoint 顶部形状未显示'
            word.get_by_role('button',name='下一页').click()
            expect(word.get_by_role('img',name='幻灯片 2')).to_be_visible()
            expect(word.get_by_label('选择幻灯片')).to_have_value('1')
            assert word.locator('#slide').screenshot()!=slide_one
            expect(word.get_by_role('button',name='下一页')).to_be_disabled()
            word.keyboard.press('ArrowLeft')
            expect(word.get_by_role('img',name='幻灯片 1')).to_be_visible()
            print('PASS native Word draft typography and table, plus visual PowerPoint rendering and navigation')
        finally:
            close(process)


if __name__ == '__main__':
    main()
