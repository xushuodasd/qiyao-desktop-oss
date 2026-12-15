"""Exercise official model settings and recovery through the desktop WebView bridge."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


ROOT = Path(__file__).resolve().parents[1]
WEB = Path(os.environ.get("QIYAO_CHECK_WEB", ROOT / "web")).resolve()

FIXTURE = NATIVE.replace("case 'workspace.update':", r"""
      case 'workspace.update':
        if(a.section==='threads'&&f.blockThreadSave){
          f.blockThreadSave=false;
          await new Promise(resolve=>f.releaseThreadSave=resolve);
        }
""", 1).replace("case 'expert.profile':", r"""
      case 'cloud.session': return {endpoint:'https://mock.invalid',user:{id:'operator',orgId:f.space||'personal',orgName:f.space?'团队空间':'个人空间'}};
      case 'cloud.models':
        if(f.catalogOld){f.catalogOld=false;await new Promise(resolve=>f.releaseCatalog=resolve);return {models:[{id:'old',displayName:'旧空间模型',enabled:true,default:true,capabilities:['chat']}]};}
        if(f.noCatalog)throw Object.assign(Error('目录未部署'),{status:404});
        return {models:[
          {id:'shared',displayName:'同名模型',enabled:true,default:true,contextTokens:65536,maxOutputTokens:4000,capabilities:['chat','tools','web_search','image_understanding','file_parse','transcription','video_understanding','image_generation','speech'],prices:[
            {capability:'chat',unit:'input_tokens_1k',pointsMicros:1250000},{capability:'transcription',unit:'minute',pointsMicros:2000000},
            {capability:'speech',unit:'characters_1k',pointsMicros:3500000}]},
          {id:'alternate',displayName:'轻量模型',enabled:!f.alternateDisabled,capabilities:['chat'],prices:[]},
          {id:'closed',displayName:'暂停的模型',enabled:false,contextTokens:0,capabilities:['chat'],prices:[]}]};
      case 'cloud.pilot':
        f.pilotCalls=(f.pilotCalls||0)+1;
        return {status:f.invite?'invited':'active',canRequestCredit:true,wallet:f.legacy?
          {currency:'CNY',availableMicros:1700000}:{availablePoints:f.points??36.125}};
      case 'cloud.openBilling': f.opened=(f.opened||0)+1;return {opened:true};
      case 'cloud.openPilot': f.pilotTarget=a.target;return {opened:true};
      case 'ai.officialInvoke':
        if(!a.idempotencyKey||!a.requestId||a.officialModel!=='shared')throw Error('未发送官方调用必要字段');
        f.invocations=(f.invocations||[]).concat(structuredClone(a));
        if(a.capability==='file_parse')return {invocationId:'fixture-file',status:'completed',result:{pages:[{index:0,text:'合成文档第一页'}]},usage:{page:1},settlement:{pointsMicros:250000}};
        if(a.capability==='transcription')return {invocationId:'fixture-audio',status:'completed',result:{text:'这是录音转写样本'},usage:{minute:0.5},settlement:{pointsMicros:1000000}};
        if(a.capability==='video_understanding')return {invocationId:'fixture-video',status:'completed',result:{text:'合成视频中有一只风筝'},usage:{second:1}};
        if(a.capability==='speech')return {invocationId:'fixture-speech',status:'completed',result:{mediaType:'audio/wav',data:'UklGRg==',artifactId:'f'.repeat(64)+'.wav'},usage:{characters_1k:0.009,call:1}};
        localStorage.setItem('media-id', 'fixture-image');
        return {invocationId:'fixture-image',status:'running',retryAfterSeconds:60};
      case 'ai.officialStatus':
        f.polls=(f.polls||[]).concat(a.invocationId);
        if(a.invocationId!==localStorage.getItem('media-id'))throw Error('未恢复原调用编号');
        if(!localStorage.getItem('image-ready'))return {invocationId:a.invocationId,status:'running',retryAfterSeconds:60};
        return {invocationId:a.invocationId,status:'completed',result:{
          mediaType:'image/png',data:'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==',
          artifactId:'a'.repeat(64)+'.png'},usage:{image:1}};
      case 'ai.officialArtifact':
        f.artifact=a.id;return {mediaType:'image/png',data:'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg=='};
      case 'usage.read':
        if(f.usageEntries)return f.usageEntries;
        return {entries:[
          {at:new Date().toISOString(),model:'shared',points:1,usage:{prompt_tokens:125,completion_tokens:9}},
          {at:new Date(Date.now()-2*86400000).toISOString(),model:'alternate',points:0.5,usage:{prompt_tokens:20,completion_tokens:2}}
        ]};
      case 'web.search':f.toolQueries=(f.toolQueries||[]).concat(a.query);return {results:[]};
      case 'image.store':f.picture=a.dataUrl;return {id:'a'.repeat(64)};
      case 'image.load':return {url:f.picture};
      case 'expert.profile':""", 1).replace("case 'ai.chat':", r"""
      case 'ai.chat':
        if(a.officialModel && !f.hold){
          f.requests.push(structuredClone(a));
          if(!a.idempotencyKey||a.expectedBaseUrl||a.chatModel)throw Error('官方凭据路由错误');
          const query=a.messages.at(-1);
          if(f.points===0)throw Object.assign(Error('点数不足'),{code:'insufficient_balance',traceId:'trace-402',status:402});
          if(query.content==='工具验收'&&f.transient!==false){
            f.transient=false;throw Object.assign(Error('请重试'),{code:'service_unavailable',status:503});
          }
          if(query.content==='工具验收')return {text:'',toolCalls:[{id:'local-search',function:{name:'web_search',arguments:'{"query":"公开演示","kind":"web"}'}}]};
          if(query.role==='tool')return {text:'本机工具结果已回填。',usage:{prompt_tokens:125,completion_tokens:9,total_tokens:134},settlement:{pointsMicros:1000000,usageUnits:{input_tokens_1k:0.125}}};
          if(a.capability==='web_search')return {text:'已查询公开资料。',sources:[{title:'验证来源',url:'https://example.com/'},{title:'丢弃无效链接',url:'file:///C:/test.txt'}]};
          if(Array.isArray(query.content))return {text:'画面是红色合成截图。'};
          if(a.stream)listener({data:{event:'ai-delta',requestId:a.requestId,text:'官方'}});
          return {text:'官方回复 '+a.officialModel};
        }
""", 1).replace("error:e.message", "error:e.message,code:e.code,traceId:e.traceId,status:e.status,retryAfterSeconds:e.retryAfterSeconds", 1)


def run(page):
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.add_init_script(FIXTURE)
    page.goto((WEB / "index.html").as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    rail = page.locator("#qy-rail")
    settings = page.locator("#qy-settings")

    def open_models():
        rail.get_by_role("button", name="设置", exact=True).click()
        settings.get_by_role("button", name="模型", exact=True).click()

    def close_models():
        settings.get_by_role("button", name="关闭设置").click()

    def open_usage():
        rail.get_by_role("button", name="设置", exact=True).click()
        settings.get_by_role("button", name="用量与账单", exact=True).click()

    def send(text):
        if text is not None:
            page.locator("#qy-prompt").fill(text)
        page.locator("#qy-send").click()

    def assistant():
        return page.locator("#qy-feed article").last

    def action(name, file=None):
        page.get_by_role("button", name="对话工具").click()
        page.get_by_role("menuitem", name="官方模型能力").click()
        control = page.get_by_role("menuitem", name=name, exact=True)
        if file is None:
            control.click()
        else:
            with page.expect_file_chooser() as chooser:
                control.click()
            chooser.value.set_files(file)

    open_models()
    official = settings.get_by_role("tab", name="官方模型")
    official.click()
    expect(settings.get_by_text("个人空间")).to_be_visible()
    expect(settings.locator(".qs-qiyao-points")).to_contain_text("36.125")
    model = settings.get_by_role("article").filter(has=page.get_by_role("heading", name="同名模型", exact=True))
    expect(model.get_by_text("上下文窗口 65,536 Token", exact=True)).to_be_visible()
    expect(settings.get_by_text("上下文窗口", exact=False)).to_have_count(1)
    expect(settings.get_by_text("每 1,000 输入 Token", exact=False)).to_be_visible()
    expect(settings.get_by_text("每 分钟", exact=False)).to_be_visible()
    expect(settings.get_by_text("每 1,000 字符", exact=False)).to_be_visible()
    expect(settings.get_by_text("全局默认", exact=True)).to_be_visible()
    expect(settings.get_by_role("button", name="设为默认 暂停的模型")).to_be_disabled()
    settings.get_by_role("button", name="查看用量账单").click()
    assert page.evaluate("fixture.opened") == 1

    page.set_viewport_size({"width": 375, "height": 760})
    expect(settings.get_by_role("button", name="设为默认 轻量模型")).to_be_visible()
    assert page.locator("#qs-model-official").evaluate("e=>e.scrollWidth<=e.clientWidth+1")
    official.press("ArrowRight")
    expect(settings.get_by_role("tab", name="自定义模型")).to_be_focused()
    settings.get_by_role("button", name="＋ 添加模型").click()
    settings.get_by_label("提供商名称").fill("本机自定义")
    settings.get_by_label("服务根地址").fill("http://localhost:3940/v1")
    settings.get_by_label("手动添加模型 ID").fill("shared")
    settings.get_by_role("button", name="加入", exact=True).click()
    settings.get_by_label("显示名称 · 1").fill("同名模型")
    settings.get_by_role("button", name="保存", exact=True).click()
    expect(settings.get_by_text("本机自定义", exact=True)).to_be_visible()
    close_models()
    page.set_viewport_size({"width": 1180, "height": 820})

    send("工具验收")
    expect(assistant()).to_contain_text("本机工具结果已回填。")
    expect(assistant()).to_contain_text("消耗 1 七曜点数")
    expect(assistant()).to_contain_text("125 输入 Token · 9 输出 Token")
    calls = page.evaluate("fixture.requests")
    assert [call["officialModel"] for call in calls] == ["shared", "shared", "shared"]
    assert calls[0]["idempotencyKey"] == calls[1]["idempotencyKey"] != calls[2]["idempotencyKey"]
    assert calls[-1]["messages"][-1]["tool_call_id"] == "local-search"
    assert page.evaluate("fixture.toolQueries") == ["公开演示"]

    open_usage()
    expect(settings.get_by_role("heading", name="用量与账单")).to_be_visible()
    expect(settings.get_by_text("个人空间", exact=True)).to_be_visible()
    expect(settings.get_by_text("合计 1.5 点 · 2 次调用", exact=True)).to_be_visible()
    expect(settings.get_by_text("同名模型", exact=True)).to_be_visible()
    budget_input = settings.get_by_label("月预算（七曜点数）")
    threshold_input = settings.get_by_label("低余额提醒阈值（七曜点数）")
    expect(budget_input).to_be_visible()
    expect(threshold_input).to_have_value("1")
    budget_input.fill("20")
    threshold_input.fill("2")
    settings.get_by_role("button", name="保存", exact=True).click()
    page.wait_for_function("JSON.parse(localStorage.getItem('workspace')).settings.usage?.budget===20")
    assert page.evaluate("JSON.parse(localStorage.getItem('workspace')).settings.usage.lowBalance") == 2
    settings.get_by_role("button", name="近 7 天", exact=True).click()
    expect(settings.get_by_role("button", name="近 7 天", exact=True)).to_have_attribute("aria-pressed", "true")
    settings.get_by_role("button", name="全部", exact=True).click()
    expect(settings.get_by_role("button", name="全部", exact=True)).to_have_attribute("aria-pressed", "true")
    opened = page.evaluate("fixture.opened")
    settings.get_by_role("button", name="打开网页账单").click()
    page.wait_for_function(f"fixture.opened==={opened + 1}")
    close_models()

    page.keyboard.press("Control+n")
    page.locator("#qy-model-switch").click()
    page.get_by_role("option", name="轻量模型").click()
    send("另一个会话")
    expect(assistant()).to_contain_text("官方回复 alternate")
    page.evaluate("async()=>{fixture.alternateDisabled=true;await QyOfficialModels.refresh();}")
    rail.get_by_role("button", name="工具验收", exact=True).click()
    page.evaluate("QyApp.flush()")
    page.evaluate("fixture.blockThreadSave=true")
    send("保存期间切换会话")
    page.wait_for_function("typeof fixture.releaseThreadSave==='function'")
    rail.get_by_role("button", name="另一个会话", exact=True).click()
    page.evaluate("fixture.releaseThreadSave()")
    page.wait_for_function("fixture.requests.at(-1).messages.at(-1).content==='保存期间切换会话'")
    assert page.evaluate("fixture.requests.at(-1).officialModel") == "shared"
    rail.get_by_role("button", name="工具验收", exact=True).click()
    expect(assistant()).to_contain_text("官方回复 shared")

    page.evaluate("fixture.points=0")
    send("保留低余额输入")
    expect(assistant()).to_contain_text("七曜点数不足")
    expect(assistant()).to_contain_text("trace-402")
    expect(assistant().get_by_role("button", name="查看额度", exact=True)).to_be_visible()
    open_usage()
    expect(settings.get_by_text("点数已用完", exact=True)).to_be_visible()
    close_models()
    assert page.evaluate("fixture.requests.every(call => call.officialModel)")
    assistant().get_by_role("button", name="切换模型", exact=True).click()
    popup = page.get_by_role("listbox", name="选择模型")
    popup.get_by_role("group", name="本机自定义").get_by_role("option", name="同名模型").click()
    expect(page.locator("#qy-model-name")).to_have_text("同名模型")
    expect(page.locator("#qy-model-switch")).not_to_contain_text("供应商账号计费")
    assistant().get_by_role("button", name="放回输入框").click()
    expect(page.locator("#qy-prompt")).to_have_value("保留低余额输入")
    send(None)
    expect(assistant()).to_contain_text("界面回归回复")
    assert not page.evaluate("fixture.requests.at(-1).officialModel")
    assert page.evaluate("fixture.points") == 0

    page.evaluate("fixture.points=26")
    page.keyboard.press("Control+n")
    expect(page.locator("#qy-model-name")).to_have_text("同名模型")
    expect(page.locator("#qy-model-switch")).not_to_contain_text("七曜点数")
    send("新会话使用官方全局默认")
    expect(assistant()).to_contain_text("官方回复 shared")
    action("联网搜索")
    send("查合成公开来源")
    expect(assistant()).to_contain_text("已查询公开资料")
    assistant().get_by_text("网页来源").click()
    expect(assistant().get_by_role("button", name="验证来源")).to_be_visible()
    expect(assistant().get_by_text("丢弃无效链接")).to_have_count(0)

    page.evaluate("""async () => {
      const canvas=document.createElement('canvas');canvas.width=4;canvas.height=4;
      const ctx=canvas.getContext('2d');ctx.fillStyle='red';ctx.fillRect(0,0,4,4);
      const blob=await new Promise(resolve=>canvas.toBlob(resolve));
      const files=new DataTransfer();files.items.add(new File([blob],'synthetic.png',{type:'image/png'}));
      document.querySelector('#qy-prompt').dispatchEvent(new ClipboardEvent('paste',{clipboardData:files,bubbles:true}));
    }""")
    expect(page.locator("#qy-refs").get_by_role("button",name="查看图片 synthetic.png")).to_be_visible()
    send("描述截图")
    expect(assistant()).to_contain_text("画面是红色合成截图")
    for name, filename, mime, data, output in [
        ("解析文件","fixture.pdf","application/pdf",b"%PDF-1.7","合成文档第一页"),
        ("转写录音","fixture.wav","audio/wav",b"RIFF\0\0\0\0WAVE","这是录音转写样本"),
        ("理解视频","fixture.mp4","video/mp4",b"\0\0\0\x14ftypisom","合成视频中有一只风筝")
    ]:
        action(name,{"name":filename,"mimeType":mime,"buffer":data})
        send(None)
        expect(assistant()).to_contain_text(output)
        args=page.evaluate("fixture.invocations.at(-1)")
        assert args["input"]["attachment"]["name"]==filename
        assert not args["input"]["attachment"].get("path")

    filename = "文" * 30 + "😀" * 4 + ".pdf"
    action("解析文件", {"name":filename,"mimeType":"application/pdf","buffer":b"%PDF-1.7"})
    send(None)
    expect(assistant()).to_contain_text("合成文档第一页")
    expect(page.locator("#qy-feed").get_by_text(filename, exact=True)).to_be_visible()
    outgoing = page.evaluate("fixture.invocations.at(-1).input.attachment.name")
    assert outgoing == "文" * 30 + "😀.pdf" and len(outgoing.encode("utf-8")) == 98
    sanitized = page.evaluate(r"""async()=> {
      const file=new File(['%PDF-1.7'],'C:\\private/report\r\n".pdf',{type:'application/pdf'});
      return (await QyOfficialMedia.attachment(file,'file_parse')).name;
    }""")
    assert sanitized == "report___.pdf"

    action("合成语音")
    send("合成语音核对")
    expect(assistant().locator("audio[controls]")).to_be_visible()
    expect(assistant()).to_contain_text("9 字符 · 1 次")
    expect(assistant().get_by_role("button",name="保存结果")).to_be_visible()
    action("生成图片")
    send("生成合成测试图片")
    expect(assistant()).to_contain_text("生成图片进行中")
    assert not page.evaluate("fixture.polls")
    page.evaluate("QyApp.flush()")
    page.evaluate("localStorage.setItem('image-ready','yes')")
    page.reload()
    expect(page.locator("body")).to_have_attribute("data-ready","true")
    expect(assistant().locator("img")).to_be_visible()
    assert page.evaluate("fixture.polls") == ["fixture-image"]
    assert not page.evaluate("fixture.invocations")
    assert not page.evaluate("JSON.stringify(JSON.parse(localStorage.getItem('workspace'))).includes('iVBORw0')")

    page.evaluate("QyApp.flush()")
    page.reload()
    expect(page.locator("body")).to_have_attribute("data-ready","true")
    assistant().get_by_role("button", name="加载结果").click()
    expect(assistant().get_by_role("button", name="保存结果")).to_be_visible()
    assert page.evaluate("fixture.artifact") == "a"*64 + ".png"

    page.evaluate("async()=>{fixture.catalogOld=true;void QyOfficialModels.refresh()}")
    page.wait_for_function("typeof fixture.releaseCatalog==='function'")
    page.evaluate("async()=>{fixture.space='team';fixture.points=8;await QyOfficialModels.refresh();fixture.releaseCatalog();}")
    open_models()
    settings.get_by_role("tab",name="官方模型").click()
    expect(settings.get_by_text("团队空间")).to_be_visible()
    expect(settings.locator(".qs-qiyao-points")).to_contain_text("8 七曜点数")
    expect(settings.get_by_text("旧空间模型")).to_have_count(0)
    page.evaluate("async()=>{fixture.invite=true;fixture.noCatalog=true;await QyOfficialModels.refresh();}")
    settings.get_by_role("button",name="兑换邀请码").click()
    assert page.evaluate("fixture.pilotTarget") == "redeem"
    expect(settings.get_by_role("button",name="重试目录")).to_be_visible()
    settings.get_by_role("tab",name="自定义模型").click()
    expect(settings.get_by_text("本机自定义",exact=True)).to_be_visible()
    close_models()
    workflow = page.evaluate("""async () => {
      await QyWorkflowDlc.load();
      const config = await qy.call('config.get'), provider = config.modelProviders[0];
      const node=(id,type,props={})=>({id,data:{type,...props}});
      const graph={nodes:[node('start','start'),node('llm','llm'),node('reply','answer',{answer:'{{#llm.text#}}'})],
        edges:[{source:'start',target:'llm',sourceHandle:'source'},{source:'llm',target:'reply',sourceHandle:'source'}]};
      const before=fixture.requests.length;
      const unavailable=await runStudioEmployee({graph},'检查未固定模型');
      const after=fixture.requests.length;
      graph.nodes[1].data.model={name:'shared',provider_id:provider.id};
      const fixed=await runStudioEmployee({graph},'检查旧固定模型');
      return {unavailable,fixed,before,after,request:fixture.requests.at(-1)};
    }""")
    assert workflow["unavailable"]["blocked"] and "官方默认模型不可用" in workflow["unavailable"]["text"]
    assert workflow["before"] == workflow["after"]
    assert not workflow["fixed"]["blocked"] and workflow["request"]["workflowModel"]["modelId"] == "shared"
    page.evaluate("async()=>{fixture.legacy=true;await QyOfficialModels.refresh({catalog:false});}")
    open_models()
    expect(settings.locator(".qs-qiyao-points")).to_have_text("当前空间点数未知")
    settings.get_by_role("button", name="查看用量账单").click()
    assert page.evaluate("fixture.opened") == 1
    assert not errors, errors


def queued_official_checks(page):
    page.add_init_script("""localStorage.workspace ||= JSON.stringify({
      threads:[],documents:[],studio:{},settings:{defaultModel:{source:'official',id:'alternate'}}
    });"""+FIXTURE)
    page.goto((WEB / "index.html").as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")

    prompt=page.locator("#qy-prompt")

    def submit(text):
        prompt.fill(text)
        prompt.press("Enter")

    page.evaluate("fixture.hold=true")
    submit("官方单次回复")
    page.wait_for_function("fixture.requests.length===1 && QyApp.busy()")
    assert page.evaluate("fixture.requests[0].officialModel") == "alternate"
    submit("先排队的补充")
    submit("后排队的补充")
    prompt.fill("未提交的独立草稿")
    page.locator("#qy-new").click()
    prompt.fill("另一个对话的草稿")
    page.evaluate("fixture.release({text:'原回复'})")

    page.wait_for_function("fixture.requests.length===3",timeout=6000)
    assert page.evaluate("fixture.requests.map(r=>r.messages.at(-1).content)") == [
        "官方单次回复", "先排队的补充", "后排队的补充"
    ]
    assert page.evaluate("fixture.requests.every(r=>r.officialModel==='alternate')")
    expect(prompt).to_have_value("另一个对话的草稿")
    page.locator(".nv-thread").filter(has_text="官方单次回复").click()
    expect(page.locator("#qy-feed").get_by_text("后排队的补充",exact=True)).to_be_visible()
    expect(prompt).to_have_value("未提交的独立草稿")


def mixed_queue_checks(page):
    page.add_init_script(FIXTURE)
    page.goto((WEB / "index.html").as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")

    prompt=page.locator("#qy-prompt")

    def submit(text):
        prompt.fill(text)
        prompt.press("Enter")

    page.get_by_role("button",name="对话工具").click()
    page.get_by_role("menuitem",name="官方模型能力").click()
    page.get_by_role("menuitem",name="联网搜索",exact=True).click()
    page.evaluate("fixture.hold=true")
    submit("单次联网查询")
    page.wait_for_function("fixture.requests.length===1 && QyApp.busy()")
    assert page.evaluate("fixture.requests[0].capability") == "web_search"
    submit("队列第一项")
    submit("队列第二项")
    page.evaluate("fixture.release({text:'联网查询结果'});fixture.hold=true")
    page.wait_for_function("fixture.requests.length===2 && QyApp.busy()")
    assert page.evaluate("fixture.requests[1].piTurn") is True
    submit("后来补充的第三项")
    page.evaluate("fixture.release({text:'第一项结果'})")
    page.wait_for_function("fixture.requests.length===4 && !QyApp.busy()")
    assert page.evaluate("fixture.requests.map(r=>r.messages.at(-1).content)") == [
        "单次联网查询", "队列第一项", "队列第二项", "后来补充的第三项"
    ]


if __name__ == "__main__":
    with sync_playwright() as playwright:
        executable = os.environ.get("QIYAO_TEST_CHROME")
        if not executable:
            for name, subpath in [
                ("ProgramFiles", "Google/Chrome/Application/chrome.exe"),
                ("ProgramFiles(x86)", "Microsoft/Edge/Application/msedge.exe"),
            ]:
                found = Path(os.environ.get(name, "")) / subpath
                if found.is_file():
                    executable = str(found)
                    break
        browser = playwright.chromium.launch(executable_path=executable, headless=True)
        try:
            run(browser.new_page(viewport={"width":1180,"height":820},locale="zh-CN"))
            queued_official_checks(browser.new_page(viewport={"width":1180,"height":820},locale="zh-CN"))
            mixed_queue_checks(browser.new_page(viewport={"width":1180,"height":820},locale="zh-CN"))
        finally:
            browser.close()
    print("PASS official settings, per-thread models, streamed tools, balance, media recovery and legacy wallet")
