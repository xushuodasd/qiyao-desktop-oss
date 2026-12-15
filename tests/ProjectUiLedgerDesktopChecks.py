"""Run the original 四季小账 project through the packaged agent's audit/edit/retest loop.

Pass the Windows executable, the original sketch.html and a new evidence directory.
The loopback model makes deterministic tool calls. Chromium runs the real ledger.
"""
import json
import shutil
import socket
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from playwright.sync_api import expect

from CodingDialogDesktopChecks import DialogHandler
from CodingWorkDesktopResumeChecks import git, launch, reply_approval, select_project, submit
from OfficialModelsDesktopChecks import MockService, seed_device


PROMPT = "请验收四季小账的记账和刷新流程，核对手机和桌面的布局及减少动态效果。发现问题就修复，再复测。先别合入。"
DONE = "四季小账已完成修复和复测。"
BOOKING = "BookingReference" + "0123456789" * 12
STEPS = [
    {"action": "fill", "selector": "#amount", "value": "0"},
    {"action": "click", "selector": "#form button"},
    {"action": "assertText", "selector": "#err", "value": "金额需大于 0"},
    {"action": "assertFocused", "selector": "#amount"},
    {"action": "fill", "selector": "#amount", "value": "37.40"},
    {"action": "fill", "selector": "#note", "value": BOOKING},
    {"action": "click", "selector": "#form button"},
    {"action": "assertMotion", "selector": "#list li"},
    {"action": "assertText", "selector": "#total", "value": "37.40"},
    {"action": "reload"},
    {"action": "assertText", "selector": "#list", "value": BOOKING},
    {"action": "assertText", "selector": "#total", "value": "37.40"},
]
FIX = """
  .list li > div:first-child { min-width: 0; overflow-wrap: anywhere; }
  @media (prefers-reduced-motion: reduce) {
    .list li { animation: none; }
    input, .toast, #form button { transition: none; }
  }
</style>"""


class LedgerModel(DialogHandler):
    def lead_reply(self, messages, tools):
        last = messages[-1]
        if last["role"] == "user" and last["content"] == PROMPT:
            assert "run_project_ui_audit" in tools, tools
            return self.audit("first-audit")
        if last["role"] != "tool":
            return {"content": "验收对话等待项目指令。"}
        call = last["tool_call_id"]
        if call in ("first-audit", "second-audit"):
            report = json.loads(last["content"])
            (self.server.evidence / (call + ".json")).write_text(
                json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
            assert report.get("passed") is (call == "second-audit"), report
            assert len(report["runs"]) == 4, report
            screenshots = self.server.evidence / call
            screenshots.mkdir()
            for run in report["runs"]:
                filename = run["screenshot"]
                assert filename in ("desktop.png", "desktop-reduced.png", "mobile.png", "mobile-reduced.png")
                assert len(run["steps"]) == len(STEPS)
                for step in run["steps"]:
                    if step["action"] == "assertMotion" and run["reducedMotion"]:
                        assert step["status"] == "skipped" and step["reason"] == "reduced-motion"
                    else:
                        assert step["passed"], step
                        if step["action"] == "assertMotion":
                            assert any(item["name"] == "rise" for item in step["motionEvidence"]), step
                shutil.copy2(Path(report["artifactDir"]) / filename, screenshots / filename)
            if call == "second-audit":
                assert self.server.before_version != report["sourceVersion"]
                return {"content": DONE}
            self.server.before_version = report["sourceVersion"]
            findings = {finding["kind"] for run in report["runs"] for finding in run["findings"]}
            assert {"overflow", "reducedMotion"} <= findings, findings
            return self.audit("layout-only", steps=[])
        if call == "layout-only":
            report = json.loads(last["content"])
            assert len(report["runs"]) == 4 and all(run["passed"] for run in report["runs"]), report
            assert report["passed"] is False, "Opening the empty ledger cannot clear failures after saving a real record"
            (self.server.evidence / "layout-only.json").write_text(
                json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
            return self.tool("inspect-ledger", "read_text_file", path="sketch.html")
        if call == "inspect-ledger":
            return self.tool("repair-ledger", "edit_text_file", path="sketch.html",
                             before="</style>", after=FIX)
        assert call == "repair-ledger" and "sketch.html" in last["content"], last
        return self.audit("second-audit")

    def audit(self, call, steps=None):
        port = self.server.audit_port
        return self.tool(call, "run_project_ui_audit",
                         command=f"python -m http.server {port} --bind 127.0.0.1",
                         url=f"http://127.0.0.1:{port}/sketch.html", steps=STEPS if steps is None else steps)


def exercise(exe, original, output, profile, service):
    repo = output / "ledger"
    repo.mkdir()
    for name in ("package.json", "README.md", "sketch.html"):
        shutil.copy2(original.parent / name, repo / name)
    for name in ("src", "tests"):
        shutil.copytree(original.parent / name, repo / name)
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Ledger Acceptance")
    git(repo, "config", "user.email", "ledger@example.invalid")
    git(repo, "add", ".")
    git(repo, "commit", "-m", "Original ledger project")
    with socket.socket() as available:
        available.bind(("127.0.0.1", 0))
        service.audit_port = available.getsockname()[1]
    service.evidence = output
    service.RequestHandlerClass = LedgerModel
    seed_device(profile, service)
    with launch(exe, profile) as (process, page):
        select_project(process, page, repo)
        submit(page, PROMPT)
        deadline = time.monotonic() + 240
        while time.monotonic() < deadline and not page.get_by_text(DONE, exact=True).is_visible():
            approval = reply_approval(page)
            if approval.is_visible():
                assert "验收" in approval.inner_text(), approval.inner_text()
                submit(page, "同意")
                expect(approval).to_be_hidden()
            card = page.get_by_role("region", name="待确认的操作")
            if card.is_visible():
                primary = card.locator("button.qy-primary")
                if primary.is_visible() and primary.is_enabled():
                    primary.click()
            page.wait_for_timeout(250)
        if not page.get_by_text(DONE, exact=True).is_visible():
            raise AssertionError(page.locator("body").inner_text()[-3000:])
        result = page.locator("details").filter(has=page.get_by_text("本次运行页面检查通过", exact=True)).last
        result.locator("summary").click()
        expect(result.get_by_role("button", name="查看截图")).to_have_count(4)
        result.get_by_role("button", name="查看截图").nth(2).click()
        expect(page.get_by_role("tab", name="mobile.png")).to_have_attribute("aria-selected", "true")
    subprocess.run(["node", "--test"], cwd=repo, check=True)
    assert git(repo, "diff", "--name-only") == "sketch.html"
    print("PASS original ledger in Windows app: two viewports, reduced motion, input validation, persistence and repair")


if __name__ == "__main__":
    exe, original, output = (Path(arg).resolve() for arg in sys.argv[1:])
    output.mkdir(parents=True, exist_ok=False)
    expect.set_options(timeout=25000)
    with tempfile.TemporaryDirectory(prefix="qy-ledger-profile-", ignore_cleanup_errors=True) as temp, MockService() as service:
        exercise(exe, original, output, Path(temp), service)
