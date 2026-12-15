"""Verify the confirmed coding acceptance contract through the packaged Windows app.

    python tests/CodingAcceptanceDesktopChecks.py path/to/七曜.exe
"""

import json
from pathlib import Path
import re
import sys
import tempfile

from playwright.sync_api import expect

from CodingDialogDesktopChecks import (
    DialogHandler, PROJECT_CHECK, create_task, expect_reply_approval, git,
    launch, main_snapshot, reply_approval, submit, worktrees,
)
from OfficialModelsDesktopChecks import MODEL_NAME, MockService, seed_device


INITIAL = "请新增离线登录模块，更新 manual.md，并核对断网登录被拒绝。"
RETRY = "请补齐 manual.md，再重试检查并合入本地 main。"
DOCUMENT = "manual.md"
HUMAN_CHECK = "断网时，登录按钮显示离线拒绝提示"
BASE_MANUAL = "Original user manual"
UPDATED_MANUAL = "Updated acceptance manual"


class AcceptanceDialogHandler(DialogHandler):
    def lead_reply(self, messages, tools):
        last = messages[-1]
        if messages[0]["content"].startswith("你负责七曜编程任务的需求澄清"):
            assert not tools
            assert json.loads(last["content"])["request"] == INITIAL
            return {"content": json.dumps({
                "summary": "新增离线登录模块", "question": "",
                "requirements": ["离线拒绝登录"], "checks": [HUMAN_CHECK],
                "documents": [DOCUMENT],
            }, ensure_ascii=False)}
        if last["role"] == "user":
            if last["content"] == RETRY:
                return self.tool("update-manual", "edit_text_file", path=DOCUMENT,
                                 before=BASE_MANUAL, after=UPDATED_MANUAL)
            plan = json.loads(last["content"])
            assert plan["request"] == INITIAL
            assert plan["documents"] == [DOCUMENT] and plan["checks"] == [HUMAN_CHECK]
            return self.tool("update-login", "edit_text_file", path="note.txt",
                             before="BASE", after="CANDIDATE")
        receipt = json.loads(last["content"])
        if last["tool_call_id"] == "update-login":
            assert receipt["path"].endswith("note.txt"), receipt
            return {"content": "登录代码已更新。"}
        if last["tool_call_id"] == "update-manual":
            assert receipt["path"].endswith(DOCUMENT), receipt
            return self.delivery_tool(tools, "deliver-accepted-task", "integrate_coding_task")
        assert last["tool_call_id"] == "deliver-accepted-task", last
        assert receipt["merged"] and receipt["targetRef"] == "refs/heads/main", receipt
        self.server.acceptance_receipt = receipt
        return {"content": "已收到通过验收的候选提交回执。"}


def initialize_acceptance_fixture(repo, executions):
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Qiyao Desktop Test")
    git(repo, "config", "user.email", "qiyao-test@example.invalid")
    git(repo, "config", "core.autocrlf", "false")
    (repo / "note.txt").write_bytes(b"BASE\n")
    (repo / DOCUMENT).write_bytes((BASE_MANUAL + "\n").encode("utf-8"))
    (repo / "package.json").write_text(json.dumps({"scripts": {"test": "node check.cjs"}}), encoding="utf-8")
    (repo / "check.cjs").write_text("\n".join([
        "const fs = require('node:fs');",
        "const {execFileSync} = require('node:child_process');",
        "const note = fs.readFileSync('note.txt', 'utf8').trim();",
        f"const manual = fs.readFileSync({json.dumps(DOCUMENT)}, 'utf8').trim();",
        "const commit = execFileSync('git', ['rev-parse', 'HEAD'], {encoding:'utf8'}).trim();",
        f"fs.appendFileSync({json.dumps(str(executions))}, JSON.stringify({{cwd:process.cwd(), commit, note, manual}}) + '\\n');",
        f"if (note !== 'CANDIDATE' || manual !== {json.dumps(UPDATED_MANUAL)}) process.exit(19);",
    ]) + "\n", encoding="utf-8")
    git(repo, "add", "--", "note.txt", DOCUMENT, "package.json", "check.cjs")
    git(repo, "commit", "-m", "Add coding acceptance fixture")


def approve_edit(page, file):
    approval = page.get_by_role("region", name="待确认的操作")
    expect(approval).to_contain_text(file)
    approval.get_by_role("button", name="同意", exact=True).click()


def exercise(exe, directory, service):
    repo = (directory / "repo").resolve()
    profile = directory / "profile"
    executions = directory / "executions.jsonl"
    repo.mkdir()
    profile.mkdir()
    initialize_acceptance_fixture(repo, executions)
    seed_device(profile, service)
    original = main_snapshot(repo)
    original_manual = (repo / DOCUMENT).read_bytes()

    def assert_unpublished():
        assert main_snapshot(repo) == original
        assert (repo / DOCUMENT).read_bytes() == original_manual

    with launch(exe, profile) as (process, page):
        task = create_task(process, page, repo)
        expect(page.locator("#qy-model-name")).to_have_text(MODEL_NAME)
        submit(page, INITIAL)
        card = page.get_by_role("region", name="需求确认")
        expect(card).to_contain_text(DOCUMENT)
        expect(card).to_contain_text(HUMAN_CHECK)
        card.get_by_role("button", name="确认需求并开始", exact=True).click()
        approve_edit(page, "note.txt")

        feed = page.locator("#qy-feed")
        expect(feed).to_contain_text(f"尚未更新确认必改的文档：{DOCUMENT}")
        expect(reply_approval(page)).to_have_count(0)
        expect(feed.locator("[data-coding-approval]")).to_have_count(0)
        assert not executions.exists()
        assert (task / "note.txt").read_text(encoding="utf-8").strip() == "CANDIDATE"
        assert (task / DOCUMENT).read_bytes() == original_manual
        assert_unpublished()

    with launch(exe, profile) as (process, page):
        feed = page.locator("#qy-feed")
        expect(feed).to_contain_text(f"尚未更新确认必改的文档：{DOCUMENT}")
        expect(page.locator("#qy-model-name")).to_have_text(MODEL_NAME)
        submit(page, RETRY)
        approve_edit(page, DOCUMENT)

        first = expect_reply_approval(page, "运行项目检查，检查通过后核对验收条件并合入本地 main", process=process)
        expect(first.locator(".qy-approval-command")).to_have_text(PROJECT_CHECK)
        expect(first.locator(".qy-approval-facts")).to_contain_text("以你的 Windows 账号运行，可访问本机文件和网络")
        first_id = first.get_attribute("data-coding-approval")
        assert worktrees(repo) == {repo, task} and not executions.exists()
        assert_unpublished()

        submit(page, "你看着来")
        expect(first).to_contain_text("明确确认以你的 Windows 账号运行")
        expect(first).to_have_attribute("data-coding-approval", first_id)
        expect(page.locator("#qy-prompt")).to_have_value("你看着来")
        assert not executions.exists()
        assert_unpublished()
        submit(page, "同意", key=None)

        final = expect_reply_approval(page, "请核对已确认的验收项")
        expect(final).not_to_have_attribute("data-coding-approval", first_id)
        commit = final.locator(".qy-approval-facts code").filter(has_text=re.compile(r"^[0-9a-f]{40}$"))
        expect(commit).to_have_count(1)
        reviewed = commit.inner_text()
        final.get_by_text("核对已确认的验收条件", exact=True).click()
        expect(final).to_contain_text(HUMAN_CHECK)
        expect(final).to_contain_text(DOCUMENT)
        assert git(repo, "show", f"{reviewed}:{DOCUMENT}") == UPDATED_MANUAL

        records = [json.loads(line) for line in executions.read_text(encoding="utf-8").splitlines()]
        assert len(records) == 1, records
        ran = records[0]
        assert ran["commit"] == reviewed and ran["manual"] == UPDATED_MANUAL and ran["note"] == "CANDIDATE", ran
        assert Path(ran["cwd"]).name.startswith("validation-"), ran
        assert_unpublished()

        submit(page, "同意")
        expect(feed.get_by_text("已收到通过验收的候选提交回执。", exact=True)).to_be_visible(timeout=45000)
        expect(feed.locator(".qy-coding-context").filter(has_text="已检查并合入本地 main")).to_contain_text(reviewed[:8])
        assert service.acceptance_receipt["commit"] == reviewed
        assert service.acceptance_receipt["acceptedDocuments"] == [DOCUMENT]
        assert git(repo, "rev-parse", "refs/heads/main") == reviewed
        assert git(repo, "rev-parse", "HEAD^1") == original[0] and not git(repo, "status", "--porcelain")
        assert (repo / DOCUMENT).read_text(encoding="utf-8").strip() == UPDATED_MANUAL
        assert len(executions.read_text(encoding="utf-8").splitlines()) == 1
    print("PASS native confirmed documents and human acceptance gate after restart, with one checked candidate publication", flush=True)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python tests/CodingAcceptanceDesktopChecks.py <path to 七曜.exe>")
    expect.set_options(timeout=20000)
    exe = Path(sys.argv[1]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="qy-acceptance-", ignore_cleanup_errors=True) as temporary:
        with MockService() as service:
            service.RequestHandlerClass = AcceptanceDialogHandler
            exercise(exe, Path(temporary), service)
