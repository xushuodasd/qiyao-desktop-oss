"""Exercise the integrated T09/T10 chat path using fixture credentials and documents."""
import argparse
import os
import re
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


base = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument("--web", type=Path, default=base / "web")
web = parser.parse_args().web.resolve()

init = r"""
localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true},
  feishu:{appId:'cli_fixture',region:'feishu',hasSecret:true}});
localStorage.workspace ??= JSON.stringify({schemaVersion:1,revision:0,threads:[],documents:[],settings:{},
  studio:{employees:[],automations:[],extensionPins:[],installedExtensions:['feishu-docx'],enabledExtensions:['feishu-docx']}});
"""
transport = NATIVE.replace("case 'ai.chat':", r"""
      case 'feishu.agent.status':
        return {enabled:ws.studio.enabledExtensions.includes('feishu-docx'),connected:cfg.feishu.hasSecret};
      case 'feishu.agent.read':
        if(a.document!=='https://meeting.feishu.cn/docx/Meet123456')throw Error('Unexpected meeting document');
        f.meetingReads=(f.meetingReads||0)+1;
        return {url:a.document,title:'例会材料',text:'本周完成了接口验收，下周安排发布。'};
      case 'feishu.agent.append': {
        if(a.document!=='https://weekly.feishu.cn/docx/Weekly123456'||a.text!=='本周：完成接口验收。\n下周：安排发布。')
          throw Error('Unexpected report target or content');
        const id=crypto.randomUUID();
        const approval=await new Promise(resolve=>{
          f.reportApproval={id,chat:a.chat,resolve};
          listener({data:{event:'workbook-approval-request',id,chat:a.chat,title:'写回飞书周报？',body:a.document+'\n\n'+a.text}});
        });
        listener({data:{event:'workbook-approval-resolved',id,chat:a.chat}});
        if(!approval)return {denied:true};
        (f.reportWrites??=[]).push(a);
        return {status:'appended',url:a.document,title:'团队周报',revision:9};
      }
      case 'workbook.approval.respond':
        if(a.id!==f.reportApproval?.id||a.chat!==f.reportApproval?.chat)return false;
        f.reportApproval.resolve(a.allow);return true;
      case 'ai.chat':
        if(a.piTurn){
          const last=a.messages.at(-1);
          const source='https://meeting.feishu.cn/docx/Meet123456',target='https://weekly.feishu.cn/docx/Weekly123456';
          const tool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
          if(last.role==='user'){
            if(!a.tools.some(t=>t.name==='read_feishu_meeting_document')||
               !a.tools.some(t=>t.name==='append_feishu_weekly_report'))throw Error('Feishu tools not registered');
            if(last.content.includes(target))return tool('append','append_feishu_weekly_report',{document:target,text:'本周：完成接口验收。\n下周：安排发布。'});
            if(last.content.includes(source))return tool('read','read_feishu_meeting_document',{document:source});
          }
          if(last.tool_call_id==='read'&&JSON.parse(last.content).text.includes('完成了接口验收'))
            return {model:'fixture',text:'本周：完成接口验收。\n下周：安排发布。'};
          if(last.tool_call_id==='append')return {model:'fixture',text:f.reportWrites?.length?'已写回团队周报。':'已取消写回。'};
        }
""")

with sync_playwright() as playwright:
    chrome = os.environ.get("QIYAO_TEST_CHROME") or str(Path(os.environ["ProgramFiles"]) / "Google/Chrome/Application/chrome.exe")
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={"width": 1320, "height": 860}, locale="zh-CN")
    page.set_default_timeout(10000)
    page.add_init_script(init + transport)
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.goto((web / "index.html").as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")

    def send(prompt):
        page.locator("#qy-prompt").fill(prompt)
        page.locator("#qy-send").click()

    send("用这份会议材料写周报 https://meeting.feishu.cn/docx/Meet123456")
    expect(page.locator("#qy-feed")).to_contain_text("本周：完成接口验收。")
    assert page.evaluate("fixture.meetingReads") == 1
    assert page.evaluate("(fixture.reportWrites||[]).length") == 0
    page.wait_for_function("!QyApp.busy()")

    for approve in [False, True]:
        send("请把这份周报写回 https://weekly.feishu.cn/docx/Weekly123456")
        approval = page.locator("#qy-workbook-approval")
        expect(approval).to_contain_text("https://weekly.feishu.cn/docx/Weekly123456")
        expect(approval).to_contain_text("本周：完成接口验收。")
        expect(approval).to_contain_text("下周：安排发布。")
        assert page.evaluate("(fixture.reportWrites||[]).length") == 0
        approval.get_by_role("button", name=re.compile(r"^确认(保存|写回)$") if approve else "取消").click()
        expect(approval).not_to_be_visible()
        page.wait_for_function("!QyApp.busy()")
        assert page.evaluate("(fixture.reportWrites||[]).length") == int(approve)

    expect(page.locator("#qy-feed")).to_contain_text("已写回团队周报。")
    page.get_by_text("网页来源", exact=True).last.click()
    expect(page.get_by_role("button", name="团队周报", exact=True)).to_be_visible()
    assert not errors, errors
    browser.close()

print("PASS Feishu chat drafts from fixture meeting, preserves cancel, and writes only the confirmed target and content")
