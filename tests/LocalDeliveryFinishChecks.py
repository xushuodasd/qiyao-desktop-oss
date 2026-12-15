"""Exercise original-directory delivery evidence through the shipping composer."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from ProjectUiAuditScenarioChecks import new_task, receipt, settle, submit, transport


MODEL = r"""
        if(f.delivery){
          const s=f.delivery;
          if(a.messages[0].content.includes('负责七曜编程任务的需求澄清')){
            s.intake=true;
            return say(JSON.stringify({summary:'交付网页',question:'',requirements:['可以保存'],checks:['保存后显示记录'],
              interfaceTask:true,documents:s.card||[]}));
          }
          s.turns=(s.turns||0)+1;
          if(last.role==='system'&&last.content.includes('交付项')){
            (s.feedback??=[]).push(last.content);
            if(s.fix||s.deny)return tool('fix-doc','write_text_file',{path:s.path||'README.md',text:'# 使用说明\n双击入口，填写名称并点击保存。'});
            return say('本轮已全部完成。');
          }
          if(last.role==='tool'){
            f.toolReceipts[last.tool_call_id]=last.content;
            if(s.auditAfterWrite&&last.tool_call_id==='fix-doc')
              return tool('retest','run_project_ui_audit',audit(61000,[]));
            return say('本轮已全部完成。');
          }
          if(s.audit)return tool('core-check','run_project_ui_audit',audit(61000,[]));
          if(s.stop){s.waiting=true;await new Promise(resolve=>s.release=resolve);}
          return say('本轮已全部完成。');
        }
"""

bridge = transport.replace("taskActive:true,taskRoot:'C:/task/audit',taskMain:'C:/main',taskProject:'C:/repo',taskTargetRef:'refs/heads/main',",
                           "taskActive:false,projectEnvironment:'local',taskTargetRef:'',", 1)
bridge = bridge.replace("if(f.core){\n          if(a.messages", MODEL+"\n        if(f.core){\n          if(a.messages", 1)
bridge = bridge.replace("if(f.core&&a.operation==='write')", """
        if(f.delivery?.deny&&a.operation==='write')return {denied:true};
        if(f.delivery&&a.operation==='write')(f.delivery.files??={})[a.parameters.path]=a.parameters.text;
        if(f.core&&a.operation==='write')""", 1)
bridge = bridge.replace("if(f.core&&a.operation==='read'){", """
        if(f.delivery&&a.operation==='read'){
          (f.delivery.reads??=[]).push({root:a.expectedRoot,path:a.parameters.path});
          if(!Object.hasOwn(f.delivery.files,a.parameters.path))throw Error('未找到项目文件');
          return {text:f.delivery.files[a.parameters.path]};
        }
        if(f.core&&a.operation==='read'){""", 1)


def run(page, web):
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + bridge)
    page.goto((web / "index.html").resolve().as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    page.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    original = "修正项目标题，最后交付 README 操作说明。"
    cases = [
        (original, {}, True, 1),
        (original, {"files": {"README.md": "# README\nTODO"}}, True, 1),
        (original, {"files": {"README.md": "?"}}, True, 1),
        (original, {"fix": True}, False, 1),
        (original, {"files": {"README.md": "双击项目入口后填写记录。"}}, False, 0),
        ("修正项目标题，参考已有 README 操作说明。", {}, False, 0),
        ("修正项目标题，不要修改 README 操作说明。", {}, False, 0),
        ("只读检查项目，看看是否需要编写 README 操作说明。", {}, False, 0),
        ("制作一个网页，保存记录后验收手机和桌面。", {"card":["docs/guide.md"], "audit":True}, True, 1),
        ("运行页面验收，写 README 操作说明。", {"audit":True, "fix":True, "auditAfterWrite":True}, False, 1),
        ("制作一个网页，参考已有 README 操作说明。", {"card":["README.md"]}, False, 0),
        ("修正项目标题，补齐 docs/操作说明.md。", {"path":"docs/操作说明.md", "fix":True}, False, 1),
        ("修正项目标题，README 仅供参考，补齐 `docs/项目 手册.md`。", {"path":"docs/项目 手册.md", "fix":True}, False, 1),
    ]
    for i,(prompt,spec,incomplete,count) in enumerate(cases):
        if i:
            new_task(page)
        page.evaluate("x=>{fixture.delivery=x;fixture.toolReceipts={};fixture.auditCalls=[]}",{"files":{},**spec})
        submit(page,prompt)
        confirm=page.get_by_role("button", name="确认需求并开始",exact=True)
        page.wait_for_function("fixture.delivery.intake || fixture.delivery.turns")
        if page.evaluate("!!fixture.delivery.intake"):
            confirm.click()
        settle(page)
        state=page.evaluate("fixture.delivery")
        assert len(state.get("feedback",[]))==count,(prompt,state)
        assert page.get_by_text("本轮已全部完成。",exact=True).count()==(0 if incomplete else 1),(prompt,state,page.locator("#qy-feed").inner_text())
        if incomplete:
            expect(page.locator("#qy-feed")).to_contain_text("项目尚未完成交付。")
        if i==0:
            assert not state.get("intake"),state
        if i in (5,6,7,10):
            assert not state.get("reads"),state
        for read in state.get("reads",[]):
            assert read["root"]=="C:/task/audit",read
        if spec.get("audit"):
            report=receipt(page,"core-check")
            assert report["passed"] and report["documentCheck"]["missing"]==(spec.get("card") or ["README.md"]),report
            assert "补齐项目文档" in report["nextAction"],report
            if spec.get("auditAfterWrite"):
                assert len(page.evaluate("fixture.auditCalls"))==2
                assert receipt(page,"retest")["documentCheck"]["missing"]==[]
    new_task(page)
    page.evaluate("fixture.delivery={files:{},deny:true}")
    submit(page,original)
    settle(page)
    assert page.evaluate("fixture.delivery.turns")==2
    assert not page.evaluate("Object.keys(fixture.delivery.files).length")
    expect(page.get_by_text("本轮已全部完成。",exact=True)).to_have_count(0)
    new_task(page)
    page.evaluate("fixture.delivery={files:{},stop:true}")
    submit(page,original)
    page.wait_for_function("fixture.delivery.waiting")
    page.get_by_role("button",name="停止任务",exact=True).click()
    page.evaluate("fixture.delivery.release()")
    settle(page)
    assert not page.evaluate("fixture.delivery.feedback?.length")
    assert page.evaluate("fixture.delivery.turns")==1
    print("PASS original-directory composer: requested document evidence, bounded correction, UI receipts, intake and direct requests, refusal and stop")


if __name__ == "__main__":
    chrome=os.environ.get("QIYAO_TEST_CHROME") or str(Path(os.environ["ProgramFiles"])/"Google/Chrome/Application/chrome.exe")
    with sync_playwright() as playwright:
        browser=playwright.chromium.launch(executable_path=chrome)
        try:
            run(browser.new_page(viewport={"width":1400,"height":920}),Path(__file__).resolve().parents[1]/"web")
        finally:
            browser.close()
