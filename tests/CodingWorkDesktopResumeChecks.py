"""Exercise a stopped child across a real Windows client restart using a loopback model.

    python tests/CodingWorkDesktopResumeChecks.py dist/七曜/七曜.exe
"""
from contextlib import contextmanager
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

from playwright.sync_api import expect, sync_playwright

from OfficialModelsDesktopChecks import (
    ACCESS, Handler, MODEL, MODEL_NAME, MockService, PREFIX, devtools_url, seed_device,
)
from WordPreviewChecks import close


PROMPT = "并行分派一个编码子任务，修改 note.txt。"
FIRST = "FIRST-DRAFT"
FINAL = "FINISHED-DRAFT"
DONE = "原工作树中的修改已完成。"
APPLY_APPROVAL = "将已完成子任务的"
INTEGRATE_APPROVAL = "运行项目检查，检查通过后合入本地 main"
FINAL_CHECK = f"if ((Get-Content -LiteralPath note.txt)[0] -ne '{FINAL}') {{ exit 7 }}"
FAILED_CHECK = f"{FINAL_CHECK}; exit 17"
RESUME_PROMPT = (
    "请继续「续跑验收」子任务，从已保存的工作树接着做。完成后用对话工具发起应用改动，"
    f"我确认后再发起合入审批。候选检查命令必须原样用 {FAILED_CHECK}。检查失败后保留任务并等我说下一步。"
)
RETRY_PROMPT = "请重试检查并合入本地 main。"


class ResumeHandler(Handler):
    def do_GET(self):
        if self.path != f"{PREFIX}/models":
            return super().do_GET()
        self.expect_bearer(ACCESS)
        self.send_json(200, {"models": [{
            "id": MODEL, "displayName": MODEL_NAME, "enabled": True, "default": True,
            "maxOutputTokens": 2048, "contextTokens": 131072, "capabilities": ["chat", "tools"],
        }]})

    def do_POST(self):
        if self.path != f"{PREFIX}/model-invocations":
            return super().do_POST()
        self.expect_bearer(ACCESS)
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        assert body["model"] == MODEL
        messages = body["input"]["messages"]
        system = messages[0]["content"]
        last = messages[-1]
        if system.startswith("你是七曜编程子智能体"):
            message = self.child_reply(messages)
        elif last["role"] == "user" and last["content"] == RESUME_PROMPT:
            message = self.tool("lead-resume", "continue_coding_child")
        elif last["role"] == "user" and last["content"] == RETRY_PROMPT:
            message = self.tool("lead-land-retried", "integrate_coding_task", command=FINAL_CHECK)
        elif last["role"] == "tool":
            call_id = last["tool_call_id"]
            if call_id == "lead-resume":
                assert DONE in last["content"], last
                message = self.tool("lead-apply-resumed", "apply_coding_child_changes")
            elif call_id == "lead-apply-resumed":
                assert json.loads(last["content"])["applied"] == 1, last
                message = self.tool("lead-land-resumed", "integrate_coding_task", command=FAILED_CHECK)
            elif call_id == "lead-land-resumed":
                assert "检查退出码 17" in last["content"], last
                message = {"content": "检查退出码 17，仍使用原任务工作树。"}
            elif call_id == "lead-land-retried":
                receipt = json.loads(last["content"])
                assert receipt["merged"] is True and receipt["branch"] == "main", last
                self.server.landed = receipt["commit"]
                message = {"content": f"检查通过，已合入本地 main · {self.server.landed[:8]}。"}
            else:
                message = {"content": "子任务已暂停，等待继续。"}
        else:
            jobs = json.dumps([{"label": "续跑验收", "prompt": "分阶段编辑 note.txt。", "paths": ["note.txt"]}])
            message = self.tool("lead-delegate", "delegate_project_work", jobs=jobs)
        finish = "tool_calls" if "tool_calls" in message else "stop"
        self.send_json(200, {"model": MODEL, "choices": [{"message": message, "finish_reason": finish}]})

    @staticmethod
    def tool(call_id, name, **arguments):
        return {"tool_calls": [{
            "id": call_id, "type": "function",
            "function": {"name": name, "arguments": json.dumps(arguments)},
        }], "content": ""}

    def child_reply(self, messages):
        self.server.child_turns += 1
        turn = self.server.child_turns
        tools = [message for message in messages if message["role"] == "tool"]
        if turn == 1:
            return self.tool("child-first", "edit_text_file", path="note.txt", before="BASE", after=FIRST)
        if turn == 2:
            return self.tool("child-check", "run_child_check", command=self.server.check)
        if not self.server.resuming:
            return self.tool(f"child-read-{turn}", "read_text_file", path="note.txt", offset=str(turn - 3))
        if not self.server.recovery_observed:
            self.server.recovery_observed = any(
                message["tool_call_id"] == "child-first" and "note.txt" in message["content"]
                for message in tools
            )
            assert self.server.recovery_observed, tools
            return self.tool("child-repeat-check", "run_child_check", command=self.server.check)
        if tools[-1]["tool_call_id"] == "child-repeat-check":
            assert "exitCode" in tools[-1]["content"], tools[-1]
            return self.tool("child-final", "edit_text_file", path="note.txt", before=FIRST, after=FINAL)
        assert tools[-1]["tool_call_id"] == "child-final" and "note.txt" in tools[-1]["content"], tools[-1]
        return {"content": DONE}


def git(root, *args):
    return subprocess.check_output(["git", "-C", str(root), *args], encoding="utf-8").strip()


def main_snapshot(root):
    return (
        git(root, "rev-parse", "HEAD"), git(root, "ls-files", "--stage"),
        git(root, "status", "--porcelain"), (root / "note.txt").read_bytes(),
    )


def worktrees(root):
    return {
        Path(line.removeprefix("worktree ")).resolve()
        for line in git(root, "worktree", "list", "--porcelain").splitlines()
        if line.startswith("worktree ")
    }


def native_window(process, title):
    user32 = ctypes.windll.user32
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user32.EnumWindows.argtypes = [callback, wintypes.LPARAM]
    match = None

    @callback
    def find_window(window, _):
        nonlocal match
        owner = wintypes.DWORD()
        user32.GetWindowThreadProcessId(window, ctypes.byref(owner))
        if owner.value == process.pid and user32.IsWindowVisible(window) and window_text(window) == title:
            match = window
        return match is None

    user32.EnumWindows(find_window, 0)
    return match


def window_text(window):
    buffer = ctypes.create_unicode_buffer(512)
    ctypes.windll.user32.GetWindowTextW(window, buffer, len(buffer))
    return buffer.value


def approve_native(process, title, confirm):
    user32 = ctypes.windll.user32
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user32.EnumChildWindows.argtypes = [wintypes.HWND, callback, wintypes.LPARAM]
    user32.PostMessageW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
    clicked = False

    @callback
    def find_button(window, _):
        nonlocal clicked
        kind = ctypes.create_unicode_buffer(32)
        user32.GetClassNameW(window, kind, len(kind))
        if "BUTTON" in kind.value.upper() and window_text(window) == confirm:
            user32.PostMessageW(window, 0x00F5, 0, 0)
            clicked = True
            return False
        return True

    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        window = native_window(process, title)
        if window:
            user32.EnumChildWindows(window, find_button, 0)
        if clicked:
            return
        time.sleep(.1)
    raise AssertionError(f"Expected native confirmation {title!r}")


@contextmanager
def launch(exe, profile):
    env = dict(os.environ, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=
               "--remote-debugging-address=127.0.0.1 --remote-debugging-port=0")
    env.pop("WEBVIEW2_USER_DATA_FOLDER", None)
    process = subprocess.Popen([str(exe), "--data-dir", str(profile)], cwd=exe.parent, env=env)
    try:
        with sync_playwright() as playwright:
            browser = playwright.chromium.connect_over_cdp(devtools_url(process, profile))
            page = next(tab for tab in browser.contexts[0].pages if tab.url == "https://qiyao.example/index.html")
            page.wait_for_selector("body[data-ready=true]")
            yield process, page
    finally:
        close(process)


def select_project(process, page, repo):
    page.get_by_role("group", name="工作模式").get_by_role("button", name="编程", exact=True).click()
    panel = page.get_by_role("region", name="右侧预览")
    if not panel.is_visible():
        page.keyboard.press("Control+Shift+B")
    git_tab = panel.get_by_role("button", name="Git 与工作树", exact=True)
    if not git_tab.is_visible():
        panel.get_by_role("button", name="新建预览标签").click()
    git_tab.click()
    panel.get_by_role("textbox", name="项目路径").fill(str(repo))
    panel.get_by_role("button", name="使用目录").click()
    approve_native(process, "使用项目目录？", "使用目录")
    expect(panel.get_by_role("heading", name=repo.name, exact=True)).to_be_visible()
    assert worktrees(repo) == {repo}, "choosing a project should not create a worktree"
    return panel


def choose_worktree(page):
    page.locator("#qy-project-environment").click()
    page.get_by_role("menuitemradio", name="独立工作树", exact=False).click()
    expect(page.locator("#qy-project-environment")).to_have_text("独立工作树")


def create_task(process, page, repo):
    panel = select_project(process, page, repo)
    panel.get_by_role("button", name="更多 Git 操作").click()
    panel.get_by_role("button", name="创建工作树", exact=True).click()
    approve_native(process, "创建独立编程任务？", "创建任务")
    expect(page.get_by_role("region", name="编程任务合入")).to_contain_text("独立任务工作树")
    task, = worktrees(repo) - {repo}
    return task


def enable_command_access(process, page):
    def command_access():
        page.get_by_role('button',name='对话工具',exact=True).click()
        page.get_by_role('menuitem',name='工作区',exact=True).click()
        page.get_by_role('menuitem',name='文件访问权限',exact=True).click()
        return page.get_by_role('menuitemradio',name='允许完全访问')

    access=command_access()
    if access.get_attribute('aria-checked') == 'true':
        access.press('Escape')
        return
    access.click()
    approve_native(process, "允许完全访问？", "允许完全访问")
    access=command_access()
    expect(access).to_have_attribute('aria-checked','true')
    access.press('Escape')


def review(page):
    page.get_by_role("button", name="审查子任务改动", exact=True).last.click()
    return page.get_by_role("dialog", name="审查子任务改动")


def check_summary(locator, reused):
    expect(locator).to_contain_text("实际执行 1 次")
    expect(locator).to_contain_text("退出码 0")
    expect(locator).to_contain_text(f"复用回执 {reused} 次")


def submit(page, instructions, *, key="Enter"):
    prompt = page.locator("#qy-prompt")
    prompt.fill(instructions)
    if key:
        prompt.press(key)
    else:
        page.locator("#qy-send").click()


def reply_approval(page):
    return page.locator('#qy-feed [data-coding-approval][data-state="waiting"]')


def expect_reply_approval(page, summary, *, process=None):
    approval = reply_approval(page)
    if process is not None:
        deadline = time.monotonic() + 20
        while time.monotonic() < deadline:
            assert not native_window(process, "恢复独立任务工作树？"), "Restarted conversation asked to restore its own task"
            if approval.is_visible():
                break
            time.sleep(.1)
    expect(approval).to_be_visible(timeout=2000 if process is not None else 20000)
    expect(approval).to_contain_text(summary)
    expect(approval.locator("button")).to_have_count(0)
    expect(page.get_by_role("region", name="待确认的操作")).to_have_count(0)
    expect(page.locator("#qy-prompt")).to_be_editable()
    expect(page.locator("#qy-send")).to_have_accessible_name("发送回复")
    return approval


def open_approval_body(approval):
    approval.get_by_text("操作详情", exact=True).click()
    approval.get_by_text("完整路径与原始请求", exact=True).click()
    body = approval.locator("pre")
    expect(body).to_be_visible()
    return body


def exercise(exe, directory, service):
    repo = (directory / "repo").resolve()
    profile = directory / "profile"
    checks = directory / "executed-checks.txt"
    repo.mkdir()
    profile.mkdir()
    seed_device(profile, service)
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Qiyao Desktop Test")
    git(repo, "config", "user.email", "qiyao-test@example.invalid")
    (repo / "note.txt").write_text("BASE\n" + "remaining context\n" * 8, encoding="utf-8")
    git(repo, "add", "note.txt")
    git(repo, "commit", "-m", "test baseline")
    main = main_snapshot(repo)
    service.check = f"Add-Content -LiteralPath '{str(checks).replace(chr(39), chr(39) * 2)}' -Value checked"

    with launch(exe, profile) as (process, page):
        task = create_task(process, page, repo)
        enable_command_access(process, page)
        expect(page.locator("#qy-model-name")).to_have_text(MODEL_NAME)
        submit(page, PROMPT)
        approval = page.get_by_role("region", name="待确认的操作")
        try:
            expect(approval).to_contain_text("运行子任务检查", timeout=12000)
        except AssertionError:
            if page.get_by_role("button", name="审查子任务改动").is_visible():
                dialog = review(page)
                expect(dialog.locator(".qy-coding-result")).to_be_visible()
                print(dialog.locator(".qy-coding-result").inner_text(), flush=True)
            print(f"Child model turn count: {service.child_turns}", flush=True)
            raise
        expect(page.locator("#qy-feed [data-coding-approval]")).to_have_count(0)
        expect(approval).to_contain_text(service.check)
        assert service.child_turns == 2 and not checks.exists()
        child, = worktrees(repo) - {repo, task}
        approval.get_by_role("button", name="确认运行", exact=True).click()
        expect(page.get_by_role("button", name="审查子任务改动")).to_be_visible(timeout=90000)
        dialog = review(page)
        expect(dialog.get_by_role("button", name="继续子任务")).to_be_visible()
        expect(dialog.get_by_role("button", name="应用整批改动")).to_have_count(0)
        check_summary(dialog.locator(".qy-coding-check"), 0)
        check_summary(page.locator("#qy-feed article").last.locator(".qy-coding-checks"), 0)
        assert service.child_turns == 30, "child did not pause after its full automatic budget"
        assert worktrees(repo) == {repo, task, child}
        assert (child / "note.txt").read_text(encoding="utf-8").startswith(FIRST)
        assert (task / "note.txt").read_bytes() == main[3]
        assert checks.read_text(encoding="utf-8").splitlines() == ["checked"]
        assert main_snapshot(repo) == main
        previous_trees = worktrees(repo)
        print(f"PASS original worktree and checkpoint paused after {service.child_turns} model turns", flush=True)

    service.resuming = True
    with launch(exe, profile) as (process, page):
        gate = page.get_by_role("region", name="编程任务合入")
        expect(gate).to_have_text(re.compile("独立任务工作树|恢复任务工作树"))
        submit(page, RESUME_PROMPT)
        expect_reply_approval(page, APPLY_APPROVAL, process=process)
        expect(page.get_by_role("region", name="需求确认")).to_have_count(0)
        assert service.recovery_observed and worktrees(repo) == previous_trees
        assert (child / "note.txt").read_text(encoding="utf-8").startswith(FINAL)
        assert (task / "note.txt").read_bytes() == main[3]
        assert checks.read_text(encoding="utf-8").splitlines() == ["checked"], "approved command was replayed"
        assert main_snapshot(repo) == main

        submit(page, "你看着来")
        approval = expect_reply_approval(page, INTEGRATE_APPROVAL)
        expect(approval.locator(".qy-approval-command")).to_have_text(FAILED_CHECK)
        assert (task / "note.txt").read_text(encoding="utf-8").startswith(FINAL)
        assert main_snapshot(repo) == main
        submit(page, "通过", key=None)
        answer = page.locator("#qy-feed article:not([data-coding-approval])").last
        expect(answer).to_contain_text("检查退出码 17，仍使用原任务工作树。", timeout=45000)
        check_summary(answer.locator(".qy-coding-checks"), 1)
        dialog = review(page)
        check_summary(dialog.locator(".qy-coding-check"), 1)
        dialog.get_by_role("button", name="关闭", exact=True).click()
        failed = git(task, "rev-parse", "HEAD")
        assert failed != main[0] and main_snapshot(repo) == main and worktrees(repo) == previous_trees

        submit(page, RETRY_PROMPT)
        approval = expect_reply_approval(page, INTEGRATE_APPROVAL)
        expect(approval.locator(".qy-approval-command")).to_have_text(FINAL_CHECK)
        submit(page, "同意")
        expect(answer).to_contain_text("检查通过，已合入本地 main", timeout=45000)
        assert checks.read_text(encoding="utf-8").splitlines() == ["checked"], "approved child command was replayed"
        assert git(repo, "rev-parse", "HEAD") == service.landed and service.landed != main[0]
        assert git(repo, "rev-parse", "HEAD^2") == failed
        assert not git(repo, "status", "--porcelain")
        assert (repo / "note.txt").read_text(encoding="utf-8").startswith(FINAL)
        print("PASS restart, same child, no command replay, candidate exit 17, approved retry and local merge", flush=True)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python tests/CodingWorkDesktopResumeChecks.py <path to 七曜.exe>")
    exe = Path(sys.argv[1]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="qy-child-resume-", ignore_cleanup_errors=True) as temporary:
        with MockService() as service:
            service.RequestHandlerClass = ResumeHandler
            service.child_turns = 0
            service.resuming = False
            service.recovery_observed = False
            exercise(exe, Path(temporary), service)
