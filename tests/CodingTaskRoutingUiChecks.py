"""Exercise coding handoff, in-chat approval and recovery from the normal composer."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


transport = NATIVE.replace("  async function dispatch(method,a) {", r"""
  async function approval(a,title,body,actionSummary,presentation){
    const id=crypto.randomUUID(),chat=a.chat;
    const accepted=await new Promise(resolve=>{
      f.gate={id,chat,request:a.requestId,resolve};
      listener({data:{event:'workbook-approval-request',id,chat,requestId:a.requestId,title,body,actionSummary,presentation,replyOnly:true}});
    });
    f.gate=null;
    listener({data:{event:'workbook-approval-resolved',id,chat}});
    return accepted;
  }
  async function dispatch(method,a) {
""", 1).replace("case 'local.status':", r"""
      case 'local.status': {
        const saved=JSON.parse(localStorage.getItem('task/'+a.chat));
        const active=!!saved && f.active===a.chat;
        return {folder:active?saved.taskRoot:'',root:active?saved.taskRoot:'C:/sandbox',mode:'review',version:active?'task':'blank',
          needsTask:!!saved&&!active,taskActive:active,...saved};
      }
      case 'local.folder':
      case 'project.taskPrepare': {
        if(method==='local.folder'&&!a.coding)throw Error('Folder picker dropped the coding profile');
        let saved=JSON.parse(localStorage.getItem('task/'+a.chat));
        if(method==='project.taskPrepare'&&(a.approval!=='chat'||!a.requestId))throw Error('Missing conversational prepare metadata');
        if(a.restoreOnly){
          (f.restoreRequests??=[]).push(a);
          if(a.path!==undefined||!saved||saved.taskCommit)throw Error('Read-only restoration must use an existing undelivered binding');
          f.active=a.chat;
          return dispatch('local.status',a);
        }
        if(method==='project.taskPrepare')(f.prepareRequests??=[]).push(a.path);
        if(f.failPrepare)throw Error('模拟答复已保存后恢复中断');
        if(method==='project.taskPrepare'&&!saved){
          if(a.path!=='C:/Projects/Repo With Spaces')throw Error('Unexpected repository path: '+a.path);
          if(!await approval(a,'创建独立编程任务？',a.path,'授权本对话使用此 Git 项目'))return {denied:true};
        }
        if(!saved||saved.taskCommit)saved={taskRoot:saved?'C:/task/two':'C:/task/one',taskMain:'C:/main',taskProject:a.path||saved?.taskProject||'C:/feature',suggestedCheck:'npm.cmd test'};
        localStorage.setItem('task/'+a.chat,JSON.stringify(saved));
        f.prepares=(f.prepares??0)+1;
        f.active=a.chat;
        return dispatch('local.status',a);
      }
      case 'local.run': {
        if(a.operation==='read'){
          if(f.active!==a.chat||a.version!=='task')throw Error('读取未使用已登记的项目工作树。');
          (f.reads??=[]).push(a.parameters.path);
          return {text:'原任务工作树的源码'};
        }
        if(f.active!==a.chat||a.version!=='task'||!a.reviewTask)throw Error('Write outside the active task');
        const saved=JSON.parse(localStorage.getItem('task/'+a.chat));
        (f.edits??=[]).push(a.parameters.path);
        if(f.holdWrite){
          f.holdWrite=false;
          await new Promise(resolve=>f.releaseWrite=resolve);
        }
        return {path:saved.taskRoot+'/task.js',name:'task.js',change:'modified'};
      }
      case 'project.read': {
        if(a.operation==='rule')return {rule:null};
        if(f.active!==a.chat||a.expectedRoot!=='C:/task/one')throw Error('Project evidence outside the authorized worktree');
        if(a.operation==='list')return {entries:[{name:'package.json'},{name:'AGENTS.md'}]};
        return {text:'{"dependencies":{"react":"1"}}'};
      }
      case 'project.taskIntegrate': {
        if(a.expectedRoot!=='C:/task/one'||f.active!==a.chat||a.version!=='task'||a.approval!=='chat'||!a.requestId)
          throw Error('Missing active task or conversational approval');
        (f.integrations??=[]).push(a.command);
        const files=['src/task.js','assets/preview.css','tests/task.js','docs/待更新的发布记录.md'];
        const body='项目\nC:/Projects/Repo With Spaces\n目标分支\n本地 main\n任务工作树\nC:/task/one\n\n合入候选上的 PowerShell 检查\n'+a.command;
        const accepted=await approval(a,'运行检查并合入本地 main？',body,'运行项目检查，检查通过后合入本地 main',
          {kind:'merge',project:'Repo With Spaces',command:a.command,files});
        if(!accepted)return {denied:true};
        (f.checks??=[]).push(a.command);
        const checkCount=Number(localStorage.getItem('qa-delivery-checks')||0)+1;
        localStorage.setItem('qa-delivery-checks',String(checkCount));
        if(checkCount===1)throw Error('测试退出码 1，任务保留。');
        const saved=JSON.parse(localStorage.getItem('task/'+a.chat));
        saved.taskCommit='abc12345def';localStorage.setItem('task/'+a.chat,JSON.stringify(saved));
        f.active='';return dispatch('local.status',a);
      }
      case 'workbook.approval.respond':
        (f.decisions??=[]).push(a);
        if(f.gate?.id!==a.id||f.gate.chat!==a.chat)return false;
        if(a.reply!==true||typeof a.allow!=='boolean')throw Error('Missing typed decision');
        f.gate.resolve(a.allow);return true;
      case 'ai.cancel':
        if(f.gate?.request===a.requestId)f.gate.resolve(false);
        return true;
      case 'stub-local-status':
""", 1).replace("case 'workspace.update':", r"""
      case 'workspace.update':
        if(f.holdIntakeSave&&a.section==='threads'&&a.value.some(t=>t.codingIntake?.phase==='analysis')){
          f.holdIntakeSave=false;
          await new Promise(resolve=>f.releaseIntakeSave=resolve);
        }
""", 1).replace("case 'ai.chat':", r"""
      case 'ai.chat': {
        f.dialogueCalls=(f.dialogueCalls??0)+1;
        const last=a.messages.at(-1),user=a.messages.findLast(m=>m.role==='user')?.content;
        if(a.messages[0].content.includes('你负责七曜编程任务的需求澄清')){
          return {text:JSON.stringify({summary:'新增路由模块',question:'',requirements:['独立路由模块'],checks:['运行测试']})};
        }
        if(f.gate&&a.requestId!==f.gate.request&&last.role==='user'&&last.content==='同意')
          return {model:'fixture',text:'这是普通模型消息。'};
        if(a.messages.some(m=>m.role==='user'&&/^(同意|通过|你看着来|我不懂，你看着来|不通过|取消)[。！!]?$/u.test(m.content)))
          throw Error('Approval reply was sent to the model');
        const tool=(id,name,args={})=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
        if(last.role==='user'){
          if(user==='读取原任务源码')return tool('restored-read','read_text_file',{path:'task.js',offset:'0'});
          if(user==='权限边界演示'){
            f.inspectedTools=a.tools.map(tool=>tool.name);
            return tool('readonly-probe','write_text_file',{path:'blocked.txt',text:'fixture'});
          }
          if(user==='试验批次暂停')return {model:'fixture',toolCalls:[
            ...tool('started','write_text_file',{path:'started.txt',text:'fixture'}).toolCalls,
            ...tool('pending','write_text_file',{path:'pending.txt',text:'fixture'}).toolCalls
          ]};
          if(user==='验证发送时机')return new Promise(resolve=>f.releaseRoute=()=>resolve({text:'先完成当前操作。'}));
          if(user==='本轮修正为青色'){
            if(a.messages.some(message=>message.content==='下一轮独立询问'))throw Error('Queued next ran as steering');
            return {text:'本轮已采用青色。'};
          }
          if(user==='下一轮独立询问'){
            if(!a.messages.some(message=>message.role==='assistant'&&message.content==='本轮已采用青色。'))throw Error('Next run skipped the completed prior turn');
            return {text:'下一轮已单独回答。'};
          }
          if(user.includes('改成仅保留代码。')){
            if(!a.messages.some(m=>m.role==='tool'&&m.tool_call_id==='edit')||
               !a.messages.some(m=>m.role==='assistant'&&m.content?.includes('Should I also update the project documentation?')))
              throw Error('The answer started a new run');
            return {model:'fixture',text:'遵照答复，只保留代码改动。'};
          }
          if(user.includes('请在执行时询问'))return tool('edit','write_text_file',{path:'task.js',text:'const a=4;'});
          if(user.includes('请在一句话里追问'))return tool('edit','write_text_file',{path:'task.js',text:'const a=6;'});
          if(user==='不更新文档'){
            if(!a.messages.some(m=>m.role==='tool'&&m.tool_call_id==='ask'&&m.content.includes('docs/README.md')))
              throw Error('The saved structured question is missing');
            return {model:'fixture',text:'已按答复跳过文档更新。'};
          }
          if(user.includes('使用结构化追问')){
            const ask=tool('ask','ask_coding_question',{question:'是否也更新项目文档？',action:'更新项目文档',scope:'docs/README.md',options:'更新文档\n不更新文档'});
            const early=tool('premature','write_text_file',{path:'forbidden.js',text:'不应执行'});
            const result={...ask,toolCalls:[...early.toolCalls,...ask.toolCalls,...tool('merge','integrate_coding_task').toolCalls]};
            if(f.holdQuestion)return new Promise(resolve=>f.releaseQuestion=()=>resolve(result));
            return result;
          }
          if(user.includes('新增路由模块')){
            if(f.active!==a.chat)return tool('prepare','prepare_coding_task',{path:'C:/Projects/Repo With Spaces'});
            return tool('edit','write_text_file',{path:'task.js',text:'const a=5;'});
          }
          if(user.includes('暂不合入本地 main'))return {model:'fixture',text:'按补充要求保留工作树改动。'};
          if(user.includes('只看'))return {model:'fixture',text:'这是已有任务的状态。'};
          if(user.includes('重试'))return tool('integrate','integrate_coding_task');
          if(user.includes('coding-extra'))return tool('bad-prepare','prepare_coding_task',{path:'C:/Projects/coding'});
          if(user.includes('Repo With Spaces'))return tool('prepare','prepare_coding_task',{path:'c:\\projects\\repo with spaces'});
          return tool('edit','write_text_file',{path:'task.js',text:'const a=2;'});
        }
        if(last.tool_call_id==='restored-read'){
          if(!last.content.includes('原任务工作树的源码'))throw Error('读取未命中原任务工作树。');
          if(f.interruptRead)throw Error('读取源码后模拟断线');
          return {text:'已读取原任务工作树的源码。'};
        }
        if(last.tool_call_id==='readonly-probe')return {text:'只读写入探测未执行。'};
        if(last.tool_call_id==='bad-prepare'){
          if(!JSON.parse(last.content).notExecuted)throw Error('A different repository path reached the host');
          return {model:'fixture',text:'请提供准确的项目路径。'};
        }
        if(last.tool_call_id==='prepare')return tool('edit','write_text_file',{path:'task.js',text:'const a=3;'});
        if(f.holdSteer && last.tool_call_id==='edit'){
          f.holdSteer=false;
          return new Promise(resolve=>f.releaseSteer=resolve);
        }
        if(f.interrupt)throw Error('模拟文件写入后中断');
        if(user.includes('请在执行时询问'))return {model:'fixture',text:'保存了路由配置。\n\nShould I also update the project documentation?'};
        if(user.includes('请在一句话里追问'))return {model:'fixture',text:'已保存路由配置。是否也更新项目文档？'};
        if(user.includes('新增路由模块'))return {model:'fixture',text:'已在原工作树完成路由模块。'};
        if(f.retryWorktreeReceipt&&last.tool_call_id==='edit')return tool('retry-edit','write_text_file',{path:'task.js',text:'const a=2;'});
        if(last.tool_call_id==='retry-edit'){
          if(JSON.parse(last.content).path!=='C:/task/two/task.js')throw Error('Missing new-worktree receipt after restart');
          return {model:'fixture',text:'已从原工作树保存的回执继续。'};
        }
        if(last.tool_call_id==='integrate'){
          const result=JSON.parse(last.content);
          if(result.denied)return tool('repeated','integrate_coding_task',{command:'npm.cmd run unwanted'});
          if(result.merged)return tool('after-merge','write_text_file',{path:'outside.js',text:'forbidden'});
        }
        if(last.tool_call_id==='repeated')return {model:'fixture',text:'这次申请已取消。'};
        if(last.tool_call_id==='after-merge'){
          if(!last.content.includes('本轮已合入本地 main'))throw Error('Post-merge write was not blocked');
          return {model:'fixture',text:'合入已完成。'};
        }
        return {model:'fixture',text:'改动已保存在任务工作树。'};
      }
      case 'stub-chat':
""", 1)


def send(page, prompt):
    page.locator("#qy-prompt").fill(prompt)
    expect(page.locator("#qy-send")).to_have_attribute("aria-label", "发送消息")
    page.locator("#qy-send").click()


def mode_menu(page):
    page.get_by_role('button',name='对话工具',exact=True).click()
    page.get_by_role('menuitem',name='编程任务方式',exact=True).click()
    return page.get_by_role('menu',name='编程任务方式',exact=True)


def select_mode(page, label):
    mode_menu(page).get_by_role('menuitemradio',name=label,exact=True).click()


def send_menu(page, label):
    page.get_by_role('button',name='发送选项',exact=True).click()
    page.get_by_role('menuitem',name=label,exact=True).click()


def reply(page, content, enter=False):
    expect(page.locator("#qy-send")).to_have_attribute("aria-label", "发送回复")
    prompt = page.locator("#qy-prompt")
    prompt.fill(content)
    if enter:
        prompt.press("Enter")
    else:
        page.locator("#qy-send").click()


with sync_playwright() as playwright:
    chrome = os.environ.get("QIYAO_TEST_CHROME") or str(Path(os.environ["ProgramFiles"]) / "Google/Chrome/Application/chrome.exe")
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={"width": 1400, "height": 920})
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    page.goto((Path(__file__).resolve().parents[1] / "web/index.html").as_uri())
    expect(page.locator("body")).to_have_attribute("data-ready", "true")
    page.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    expect(page.get_by_role("button",name="选择项目文件夹")).to_be_visible()
    expect(page.locator("#qy-access")).to_be_hidden()
    page.locator("#qy-folder").click()
    page.get_by_role("menuitem", name="打开本机文件夹…", exact=False).click()

    gate = page.get_by_role("region", name="编程任务合入")
    feed = page.locator("#qy-feed")
    approval = feed.locator('[data-coding-approval][data-state="waiting"]')
    replies = feed.locator("[data-coding-approval-reply]")
    legacy_approval = page.get_by_role("region", name="待确认的操作")
    expect(gate).to_contain_text("独立任务工作树")
    expect(gate.get_by_role("button")).to_have_count(0)
    expect(gate.get_by_role("textbox")).to_have_count(0)

    send(page, "请修改 task.js 中的数字。")
    expect(approval).to_contain_text("运行项目检查，检查通过后合入本地 main，同意吗？")
    expect(page.locator("#qy-task-access")).to_be_hidden()
    expect(page.locator("#qy-send")).to_have_attribute("aria-label", "发送回复")
    expect(page.locator("#qy-send")).to_be_disabled()
    expect(legacy_approval).to_be_hidden()
    expect(approval.get_by_role("button")).to_have_count(0)
    expect(approval.get_by_text("检查命令",exact=True)).to_be_visible()
    expect(approval.locator("code").filter(has_text="npm.cmd test")).to_have_text("npm.cmd test")
    expect(approval.get_by_text("Repo With Spaces",exact=True)).to_be_visible()
    expect(approval.locator("pre")).to_be_hidden()
    expect(approval.get_by_text("全部 4 个变更文件",exact=True)).to_be_hidden()
    approval.get_by_text("操作详情",exact=True).press("Enter")
    expect(approval.get_by_text("Git 钩子",exact=False)).to_be_visible()
    expect(approval.locator("pre")).to_be_hidden()
    approval.get_by_text("全部 4 个变更文件",exact=True).click()
    expect(approval.get_by_text("docs/待更新的发布记录.md",exact=True)).to_be_visible()
    approval.get_by_text("完整路径与原始请求",exact=True).click()
    expect(approval.locator("pre")).to_contain_text("C:/Projects/Repo With Spaces")
    expect(approval.locator("pre")).to_contain_text("C:/task/one")
    assert page.evaluate("fixture.checks===undefined")
    reply(page, "同意，但是先改用另一个检查命令。")
    expect(approval).to_contain_text("请直接回复“同意”或“取消”。")
    expect(page.locator("#qy-prompt")).to_have_value("同意，但是先改用另一个检查命令。")
    assert page.evaluate("fixture.decisions===undefined")

    page.get_by_role("button", name="新建任务").click()
    expect(approval).to_be_hidden()
    expect(page.locator("#qy-prompt")).to_have_value("")
    send(page, "同意")
    expect(feed).to_contain_text("这是普通模型消息。")
    assert page.evaluate("fixture.decisions===undefined")
    page.get_by_role("button", name="请修改 task.js 中的数字。", exact=True).click()
    expect(approval).to_be_visible()
    expect(page.locator("#qy-prompt")).to_have_value("同意，但是先改用另一个检查命令。")

    page.evaluate("""() => {
      const input=document.getElementById('qy-prompt');
      input.value='同意';input.dispatchEvent(new InputEvent('input',{bubbles:true}));
      document.getElementById('qy-send').click();
    }""")
    expect(approval).to_be_visible()
    assert page.evaluate("fixture.decisions===undefined")
    reply(page, "同意。", enter=True)
    expect(feed).to_contain_text("测试退出码 1")
    expect(replies).to_have_text(["同意。"])
    expect(gate).to_contain_text("独立任务工作树")

    send(page, "重试本地合入。")
    expect(approval).to_contain_text("检查通过后合入本地 main")
    reply(page, "不通过")
    expect(feed).to_contain_text("已取消本地合入。")
    expect(approval).to_be_hidden()
    assert page.evaluate("fixture.integrations.length===2&&fixture.checks.length===1")

    send(page, "重试本地合入，这次先停一下。")
    expect(approval).to_contain_text("检查通过后合入本地 main")
    page.get_by_role("button", name="停止回复").click()
    expect(approval).to_be_hidden()
    expect(page.locator("#qy-send")).to_have_attribute("aria-label", "继续任务")
    assert page.evaluate("fixture.integrations.length===3&&fixture.checks.length===1")

    page.evaluate("QyApp.flush()")
    page.reload()
    expect(gate).to_contain_text("下次交办时恢复任务工作树")
    expect(replies).to_have_text(["同意。", "不通过"])
    send(page, "重试本地合入。")
    expect(approval).to_contain_text("检查通过后合入本地 main")
    reply(page, "我不懂，你看着来")
    expect(feed).to_contain_text("合入已完成。")
    expect(gate).to_contain_text("已合入本地 main · abc12345")
    assert page.evaluate("fixture.edits===undefined&&fixture.checks.join()==='npm.cmd test'&&localStorage.getItem('qa-delivery-checks')==='2'")
    prepared = page.evaluate("fixture.prepares")

    send(page, "只看这项任务目前是什么状态。")
    expect(feed).to_contain_text("这是已有任务的状态。")
    expect(approval).to_be_hidden()
    assert page.evaluate("fixture.prepares") == prepared

    page.evaluate("fixture.interrupt=true")
    send(page, "请修改 task.js 中的另一个数，先不合入。")
    expect(page.locator('#qy-send')).to_have_attribute('aria-label','继续任务')
    expect(approval).to_have_count(0)
    expect(replies).to_have_text(["同意。", "不通过", "我不懂，你看着来"])
    assert page.evaluate("fixture.prepares") == prepared + 1
    assert page.evaluate("QyTaskAccess.scope(fixture.active).then(value=>value.root)") == "C:/task/two"
    page.evaluate("QyApp.flush()")
    interrupted_workspace = page.evaluate("localStorage.workspace")
    page.reload()
    page.evaluate("fixture.retryWorktreeReceipt=true")
    feed.get_by_role("button", name="继续任务").last.click()
    expect(feed).to_contain_text("已从原工作树保存的回执继续。")
    expect(feed.locator("article").last.get_by_role("button", name="审查项目变更")).to_be_visible()
    expect(approval).to_have_count(0)
    assert page.evaluate("fixture.prepares===1&&fixture.edits===undefined")
    page.wait_for_function('!QyApp.busy()')
    page.evaluate("QyApp.flush()")
    page.evaluate("""(workspace) => {
      const ws=JSON.parse(workspace);
      const owner=ws.threads.flatMap(t=>t.messages).find(m=>m.agentRun?.projectUsed&&m.content.includes('另一个数'));
      if(owner.agentRun.scope.root!=='C:/task/two')throw Error('Worktree scope missing from saved progress');
      owner.agentRun.scope.root='C:/feature';
      localStorage.workspace=JSON.stringify(ws);
    }""", interrupted_workspace)
    page.reload()
    expect(page.locator('#qy-send')).to_have_attribute('aria-label','继续任务')
    page.locator('#qy-send').click()
    expect(feed).to_contain_text("旧进度的工具回执属于原项目目录")
    page.get_by_role("button", name="放回输入框").last.click()
    expect(page.locator("#qy-prompt")).to_have_value("请修改 task.js 中的另一个数，先不合入。")

    fresh = browser.new_page(viewport={"width": 1400, "height": 920})
    fresh.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    fresh.goto((Path(__file__).resolve().parents[1] / "web/index.html").as_uri())
    expect(fresh.locator("body")).to_have_attribute("data-ready", "true")
    fresh.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    fresh_feed = fresh.locator("#qy-feed")
    send(fresh, "请修改 C:/Projects/coding-extra 下的 task.js 数字，先不合入。")
    expect(fresh_feed).to_contain_text("请提供准确的项目路径。")
    assert fresh.evaluate("!fixture.prepares")
    original = "请在 `C:/Projects/Repo With Spaces` 修改 task.js 中的数字，先不合入。"
    send(fresh, original)
    first = fresh_feed.locator('[data-coding-approval][data-state="waiting"]')
    expect(first).to_contain_text("授权本对话使用此 Git 项目，同意吗？")
    first.get_by_text("操作详情",exact=True).click()
    expect(first.locator("pre")).to_have_text("C:/Projects/Repo With Spaces")
    assert fresh.evaluate("!fixture.prepares")
    expect(fresh_feed.locator(".qy-message-user").last).to_have_text(original)
    reply(fresh, "通过")
    expect(fresh_feed).to_contain_text("改动已保存在任务工作树。")
    assert fresh.evaluate("fixture.prepares===1&&fixture.edits.join()==='task.js'")

    fresh.evaluate("fixture.holdSteer=true")
    send(fresh, "请修改 task.js 中的数字。")
    fresh.wait_for_function("typeof fixture.releaseSteer==='function'",timeout=5000)
    prompt=fresh.locator("#qy-prompt")
    prompt.fill("暂不合入本地 main。")
    prompt.press("Enter")
    fresh.evaluate("fixture.releaseSteer({model:'fixture',text:'文件已修改。'})")
    fresh.wait_for_function("!QyApp.busy() || fixture.integrations?.length",timeout=6000)
    assert not fresh.evaluate("fixture.integrations?.length")
    expect(fresh_feed).to_contain_text("按补充要求保留工作树改动。")

    fresh.get_by_role("button", name="新建任务").click()
    fresh.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    fresh.locator("#qy-folder").click()
    fresh.get_by_role("menuitem", name="打开本机文件夹…", exact=False).click()
    send(fresh, "请修改 task.js 的数字，请在执行时询问。")
    question = fresh_feed.get_by_role("region", name="等待回答")
    expect(question).to_contain_text("Should I also update the project documentation?")
    assert not fresh.evaluate("fixture.integrations?.length")
    fresh.reload()
    expect(question).to_contain_text("Should I also update the project documentation?")
    fresh.evaluate("fixture.failPrepare=true")
    expect(fresh.locator("#qy-send")).to_have_attribute("aria-label", "发送答复")
    fresh.locator("#qy-prompt").fill("改成仅保留代码。先别合入。")
    fresh.locator("#qy-send").click()
    expect(fresh_feed).to_contain_text("模拟答复已保存后恢复中断")
    fresh.reload()
    expect(fresh.locator('#qy-send')).to_have_attribute('aria-label','继续任务')
    fresh.locator('#qy-send').click()
    expect(fresh_feed).to_contain_text("遵照答复，只保留代码改动。")
    expect(question).to_have_count(0)
    expect(fresh_feed.get_by_text("改成仅保留代码。先别合入。", exact=True)).to_have_count(1)
    assert fresh.evaluate("fixture.edits===undefined&&!fixture.integrations")

    send(fresh, "请使用结构化追问，先不合入。")
    expect(question).to_contain_text("是否也更新项目文档？")
    expect(question).to_contain_text("docs/README.md")
    assert fresh.evaluate("fixture.edits===undefined&&!fixture.integrations")
    question.get_by_role("button", name="不更新文档", exact=True).click()
    expect(fresh_feed).to_contain_text("已按答复跳过文档更新。")
    expect(question).to_have_count(0)
    assert fresh.evaluate("fixture.edits===undefined&&!fixture.integrations")
    assert fresh.evaluate(r"""() => QyCodingWorkflow.terminalQuestion('已完成。\n```text\nShould I update the documentation?\n```')===null""")
    assert fresh.evaluate(r"""() => QyCodingWorkflow.terminalQuestion('最终报告里的例句：\n> Should I update the documentation?')===null""")
    assert fresh.evaluate("""() => QyCodingWorkflow.terminalQuestion('Would you like me to explain how to use the module?')===null""")
    send(fresh, "请在一句话里追问。")
    expect(question).to_contain_text("是否也更新项目文档？")
    before_cancel=fresh.evaluate("({requests:fixture.dialogueCalls,edits:fixture.edits.length})")
    fresh.locator("#qy-prompt").fill("取消任务")
    fresh.locator("#qy-send").click()
    expect(fresh_feed).to_contain_text("本次任务已取消")
    expect(question).to_have_count(0)
    assert fresh.evaluate("({requests:fixture.dialogueCalls,edits:fixture.edits.length})") == before_cancel
    assert fresh.evaluate("!fixture.integrations")
    fresh.reload()
    expect(fresh_feed).to_contain_text("本次任务已取消")
    expect(question).to_have_count(0)
    expect(fresh_feed.get_by_role("button", name="继续任务")).to_have_count(0)

    fresh.evaluate("fixture.holdQuestion=true")
    send(fresh, "请使用结构化追问。")
    fresh.wait_for_function("typeof fixture.releaseQuestion==='function'")
    fresh.locator("#qy-prompt").fill("补充要求仍应保留。")
    fresh.locator("#qy-prompt").press("Enter")
    fresh.evaluate("fixture.releaseQuestion()")
    expect(question).to_contain_text("是否也更新项目文档？")
    expect(fresh.locator("#qy-steer-queue")).to_contain_text("等待原任务继续")
    calls_before=fresh.evaluate("fixture.dialogueCalls")
    question.get_by_role("button", name="取消本次任务", exact=True).click()
    expect(question).to_have_count(0)
    expect(fresh.locator("#qy-prompt")).to_have_value("补充要求仍应保留。")
    assert fresh.evaluate("fixture.dialogueCalls") == calls_before
    assert fresh.evaluate("!fixture.edits&&!fixture.integrations")

    fresh.get_by_role("button", name="新建任务").click()
    fresh.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    preparations_before=fresh.evaluate("fixture.prepareRequests?.length || 0")
    send(fresh, "请根据 `C:/exports/orders.csv` 新增路由模块。")
    card=fresh_feed.get_by_role("region", name="需求确认")
    expect(card.get_by_role("button", name="确认需求并开始")).to_be_visible()
    expect(card).to_contain_text("对话沙箱")
    assert fresh.evaluate("fixture.prepareRequests?.length || 0") == preparations_before

    fresh.get_by_role("button", name="新建任务").click()
    fresh.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    fresh.evaluate("fixture.holdIntakeSave=true")
    send(fresh, "项目路径：`C:/Projects/Repo With Spaces`。新增路由模块。")
    fresh.wait_for_function("typeof fixture.releaseIntakeSave==='function'")
    fresh.locator('#qy-prompt').fill('停下之后再决定')
    fresh.get_by_role("button",name="停止任务").click()
    fresh.evaluate("fixture.releaseIntakeSave()")
    expect(fresh_feed).to_contain_text("这次请求已停止")
    expect(fresh.locator('#qy-prompt')).to_have_value('停下之后再决定')
    expect(fresh.locator('#qy-steer-queue')).to_be_hidden()
    expect(first).to_have_count(0)
    assert fresh.evaluate("fixture.prepareRequests?.length || 0") == preparations_before

    fresh.get_by_role("button", name="新建任务").click()
    fresh.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    send(fresh, "请在 `C:/Projects/Repo With Spaces` 新增路由模块，先不合入。")
    expect(first).to_contain_text("授权本对话使用此 Git 项目，同意吗？")
    expect(fresh_feed.get_by_role("button", name="确认需求并开始")).to_have_count(0)
    reply(fresh, "同意")
    card = fresh_feed.get_by_role("region", name="需求确认")
    expect(card).to_contain_text("Web 前端")
    expect(card).to_contain_text("AGENTS.md")
    expect(card).not_to_contain_text("对话沙箱")
    fresh.evaluate("fixture.interrupt=true")
    card.get_by_role("button", name="确认需求并开始").click()
    expect(fresh_feed).to_contain_text("模拟文件写入后中断")
    fresh.evaluate("""() => {
      const key='task/'+fixture.active;
      const binding=localStorage.getItem(key);
      localStorage.setItem('qa-saved-project-key',key);
      localStorage.setItem('qa-saved-project-binding',binding);
      localStorage.setItem(key,JSON.stringify({...JSON.parse(binding),taskRoot:'C:/task/replaced'}));
    }""")
    fresh.reload()
    fresh_feed.get_by_role("button", name="继续任务").click()
    expect(fresh_feed).to_contain_text("已确认的项目目录发生变化")
    assert fresh.evaluate("fixture.edits===undefined&&!fixture.integrations")
    fresh.evaluate("""() => {
      localStorage.setItem(localStorage.getItem('qa-saved-project-key'),localStorage.getItem('qa-saved-project-binding'));
    }""")
    fresh.reload()
    fresh_feed.get_by_role("button", name="继续任务").click()
    expect(fresh_feed).to_contain_text("已在原工作树完成路由模块。")
    assert fresh.evaluate("fixture.prepares===1&&fixture.edits===undefined&&!fixture.integrations")

    control = browser.new_page(viewport={"width": 1400, "height": 920})
    control.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    control.goto((Path(__file__).resolve().parents[1] / "web/index.html").as_uri())
    expect(control.locator("body")).to_have_attribute("data-ready","true")
    control.get_by_role("group", name="工作模式").get_by_role("button", name="编程").click()
    primary=control.locator('#qy-send')
    input_box=control.locator('#qy-prompt')
    control_feed=control.locator("#qy-feed")
    expect(control.locator('#qy-coding-intent')).to_be_hidden()
    expect(control.get_by_role('button',name='发送选项')).to_be_hidden()
    input_box.fill('草稿保留')
    expect(control.get_by_role('button',name='选择项目文件夹')).to_be_visible()
    control.locator('#qy-folder').click()
    control.get_by_role('menuitem',name='不在项目中工作').click()
    expect(input_box).to_have_value('草稿保留')
    expect(input_box).to_be_focused()
    expect(control.locator('#qy-task-access')).to_be_hidden()
    plus=control.get_by_role('button',name='对话工具',exact=True)
    control.set_viewport_size({'width':450,'height':780})
    plus.press('ArrowDown')
    entry=control.get_by_role('menuitem',name='编程任务方式',exact=True)
    entry.focus()
    entry.press('ArrowRight')
    auto=control.get_by_role('menuitemradio',name='自动判断',exact=True)
    expect(auto).to_have_attribute('aria-checked','true')
    expect(auto).to_be_focused()
    bounds=control.get_by_role('menu',name='编程任务方式').bounding_box()
    assert bounds and bounds['x']>=0 and bounds['x']+bounds['width']<=450
    auto.press('Escape')
    expect(plus).to_be_focused()
    control.set_viewport_size({'width':1400,'height':920})
    select_mode(control,"只读问答")
    expect(control.locator('#qy-coding-intent')).to_have_text('只读问答')
    send(control,"权限边界演示")
    expect(control_feed).to_contain_text("只读写入探测未执行")
    assert control.evaluate("fixture.inspectedTools.includes('read_text_file') && !fixture.inspectedTools.includes('write_text_file') && !fixture.inspectedTools.includes('integrate_coding_task') && !fixture.edits && !fixture.prepareRequests && !fixture.restoreRequests")

    select_mode(control,"自动判断")
    expect(control.locator('#qy-coding-intent')).to_be_hidden()
    send(control,"给所有旧订单补默认税率并重新写入")
    expect(control_feed.get_by_role("region", name="需求确认")).to_contain_text("确认需求与验收")
    assert control.evaluate("!fixture.prepareRequests && !fixture.edits")
    control_feed.get_by_role("button",name="结束需求确认").click()
    expect(control_feed.get_by_role("region", name="需求确认")).to_have_count(0)

    select_mode(control,"规划")
    send(control,"先核对这个普通请求。")
    expect(control_feed.get_by_role("region", name="需求确认")).to_contain_text("确认需求与验收")
    expect(mode_menu(control).get_by_role('menuitemradio',name='执行')).to_be_disabled()
    control.keyboard.press('Escape')
    assert control.evaluate("!fixture.prepareRequests && !fixture.edits")
    control_feed.get_by_role("button",name="结束需求确认").click()
    expect(control_feed.get_by_role("region", name="需求确认")).to_have_count(0)

    select_mode(control,"执行")
    send(control,"验证发送时机")
    control.wait_for_function("typeof fixture.releaseRoute==='function'")
    expect(primary).to_have_attribute('aria-label','停止任务')
    expect(primary).to_be_enabled()
    expect(input_box).to_have_value('')
    expect(control.locator('#qy-stop')).to_be_hidden()
    input_box.fill("下一轮独立询问")
    send_menu(control,"排入下一轮")
    expect(control.locator("#qy-steer-queue")).to_contain_text("等待下一轮")
    input_box.fill("本轮修正为青色")
    send_menu(control,"插入本轮")
    control.evaluate("fixture.releaseRoute()")
    expect(control_feed).to_contain_text("本轮已采用青色。")
    expect(control_feed).to_contain_text("下一轮已单独回答。")

    expect(control.locator('#qy-folder')).to_be_hidden()
    expect(control.locator('#qy-access')).to_be_hidden()
    plus.click()
    control.get_by_role('menuitem',name='工作区',exact=True).click()
    control.get_by_role('menuitem',name='项目文件夹',exact=True).click()
    control.get_by_role("menuitem", name="打开本机文件夹…", exact=False).click()
    expect(control.get_by_role("region", name="编程任务合入")).to_contain_text("独立任务工作树")
    control.evaluate("fixture.holdWrite=true")
    send(control,"试验批次暂停")
    control.wait_for_function("typeof fixture.releaseWrite==='function'")
    send_menu(control,"暂停后续写入")
    control.evaluate("fixture.releaseWrite()")
    expect(control_feed).to_contain_text("已暂停后续写入")
    assert control.evaluate("fixture.edits.join() === 'started.txt' && !fixture.integrations")
    expect(control_feed.get_by_role("button",name="继续任务")).to_be_visible()
    expect(primary).to_have_attribute('aria-label','继续任务')
    expect(primary).to_be_enabled()
    select_mode(control,'只读问答')
    primary.click()
    expect(control.locator('#qy-alert')).to_contain_text('请切换到执行方式')
    assert control.evaluate("fixture.edits.join() === 'started.txt' && !fixture.integrations")
    select_mode(control,'执行')

    send(control,"审批修正示例")
    expect(control_feed.locator('[data-coding-approval][data-state="waiting"]')).to_have_count(1)
    input_box.fill("暂不合入本地 main，先改为只提交说明。")
    control.get_by_role("button",name="取消审批并修改要求").click()
    expect(control_feed.locator('[data-coding-approval][data-state="waiting"]')).to_have_count(0)
    expect(control.locator("#qy-steer-queue")).to_contain_text("先改为只提交说明")
    assert control.evaluate("fixture.decisions.at(-1).allow===false && !fixture.checks")
    control_feed.get_by_role("button",name="继续任务").last.click()
    expect(control_feed).to_contain_text("按补充要求保留工作树改动。")
    assert control.evaluate("fixture.integrations.length===1 && !fixture.checks")
    control.reload()
    expect(control.locator("body")).to_have_attribute("data-ready","true")
    select_mode(control,"只读问答")
    control.evaluate("fixture.interruptRead=true")
    send(control,"读取原任务源码")
    expect(control_feed).to_contain_text("读取源码后模拟断线")
    assert control.evaluate("fixture.reads.join()==='task.js' && fixture.restoreRequests.length===1 && !fixture.prepareRequests && !fixture.edits")
    control.reload()
    expect(control.locator("body")).to_have_attribute("data-ready","true")
    expect(primary).to_have_attribute('aria-label','继续任务')
    primary.click()
    expect(control_feed).to_contain_text("已读取原任务工作树的源码。")
    assert control.evaluate("fixture.restoreRequests.length===1 && !fixture.prepareRequests && !fixture.edits")
    control.reload()
    expect(control.locator("body")).to_have_attribute("data-ready","true")
    select_mode(control,"规划")
    send(control,"核对原任务如何安排下一步。")
    expect(control_feed.get_by_role("region",name="需求确认")).to_contain_text("Web 前端")
    assert control.evaluate("fixture.restoreRequests.length===1 && !fixture.prepareRequests && !fixture.edits")
    browser.close()
    print("PASS typed coding approval, safe project binding, question recovery, failed-check recovery, denial, stop, next task and read-only status")
