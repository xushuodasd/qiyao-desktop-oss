"""Check local HTML in the isolated native Windows WebView2 preview.

    python tests/HtmlPreviewDesktopChecks.py dist/七曜/七曜.exe
"""

from base64 import b64decode
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from playwright.sync_api import expect, sync_playwright

from OfficialModelsDesktopChecks import Handler, MockService, devtools_url, seed_device
from WordPreviewChecks import close, connect


class ProbeHandler(Handler):
    def do_GET(self):
        if self.path == "/preview-probe":
            self.server.preview_requests.append(self.path)
            self.send_json(200, {"reached": True})
        else:
            super().do_GET()


def write_fixture(path, origin):
    reference = path.with_name("reference.png")
    reference.write_bytes(b64decode(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+X2xkAAAAASUVORK5CYII="
    ))
    path.write_text(f"""<!doctype html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8">
  <title>本地交互预览</title>
  <meta name="color-scheme" content="light dark">
  <style>body {{ font-family: sans-serif; }} main {{ min-height: 2400px; }}</style>
</head>
<body>
  <main>
    <h1>四季小账</h1>
    <form id="ledger">
      <button type="submit">保存支出</button>
    </form>
    <form id="outbound" action="{origin}/preview-probe">
      <button type="submit">尝试外发</button>
    </form>
    <form id="within-preview" action="?run=1" method="post">
      <button type="submit">尝试页内提交</button>
    </form>
    <p id="result"></p>
    <p id="network"></p>
    <p id="storage"></p>
    <p id="bridge"></p>
    <img id="external" src="{origin}/preview-probe" alt="">
    <img id="reference" src="reference.png" alt="">
    <img id="direct-file" src="{reference.as_uri()}" alt="">
  </main>
  <script>
    document.addEventListener('scrollend', () => document.documentElement.dataset.scroll = 'ended');
    document.querySelector('#ledger').onsubmit = event => {{
      event.preventDefault();
      document.querySelector('#result').textContent = '已保存 ¥12.30';
    }};
    fetch('{origin}/preview-probe').then(
      () => document.querySelector('#network').textContent = 'available',
      () => document.querySelector('#network').textContent = 'blocked'
    );
    try {{
      localStorage.setItem('preview-probe', 'value');
    }} catch (error) {{
      document.querySelector('#storage').textContent = error.name;
    }}
    const bridge = document.querySelector('#bridge');
    bridge.textContent = window.qy ? 'available' : 'blocked';
    if (window.chrome?.webview) {{
      try {{
        window.chrome.webview.addEventListener('message', event => {{
          if (event.data?.id === 'preview-probe') bridge.textContent = 'available';
        }});
        window.chrome.webview.postMessage({{id: 'preview-probe', method: 'local.status', args: {{}}}});
      }} catch {{ /* The preview cannot send messages through the trusted shell bridge. */ }}
    }}
  </script>
</body>
</html>""", encoding="utf-8")


def open_fixture(shell, origin):
    shell.wait_for_selector("body[data-ready=true]")
    seed = shell.evaluate("""async () => {
      const chat = crypto.randomUUID();
      const access = await qy.call('local.status', {chat});
      return {chat, root: access.root};
    }""")
    root = Path(seed["root"])
    root.mkdir(parents=True, exist_ok=True)
    fixture = root / "sketch.html"
    write_fixture(fixture, origin)
    shell.evaluate("""async ({chat, path, name}) => {
      const at = new Date().toISOString();
      await qy.call('workspace.update', {section: 'threads', value: [{
        id: chat, title: '本地网页验收', updatedAt: at, draft: '', refs: [],
        mode: {kind: 'chat', name: '通用对话'}, messages: [{
          id: crypto.randomUUID(), role: 'assistant', at, content: '记账草图',
          localFiles: [{path, name, change: 'created'}]
        }]
      }]});
    }""", {**seed, "path": str(fixture), "name": fixture.name})
    shell.reload()
    shell.wait_for_selector("body[data-ready=true]")
    shell.get_by_role("button", name="打开 sketch.html", exact=True).click()
    panel = shell.get_by_role("region", name="右侧预览")
    expect(panel.get_by_role("tab", name="sketch.html")).to_have_attribute("aria-selected", "true")
    expect(panel.locator(".qp-native")).to_have_attribute("data-ready", "", timeout=25000)
    expect(panel.locator(".qp-browserbar")).to_have_count(0)


def check_page(page, server):
    expect(page).to_have_title("本地交互预览")
    page.get_by_role("button", name="保存支出").click()
    expect(page.locator("#result")).to_have_text("已保存 ¥12.30")
    expect(page.locator("#network")).to_have_text("blocked")
    expect(page.locator("#storage")).to_have_text("SecurityError")
    assert page.locator("#reference").evaluate("image => image.naturalWidth") == 1
    assert page.locator("#direct-file").evaluate("image => image.naturalWidth") == 0
    assert server.preview_requests == [], server.preview_requests
    assert page.evaluate("window.origin") == "null"

    scrollbar = """() => {
      const style = part => getComputedStyle(document.documentElement, '::-webkit-scrollbar' + part);
      const thumb = style('-thumb');
      return [style('').width, style('-button').display, style('-track').backgroundColor,
        thumb.backgroundColor, thumb.borderLeftWidth];
    }"""
    for scheme in ("light", "dark"):
        page.emulate_media(color_scheme=scheme, forced_colors="none")
        style = page.evaluate(scrollbar)
        assert style[:3] == ["9px", "none", "rgba(0, 0, 0, 0)"], (scheme, style)
        assert style[3] in ("rgba(127, 127, 127, 0.6)", "rgba(127, 127, 127, 0.8)"), (scheme, style)
        assert style[4] == "2px", (scheme, style)
    page.emulate_media(forced_colors="active")
    assert page.evaluate(scrollbar)[0] != "9px"
    page.emulate_media(color_scheme="light", forced_colors="none")

    page.mouse.move(100, 100)
    for name, move in (
        ("wheel", lambda: page.mouse.wheel(0, 400)),
        ("keyboard", lambda: page.keyboard.press("PageDown")),
        ("touch", lambda: swipe_up(page)),
    ):
        start = page.evaluate("delete document.documentElement.dataset.scroll; scrollY")
        move()
        expect(page.locator("html"), f"{name} scrolling").to_have_attribute("data-scroll", "ended")
        assert page.evaluate("scrollY") > start, name
    expect(page.locator("#bridge")).to_have_text("blocked")
    print("PASS wheel, PageDown and touch scrolling in native WebView2")

    if os.environ.get("QIYAO_HTML_PREVIEW_SHOT"):
        page.evaluate("scrollTo(0, 0)")
        page.screenshot(path=os.environ["QIYAO_HTML_PREVIEW_SHOT"])

    address = page.url
    for form_id in ("outbound", "within-preview"):
        with page.expect_event("console", predicate=lambda message: "form-action" in message.text, timeout=5000):
            page.evaluate("id => document.getElementById(id).requestSubmit()", form_id)
        assert page.evaluate("location.href") == address
    assert page.evaluate("document.getElementById('result').textContent") == "已保存 ¥12.30"
    assert server.preview_requests == [], server.preview_requests


def swipe_up(page):
    viewport = page.evaluate("({x: innerWidth / 2, y: innerHeight * 3 / 4})")
    devtools = page.context.new_cdp_session(page)
    devtools.send("Emulation.setTouchEmulationEnabled", {"enabled": True})
    point = {"x": viewport["x"], "y": viewport["y"]}
    devtools.send("Input.dispatchTouchEvent", {"type": "touchStart", "touchPoints": [point]})
    for _ in range(6):
        point["y"] -= 24
        devtools.send("Input.dispatchTouchEvent", {"type": "touchMove", "touchPoints": [point]})
    devtools.send("Input.dispatchTouchEvent", {"type": "touchEnd", "touchPoints": []})


def main():
    app = Path(sys.argv[1]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="Qiyao-html-preview-", ignore_cleanup_errors=True) as temp:
        profile = Path(temp)
        with MockService() as server, sync_playwright() as playwright:
            server.RequestHandlerClass = ProbeHandler
            server.preview_requests = []
            seed_device(profile, server)
            env = dict(os.environ, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=
                       "--remote-debugging-address=127.0.0.1 --remote-debugging-port=0")
            env.pop("WEBVIEW2_USER_DATA_FOLDER", None)
            process = subprocess.Popen([str(app), "--data-dir", str(profile)], cwd=app.parent, env=env)
            try:
                browser = playwright.chromium.connect_over_cdp(devtools_url(process, profile))
                shell = next(tab for tab in browser.contexts[0].pages if tab.url == "https://qiyao.example/index.html")
                shell.set_viewport_size({"width": 1280, "height": 820})
                open_fixture(shell, server.origin)
                marker, = profile.glob("accounts/*/WebView/EBWebView/DevToolsActivePort")
                isolated = connect(marker.parents[2] / "PreviewWebView", playwright.chromium, process)
                preview = isolated.contexts[0].pages[0]
                check_page(preview, server)
            finally:
                close(process)
    print("PASS native HTML defaults to offline interaction with an isolated origin and accessible scrollbars")


if __name__ == "__main__":
    main()
