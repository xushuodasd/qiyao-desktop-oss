"""Exercise conversational coding delivery against the packaged Windows app and real Git.

    python tests/CodingDialogDesktopChecks.py dist/七曜/七曜.exe

The loopback model proposes tools. The app owns approvals, checks, and publication.
"""
import json
from pathlib import Path
import re
import sys
import tempfile
from uuid import uuid4

from playwright.sync_api import expect

from CodingWorkDesktopResumeChecks import (
    APPLY_APPROVAL, INTEGRATE_APPROVAL, ResumeHandler,
    choose_worktree, create_task, expect_reply_approval, git, launch, main_snapshot,
    open_approval_body, reply_approval, submit, worktrees,
)
from OfficialModelsDesktopChecks import ACCESS, Handler, MODEL, MODEL_NAME, MockService, PREFIX, seed_device


INITIAL = "请把 note.txt 中的 BASE 改成 CANDIDATE，检查通过后合入本地 main。"
INITIAL_CHILD = "请在 Git 项目「{}」中委派一个编码子任务，把 note.txt 中的 BASE 改成 CANDIDATE，检查通过后合入本地 main。"
PROJECT_APPROVAL = "从本地 main 创建独立编程任务"
RETRY = "请用 npm.cmd test 重试检查并合入本地 main。"
STATUS = "只读确认这项任务是否已经合入。"
NEXT_PROMPT = "请把 note.txt 中的 CANDIDATE 改成 NEXT，先别合入。"
PROJECT_CHECK = "npm.cmd test"

CANDIDATE_PROMPT = "请把 note.txt 中的 BASE 改成 CANDIDATE，检查通过后合入本地目标分支。"


class DialogHandler(ResumeHandler):
    def do_POST(self):
        if self.path != f"{PREFIX}/model-invocations":
            return Handler.do_POST(self)
        self.expect_bearer(ACCESS)
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        assert body["model"] == MODEL
        request = body["input"]
        messages = request["messages"]
        tools = {tool["function"]["name"] for tool in request.get("tools", [])}
        if messages[0]["content"].startswith("你是七曜编程子智能体"):
            if messages[-1]["role"] == "tool":
                assert "note.txt" in messages[-1]["content"]
                reply = {"content": "子任务差异已就绪。"}
            else:
                reply = self.tool("child-edit", "edit_text_file", path="note.txt", before="BASE", after="CANDIDATE")
        else:
            reply = self.lead_reply(messages, tools)
        finish = "tool_calls" if "tool_calls" in reply else "stop"
        self.send_json(200, {"model": MODEL, "choices": [{"message": reply, "finish_reason": finish}]})

    def lead_reply(self, messages, tools):
        last = messages[-1]
        if last["role"] == "user" and last["content"] == INITIAL:
            return self.tool("edit", "edit_text_file", path="note.txt", before="BASE", after="CANDIDATE")
        if last["role"] == "user" and last["content"] == INITIAL_CHILD.format(self.server.repo):
            return self.tool("select-project", "prepare_coding_task", path=str(self.server.repo))
        if last["role"] == "user" and last["content"] == RETRY:
            self.server.retry_count += 1
            return self.delivery_tool(tools, f"inspect-{self.server.retry_count}", "inspect_coding_delivery")
        if last["role"] == "user" and last["content"] == STATUS:
            return self.delivery_tool(tools, "read-status", "inspect_coding_delivery")
        if last["role"] == "user" and last["content"] == NEXT_PROMPT:
            return self.tool("edit-next", "edit_text_file", path="note.txt", before="CANDIDATE", after="NEXT")
        if last["role"] != "tool":
            return {"content": "验收对话等待项目交付指令。"}
        call_id = last["tool_call_id"]
        if call_id == "select-project":
            scope = json.loads(last["content"])
            assert scope["needsTask"] and not scope["taskActive"], last
            assert Path(scope["projectFolder"]).resolve() == self.server.repo, last
            assert worktrees(self.server.repo) == {self.server.repo}
            jobs = [{"label": "编辑验收文件", "prompt": "按要求编辑 note.txt。", "paths": ["note.txt"]}]
            return self.tool("delegate", "delegate_project_work", jobs=json.dumps(jobs))
        if call_id == "delegate":
            self.server.task, = (tree for tree in worktrees(self.server.repo) if
                                 git(tree, "branch", "--show-current").startswith("qiyao/task-"))
            return self.delivery_tool(tools, "apply", "apply_coding_child_changes")
        if call_id == "edit":
            assert "note.txt" in last["content"], last
            return self.delivery_tool(tools, "inspect-0", "inspect_coding_delivery")
        if call_id == "apply":
            assert "1" in last["content"], last
            return self.delivery_tool(tools, "inspect-0", "inspect_coding_delivery")
        if call_id == "read-status":
            assert any(commit in last["content"] for commit in self.server.reported_commits), last
            return {"content": "已核对本地交付回执。"}
        if call_id == "edit-next":
            assert "note.txt" in last["content"], last
            return {"content": "下一项任务的改动已写入工作树。"}
        if call_id.startswith("inspect-"):
            assert PROJECT_CHECK in last["content"], last
            number = call_id.removeprefix("inspect-")
            return self.delivery_tool(tools, f"integrate-{number}", "integrate_coding_task")
        if call_id.startswith("integrate-"):
            result = last["content"]
            self.server.gates.append(result)
            if len(self.server.gates) == 1:
                assert "denied" in result.lower() or "取消" in result or "未批准" in result, last
                return {"content": "已取消。改动仍在任务工作树。"}
            if len(self.server.gates) == 2:
                assert "17" in result and "检查" in result, last
                return {"content": "检查退出码 17，改动仍在任务工作树。"}
            commits = re.findall(r"\b[0-9a-f]{7,40}\b", result)
            assert commits, last
            self.server.reported_commits = commits
            return {"content": f"检查通过，已合入本地 main，提交 {commits[-1]}。"}
        raise AssertionError(f"Unexpected assistant tool receipt {call_id}")

    def delivery_tool(self, tools, call_id, name):
        if name not in tools:
            return {"content": f"当前客户端没有提供交付工具 {name}。"}
        return self.tool(call_id, name)


def assert_integration_approval(page, *, process=None):
    approval = expect_reply_approval(page, INTEGRATE_APPROVAL, process=process)
    expect(approval.locator(".qy-approval-command")).to_have_text(PROJECT_CHECK)
    expect(approval.locator(".qy-msg")).to_contain_text("note.txt")
    expect(approval.locator("pre")).to_be_hidden()
    expect(page.get_by_role("textbox", name="项目检查命令")).to_have_count(0)
    expect(page.get_by_role("button", name="检查并合入", exact=True)).to_have_count(0)
    return approval


def assert_ambiguous_replies_ignored(page, approval, repo, task, executions, service):
    native_id = approval.get_attribute("data-coding-approval")
    before = main_snapshot(repo), main_snapshot(task), worktrees(repo)
    for reply in ("同意，但先别合入", "先解释一下检查内容"):
        submit(page, reply)
        expect(approval.get_by_text("请直接回复“同意”或“取消”。", exact=True)).to_be_visible()
        expect(page.locator("#qy-prompt")).to_have_value(reply)
        expect(approval).to_have_attribute("data-coding-approval", native_id)
        assert (main_snapshot(repo), main_snapshot(task), worktrees(repo)) == before
        assert not executions.exists() and not service.gates


def refused_task_scope(page, chat, path, message):
    result = page.evaluate("""async ({chat,path}) => {
      const scope = () => qy.call('local.status', {chat,coding:true});
      const {version} = await scope();
      let error = '';
      try {
        await Promise.race([
          qy.call('project.taskPrepare', {chat,version,path}),
          new Promise((_,reject) => setTimeout(() => reject(Error('Task binding did not respond')),8000))
        ]);
      } catch (failure) { error = failure.message; }
      return {error, active:(await scope()).taskActive};
    }""", {"chat": chat, "path": str(path)})
    assert message in result["error"] and not result["active"], result


def assert_task_binding_boundaries(page, profile, task):
    run, = profile.glob("accounts/*/coding-work/*/run.json")
    chat = json.loads(run.read_text(encoding="utf-8"))["Chat"]
    refused_task_scope(page, str(uuid4()), task, "已有对应的编程对话")
    moved = task.with_name(task.name + "-original")
    task.rename(moved)
    task.mkdir()
    try:
        (task / ".git").write_bytes((moved / ".git").read_bytes())
        refused_task_scope(page, chat, task, "已被替换")
    finally:
        (task / ".git").unlink(missing_ok=True)
        task.rmdir()
        moved.rename(task)
    print("PASS foreign conversation and replaced task directory cannot gain access", flush=True)


def use_legacy_task_binding(profile, task):
    bindings = []
    for path in profile.glob("accounts/*/coding-task-bindings/*.json"):
        saved = json.loads(path.read_text(encoding="utf-8"))
        if saved.get("Environment") is None and saved.get("Root") and Path(saved["Root"]).resolve() == task:
            bindings.append((path, saved))
    (binding, saved), = bindings
    for field in ("Identity", "ProjectIdentity", "RepositoryIdentity"):
        saved.pop(field, None)
    binding.write_text(json.dumps(saved), encoding="utf-8")


def initialize(repo, ready, executions):
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Qiyao Desktop Test")
    git(repo, "config", "user.email", "qiyao-test@example.invalid")
    (repo / "note.txt").write_text("BASE\n", encoding="utf-8")
    (repo / "package.json").write_text(json.dumps({"scripts": {"test": "node check.cjs"}}), encoding="utf-8")
    script = "\n".join([
        "const fs = require('node:fs');",
        f"fs.appendFileSync({json.dumps(str(executions))}, JSON.stringify({{cwd:process.cwd(), text:fs.readFileSync('note.txt','utf8').trim()}}) + '\\n');",
        "if (fs.readFileSync('note.txt', 'utf8').trim() !== 'CANDIDATE') process.exit(18);",
        f"if (!fs.existsSync({json.dumps(str(ready))})) {{ console.error('fixture gate is not ready'); process.exit(17); }}",
    ])
    (repo / "check.cjs").write_text(script, encoding="utf-8")
    git(repo, "add", "--", "note.txt", "package.json", "check.cjs")
    git(repo, "commit", "-m", "test baseline")


def exercise(exe, directory, service, with_child):
    repo = (directory / "repo").resolve()
    profile = directory / "profile"
    ready = directory / "allow-check"
    executions = directory / "executions.jsonl"
    repo.mkdir()
    profile.mkdir()
    initialize(repo, ready, executions)
    seed_device(profile, service)
    main = main_snapshot(repo)
    service.repo = repo

    with launch(exe, profile) as (process, page):
        if with_child:
            page.get_by_role("group", name="工作模式").get_by_role("button", name="编程", exact=True).click()
            choose_worktree(page)
        else:
            task = create_task(process, page, repo)
        expect(page.locator("#qy-model-name")).to_have_text(MODEL_NAME)
        answer = page.locator("#qy-feed article:not([data-coding-approval])").last
        chat_approvals = page.locator("#qy-feed [data-coding-approval]")

        if with_child:
            submit(page, INITIAL_CHILD.format(repo))
            selection_approval = expect_reply_approval(page, "授权本对话使用此项目目录")
            expect(open_approval_body(selection_approval)).to_contain_text(str(repo))
            assert worktrees(repo) == {repo} and main_snapshot(repo) == main
            submit(page, "同意")
            project_approval = expect_reply_approval(page, PROJECT_APPROVAL)
            expect(project_approval.get_by_text(repo.name, exact=True)).to_be_visible()
            expect(open_approval_body(project_approval)).to_contain_text(str(repo))
            assert worktrees(repo) == {repo} and main_snapshot(repo) == main
            submit(page, "同意")
            applied = expect_reply_approval(page, APPLY_APPROVAL)
            expect(chat_approvals).to_have_count(3)
            task = service.task
            expect(applied.get_by_text(repo.name, exact=True)).to_be_visible()
            expect(open_approval_body(applied)).to_contain_text(str(task))
            assert main_snapshot(repo) == main
            assert (task / "note.txt").read_bytes() == main[3]
            assert len(worktrees(repo) - {repo, task}) == 1
            submit(page, "你看着来", key=None)
        else:
            submit(page, INITIAL)
            approval = page.get_by_role("region", name="待确认的操作")
            expect(approval).to_contain_text("note.txt", timeout=20000)
            expect(chat_approvals).to_have_count(0)
            assert main_snapshot(repo) == main
            assert (task / "note.txt").read_bytes() == main[3]
            approval.get_by_role("button", name="同意", exact=True).click()
        approval = assert_integration_approval(page)
        assert (task / "note.txt").read_text(encoding="utf-8").strip() == "CANDIDATE"
        assert not executions.exists()
        assert_ambiguous_replies_ignored(page, approval, repo, task, executions, service)
        task_before_denial = main_snapshot(task)
        denial = "取消" if with_child else "不通过"
        submit(page, denial)
        expect(answer).to_contain_text("已取消。改动仍在任务工作树。", timeout=20000)
        expect(page.locator("#qy-feed [data-coding-approval-reply]").last).to_have_text(denial)
        expect(reply_approval(page)).to_have_count(0)
        assert not executions.exists() and main_snapshot(repo) == main
        assert main_snapshot(task) == task_before_denial

        submit(page, RETRY)
        assert_integration_approval(page)
        submit(page, "通过")
        expect(answer).to_contain_text("检查退出码 17，改动仍在任务工作树。", timeout=45000)
        assert main_snapshot(repo) == main
        failed = git(task, "rev-parse", "HEAD")
        assert failed != main[0]
        assert not git(task, "status", "--porcelain")
        assert (task / "note.txt").read_text(encoding="utf-8").strip() == "CANDIDATE"
        assert len(executions.read_text(encoding="utf-8").splitlines()) == 1

    if not with_child:
        # Exercise a binding saved by a client version that did not record directory identities.
        use_legacy_task_binding(profile, task)

    ready.touch()
    with launch(exe, profile) as (process, page):
        if with_child:
            assert_task_binding_boundaries(page, profile, task)
        answer = page.locator("#qy-feed article:not([data-coding-approval])").last
        trees = worktrees(repo)
        submit(page, RETRY)
        assert_integration_approval(page, process=process)
        assert main_snapshot(repo) == main and worktrees(repo) == trees
        submit(page, "同意", key=None)
        expect(answer).to_contain_text("检查通过，已合入本地 main", timeout=45000)
        landed = git(repo, "rev-parse", "HEAD")
        expect(page.get_by_role("region", name="编程任务合入")).to_contain_text(landed[:8])
        assert landed != main[0] and not git(repo, "status", "--porcelain")
        assert git(repo, "rev-parse", "HEAD^1") == main[0]
        assert git(repo, "rev-parse", "HEAD^2") == failed
        assert (repo / "note.txt").read_text(encoding="utf-8").strip() == "CANDIDATE"
        assert any(landed.startswith(commit) for commit in service.reported_commits), service.gates
        records = [json.loads(line) for line in executions.read_text(encoding="utf-8").splitlines()]
        assert len(records) == 2 and all(record["text"] == "CANDIDATE" for record in records)
        assert all(Path(record["cwd"]).name.startswith("validation-") for record in records), records
        assert len(service.gates) == 3 and service.retry_count == 2

        delivered = main_snapshot(repo)
        trees = worktrees(repo)
        submit(page, STATUS)
        expect(answer).to_contain_text("已核对本地交付回执。", timeout=20000)
        expect(reply_approval(page)).to_have_count(0)
        assert worktrees(repo) == trees and main_snapshot(repo) == delivered

    if not with_child:
        use_legacy_task_binding(profile, task)
        with launch(exe, profile) as (_, page):
            expect(page.get_by_role("region", name="编程任务合入")).to_contain_text(landed[:8])
            answer = page.locator("#qy-feed article:not([data-coding-approval])").last
            chat_approvals = page.locator("#qy-feed [data-coding-approval]")
            approval_count = chat_approvals.count()
            submit(page, NEXT_PROMPT)
            edit_approval = page.get_by_role("region", name="待确认的操作")
            expect(edit_approval).to_contain_text("note.txt", timeout=20000)
            expect(chat_approvals).to_have_count(approval_count)
            expect(reply_approval(page)).to_have_count(0)
            next_task, = worktrees(repo) - trees
            assert next_task != task and git(next_task, "rev-parse", "HEAD") == landed
            assert (next_task / "note.txt").read_bytes() == delivered[3]
            edit_approval.get_by_role("button", name="同意", exact=True).click()
            expect(answer).to_contain_text("下一项任务的改动已写入工作树。", timeout=20000)
            expect(reply_approval(page)).to_have_count(0)
            assert (next_task / "note.txt").read_text(encoding="utf-8").strip() == "NEXT"
            assert main_snapshot(repo) == delivered
            print("PASS a legacy delivery opens a new task from current main with only its normal edit approval", flush=True)
    kind = "child change" if with_child else "direct edit"
    print(f"PASS {kind}, typed approval and denial, ambiguous replies declined, failed check preserving main, and checked merge after restart", flush=True)


class CandidateDialogHandler(DialogHandler):
    def lead_reply(self, messages, tools):
        last = messages[-1]
        if last["role"] == "user" and last["content"] == CANDIDATE_PROMPT:
            return self.tool("candidate-edit", "edit_text_file", path="note.txt", before="BASE", after="CANDIDATE")
        if last.get("tool_call_id") == "candidate-edit":
            return self.delivery_tool(tools, "candidate-integrate", "integrate_coding_task")
        if last.get("tool_call_id") == "candidate-integrate":
            try:
                receipt = json.loads(last["content"])
            except json.JSONDecodeError as error:
                raise AssertionError(f"Expected a structured candidate receipt, got: {last['content']}") from error
            assert receipt["branch"] == "trunk" and receipt["targetRef"] == "refs/heads/trunk", last
            self.server.candidate_receipt = receipt
            return {"content": "已收到候选提交的交付回执。"}
        return super().lead_reply(messages, tools)


def exercise_candidate_approval(exe, directory, service):
    repo = (directory / "repo").resolve()
    profile = directory / "profile"
    ready = directory / "allow-check"
    executions = directory / "executions.jsonl"
    repo.mkdir()
    profile.mkdir()
    initialize(repo, ready, executions)
    (repo / ".gitattributes").write_bytes(b".project-hooks/* text eol=lf\n")
    (repo / "manifest.txt").write_text("original manifest\n", encoding="utf-8")
    hook = repo / ".project-hooks" / "pre-commit"
    hook.parent.mkdir()
    hook.write_bytes(b"#!/bin/sh\nprintf 'generated manifest\\n' > manifest.txt\ngit add -- manifest.txt\n")
    git(repo, "add", "--", ".gitattributes", "manifest.txt", ".project-hooks/pre-commit")
    git(repo, "update-index", "--chmod=+x", "--", ".project-hooks/pre-commit")
    git(repo, "commit", "-m", "install fixture hook")
    git(repo, "config", "core.hooksPath", ".project-hooks")
    git(repo, "switch", "-c", "trunk")
    main_tip = git(repo, "rev-parse", "refs/heads/main")
    original_trunk = main_snapshot(repo)
    assert not original_trunk[2], original_trunk[2]
    ready.touch()
    seed_device(profile, service)

    with launch(exe, profile) as (process, page):
        settings = page.evaluate("qy.call('git.defaults.set',{branch:'trunk'})")
        assert settings["branch"] == "trunk"
        create_task(process, page, repo)
        submit(page, CANDIDATE_PROMPT)
        edit_approval = page.get_by_role("region", name="待确认的操作")
        expect(edit_approval).to_contain_text("note.txt", timeout=20000)
        edit_approval.get_by_role("button", name="同意", exact=True).click()

        first = expect_reply_approval(page, "运行项目检查，检查通过后合入本地 trunk")
        expect(first.locator(".qy-approval-facts")).to_contain_text("trunk")
        expect(first.locator(".qy-msg")).not_to_contain_text("manifest.txt")
        first_id = first.get_attribute("data-coding-approval")
        assert not executions.exists() and main_snapshot(repo) == original_trunk
        settings = page.evaluate("qy.call('git.defaults.set',{branch:'main'})")
        assert settings["branch"] == "main"
        submit(page, "同意")

        final = expect_reply_approval(page, "候选已通过检查，确认后合入本地 trunk")
        expect(final).not_to_have_attribute("data-coding-approval", first_id)
        expect(final.locator(".qy-approval-facts")).to_contain_text("trunk")
        expect(final.locator(".qy-approval-facts")).to_contain_text("候选提交")
        reviewed = final.locator(".qy-approval-facts code").filter(has_text=re.compile(r"^[0-9a-f]{40}$")).inner_text()
        final.get_by_text("操作详情", exact=True).click()
        final.get_by_text("查看候选 Diff", exact=True).click()
        diff = final.locator(".qy-approval-candidate-diff")
        expect(diff).to_contain_text("manifest.txt")
        expect(diff).to_contain_text("+generated manifest")
        assert main_snapshot(repo) == original_trunk and git(repo, "rev-parse", "refs/heads/main") == main_tip
        assert len(executions.read_text(encoding="utf-8").splitlines()) == 1
        submit(page, "同意")

        receipt = page.locator("#qy-feed .qy-coding-context").filter(has_text="已检查并合入本地 trunk")
        expect(receipt).to_contain_text(reviewed[:8], timeout=45000)
        assert service.candidate_receipt["commit"] == reviewed
        assert git(repo, "rev-parse", "refs/heads/trunk") == reviewed
        assert git(repo, "rev-parse", "refs/heads/main") == main_tip
        assert not git(repo, "status", "--porcelain")
        assert (repo / "manifest.txt").read_text(encoding="utf-8").strip() == "generated manifest"
        assert len(executions.read_text(encoding="utf-8").splitlines()) == 1
    print("PASS pinned target, checked candidate Diff approval, and published trunk receipt", flush=True)

if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python tests/CodingDialogDesktopChecks.py <path to 七曜.exe>")
    exe = Path(sys.argv[1]).resolve(strict=True)
    for with_child in (False, True):
        with tempfile.TemporaryDirectory(prefix="qy-dialog-delivery-", ignore_cleanup_errors=True) as temporary:
            with MockService() as service:
                service.RequestHandlerClass = DialogHandler
                service.retry_count = 0
                service.gates = []
                exercise(exe, Path(temporary), service, with_child)

    with tempfile.TemporaryDirectory(prefix="qy-dialog-candidate-", ignore_cleanup_errors=True) as temporary:
        with MockService() as service:
            service.RequestHandlerClass = CandidateDialogHandler
            exercise_candidate_approval(exe, Path(temporary), service)
