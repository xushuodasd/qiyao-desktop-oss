"""Replay a frozen project and its browser steps in an isolated packaged app.

Arguments: app.exe project receipt.json output.json before|after.
Both the project and the WebView profile used by the test are temporary copies.
"""
import hashlib
import json
import shutil
import socket
import sys
import tempfile
import time
from pathlib import Path

from playwright.sync_api import expect

from CodingDialogDesktopChecks import DialogHandler
from CodingWorkDesktopResumeChecks import git, launch, reply_approval, select_project, submit
from OfficialModelsDesktopChecks import MockService, seed_device


class EntryModel(DialogHandler):
    def lead_reply(self, messages, tools):
        if "负责七曜编程任务的需求澄清" in messages[0]["content"]:
            return {"content": json.dumps({"summary": "验收当前离线网页", "question": "",
                "requirements": ["从 index.html 验收上传结果"], "checks": ["可观察到处理结果"],
                "interfaceTask": True, "documents": []}, ensure_ascii=False)}
        last = messages[-1]
        if last["role"] == "tool":
            self.server.report = json.loads(last["content"])
            return {"content": "入口回执已返回。"}
        port = self.server.port
        return self.tool("verify-entry", "run_project_ui_audit", command=f"python -m http.server {port} --bind 127.0.0.1",
                         url=f"http://127.0.0.1:{port}/index.html", steps=self.server.steps)


def exercise(exe, source, recipe, output, fixed):
    frozen = (source / "index.html").read_bytes()
    with tempfile.TemporaryDirectory(prefix="qy-entry-read-", ignore_cleanup_errors=True) as temp, MockService() as service:
        root = Path(temp)
        repo = root / "project"
        shutil.copytree(source, repo, ignore=shutil.ignore_patterns(".git"))
        git(repo, "init", "-b", "main")
        git(repo, "config", "user.name", "Entry Audit")
        git(repo, "config", "user.email", "test@example.invalid")
        git(repo, "add", ".")
        git(repo, "commit", "-m", "Frozen fixture")
        service.steps = json.loads(recipe.read_text(encoding="utf-8-sig"))["steps"]
        service.RequestHandlerClass = EntryModel
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            service.port = sock.getsockname()[1]
        profile = root / "profile"
        profile.mkdir()
        seed_device(profile, service)
        with launch(exe, profile) as (process, page):
            select_project(process, page, repo)
            page.evaluate("""() => window.addEventListener('qy:workbook-approval-request',e=>window.auditChat=e.detail.chat)""")
            submit(page, "请实际验收现有离线网页 index.html 的文件上传交互，检查页面的处理结果。先别合入。")
            deadline = time.monotonic() + 100
            while time.monotonic() < deadline and not hasattr(service, "report"):
                approval = reply_approval(page)
                card = page.get_by_role("button", name="确认需求并开始", exact=True)
                if approval.is_visible():
                    assert "验收" in approval.inner_text(), approval.inner_text()
                    submit(page, "同意")
                    expect(approval).to_be_hidden(timeout=20000)
                elif card.is_visible():
                    card.click()
                else:
                    page.wait_for_timeout(150)
            assert hasattr(service, "report"), page.locator("body").inner_text()[-1500:]
            report = service.report
            assert git(repo, "status", "--short") == "", "Browser check changed the copied project"
            assert report["passed"] is fixed and bool(report.get("coreActionVerified")) is fixed, report.get("error")
            assert len(report["runs"]) == 4 and all(run["passed"] and len(run["steps"]) == len(service.steps) for run in report["runs"])
            if not fixed:
                assert "读取位置无效" in report["error"]
            # Read through the actual WebView2 bridge and its selected checkout.
            long_html = "中" * 11999 + "😀" + "文" * 12003
            (repo / "long.html").write_text(long_html, encoding="utf-8")
            (repo / "README.md").write_text("启动方式：双击 long.html。", encoding="utf-8")
            checks = page.evaluate("""async () => {
              const chat=window.auditChat,scope=await QyTaskAccess.scope(chat);
              const read=(operation,parameters)=>QyTaskAccess.project(chat,'project.read',{expectedRoot:scope.root,operation,parameters});
              const readAt=(path,offset)=>read('read',{path,offset});
              const rejected=async op=>{try{await op();return false;}catch{return true;}};
              const readEntry=async stringify=>{
                let offset=0,text='',firstLength;const cursors=[];
                do{
                  const part=await readAt('index.html',stringify?String(offset):offset);
                  firstLength??=part.text.length;
                  text+=part.text;
                  if(part.next!=null&&(!Number.isInteger(part.next)||part.next!==text.length||part.next<=offset))
                    throw Error('Unexpected entry cursor');
                  offset=part.next;cursors.push(offset);
                }while(offset!=null);
                const digest=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(text));
                return {firstLength,units:text.length,cursors,sha256:Array.from(new Uint8Array(digest),
                  b=>b.toString(16).padStart(2,'0')).join('')};
              };
              const legacy=await readEntry(true);
              const result={zeroRejected:await rejected(()=>readAt('index.html',0)),
                legacyLength:legacy.firstLength,legacy,
                overrunRejected:await rejected(()=>readAt('index.html',1000000)),
                unreadableRejected:await rejected(()=>readAt('absent.html','0')),
                escapeRejected:await rejected(()=>readAt('../outside.html','0'))};
              if(!result.zeroRejected){
                result.numeric=await readEntry(false);
                let text='',offset=0;result.cursors=[];
                do{const part=await readAt('long.html',offset);text+=part.text;offset=part.next;result.cursors.push(offset);}while(offset!=null);
                result.complete=text==='中'.repeat(11999)+'😀'+'文'.repeat(12003);
                result.eof=(await readAt('long.html',text.length)).next===null;
                const selection=await QyCodingWorkflow.offlineEntrySelection('请验收离线网页',read);
                result.readmeSelection=selection.entry;
              }
              return result;
            }""")
            decoded = frozen.decode("utf-8-sig")
            utf16 = decoded.encode("utf-16-le")
            units = len(utf16)//2
            first = min(units, 12000)
            if fixed and first < units and 0xD800 <= int.from_bytes(utf16[2*first-2:2*first], "little") <= 0xDBFF:
                first -= 1
            assert checks["zeroRejected"] is not fixed and checks["legacyLength"] == first, checks
            assert checks["legacy"]["units"] == units and checks["legacy"]["sha256"] == hashlib.sha256(decoded.encode("utf-8")).hexdigest(), checks
            assert checks["overrunRejected"] and checks["unreadableRejected"] and checks["escapeRejected"], checks
            if fixed:
                assert checks["numeric"] == checks["legacy"], checks
                assert checks["cursors"] == [11999, 23999, None] and checks["complete"] and checks["eof"], checks
                assert checks["readmeSelection"] == "long.html", checks
            summary = {"appSha256": hashlib.sha256(exe.read_bytes()).hexdigest(), "entrySha256": hashlib.sha256(frozen).hexdigest(),
                "bytes": len(frozen), "stepsSha256": hashlib.sha256(json.dumps(service.steps,sort_keys=True).encode()).hexdigest(),
                "passed": report["passed"], "coreActionVerified": bool(report.get("coreActionVerified")), "error": report.get("error"),
                "surfaces": [{"viewport": r["viewport"],"reducedMotion":r["reducedMotion"],"steps":len(r["steps"]),
                              "fileSelections":sum(s["action"]=="selectFile" and s["passed"] for s in r["steps"]),
                              "passed":r["passed"]} for r in report["runs"]], "bridge": checks}
            output.parent.mkdir(parents=True, exist_ok=True)
            output.write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding="utf-8")
            print("PASS",output)


if __name__ == "__main__":
    exercise(*(Path(arg).resolve() for arg in sys.argv[1:5]), fixed=sys.argv[5]=="after")
