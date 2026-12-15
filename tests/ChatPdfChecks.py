"""Exercise the packaged PDF reader through the normal chat composer."""
import base64
import json
import mimetypes
import os
import sys
from pathlib import Path
from urllib.parse import unquote, urlparse

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


def pdf_fixture():
    """Make five distinct pages, with an image-only page in the selected range."""
    def stream(data, settings=b''):
        return b'<< /Length %d %s >>\nstream\n'% (len(data), settings) + data + b'\nendstream'

    objects = [b'<< /Type /Catalog /Pages 2 0 R >>',
               b'<< /Type /Pages /Count 5 /Kids [5 0 R 7 0 R 9 0 R 11 0 R 13 0 R] >>',
               b'<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>',
               stream(b'\xff\0\0'*4, b'/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8')]
    for number, marker in enumerate(['FIRST_EXCLUDED', 'SECOND_EXCLUDED', 'THIRD_INCLUDED', None, 'FIFTH_INCLUDED']):
        objects.append(b'<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources '
                       b'<< /Font << /F1 3 0 R >> /XObject << /Im1 4 0 R >> >> /Contents %d 0 R >>' % (6 + 2*number))
        objects.append(stream(b'BT /F1 18 Tf 30 220 Td ('+marker.encode()+b') Tj ET'
                              if marker else b'q 260 0 0 260 20 20 cm /Im1 Do Q'))
    data = bytearray(b'%PDF-1.7\n')
    offsets = [0]
    for index, obj in enumerate(objects, 1):
        offsets.append(len(data))
        data.extend(b'%d 0 obj\n'% index + obj + b'\nendobj\n')
    xref = len(data)
    data.extend(b'xref\n0 %d\n0000000000 65535 f \n'% len(offsets))
    for offset in offsets[1:]:
        data.extend(b'%010d 00000 n \n'% offset)
    data.extend(b'trailer\n<< /Size %d /Root 1 0 R >>\nstartxref\n%d\n%%%%EOF\n'% (len(offsets), xref))
    return bytes(data)


web = Path(sys.argv[1]).resolve()
assert (web/'vendor/pdfjs/pdf.worker.js').is_file(), 'Run build.ps1 and pass the packaged web folder.'
document = json.dumps({'id': 'a'*64, 'name': '五页资料.pdf', 'base64': base64.b64encode(pdf_fixture()).decode()})
native = NATIVE.replace("case 'workspace.load':", r"""
      case 'file.open': if(a.kind==='pdf')return PDF_FIXTURE;break;
      case 'file.keepPdf': f.pinnedPdf=a.id;return true;
      case 'file.discardPdf': return true;
      case 'preview.layout': (f.layouts??=[]).push(a);return true;
      case 'preview.chatPdf': f.preview=a;return {kind:'native',name:a.name,id:'pdf-pane'};
      case 'image.store': f.scan=a.dataUrl;return {id:'b'.repeat(64)};
      case 'workspace.load':
""".replace('PDF_FIXTURE', document))


def route_assets(route):
    target = web / unquote(urlparse(route.request.url).path).lstrip('/')
    if not target.is_file():
        route.fulfill(status=404)
        return
    mime = 'text/javascript' if target.suffix=='.js' else (mimetypes.guess_type(str(target))[0] or 'application/octet-stream')
    route.fulfill(path=target, content_type=mime)


def run(browser, vision):
    context = browser.new_context(viewport={'width':1350, 'height':900}, locale='zh-CN')
    context.route('https://qiyao.example/**', route_assets)
    config = json.dumps({'ai':{'baseUrl':'http://localhost:12345/v1','model':'pdf-fixture','vision':vision}})
    context.add_init_script('localStorage.setItem("config", '+json.dumps(config)+');\n'+native)
    page = context.new_page()
    errors = []
    page.on('pageerror', lambda error:errors.append(str(error)))
    page.goto('https://qiyao.example/index.html')
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.get_by_role('button',name='对话工具').click()
    page.get_by_role('menuitem',name='添加资料').click()
    page.get_by_role('menuitem',name='添加 PDF').click()
    dialog = page.get_by_role('dialog',name='五页资料.pdf')
    pages = dialog.get_by_role('textbox',name='PDF 物理页码')
    pages.fill('6')
    dialog.get_by_role('button',name='添加所选页').click()
    expect(dialog.get_by_role('status')).to_contain_text('这份 PDF 共 5 页')
    assert not page.evaluate('Boolean(fixture.pinnedPdf)')
    pages.fill('3–5')
    if vision:
        dialog.get_by_role('checkbox').check()
    dialog.get_by_role('button',name='添加所选页').click()
    expect(dialog).not_to_be_visible()
    assert page.evaluate('fixture.pinnedPdf') == 'a'*64
    page.locator('#qy-prompt').fill('只整理这份 PDF 的所选页。')
    page.get_by_role('button',name='发送消息').click()
    page.wait_for_function('fixture.requests.length > 0')
    content = page.evaluate('fixture.requests.at(-1).messages.at(-1).content')
    payload = content[0]['text'] if vision else content
    assert 'FIRST_EXCLUDED' not in payload and 'SECOND_EXCLUDED' not in payload
    assert all(part in payload for part in ['第 3 页','第 4 页','第 5 页','THIRD_INCLUDED','FIFTH_INCLUDED'])
    if vision:
        assert content[1:] == [{'type':'image','id':'b'*64}], content
        assert page.evaluate('fixture.scan.startsWith("data:image/jpeg;base64,")')
    else:
        assert '请启用已配置的视觉模型' in payload
        assert not page.evaluate('Boolean(fixture.scan)')
    page.get_by_role('button',name='五页资料.pdf · 第 3、4、5 页').click()
    expect(page.get_by_role('tab',name='五页资料.pdf')).to_be_visible()
    assert page.evaluate('fixture.preview') == {'id':'a'*64,'name':'五页资料.pdf'}
    assert not errors, errors
    context.close()


with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles'])/'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    run(browser, False)
    run(browser, True)
    browser.close()

print('PASS: selected physical PDF pages, scan fallback, model payload and side preview handoff')
