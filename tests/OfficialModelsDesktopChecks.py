"""Run the packaged Windows client against isolated loopback services.

    python tests/OfficialModelsDesktopChecks.py dist/七曜/七曜.exe --screenshots dist/official-models-qa

Requires Windows, WebView2 Runtime and Python Playwright. The synthetic saved
session drives native device renewal. DesktopAccountChecks covers first login.
"""

import argparse
import base64
from datetime import datetime, timedelta, timezone
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import os
from pathlib import Path
import re
import struct
import subprocess
import tempfile
from threading import Event, Thread
import time
from urllib.request import ProxyHandler, build_opener
import wave
import zlib

from playwright.sync_api import expect, sync_playwright


ORG = "bf2b7965-6202-484e-a2fa-923ec9939b69"
USER = "df0a69e1-e558-4df0-abbc-98d563c3ca96"
DEVICE = "5d02ceb8-6b88-431c-8074-0d4d95bedc3c"
REFRESH = "r" * 43
ACCESS = "qa-only-organization-access"
CUSTOM_KEY = "qa-only-custom-provider-key"
PROFILE = {"id": USER, "orgId": ORG, "orgName": "七曜验收团队", "displayName": "验收成员", "roles": ["owner"]}
PREFIX = f"/v1/orgs/{ORG}/qiyao"
MODEL = "qiyao-fixture-chat"
MODEL_NAME = "七曜对话模型"
CUSTOM_MODEL = "fixture-custom-chat"
FIRST_PROMPT = "请验证官方模型流式回复"
STOP_PROMPT = "请验证可以停止官方模型回复"
RETRY_PROMPT = "请检查本次对话的模型"
FIRST_DELTA = "官方模型正在流式回复"
FINAL_DELTA = "，模拟结算已完成。"
STOP_DELTA = "停止前已经显示的官方回复"
CUSTOM_REPLY = "已由自定义模型回复。"
TRACE_ID = "qa-official-insufficient-01"
MEDIA = "qiyao-fixture-vision"
MEDIA_NAME = "七曜多媒体模型"


def fixture_png():
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    dimensions = struct.pack(">IIBBBBB", 8, 6, 8, 2, 0, 0, 0)
    pixels = (b"\0" + bytes((164, 63, 45)) * 8) * 6
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", dimensions) + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b"")


def fixture_wav():
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as audio:
        audio.setparams((1, 2, 8000, 0, "NONE", "not compressed"))
        audio.writeframes(bytes(3200))
    return buffer.getvalue()


def fixture_pdf():
    objects = [b"<< /Type /Catalog /Pages 2 0 R >>", b"<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
               b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 72 72] >>"]
    document = io.BytesIO(b"%PDF-1.4\n")
    document.seek(0, io.SEEK_END)
    positions = []
    for index, value in enumerate(objects, 1):
        positions.append(document.tell())
        document.write(f"{index} 0 obj\n".encode() + value + b"\nendobj\n")
    xref = document.tell()
    document.write(b"xref\n0 4\n0000000000 65535 f \n")
    for position in positions:
        document.write(f"{position:010d} 00000 n \n".encode())
    document.write(f"trailer\n<< /Size 4 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode())
    return document.getvalue()


PNG = fixture_png()
WAV = fixture_wav()
MEDIA_INPUTS = {
    "file_parse": ("fixture.pdf", "application/pdf", fixture_pdf(), "解析文件", "已解析合成 PDF。", "page"),
    "transcription": ("fixture.wav", "audio/wav", WAV, "转写录音", "已转写合成录音。", "minute"),
    # The mock only inspects the MP4 file type box; it never decodes video frames.
    "video_understanding": ("fixture.mp4", "video/mp4", b"\x00\x00\x00\x18ftypisom\x00\x00\x02\x00isommp41",
                            "理解视频", "已理解合成视频。", "second"),
}
MEDIA_OUTPUTS = {"speech": ("合成语音", "audio/wav", WAV, "character"),
                 "image_generation": ("生成图片", "image/png", PNG, "image")}


def iso_now(**offset):
    return (datetime.now(timezone.utc) + timedelta(**offset)).isoformat()


class MockService(ThreadingHTTPServer):
    def __init__(self, custom=False):
        super().__init__(("127.0.0.1", 0), Handler)
        self.custom = custom
        self.origin = f"http://127.0.0.1:{self.server_port}"
        self.balance = 24.75
        self.renewals = 0
        self.pilot_reads = 0
        self.invocations = []
        self.custom_calls = []
        self.settled_keys = set()
        self.media_calls = []
        self.media_polls = []
        self.media_ready = set()
        self.finish_stream = Event()
        self.finish_cancelled_stream = Event()
        self.worker = Thread(target=self.serve_forever, daemon=True)

    def __enter__(self):
        self.worker.start()
        return self

    def __exit__(self, *_):
        self.finish_stream.set()
        self.finish_cancelled_stream.set()
        self.shutdown()
        self.server_close()
        self.worker.join()


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def send_json(self, status, value):
        body = json.dumps(value).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def expect_bearer(self, key):
        assert self.headers.get("Authorization") == f"Bearer {key}", "request used the wrong credential"

    def missing(self):
        self.send_json(404, {"code": "NOT_FOUND", "message": "fixture endpoint not found", "traceId": "qa-not-found"})

    def do_GET(self):
        if self.server.custom:
            self.missing()
            return
        self.expect_bearer(ACCESS)
        if self.path == "/v1/me":
            self.send_json(200, PROFILE)
        elif self.path == f"{PREFIX}/models":
            self.send_json(200, {"models": [
                {"id": MODEL, "displayName": MODEL_NAME, "enabled": True, "default": True,
                 "maxOutputTokens": 2048, "capabilities": ["chat"], "prices": [
                     {"capability": "chat", "unit": "input_tokens_1k", "pointsMicros": 125000},
                     {"capability": "chat", "unit": "output_tokens_1k", "pointsMicros": 500000},
                 ]},
                {"id": MEDIA, "displayName": MEDIA_NAME, "enabled": True, "default": False,
                 "maxOutputTokens": 4096, "capabilities": ["chat", "image_understanding", "web_search",
                      *MEDIA_INPUTS, *MEDIA_OUTPUTS], "prices": [
                     {"capability": "image_understanding", "unit": "image", "pointsMicros": 300000},
                 ]},
            ]})
        elif self.path == f"{PREFIX}/pilot":
            self.server.pilot_reads += 1
            balance = self.server.balance
            amount = round(balance * 10000)
            self.send_json(200, {
                "status": "active", "tier": "team", "managed": True, "enforced": True,
                "canRequestCredit": True, "canViewCreditRequests": True, "canOperate": False,
                "expiresAt": iso_now(days=7), "seatLimit": 3,
                "wallet": {"orgId": ORG, "currency": "CNY", "balanceMicros": amount,
                           "reservedMicros": 0, "availableMicros": amount,
                           "balancePoints": balance, "reservedPoints": 0, "availablePoints": balance,
                           "updatedAt": iso_now()},
            })
        elif self.path.startswith(f"{PREFIX}/model-invocations/"):
            identifier = self.path.rsplit("/", 1)[-1]
            capability = identifier.removeprefix("qa-")
            _, mime, contents, unit = MEDIA_OUTPUTS[capability]
            self.server.media_polls.append(identifier)
            if identifier in self.server.media_ready:
                self.send_json(200, self.media_result(capability, {"mediaType": mime, "data": base64.b64encode(contents).decode()}, unit))
            else:
                self.pending_media(capability)
        else:
            self.missing()

    def do_POST(self):
        length = int(self.headers.get("Content-Length", "0"))
        assert 0 < length <= 1024 * 1024
        body = json.loads(self.rfile.read(length))
        if self.server.custom:
            if self.path != "/v1/chat/completions":
                self.missing()
                return
            self.expect_bearer(CUSTOM_KEY)
            assert body["model"] == CUSTOM_MODEL
            self.server.custom_calls.append(body["messages"][-1]["content"])
            self.send_json(200, {"model": CUSTOM_MODEL, "choices": [{"message": {"content": CUSTOM_REPLY}}]})
        elif self.path == "/v1/auth/desktop/token":
            assert self.headers.get("Authorization") is None
            assert body == {"client_id": "qiyao-desktop", "grant_type": "refresh_token", "refresh_token": REFRESH}
            self.server.renewals += 1
            self.send_json(200, {"token": ACCESS, "refreshToken": REFRESH, "deviceId": DEVICE,
                                 "expiresAt": iso_now(minutes=15), "offlineUntil": iso_now(hours=1), "user": PROFILE})
        elif self.path == f"{PREFIX}/model-invocations":
            self.expect_bearer(ACCESS)
            key = self.headers.get("Idempotency-Key", "")
            assert re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._:-]{0,127}", key)
            if body["model"] == MEDIA:
                self.invoke_media(body, key)
                return
            assert body["model"] == MODEL and body["capability"] == "chat" and body["stream"] is True
            prompt = body["input"]["messages"][-1]["content"]
            self.server.invocations.append((key, prompt))
            if self.server.balance <= 0:
                self.send_json(402, {"code": "INSUFFICIENT_BALANCE", "message": "insufficient points", "traceId": TRACE_ID})
                return
            assert prompt in (FIRST_PROMPT, STOP_PROMPT)
            self.stream_official(key, prompt)
        else:
            self.missing()

    def media_result(self, capability, result, unit):
        return {"id": f"qa-{capability}", "model": MEDIA, "capability": capability, "status": "completed",
                "result": result, "usage": {unit: 1}, "pointsMicros": 250000}

    def pending_media(self, capability):
        self.send_json(202, {"id": f"qa-{capability}", "model": MEDIA, "capability": capability, "status": "running"})

    def invoke_media(self, body, key):
        capability = body["capability"]
        self.server.media_calls.append((capability, key))
        request = body["input"]
        if capability in MEDIA_INPUTS:
            filename, mime, contents, _, text, unit = MEDIA_INPUTS[capability]
            assert body["stream"] is False
            assert request["attachments"] == [{"name": filename, "mimeType": mime, "data": base64.b64encode(contents).decode()}]
            result = {"pages": [{"index": 0, "text": text}]} if capability == "file_parse" else {"text": text}
            if capability == "video_understanding":
                assert request["messages"][-1]["role"] == "user"
                self.send_json(200, {"choices": [{"message": {"content": text}}], "deos": {
                    "trace_id": "qa-video", "points_micros": 250000, "usage_units": {"second": 1}}})
            else:
                self.send_json(200, self.media_result(capability, result, unit))
        elif capability in MEDIA_OUTPUTS:
            assert body["stream"] is False and request == {"text": "合成结果验收"}
            self.pending_media(capability)
        elif capability == "web_search":
            self.send_json(200, {"choices": [{"message": {"content": "已完成模拟联网搜索。"}}], "sources": [
                {"title": "合成来源", "url": "https://example.com/"}, {"title": "不受支持的来源", "url": "file:///C:/fixture"},
            ]})
        else:
            assert capability == "image_understanding"
            attachment, = request["attachments"]
            assert set(attachment) == {"name", "mimeType", "data"}
            assert attachment["name"] == "image-1.jpg" and attachment["mimeType"] == "image/jpeg"
            assert base64.b64decode(attachment["data"], validate=True).startswith(b"\xff\xd8\xff")
            self.send_json(200, {"choices": [{"message": {"content": "已理解合成截图。"}}]})

    def write_sse(self, value, event=None):
        event_line = f"event: {event}\n" if event else ""
        data = value if isinstance(value, str) else json.dumps(value)
        self.wfile.write(f"{event_line}data: {data}\n\n".encode("utf-8"))
        self.wfile.flush()

    def stream_official(self, key, prompt):
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.end_headers()
        if prompt == STOP_PROMPT:
            self.write_sse({"choices": [{"index": 0, "delta": {"content": STOP_DELTA}}]})
            self.server.finish_cancelled_stream.wait(15)
            return
        self.write_sse({"model": MODEL, "choices": [{"index": 0, "delta": {"content": FIRST_DELTA}}]})
        if not self.server.finish_stream.wait(15):
            return
        if key not in self.server.settled_keys:
            self.server.settled_keys.add(key)
            self.server.balance -= 0.25
        self.write_sse({"model": MODEL, "choices": [{"index": 0, "delta": {"content": FINAL_DELTA}, "finish_reason": "stop"}]})
        self.write_sse({"trace_id": "qa-official-settlement-01", "points_micros": 250000,
                        "usage": {"prompt_tokens": 1000, "completion_tokens": 250},
                        "usage_units": {"input_tokens_1k": 1, "output_tokens_1k": 0.25}}, "deos")
        self.write_sse("[DONE]")


def seed_device(root, server):
    """Only write synthetic credentials to the profile created for this run."""
    powershell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    seed = {"endpoint": server.origin, "refreshToken": REFRESH, "deviceId": DEVICE,
            "offlineUntil": iso_now(hours=1), "verifiedAt": iso_now(), "user": PROFILE}
    env = dict(os.environ, QIYAO_TEST_DEVICE_FILE=str(root / "desktop-account.dpapi"))
    protect = """
        $ErrorActionPreference = 'Stop'
        Add-Type -AssemblyName System.Security
        $value = [Text.Encoding]::UTF8.GetBytes([Console]::In.ReadToEnd())
        $encrypted = [Security.Cryptography.ProtectedData]::Protect($value, $null, 'CurrentUser')
        [IO.File]::WriteAllBytes($env:QIYAO_TEST_DEVICE_FILE, $encrypted)
    """
    subprocess.run([str(powershell), "-NoProfile", "-NonInteractive", "-Command", protect],
                   input=json.dumps(seed), text=True, check=True, timeout=15, env=env,
                   creationflags=subprocess.CREATE_NO_WINDOW)


def devtools_url(process, root):
    local_http = build_opener(ProxyHandler({}))
    deadline = time.monotonic() + 35
    while time.monotonic() < deadline and process.poll() is None:
        for marker in root.glob("accounts/*/WebView/EBWebView/DevToolsActivePort"):
            try:
                port = int(marker.read_text(encoding="utf-8").splitlines()[0])
                base = f"http://127.0.0.1:{port}"
                with local_http.open(f"{base}/json/list", timeout=1) as response:
                    targets = json.load(response)
                if any(target["url"] == "https://qiyao.example/index.html" for target in targets):
                    return base
            except (OSError, ValueError, IndexError):
                pass
        time.sleep(0.15)
    raise AssertionError("isolated Windows WebView2 did not start on its loopback DevTools port")


def use_command(page, name):
    page.keyboard.press("Control+k")
    commands = page.locator("#qy-dialog")
    commands.get_by_role("searchbox").fill(name)
    commands.locator(".qy-row").filter(has=page.get_by_text(name, exact=True)).click()


def open_model_settings(page):
    use_command(page, "模型设置")
    settings = page.locator("#qy-settings")
    expect(settings).to_be_visible()
    return settings


def add_custom_provider(settings, provider):
    settings.get_by_role("tab", name="自定义模型", exact=True).click()
    settings.get_by_role("button", name="＋ 添加模型", exact=True).click()
    settings.get_by_label("提供商名称").fill("验收自定义连接")
    settings.get_by_label("服务根地址").fill(f"{provider.origin}/v1")
    settings.get_by_label("API Key", exact=True).fill(CUSTOM_KEY)
    settings.get_by_label("手动添加模型 ID").fill(CUSTOM_MODEL)
    settings.get_by_role("button", name="保存", exact=True).click()
    custom = settings.get_by_role("tabpanel", name="自定义模型", exact=True)
    expect(custom.get_by_role("status")).to_contain_text("已保存")


def send_message(page, text=None):
    if text is not None:
        page.locator("#qy-prompt").fill(text)
    page.get_by_role("button", name="发送消息", exact=True).click()


def screenshot(page, directory, name):
    if directory is not None:
        page.screenshot(path=str(directory / name), animations="disabled")


def use_official_capability(page, name, attachment=None):
    page.get_by_role("button", name="对话工具").click()
    page.get_by_role("menuitem", name="官方模型能力").click()
    control = page.get_by_role("menuitem", name=name, exact=True)
    if attachment is None:
        control.click()
    else:
        filename, mime, contents = attachment
        with page.expect_file_chooser() as chooser:
            control.click()
        chooser.value.set_files({"name": filename, "mimeType": mime, "buffer": contents})


def exercise_media(page, os_service, root):
    os_service.balance = 24
    page.keyboard.press("Control+n")
    page.get_by_role("button", name="选择模型", exact=True).click()
    page.get_by_role("option", name=MEDIA_NAME, exact=True).click()
    feed = page.locator("#qy-feed")
    use_official_capability(page, "联网搜索")
    send_message(page, "查找合成公开来源")
    expect(feed).to_contain_text("已完成模拟联网搜索。")
    feed.get_by_text("网页来源").click()
    expect(feed.get_by_role("button", name="合成来源")).to_be_visible()
    expect(feed.get_by_text("不受支持的来源")).to_have_count(0)

    page.evaluate("""encoded => {
        const bytes=Uint8Array.from(atob(encoded), byte=>byte.charCodeAt(0));
        const files=new DataTransfer();
        files.items.add(new File([bytes],'fixture.png',{type:'image/png'}));
        document.querySelector('#qy-prompt').dispatchEvent(new ClipboardEvent('paste',{clipboardData:files,bubbles:true}));
    }""", base64.b64encode(PNG).decode())
    expect(page.locator("#qy-refs").get_by_role("button", name="查看图片 fixture.png")).to_be_visible()
    send_message(page, "描述合成截图")
    expect(feed).to_contain_text("已理解合成截图。")

    for filename, mime, contents, action, text, _ in MEDIA_INPUTS.values():
        use_official_capability(page, action, (filename, mime, contents))
        send_message(page)
        expect(feed).to_contain_text(text)

    for capability, (action, mime, contents, _) in MEDIA_OUTPUTS.items():
        use_official_capability(page, action)
        send_message(page, "合成结果验收")
        page.wait_for_function("!QyApp.busy()")
        message = feed.locator("article").last
        expect(message).to_contain_text(action + "进行中")
        page.evaluate("QyApp.flush()")
        os_service.media_ready.add(f"qa-{capability}")
        page.reload()
        expect(page.locator("#qy-prompt")).to_be_enabled()
        expect(message.get_by_role("button", name="保存结果")).to_be_visible()
        if mime == "audio/wav":
            player = message.locator("audio[controls]")
            expect(player).to_be_visible()
            player.evaluate("player => player.load()")
            page.wait_for_function("document.querySelector('#qy-feed audio')?.duration > 0")
        else:
            expect(message.get_by_role("img", name=action, exact=True)).to_be_visible()
        extension = mime.split("/", 1)[1]
        artifact = hashlib.sha256(contents).hexdigest() + "." + extension
        stored, = root.glob("accounts/*/official-model-results/" + artifact)
        assert stored.read_bytes() == contents
        page.evaluate("QyApp.flush()")
        page.reload()
        message.get_by_role("button", name="加载结果").click()
        expect(message.get_by_role("button", name="保存结果")).to_be_visible()
    called = [capability for capability, _ in os_service.media_calls]
    assert called == ["web_search", "image_understanding", *MEDIA_INPUTS, *MEDIA_OUTPUTS]
    assert len({key for _, key in os_service.media_calls}) == len(called)
    assert set(os_service.media_polls) == {f"qa-{capability}" for capability in MEDIA_OUTPUTS}


def exercise(page, os_service, custom, shots, root):
    expect(page.locator("#qy-prompt")).to_be_enabled()
    assert os_service.renewals == 1, "native process did not restore the synthetic device through the OS"
    settings = open_model_settings(page)
    settings.get_by_role("tab", name="官方模型", exact=True).click()
    expect(settings.get_by_text(MODEL_NAME, exact=True)).to_be_visible()
    expect(settings).to_contain_text(PROFILE["orgName"])
    expect(settings.locator(".qs-qiyao-points")).to_contain_text("24.75")
    expect(settings.get_by_text("全局默认", exact=True)).to_be_visible()
    expect(settings.get_by_text("1,000 输入 Token", exact=False)).to_be_visible()
    screenshot(page, shots, "official-models.png")

    settings.get_by_role("button", name="关闭设置", exact=True).click()
    use_command(page, "通用对话")
    feed = page.locator("#qy-feed")
    send_message(page, FIRST_PROMPT)
    expect(feed).to_contain_text(FIRST_DELTA)
    expect(feed).not_to_contain_text(FINAL_DELTA)
    refresh_before_settlement = os_service.pilot_reads
    os_service.finish_stream.set()
    expect(feed).to_contain_text(FIRST_DELTA + FINAL_DELTA)
    expect(page.get_by_role("button", name="发送消息", exact=True)).to_be_visible()
    expect(feed.get_by_role("list", name="本次调用用量")).to_contain_text("0.25 七曜点数")
    page.wait_for_function("QyOfficialModels.points() === 24.5")
    assert os_service.pilot_reads > refresh_before_settlement

    send_message(page, STOP_PROMPT)
    expect(feed).to_contain_text(STOP_DELTA)
    page.get_by_role("button", name="停止回复", exact=True).click()
    expect(page.get_by_role("button", name="发送消息", exact=True)).to_be_visible()
    expect(feed).to_contain_text(STOP_DELTA)
    os_service.finish_cancelled_stream.set()

    settings = open_model_settings(page)
    settings.get_by_role("tab", name="官方模型", exact=True).click()
    expect(settings.locator(".qs-qiyao-points")).to_contain_text("24.5")
    add_custom_provider(settings, custom)
    settings.get_by_role("button", name="关闭设置", exact=True).click()

    os_service.balance = 0
    send_message(page, RETRY_PROMPT)
    error = feed.locator("article").filter(has_text=TRACE_ID)
    expect(error.get_by_role("button", name="查看额度", exact=True)).to_be_visible()
    switch = error.get_by_role("button", name="切换模型", exact=True)
    expect(switch).to_be_visible()
    assert not custom.custom_calls, "point failure triggered a custom request"
    screenshot(page, shots, "official-points-insufficient.png")

    switch.click()
    page.get_by_role("option", name=CUSTOM_MODEL, exact=True).click()
    expect(page.locator("#qy-model-name")).to_have_text(CUSTOM_MODEL)
    expect(page.locator("#qy-model-switch")).not_to_contain_text("供应商账号计费")
    assert not custom.custom_calls, "selecting a custom model started a request"
    error.get_by_role("button", name="放回输入框", exact=True).click()
    expect(page.locator("#qy-prompt")).to_have_value(RETRY_PROMPT)
    send_message(page)
    expect(feed).to_contain_text(CUSTOM_REPLY)
    assert custom.custom_calls == [RETRY_PROMPT]
    assert [prompt for _, prompt in os_service.invocations] == [FIRST_PROMPT, STOP_PROMPT, RETRY_PROMPT]
    assert len({key for key, _ in os_service.invocations}) == 3 and len(os_service.settled_keys) == 1
    exercise_media(page, os_service, root)


def run(client, screenshots):
    with MockService() as os_service, MockService(custom=True) as custom:
        with tempfile.TemporaryDirectory(prefix="qiyao-official-models-", ignore_cleanup_errors=True) as name:
            root = Path(name)
            seed_device(root, os_service)
            env = dict(os.environ, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=(
                "--disable-background-networking --remote-debugging-address=127.0.0.1 --remote-debugging-port=0"))
            env.pop("WEBVIEW2_USER_DATA_FOLDER", None)
            process = subprocess.Popen([str(client), "--data-dir", str(root)], cwd=client.parent, env=env)
            try:
                endpoint = devtools_url(process, root)
                with sync_playwright() as playwright:
                    browser = playwright.chromium.connect_over_cdp(endpoint, timeout=10000)
                    context = browser.contexts[0]
                    context.set_default_timeout(10000)
                    page = next(page for page in context.pages if page.url == "https://qiyao.example/index.html")
                    exercise(page, os_service, custom, screenshots, root)
            finally:
                if process.poll() is None:
                    process.terminate()
                process.wait(timeout=10)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("client", type=Path, help="compiled 七曜.exe")
    parser.add_argument("--screenshots", type=Path)
    args = parser.parse_args()
    client = args.client.resolve(strict=True)
    if args.screenshots:
        args.screenshots.mkdir(parents=True, exist_ok=True)
    run(client, args.screenshots)
    print(f"PASS: Win32 device renewal, official SSE and 402, explicit custom retry, official media (fixture trace {TRACE_ID})")
