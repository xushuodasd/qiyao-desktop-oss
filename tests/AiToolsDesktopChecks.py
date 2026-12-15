"""Exercise model-visible MCP, patch review, and diagnostics in the packaged Windows app."""
import json
from pathlib import Path
import sys
import tempfile

from playwright.sync_api import expect

from CodingDialogDesktopChecks import DialogHandler
from CodingWorkDesktopResumeChecks import approve_native, git, launch, select_project, submit
from OfficialModelsDesktopChecks import MockService, seed_device


MCP = '请用已授权的本机工具校验 JSON 文本 {"total":12}。'
DIAGNOSE = '只读检查 totals.ts 的语法，列出具体行号。'
DECLINE = '请修改 totals.ts 和 settings.json，先预览本次补丁。'
APPLY = '请用同一个补丁修复 totals.ts 和 settings.json，先别合入。'
EDITS = [
    {"path": "totals.ts", "before": "const total: number = ;", "after": "const total: number = 12;"},
    {"path": "settings.json", "before": '{"currency":}', "after": '{"currency":"CNY"}'},
]
BATCH_DONE = "已核对两份文件的补丁与写入回执。"


class ToolsHandler(DialogHandler):
    def lead_reply(self, messages, tools):
        last = messages[-1]
        if last["role"] == "user":
            prompt = last["content"]
            if prompt == MCP:
                typed, = [name for name in tools if name.startswith("mcp_validate_json_")]
                assert "call_approved_mcp" not in tools, tools
                return self.tool("mcp-check", typed, text='{"total":12}')
            if prompt == DIAGNOSE:
                assert "project_diagnostics" in tools
                assert "apply_project_patch" not in tools
                return self.tool("diagnose", "project_diagnostics", path="totals.ts")
            if prompt in (DECLINE, APPLY):
                assert {"preview_project_patch", "apply_project_patch", "project_diagnostics"} <= tools
                return self.tool("preview", "preview_project_patch", edits=EDITS)
        assert last["role"] == "tool", last
        call_id = last["tool_call_id"]
        if call_id == "batch" and '取消了文件操作' in last["content"]:
            return {"content": "已取消两份文件的修改。"}
        data = json.loads(last["content"])
        if call_id == "mcp-check":
            assert data["structuredContent"] == {"valid": True, "type": "object", "items": 1}, data
            assert data["content"][0]["type"] == "text" and not data["isError"], data
            return {"content": "已收到结构化 JSON 校验结果。"}
        if call_id == "diagnose":
            assert data["status"] == "checked" and data["diagnostics"][0]["line"] == 1, data
            assert data["diagnostics"][0]["column"] > 0, data
            return self.tool("diagnose-cts", "project_diagnostics", path="currency.cts")
        if call_id == "diagnose-cts":
            assert data["status"] == "checked" and not data["diagnostics"], data
            return {"content": "语法问题位于第 1 行。"}
        if call_id == "preview":
            assert data["previewId"], data
            assert {file["path"] for file in data["files"]} == {edit["path"] for edit in EDITS}, data
            return self.tool("batch", "apply_project_patch", edits=EDITS, previewId=data["previewId"])
        if call_id == "batch":
            assert data["applied"], data
            assert len(data["files"]) == 2, data
            reports = data["projectDiagnostics"]
            assert reports["remaining"] == 0, reports
            assert {report["path"] for report in reports["files"]} == {edit["path"] for edit in EDITS}, reports
            assert all(report["status"] == "checked" and not report["diagnostics"] for report in reports["files"]), reports
            return self.tool("verify", "project_diagnostics", path="totals.ts")
        assert call_id == "verify" and data["status"] == "checked" and not data["diagnostics"], data
        return {"content": BATCH_DONE}


def exercise(exe, directory, service):
    repo, profile = directory / "repo", directory / "profile"
    repo.mkdir()
    profile.mkdir()
    seed_device(profile, service)
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Qiyao Desktop Test")
    git(repo, "config", "user.email", "qiyao-test@example.invalid")
    (repo / "totals.ts").write_bytes(b'const total: number = ;\r\nthrow new Error("executed source");\r\n')
    (repo / "settings.json").write_bytes(b'{"currency":}\n')
    (repo / "currency.cts").write_bytes(b'export const currency: string = "CNY";\n')
    git(repo, "add", "totals.ts", "settings.json", "currency.cts")
    git(repo, "commit", "-m", "fixture")
    base = git(repo, "rev-parse", "HEAD")
    service.RequestHandlerClass = ToolsHandler
    with launch(exe, profile) as (_, page):
        page.evaluate("""async () => {
          const {studio}=await qy.call('workspace.load');
          for(const name of ['installedExtensions','enabledExtensions'])
            studio[name]=[...new Set([...(studio[name]||[]),'qiyao-local-json'])];
          await qy.call('workspace.update',{section:'studio',value:studio});
        }""")

    with launch(exe, profile) as (process, page):
        page.evaluate("QyConnectors.open('qiyao-local-json')")
        connector = page.locator('#qy-connector')
        connector.get_by_role('button', name='允许助理调用').click()
        approve_native(process, '允许助理调用此工具？', '允许')
        expect(connector.get_by_role('button', name='撤销助理授权')).to_be_visible()
        connector.get_by_role('button', name='关闭连接面板').click()
        submit(page, MCP)
        expect(page.get_by_text('已收到结构化 JSON 校验结果。', exact=True)).to_be_visible()
        print('PASS native MCP grant, typed invocation and structured model receipt', flush=True)

        select_project(process, page, repo)
        submit(page, DIAGNOSE)
        expect(page.get_by_text('语法问题位于第 1 行。', exact=True)).to_be_visible()

        approval = page.get_by_role('region', name='待确认的操作')
        before = {edit['path']: (repo / edit['path']).read_bytes() for edit in EDITS}
        submit(page, DECLINE)
        expect(approval).to_be_visible()
        expect(approval).to_contain_text('totals.ts')
        expect(approval).to_contain_text('settings.json')
        assert all((repo / path).read_bytes() == data for path, data in before.items())
        approval.get_by_role('button', name='取消', exact=True).click()
        page.wait_for_function('!QyApp.busy()')
        expect(approval).to_be_hidden()
        assert all((repo / path).read_bytes() == data for path, data in before.items())

        submit(page, APPLY)
        expect(approval).to_be_visible()
        approval.get_by_role('button', name='同意', exact=True).click()
        expect(page.get_by_text(BATCH_DONE, exact=True)).to_be_visible()
        for edit in EDITS:
            path = edit['path']
            assert (repo / path).read_bytes() == before[path].replace(edit['before'].encode(), edit['after'].encode())
        assert git(repo, 'diff', '--cached', '--name-only') == ''
        assert git(repo, 'rev-parse', 'HEAD') == base
        print('PASS native two-file preview, cancellation, approval, unstaged patch and parsed source positions', flush=True)


if __name__ == '__main__':
    exe = Path(sys.argv[1]).resolve(strict=True)
    expect.set_options(timeout=20000)
    with tempfile.TemporaryDirectory(prefix='qy-ai-tools-', ignore_cleanup_errors=True) as temp, MockService() as service:
        exercise(exe, Path(temp), service)
