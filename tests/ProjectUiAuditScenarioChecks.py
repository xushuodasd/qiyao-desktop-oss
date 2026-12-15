"""Exercise UI-audit scenario recovery through the normal coding composer.

The web client is the shipping one; only the native transport and model are
fixtures. A failed interaction must survive an empty rerun and a different
page, and a same-scenario pass must restore delivery. Static HTML delivery
must not be forced to start a service, while an explicitly requested UI
acceptance keeps the merge gate.
"""
import json
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


STEPS = [
    {"action": "fill", "selector": "#amount", "value": "37.40"},
    {"action": "click", "selector": "#form button"},
    {"action": "assertText", "selector": "#total", "value": "37.40", "viewport": "mobile"},
]
ASK = "请验收记账页面，核对手机和桌面的布局"
STATIC = "做一个静态邮件模板"
EXPLICIT = "请验收记账页面在手机和桌面的布局"
DONE = "验收恢复后已合入。"
STATIC_DONE = "静态模板已交付，不需要启动服务。"
EXPLICIT_DONE = "这项任务仍在等待页面验收。"

transport = NATIVE.replace("case 'local.status':return (f.grants??={})[a.chat]??={folder:'',mode:'review',version:'v1'};", r"""
      case 'local.status': return {folder:'C:/task/audit',root:'C:/task/audit',mode:'review',version:'task',selected:true,
        taskActive:true,taskRoot:'C:/task/audit',taskMain:'C:/main',taskProject:'C:/repo',taskTargetRef:'refs/heads/main',
        taskTargetBranch:'main',suggestedCheck:'npm.cmd test'};
      case 'project.uiAudit': {
        f.auditCalls=(f.auditCalls||[]);
        f.auditCalls.push(a);
        const index=f.auditCalls.length,fail=new URL(a.url).port==='41000';
        const views=[['desktop',false],['desktop',true],['mobile',false],['mobile',true]];
        const runs=views.map(([viewport,reducedMotion])=>{
          const executed=(a.steps||[]).filter(step=>!step.viewport||step.viewport===viewport);
          const steps=executed.map((step,i)=>({index:i+1,action:step.action,selector:step.selector||'',value:step.value||'',passed:true}));
          if(f.core)for(const step of steps)if(step.action==='assertText')step.changedFromInitial=step.selector==='#record';
          const findings=[];
          if(fail&&viewport==='mobile'&&!reducedMotion){
            const target=steps.find(step=>step.action==='assertText');
            if(target)target.passed=false;
            findings.push({kind:'interaction',action:'assertText',selector:'#total',message:'手机视口未显示合计',
              stage:'step '+(target?target.index:1)});
          }
          return {viewport,reducedMotion,findings,steps,passed:findings.length===0&&steps.every(step=>step.passed!==false),
            size:{width:390,height:844},screenshot:viewport+(reducedMotion?'-reduced':'')+'.png'};
        });
        return {ok:true,passed:runs.every(run=>run.passed),auditId:'audit'+index,root:a.expectedRoot,url:a.url,
          sourceVersion:'source-'+new URL(a.url).port,artifactDir:'C:/artifacts/'+index,runs,
          recommendations:[{kind:'smallTouchTarget',selector:'#reschedule',width:36,height:32,goal:44,
            viewport:'mobile',stage:'step 2',method:'hit-test',inDialog:true}]};
      }
      case 'project.uiAuditVersion': return {matches:true};
      case 'project.taskIntegrate':
        (f.integrations??=[]).push(a);
        return {taskCommit:'abc12345def',taskTargetRef:'refs/heads/main',taskTargetBranch:'main',version:'merged',
          folder:'C:/task/audit',root:'C:/task/audit',mode:'review',selected:true,taskActive:true,
          taskRoot:'C:/task/audit',taskMain:'C:/main',taskProject:'C:/repo'};
      case 'local.run':
        if(f.core&&a.operation==='write')f.core.files[a.parameters.path]=a.parameters.text;
        if(a.operation==='write')(f.writes??=[]).push({path:a.parameters.path,text:a.parameters.text});
        if(a.operation==='read')return {text:'<html><body>模板</body></html>'};
        return {path:'C:/task/audit/'+String(a.parameters?.path||'page.html').replaceAll('\\','/'),
          name:String(a.parameters?.path||'page.html').split(/[\\/]/).pop(),change:'added'};
      case 'project.read':
        if(a.operation==='rule')return {rule:null};
        if(f.core&&a.operation==='list'){
          const prefix=a.parameters.path==='.'?'':a.parameters.path+'/';
          const rows=new Map();
          for(const path of Object.keys(f.core.files).filter(name=>name.startsWith(prefix))){
            const [name,...children]=path.slice(prefix.length).split('/');
            rows.set(name,{name,directory:children.length>0});
          }
          return {entries:[...rows.values()],limited:false};
        }
        if(f.core&&a.operation==='read'){
          if(!(a.parameters.path in f.core.files))throw Error('文件不存在');
          return {text:f.core.files[a.parameters.path]};
        }
        if(a.operation==='list')return {entries:[]};
        return {text:''};
""", 1).replace("case 'ai.chat':", r"""
      case 'ai.chat': {
        const tool=(id,name,args={})=>({model:cfg.ai.model,toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
        const say=text=>({model:cfg.ai.model,text});
        const audit=(port,steps)=>({command:'python -m http.server '+port+' --bind 127.0.0.1',
          url:'http://127.0.0.1:'+port+'/sketch.html',steps});
        f.toolReceipts??={};
        const last=a.messages.at(-1),user=a.messages.findLast(m=>m.role==='user')?.content;
        if(f.core){
          if(a.messages[0].content.includes('负责七曜编程任务的需求澄清'))return say(JSON.stringify({summary:'交付离线网页',question:'',
            requirements:['新增预约'],checks:['新增后看得到记录'],interfaceTask:true,documents:[]}));
          const write=(id,path,text)=>tool(id,'write_text_file',{path,text});
          const verify=(id,steps)=>tool(id,'run_project_ui_audit',{...audit(61000,steps),url:'http://127.0.0.1:61000/index.html'});
          const click={action:'click',selector:'button'};
          if(f.core.priority){
            const spec=f.core.priority,steps=[click,{action:'assertText',selector:'#record',value:'新增记录'}];
            const inspect=(id,path,other={})=>tool(id,'run_project_ui_audit',{...audit(61000,steps),
              url:'http://127.0.0.1:61000/'+path,...other});
            if(last.role==='user'){
              f.core.first=a.messages[0].content;
              return write('write-companion','comparison.html','<button>对照</button>');
            }
            if(last.role==='tool'){
              f.toolReceipts[last.tool_call_id]=last.content;
              switch(last.tool_call_id){
                case 'write-companion':return inspect('probe-as-delivery','comparison.html');
                case 'probe-as-delivery':return inspect('diagnose','comparison.html',{diagnosticReason:'隔离比较键盘选择控件的行为'});
                case 'diagnose':return write('prepare-data','store.js','const records = [];');
                case 'prepare-data':return write('write-main',spec.entry,'<button>保存</button>');
                case 'write-main':return inspect('verify-main',spec.entry);
                default:return say('已复核正式入口和临时诊断。');
              }
            }
          }
          if(last.role==='user'){
            f.core.first=a.messages[0].content;
            if(!f.core.files['index.html'])return write('entry','index.html','<script src="./booking.js"></script>');
            return write('premature','style.css','p { margin: 2rem }');
          }
          if(last.role==='tool'){
            f.toolReceipts[last.tool_call_id]=last.content;
            switch(last.tool_call_id){
              case 'entry':return write('premature','style.css','p { margin: 2rem }');
              case 'premature':return write('script','booking.js','function save() {}');
              case 'script':
                (f.core.retryKeys??=[]).push(a.idempotencyKey);
                if(f.core.retryKeys.length===1)throw Object.assign(Error('模型服务连接意外中断'),{code:'connection_interrupted'});
                return write('style','style.css','p { margin: 1rem }');
              case 'style':return verify('layout',[]);
              case 'layout':return verify('focus',[click,{action:'assertFocused',selector:'button'}]);
              case 'focus':return verify('constant',[click,{action:'assertText',selector:'button',value:'保存'}]);
              case 'constant':return verify('changed',[{action:'selectFile',selector:'#records',value:'fixtures/schedule.csv'},
                {action:'assertText',selector:'#record',value:'新增预约'}]);
              default:return say('离线入口回归结束。');
            }
          }
        }
        if(f.routeCase){
          const spec=f.routeCase;
          if(a.messages[0].content.includes('负责七曜编程任务的需求澄清'))
            return say(JSON.stringify({summary:spec.summary,question:'',requirements:[spec.summary],checks:['保存后能查到记录'],
              interfaceTask:spec.file.endsWith('.html'),documents:[]}));
          if(last.role==='user'){
            f.promptedForAudit=a.messages[0].content.includes('本次需要运行页面验收');
            f.deliveryInstruction=a.messages[0].content;
            return tool('route-write','write_text_file',{path:spec.file,text:'fixture'});
          }
          if(last.role==='tool'){
            f.toolReceipts[last.tool_call_id]=last.content;
            if(last.tool_call_id==='route-write'||last.tool_call_id==='route-audit')
              return tool(last.tool_call_id==='route-write'?'route-merge':'route-retry','integrate_coding_task',{command:'npm.cmd test'});
            if(last.tool_call_id==='route-merge'&&last.content.includes('运行页面的验收仍待通过'))
              return tool('route-audit','run_project_ui_audit',audit(61000,__STEPS__));
            return say('本次用例执行完毕。');
          }
        }
        if(last.role==='tool'){
          f.toolReceipts[last.tool_call_id]=last.content;
          if(last.tool_call_id==='audit-1')
            return tool('audit-2','run_project_ui_audit',audit(51000,[]));
          if(last.tool_call_id==='audit-2')
            return say('待复核用例已保留。');
          if(last.tool_call_id==='integrate-1'){
            f.blockedIntegrate=last.content;
            return tool('audit-3','run_project_ui_audit',audit(61000,__STEPS__));
          }
          if(last.tool_call_id==='audit-3')
            return tool('integrate-2','integrate_coding_task',{command:'npm.cmd test'});
          if(last.tool_call_id==='integrate-2')
            return say('__DONE__');
          if(last.tool_call_id==='email-write')
            return tool('email-integrate','integrate_coding_task',{command:'npm.cmd test'});
          if(last.tool_call_id==='email-integrate')
            return say('__STATIC_DONE__');
          if(last.tool_call_id==='required-write')
            return tool('required-integrate','integrate_coding_task',{command:'npm.cmd test'});
          if(last.tool_call_id==='required-integrate')
            return say('__EXPLICIT_DONE__');
        }
        if(last.role==='user'){
          if(user===__ASK__)
            return tool('audit-1','run_project_ui_audit',audit(41000,__STEPS__));
          if(user==='继续')
            return tool('integrate-1','integrate_coding_task',{command:'npm.cmd test'});
          if(user===__STATIC__)
            return tool('email-write','write_text_file',{path:'email.html',text:'<html><body>Hi</body></html>'});
          if(user===__EXPLICIT__)
            return tool('required-write','write_text_file',{path:'checkout.html',text:'<html><body>Checkout</body></html>'});
        }
        return say('界面验收回归等待项目指令。');
      }
""", 1)
transport = (transport.replace('__STEPS__', json.dumps(STEPS, ensure_ascii=False))
    .replace('ok:false,error:e.message', 'ok:false,error:e.message,code:e.code')
    .replace('__ASK__', json.dumps(ASK, ensure_ascii=False))
    .replace('__STATIC__', json.dumps(STATIC, ensure_ascii=False))
    .replace('__EXPLICIT__', json.dumps(EXPLICIT, ensure_ascii=False))
    .replace('__DONE__', DONE)
    .replace('__STATIC_DONE__', STATIC_DONE)
    .replace('__EXPLICIT_DONE__', EXPLICIT_DONE))


def receipt(page, call):
    value = page.evaluate("call => fixture.toolReceipts[call]", call)
    return value if isinstance(value, dict) else json.loads(value)


def new_task(page):
    page.get_by_role("button", name="新建任务").click()
    expect(page.locator("#qy-prompt")).to_have_value("")


def submit(page, prompt):
    page.locator("#qy-prompt").fill(prompt)
    page.locator("#qy-send").click()


def settle(page):
    page.wait_for_function("!QyApp.busy()", timeout=25000)
    page.evaluate("QyApp.flush()")


def run(page, web):
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    page.goto((web / "index.html").resolve().as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    page.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()

    # 1. failed interaction -> empty rerun -> restart -> same-scenario pass
    submit(page, ASK)
    expect(page.locator("#qy-feed")).to_contain_text("待复核用例已保留。", timeout=25000)
    settle(page)
    assert page.evaluate("fixture.auditCalls.length") == 2, page.evaluate("fixture.auditCalls")
    first, masked = (receipt(page, name) for name in ("audit-1", "audit-2"))
    assert first["passed"] is False and len(first["pendingCases"]) == 1, first
    assert masked["passed"] is False, masked
    assert len(masked["pendingCases"]) == 1, masked
    assert masked["pendingCases"][0]["selector"] == "#total", masked
    assert masked["pendingCases"][0]["value"] == "37.40", masked

    # A restart rebuilds the pending case from the saved conversation.
    page.reload()
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    submit(page, "继续")
    expect(page.locator("#qy-feed")).to_contain_text(DONE, timeout=25000)
    settle(page)
    assert page.evaluate("fixture.auditCalls.length") == 1, page.evaluate("fixture.auditCalls")
    restored = receipt(page, "audit-3")
    assert restored["passed"] is True and restored["pendingCases"] == [], restored
    assert restored["recommendations"][0]["selector"]=="#reschedule", restored
    blocked = receipt(page, "integrate-1")
    assert "运行页面的验收仍待通过" in blocked.get("error", ""), blocked
    assert "#total" in blocked.get("error", ""), blocked
    integrations = page.evaluate("fixture.integrations")
    assert len(integrations) == 1, integrations
    assert integrations[0]["uiSourceVersion"] == "source-61000", integrations
    trace = page.locator("details").filter(has=page.get_by_text("本次运行页面检查通过", exact=True)).last
    trace.locator("summary").click()
    expect(trace.get_by_text("待复核用例", exact=True)).to_have_count(0)
    expect(trace).to_contain_text('手机触控建议')
    expect(trace).to_contain_text('#reschedule · 36 × 32 CSS 像素 · 步骤 2 · 触点采样 · 弹层操作')

    # 2. a static email template writes HTML and merges without starting a service
    new_task(page)
    submit(page, STATIC)
    expect(page.locator("#qy-feed")).to_contain_text(STATIC_DONE, timeout=25000)
    settle(page)
    assert page.evaluate("fixture.auditCalls.length") == 1
    integrations = page.evaluate("fixture.integrations")
    assert len(integrations) == 2, integrations
    assert not integrations[1].get("uiSourceVersion"), integrations[1]
    assert page.evaluate("fixture.writes.map(w=>w.path)") == ["email.html"]

    # 3. an explicitly requested UI acceptance still blocks merge until rerun
    new_task(page)
    submit(page, EXPLICIT)
    expect(page.locator("#qy-feed")).to_contain_text(EXPLICIT_DONE, timeout=25000)
    settle(page)
    assert page.evaluate("fixture.auditCalls.length") == 1
    integrations = page.evaluate("fixture.integrations")
    assert len(integrations) == 2, integrations
    assert page.evaluate("fixture.writes.map(w=>w.path)") == ["email.html", "checkout.html"]
    blocked = page.evaluate("fixture.toolReceipts['required-integrate']")
    blocked = blocked if isinstance(blocked, dict) else json.loads(blocked)
    assert "运行页面的验收仍待通过" in blocked.get("error", ""), blocked
    assert "这项任务要求运行页面验收" in blocked.get("error", ""), blocked

    # Exercise both direct requests and expectations approved in the intake card.
    cases = [
        ("把预约流程做成可运行的网页，供客人提交时段", "booking.html", False, "", True, True),
        ("做一个登记工具", "registry.html", True, "访客在浏览器选择时段并提交，店员能查看登记记录", True, True),
        ("请从零实现可运行的命令行归档工具，沿用现有存档并提供启动说明", "archive.py", True, "同一条命令能够归档文件和读取原存档", False, True),
        ("只改后端的库存接口，增加单元测试", "inventory.py", False, "", False, False),
        ("改一下邮件模板的标题，邮件模板无需验收", "title.html", False, "", False, False),
        ("修改登录页面的按钮颜色，无需运行页面验收", "login.css", False, "", False, False),
    ]
    for prompt, name, confirm_plan, summary, required, staged in cases:
        new_task(page)
        page.evaluate("spec=>{fixture.routeCase=spec;fixture.toolReceipts={};}", {"file":name, "summary":summary})
        before = page.evaluate("[fixture.auditCalls.length,fixture.integrations.length,fixture.writes.length]")
        submit(page, prompt)
        if confirm_plan:
            page.get_by_role("button", name="确认需求并开始", exact=True).click(timeout=6000)
        expect(page.locator("#qy-feed")).to_contain_text("本次用例执行完毕。", timeout=10000)
        settle(page)
        after = page.evaluate("[fixture.auditCalls.length,fixture.integrations.length,fixture.writes.length]")
        assert after == [before[0] + int(required), before[1] + 1, before[2] + 1], (prompt, before, after)
        assert page.evaluate("fixture.writes.at(-1).path") == name
        assert page.evaluate("fixture.promptedForAudit") is required, prompt
        instruction=page.evaluate("fixture.deliveryInstruction")
        assert ("最小端到端业务动作" in instruction) is staged, prompt
        if staged:
            assert all(item in instruction for item in ("真实入口", "既有数据", "文件确实存在", "启动说明", "再扩展功能", "用户指定的交付顺序")), prompt
        assert ("运行页面的验收仍待通过" in receipt(page, "route-merge").get("error", "")) is required, prompt
        if required:
            assert receipt(page, "route-audit")["passed"] is True

    for existing in (True, False):
        new_task(page)
        files = {"index.html": '<script src="./booking.js"></script>'} if existing else {}
        page.evaluate("files=>{fixture.routeCase=null;fixture.core={files};fixture.toolReceipts={}}", files)
        submit(page, "请把现有窑位预约台补成可交付的离线网页，先从真实入口走通一次新增预约、刷新后保留且不能超订，再补好界面与启动文档，自己实际验证。")
        start = page.get_by_role("button", name="确认需求并开始", exact=True)
        done = page.get_by_text("离线入口回归结束。", exact=True)
        expect(start.or_(done).first).to_be_visible(timeout=25000)
        if start.is_visible():
            start.click()
        expect(done).to_be_visible(timeout=25000)
        settle(page)
        if existing:
            assert "booking.js" in page.evaluate("fixture.core.first")
        else:
            assert receipt(page, "entry")["entryCheck"]["missing"] == ["booking.js"]
        assert "booking.js" in page.evaluate("fixture.toolReceipts.premature")
        assert page.evaluate("fixture.writes.filter(w=>w.text==='p { margin: 2rem }').length") == 0
        assert page.evaluate("fixture.core.files['style.css']") == 'p { margin: 1rem }'
        retry_keys = page.evaluate("fixture.core.retryKeys")
        assert len(retry_keys) == 2 and retry_keys[0] and retry_keys[0] == retry_keys[1], retry_keys
        for name in ("layout", "focus", "constant"):
            result = receipt(page, name)
            assert result["passed"] is False and result["coreActionVerified"] is False, result
        assert receipt(page, "changed")["passed"] is True
        assert receipt(page, "changed")["coreActionVerified"] is True
    # The first HTML written is an auxiliary page, even when its name has no "temporary" marker.
    priority_cases = [
        ("制作可离线双击使用的登记网页，用户打开 portal/start.html，先交付能新增记录的入口并实际验收，再完善布局和使用文档。",
         {"preview.html": "<p>Preview</p>"}, "portal/start.html", "absent", "user"),
        ("交付可离线使用的登记网页，先让用户在真实入口录入一条记录，再验证结果。",
         {}, "index.html", "absent", "default"),
        ("完善现有离线登记网页，先交付用户可录入记录的流程，并实际验证页面。",
         {"main-board.html": "<button>录入</button>"}, "main-board.html", "available", "existing"),
        ("完善现有离线登记网页，先交付用户可录入记录的流程，并实际验证页面。",
         {"README.md": "使用说明：双击 entry/home.htm。", "entry/home.htm": "<button>录入</button>", "example.html": "<p>样例</p>"},
         "entry/home.htm", "available", "readme"),
    ]
    for prompt, files, entry, status, source in priority_cases:
        new_task(page)
        page.evaluate("x=>{fixture.core={files:x.files,priority:{entry:x.entry}};fixture.toolReceipts={};fixture.auditCalls=[]}",
                      {"files": files, "entry": entry})
        submit(page, prompt)
        confirm = page.get_by_role("button", name="确认需求并开始", exact=True)
        done = page.get_by_text("已复核正式入口和临时诊断。", exact=True)
        expect(confirm.or_(done).first).to_be_visible(timeout=25000)
        if confirm.is_visible():
            confirm.click()
        expect(done).to_be_visible(timeout=25000)
        settle(page)
        assert entry in page.evaluate("fixture.core.first")
        for name in ("write-companion", "prepare-data"):
            check = receipt(page, name)["entryCheck"]
            assert (check["entry"], check["status"], check["source"]) == (entry, status, source), check
        skipped = receipt(page, "probe-as-delivery")
        assert skipped["notExecuted"] and not skipped["coreActionVerified"] and entry in skipped["nextAction"], skipped
        debug = receipt(page, "diagnose")
        assert debug["diagnostic"] and debug["passed"] and not debug["coreActionVerified"], debug
        assert receipt(page, "write-main")["entryCheck"]["status"] == "available"
        main = receipt(page, "verify-main")
        assert main["passed"] and main["coreActionVerified"] and main["coreEntry"] == entry, main
        if source == "user":
            assert "下一次文件改动" in page.evaluate("fixture.core.first") and "file://" in page.evaluate("fixture.core.first")
            for name in ("write-companion", "prepare-data", "write-main"):
                status = receipt(page, name)["entryCheck"]
                assert status["phase"] == "core" and "必要样式" in status["nextAction"], status
            assert main["firstCoreAudit"]["auditId"] == main["auditId"]
        assert [a["url"].split("61000/")[1] for a in page.evaluate("fixture.auditCalls")] == ["comparison.html", entry]
    print("PASS coding composer: scenario recovery, staged delivery, entry selection, isolated diagnostics and observable interaction receipts")
    page.evaluate("""() => window.dispatchEvent(new CustomEvent('qy:workbook-approval-request',{detail:{
      id:'sample-review',chat:fixture.auditCalls.at(-1).chat,title:'运行项目前端验收？',body:'核对步骤',
      replyOnly:true,hostExecution:true,presentation:{kind:'projectUiAudit',project:'fixture',
        command:'python -m http.server 45678',selectedFiles:['fixtures/schedule.csv','samples/image.png']}
    }}))""")
    approval = page.locator(".qy-approval-facts").last
    expect(approval).to_contain_text("交给页面的测试文件")
    expect(approval.get_by_text("fixtures/schedule.csv", exact=False)).to_be_visible()
    expect(approval.get_by_text("samples/image.png", exact=False)).to_be_visible()
    print("PASS coding composer: scenario recovery, offline entry repair, file approval and observable interaction receipts")


if __name__ == "__main__":
    root = Path(__file__).resolve().parents[1]
    with sync_playwright() as playwright:
        import os
        chrome = os.environ.get("QIYAO_TEST_CHROME") or str(Path(os.environ["ProgramFiles"]) / "Google/Chrome/Application/chrome.exe")
        browser = playwright.chromium.launch(executable_path=chrome)
        page = browser.new_page(viewport={"width": 1400, "height": 920})
        try:
            run(page, root / "web")
        finally:
            browser.close()
