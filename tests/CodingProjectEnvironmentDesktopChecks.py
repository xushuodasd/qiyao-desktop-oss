"""Verify project selection, original checkout, and deferred worktree via Windows UI."""
from pathlib import Path
import sys
import tempfile

from playwright.sync_api import expect

from CodingDialogDesktopChecks import DialogHandler
from CodingWorkDesktopResumeChecks import (
    choose_worktree, expect_reply_approval, git, launch, select_project, submit, worktrees,
)
from OfficialModelsDesktopChecks import MockService, seed_device


READ = "只读核对 note.txt 中的第一行。"
EDIT = "请把 note.txt 中的 BASE 改成 ENVIRONMENT，先不合入。"


class EnvironmentHandler(DialogHandler):
    def lead_reply(self, messages, tools):
        last = messages[-1]
        if last["role"] == "user" and last["content"] == READ:
            assert "edit_text_file" not in tools
            return self.tool("environment-read", "read_text_file", path="note.txt", offset="0")
        if last["role"] == "user" and last["content"] == EDIT:
            assert ("integrate_coding_task" in tools) == self.server.isolated
            return self.tool("environment-edit", "edit_text_file", path="note.txt", before="BASE", after="ENVIRONMENT")
        if last.get("tool_call_id") == "environment-read":
            assert "BASE" in last["content"], last
            return {"content": "已核对原目录的源码。"}
        if last.get("tool_call_id") == "environment-edit":
            assert "note.txt" in last["content"], last
            return {"content": "环境验收写入完成。"}
        raise AssertionError(last)


def initialize(directory, service, isolated):
    repo, profile = directory / "repo", directory / "profile"
    repo.mkdir()
    profile.mkdir()
    seed_device(profile, service)
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Qiyao Desktop Test")
    git(repo, "config", "user.email", "qiyao-test@example.invalid")
    (repo / "note.txt").write_text("BASE\n", encoding="utf-8")
    git(repo, "add", "note.txt")
    git(repo, "commit", "-m", "fixture")
    if not isolated:
        git(repo, "switch", "-c", "feature/local")
        (repo / "dirty.txt").write_text("existing local changes\n", encoding="utf-8")
    service.RequestHandlerClass = EnvironmentHandler
    service.isolated = isolated
    return repo, profile


def exercise(exe, directory, service, isolated):
    repo, profile = initialize(directory, service, isolated)
    before = git(repo, "rev-parse", "HEAD")
    label = "独立工作树" if isolated else "在原目录工作"
    with launch(exe, profile) as (process, page):
        select_project(process, page, repo)
        if isolated:
            choose_worktree(page)
        expect(page.locator("#qy-project-environment")).to_have_text(label)
        expect(page.locator("#qy-folder")).to_have_text(repo.name)
        assert worktrees(repo) == {repo}
        page.wait_for_function("""label => qy.call('workspace.load').then(workspace =>
            workspace.threads.some(thread=>thread.codingEnvironment===label))""", arg="worktree" if isolated else "local")
        chat = page.evaluate("qy.call('workspace.load').then(workspace=>workspace.threads.find(t=>t.profile==='coding').id)")

    with launch(exe, profile) as (_, page):
        expect(page.locator("#qy-folder")).to_have_text(repo.name)
        expect(page.locator("#qy-project-environment")).to_have_text(label)
        if not isolated:
            moved = directory / "original"
            repo.rename(moved)
            try:
                repo.mkdir()
                git(repo, "init", "-b", "main")
                refused = page.evaluate("""async chat => {
                  const {version}=await qy.call('local.status',{chat,coding:true});
                  try{await qy.call('project.taskPrepare',{chat,version,selectOnly:true});}
                  catch(error){return error.message;}
                }""", chat)
                assert "被替换" in refused
            finally:
                repo.rename(directory / "replacement")
                moved.rename(repo)
        submit(page, READ)
        expect(page.get_by_text("已核对原目录的源码。", exact=True)).to_be_visible()
        expect(page.locator("#qy-task-access")).to_be_hidden()
        assert worktrees(repo) == {repo}
        if isolated:
            refused = page.evaluate("""async chat => {
              const {version}=await qy.call('local.status',{chat,coding:true});
              try{await qy.call('local.run',{chat,version,operation:'write',
                parameters:{path:'note.txt',text:'WRONG'}});}
              catch(error){return error.message;}
            }""", chat)
            assert "先创建任务工作树" in refused
        submit(page, EDIT)
        if isolated:
            expect_reply_approval(page, "从本地 main 创建独立编程任务")
            assert worktrees(repo) == {repo}
            submit(page, "同意")
            expect(page.get_by_role("region", name="编程任务合入")).to_contain_text("独立任务工作树")
        approval = page.get_by_role("region", name="待确认的操作")
        expect(approval).to_contain_text("note.txt")
        assert (repo / "note.txt").read_text(encoding="utf-8").strip() == "BASE"
        approval.get_by_role("button", name="同意", exact=True).click()
        expect(page.get_by_text("环境验收写入完成。", exact=True)).to_be_visible()
        assert git(repo, "rev-parse", "HEAD") == before
        if isolated:
            task, = worktrees(repo) - {repo}
            managed = Path(page.evaluate("qy.call('git.defaults.get').then(settings=>settings.defaultWorktreeRoot)"))
            assert task.is_relative_to(managed)
            assert not repo.with_name(repo.name + ".qiyao-worktrees").exists()
            assert (task / "note.txt").read_text(encoding="utf-8").strip() == "ENVIRONMENT"
            assert (repo / "note.txt").read_text(encoding="utf-8").strip() == "BASE"
        else:
            assert worktrees(repo) == {repo}
            assert git(repo, "branch", "--show-current") == "feature/local"
            assert git(repo, "diff", "--cached", "--name-only") == ""
            assert (repo / "dirty.txt").read_text(encoding="utf-8").strip() == "existing local changes"
            assert (repo / "note.txt").read_text(encoding="utf-8").strip() == "ENVIRONMENT"
    print("PASS project selection, restart and " + ("deferred independent worktree" if isolated else "scoped original checkout"), flush=True)


if __name__ == "__main__":
    exe = Path(sys.argv[1]).resolve(strict=True)
    expect.set_options(timeout=20000)
    for isolated in (False, True):
        with tempfile.TemporaryDirectory(prefix="qy-project-environment-", ignore_cleanup_errors=True) as temp, MockService() as service:
            exercise(exe, Path(temp), service, isolated)
