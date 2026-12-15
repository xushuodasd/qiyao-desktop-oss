"""Exercise project delegation, parallel child tool calls, and review approval in the desktop frontend."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


transport = NATIVE.replace("  async function dispatch(method,a) {", r"""
  async function approval(a,title,body,replyOnly=false){
    const id=crypto.randomUUID(),chat=a.chat;
    const allowed=await new Promise(resolve=>{
      f.codingApproval={id,chat,resolve,replyOnly};
      listener({data:{event:'workbook-approval-request',id,chat,requestId:a.requestId,title,body,replyOnly,hostExecution:!!f.pauseCheck}});
    });
    f.codingApproval=null;
    listener({data:{event:'workbook-approval-resolved',id,chat}});
    return allowed;
  }
  async function dispatch(method,a) {
""", 1).replace("case 'ai.chat':", r"""
      case 'project.taskPrepare':
        if(a.version!=='delivered'||!a.requestId||a.path)throw Error('Incorrect selected project preparation');
        f.prepared=(f.prepared??0)+1;
        return dispatch('local.status',a);
      case 'coding.start': {
        const jobs=JSON.parse(a.jobs);
        if(a.version!=='fixture'||f.prepared!==1||!a.requestId||jobs.map(job=>job.paths.join()).join()!=='one.js,two.js')
          throw Error('Incorrect task scope or allowlist');
        f.childJobs=jobs.map((job,i)=>({id:String(i),...job}));
        f.childStates={};f.childCheckpoints={};f.childReads=0;
        return {id:'batch',jobs:f.childJobs};
      }
      case 'coding.file': {
        if(a.operation==='rule'&&a.parameters.path==='AGENTS.md')return {rule:null};
        if(a.requestId===undefined||a.run!=='batch'||a.parameters.path!==['one.js','two.js'][Number(a.job)])throw Error('Missing scoped child file operation');
        if(a.operation==='read'){
          f.childReads++;
          return {text:'worktree content',offset:a.parameters.offset};
        }
        if(a.operation==='edit'){
          f.rejectedEdit=true;
          return {notExecuted:true,error:'旧文本必须精确匹配'};
        }
        if(a.operation!=='write')throw Error('Unexpected file operation');
        (f.codingWrites??=[]).push(a);return {name:a.parameters.path};
      }
      case 'coding.check': {
        if(f.pauseCheck){
          f.pendingCheck={chat:a.chat,requestId:a.requestId};
          if(f.pauseCheck==='late')await new Promise(resolve=>f.releaseCheck=resolve);
        }
        if(!await approval(a,'运行子任务检查？',a.command))return {denied:true};
        if(f.pauseCheck)f.checkEffects=(f.checkEffects??0)+1;
        if(a.job==='0'&&a.command==='node --check one.js'){
          f.childChecks=(f.childChecks??0)+1;
          return {exitCode:0,output:'syntax good'};
        }
        if(a.job==='1'&&a.command==='node --check two.js')return {exitCode:7,output:'invalid syntax'};
        throw Error('Wrong child check');
      }
      case 'coding.checkpoint': {
        const saved=JSON.parse(a.checkpoint);
        if(!/^[a-f0-9]{64}$/.test(saved.wireTarget)||!saved.checkpoint.messages.length||a.run!=='batch')
          throw Error('Invalid durable child progress');
        if(a.checkpoint.includes('https://example.com'))throw Error('Checkpoint should keep model fingerprint only');
        const expectedReuses=saved.checkpoint.receipts.filter(item=>item.reusedChildCheck===true).length;
        if(a.reusedReceiptCount!==expectedReuses||saved.reusedReceiptCount!==expectedReuses)
          throw Error('Checkpoint should carry the exact reuse count');
        f.childCheckpoints[a.job]=a.checkpoint;return true;
      }
      case 'coding.finish': {
        const checkSummary={executionCount:1,exitCodes:[a.job==='0'?0:7],
          reusedReceiptCount:JSON.parse(f.childCheckpoints[a.job]).reusedReceiptCount};
        f.childStates[a.job]={status:a.status,report:a.report,checkSummary};
        return {status:a.status,files:[f.childJobs[Number(a.job)].paths[0]],checks:checkSummary.exitCodes,checkSummary};
      }
      case 'coding.resume': {
        if(a.run!=='batch'||a.job!=='0'||a.version!=='fixture'||f.childStates[a.job].status!=='paused')
          throw Error('Missing single-child resume scope');
        f.resuming=true;f.resumeClaim=a;
        return {id:'batch',job:f.childJobs[Number(a.job)],checkpoint:f.childCheckpoints[a.job]};
      }
      case 'coding.close': return true;
      case 'coding.review':
        if(a.path)return {path:a.path,before:'old();\n',after:'new();\n'};
        return {root:'C:/fixture',head:'123456789',jobs:['one','two'].map((name,i)=>({id:String(i),label:name,...f.childStates[i],
          ...(!f.legacyChecks&&{checkSummary:f.childStates[i].checkSummary}),
          ...(f.legacyChecks&&{checkSummary:undefined,checks:[0,1,2,3,4,5,6,7]}),
          resumable:f.childStates[i]?.status==='paused'||!!f.extraResumable,files:[{path:name+'.js',applied:!!f.codingApplied}]}))};
      case 'coding.apply': {
        if(a.approval!=='chat'||!a.requestId)throw Error('Missing conversational apply metadata');
        f.chatApply=a;
        if(!await approval(a,'应用这些子任务改动？','one.js、two.js',true))return {denied:true};
        f.codingApplied=true;
        return {applied:2};
      }
      case 'workbook.approval.respond':
        if(a.id!==f.codingApproval?.id||a.chat!==f.codingApproval?.chat)return false;
        if((a.reply===true)!==f.codingApproval.replyOnly)throw Error('Wrong approval channel');
        if(f.pauseCheck)f.pauseReply={allow:a.allow,reply:a.reply,hostExecution:a.hostExecution};
        f.codingApproval.resolve(a.allow);return true;
      case 'ai.chat': {
        const first=a.messages[0],last=a.messages.at(-1);
        const tool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
        if(first.content.startsWith('你是七曜编程子智能体')){
          if(a.tools.some(t=>t.name==='delegate_project_work'||t.name.startsWith('browser_')))throw Error('Child tool isolation missing');
          const name=a.messages.find(m=>m.role==='user')?.content.trim();
          if(name==='one'&&f.resuming){
            if(f.failModel){
              f.transportAttempts=(f.transportAttempts??0)+1;
              throw Error('远程服务返回 HTTP 503。');
            }
            if(last.tool_call_id==='after-resume'){
              if(!last.content.includes('没有重新运行'))throw Error('Reused check was presented as new');
              return {model:'fixture',text:'已从保存的进度继续。'};
            }
            if(last.role!=='tool'||!a.messages.some(m=>m.tool_call_id==='write-one'&&m.content.includes('one.js')))
              throw Error('Resume was missing the earlier file receipt');
            return tool('after-resume','run_child_check',{command:'node --check one.js'});
          }
          if(last.role==='user'){
            (f.childStarts??=[]).push(a.requestId);
            const parsed=last.content.trim();
            if(parsed==='one')return tool('one-rejected','edit_text_file',{path:'one.js',before:'wrong',after:'new();'});
            return tool('write-'+parsed,'write_text_file',{path:parsed+'.js',text:'new();'});
          }
          if(name==='one'){
            if(last.tool_call_id==='one-rejected'){
              if(!last.content.includes('旧文本必须精确匹配'))throw Error('Known failed operation lost its receipt');
              return tool('write-one','write_text_file',{path:'one.js',text:'new();'});
            }
            if(last.tool_call_id==='write-one')return tool('first-check','run_child_check',{command:'node --check one.js'});
            const index=(f.firstChildTurns??0)+1;
            f.firstChildTurns=index;
            return tool('read-'+index,'read_text_file',{path:'one.js',offset:String(Math.min(index,12))});
          }
          if(last.tool_call_id==='write-two')return tool('check-two','run_child_check',{command:'node --check two.js'});
          if(last.tool_call_id==='check-two')return tool('denied-check','run_child_check',{command:'node --check denied.js'});
          if(last.tool_call_id==='denied-check'&&!last.content.includes('未批准'))throw Error('Missing rejected check feedback');
          return {model:'fixture',text:'工作树内已写入。'};
        }
        if(first.content.startsWith('你是七曜的编程模式')){
          if(last.role==='user'){
            if(last.content.startsWith('请继续「one」子任务'))return tool('inspect-resume','inspect_coding_delivery',{});
            if(last.content.startsWith('请继续当前子任务'))return tool('ambiguous-resume','continue_coding_child',{});
            if(last.content.startsWith('请应用子任务'))return tool('chat-apply','apply_coding_child_changes',{});
            if(!a.tools.some(t=>t.name==='delegate_project_work'&&t.description.includes('自动准备独立工作树'))||
                !first.content.includes('独立工作树模式中，用户明确要求并行实现时用 delegate_project_work'))throw Error('Missing automatic delegation guidance');
            const jobs=['one','two'].map(name=>({label:name,prompt:name,paths:[name+'.js']}));
            return tool('delegate','delegate_project_work',{jobs:JSON.stringify(jobs)});
          }
          if(last.tool_call_id==='ambiguous-resume'){
            const receipt=JSON.parse(last.content);
            if(!receipt.notExecuted||!receipt.error.includes('唯一'))throw Error('Ambiguous resume must ask for a child');
            return {model:'fixture',text:'请指定要继续的子任务。'};
          }
          if(last.tool_call_id==='inspect-resume'){
            if(JSON.parse(last.content).jobs.filter(job=>job.resumable).length!==1)throw Error('Missing paused child scope');
            return tool('chat-resume','continue_coding_child',{});
          }
          if(last.tool_call_id==='chat-resume'){
            if(JSON.parse(last.content).status!=='done')throw Error('Conversational resume failed');
            return {model:'fixture',text:'已在对话中继续原子任务。'};
          }
          if(last.tool_call_id==='chat-apply'){
            if(JSON.parse(last.content).applied!==2)throw Error('Conversational child apply did not finish');
            return {model:'fixture',text:'两项子任务改动已应用。'};
          }
          if(last.tool_call_id==='delegate'){
            const result=JSON.parse(last.content);
            const checkSummary=result.jobs[0].checkSummary;
            if(result.jobs[0].checks||checkSummary.executionCount!==1||checkSummary.exitCodes[0]!==0||checkSummary.reusedReceiptCount!==0||
                result.jobs[1].checkSummary.exitCodes[0]!==7||!first.content.includes('退出码 0 表示该次检查成功'))
              throw Error('Leader did not receive labeled check facts');
          }
          return {model:'fixture',text:'子任务已返回，等待审查。'};
        }
        return {model:'fixture',text:'普通对话'};
      }
      case 'coding-ui-fixture-end':
""").replace("case 'local.status':", r"""
      case 'local.status':
        return f.prepared
          ?{folder:'C:/fixture',root:'C:/fixture',mode:'review',version:'fixture',taskActive:true,taskRoot:'C:/fixture'}
          :{folder:'',root:'C:/sandbox',mode:'review',version:'delivered',needsTask:true,taskActive:false,
             taskRoot:'C:/previous',taskCommit:'abc12345def',taskProject:'C:/repo'};
      case 'coding-ui-fixture-local-status':
""", 1)

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1300, 'height': 850}, locale='zh-CN')
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.get_by_role('group', name='工作模式').get_by_role('button', name='编程').click()
    page.locator('#qy-prompt').fill('请分派两个编码子任务并行开发。')
    page.locator('#qy-send').click()
    approval = page.get_by_role('region', name='待确认的操作')
    typed_approval = page.locator('[data-coding-approval][data-state="waiting"]')
    checks_seen = set()
    for _ in range(3):
        expect(approval).to_contain_text('运行子任务检查')
        expect(typed_approval).to_have_count(0)
        command = approval.locator('pre').inner_text()
        assert command not in checks_seen
        checks_seen.add(command)
        approval.get_by_role('button', name='取消' if command.endswith('denied.js') else '确认运行').click()
        page.wait_for_function('(recent) => !fixture.codingApproval || !document.getElementById("qy-workbook-approval").textContent.includes(recent)', arg=command)
    assert checks_seen == {'node --check one.js', 'node --check two.js', 'node --check denied.js'}
    expect(page.locator('#qy-feed article').last).to_contain_text('等待审查', timeout=20000)
    assert page.evaluate("fixture.rejectedEdit && fixture.codingWrites.length===2 && new Set(fixture.childStarts).size===2")
    assert page.evaluate("fixture.firstChildTurns > 10 && fixture.childChecks===1 && fixture.childStates[0].status==='paused'")
    summary = page.get_by_role('list', name='子任务检查摘要').first
    expect(summary).to_contain_text('one · 实际执行 1 次 · 退出码 0 · 复用回执 0 次')
    expect(summary).to_contain_text('two · 实际执行 1 次 · 退出码 7 · 复用回执 0 次')
    page.get_by_role('button', name='审查子任务改动').first.click()
    dialog = page.get_by_role('dialog', name='审查子任务改动')
    expect(dialog.get_by_role('heading', name='one · 已暂停')).to_be_visible()
    expect(dialog.locator('.qy-coding-check').first).to_have_text('实际执行 1 次 · 退出码 0 · 复用回执 0 次')
    expect(dialog.get_by_role('button', name='应用整批改动')).to_have_count(0)
    dialog.get_by_text('one.js', exact=True).click()
    expect(dialog.locator('pre')).to_contain_text('old();')
    expect(dialog.locator('pre')).to_contain_text('new();')
    page.evaluate("""() => {
        fixture.originalChildCheckpoint=fixture.childCheckpoints[0];
        const saved=JSON.parse(fixture.originalChildCheckpoint);
        fixture.childCheckpoints[0]=JSON.stringify({...saved,wireTarget:'0'.repeat(64)});
    }""")
    dialog.get_by_role('button', name='继续子任务').click()
    expect(dialog.get_by_text('请切回发起这个子任务时使用的模型，然后继续。', exact=True).first).to_be_visible()
    assert page.evaluate("fixture.childChecks===1 && fixture.codingWrites.length===2 && fixture.childStates[0].status==='paused'")
    page.evaluate("fixture.childCheckpoints[0]=fixture.originalChildCheckpoint;fixture.failModel=true")
    dialog.get_by_role('button', name='继续子任务').click()
    expect(dialog.get_by_text('模型连接暂时中断。进度已保存，可以继续子任务。', exact=True)).to_be_visible(timeout=10000)
    assert page.evaluate("fixture.transportAttempts===2 && fixture.childChecks===1 && fixture.codingWrites.length===2")
    page.evaluate("fixture.failModel=false")
    dialog.get_by_role('button', name='关闭').click()
    page.evaluate('fixture.extraResumable=true;delete fixture.resumeClaim')
    page.locator('#qy-prompt').fill('请继续当前子任务，从已保存的工作树接着做。完成后发起应用改动。')
    page.locator('#qy-send').click()
    expect(page.locator('#qy-feed article').last).to_contain_text('请指定要继续的子任务。')
    assert page.evaluate("fixture.resumeClaim===undefined")
    page.evaluate('fixture.extraResumable=false')
    page.locator('#qy-prompt').fill('请继续「one」子任务，从已保存的工作树接着做。完成后用对话工具发起应用改动，我确认后再发起合入审批。')
    page.locator('#qy-send').click()
    expect(page.locator('#qy-feed article').last).to_contain_text('已在对话中继续原子任务。', timeout=10000)
    expect(page.get_by_role('region', name='需求确认')).to_have_count(0)
    page.get_by_role('button', name='审查子任务改动').first.click()
    expect(dialog.get_by_role('heading', name='one · 已完成')).to_be_visible()
    assert page.evaluate("fixture.resumeClaim.job==='0' && fixture.childChecks===1 && fixture.codingWrites.length===2")
    expect(dialog.locator('.qy-coding-check').first).to_have_text('实际执行 1 次 · 退出码 0 · 复用回执 1 次')
    expect(summary).to_contain_text('one · 实际执行 1 次 · 退出码 0 · 复用回执 1 次')
    expect(summary).to_contain_text('two · 实际执行 1 次 · 退出码 7 · 复用回执 0 次')
    dialog.get_by_role('button', name='关闭').click()
    page.locator('#qy-prompt').fill('请应用子任务改动，先不合入。')
    page.locator('#qy-send').click()
    expect(typed_approval).to_contain_text('应用这些子任务改动')
    expect(approval).to_be_hidden()
    assert page.evaluate('!fixture.codingApplied')
    expect(page.locator('#qy-send')).to_have_attribute('aria-label', '发送回复')
    page.locator('#qy-prompt').fill('同意')
    page.locator('#qy-send').click()
    expect(page.locator('#qy-feed article').last).to_contain_text('两项子任务改动已应用。')
    assert page.evaluate('fixture.chatApply.run==="batch"&&fixture.chatApply.requestId')
    page.get_by_role('button', name='审查子任务改动').first.click()
    expect(dialog.get_by_role('button', name='回退整批改动')).to_be_visible()
    dialog.get_by_role('button', name='关闭').click()
    page.evaluate('fixture.legacyChecks=true')
    page.get_by_role('button', name='审查子任务改动').first.click()
    expect(dialog.locator('.qy-coding-check').first).to_have_text('实际执行 未记录 · 退出码 0、1、2、3、4、5、6、7 · 复用回执 未记录')
    page.reload()
    expect(summary).to_contain_text('one · 实际执行 1 次 · 退出码 0 · 复用回执 1 次')
    assert not errors, errors

    for timing in ['pending','late']:
        paused=browser.new_page(viewport={'width':1300,'height':850},locale='zh-CN')
        paused.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
        paused.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
        expect(paused.locator('body')).to_have_attribute('data-ready','true')
        paused.get_by_role('group', name='工作模式').get_by_role('button', name='编程').click()
        paused.evaluate('(timing)=>fixture.pauseCheck=timing',timing)
        paused.locator('#qy-prompt').fill('请分派两个编码子任务并行开发。')
        paused.locator('#qy-send').click()
        gate=paused.get_by_role('region',name='待确认的操作')
        if timing=='pending':
            expect(gate).to_contain_text('运行子任务检查')
        else:
            paused.wait_for_function("typeof fixture.releaseCheck==='function'")
            paused.evaluate("""() => window.dispatchEvent(new CustomEvent('qy:workbook-approval-request',{detail:{
              id:'different',chat:fixture.pendingCheck.chat,requestId:'different-request',title:'单独发起的操作',body:'明确属于另一请求。'
            }}))""")
            expect(gate).to_contain_text('单独发起的操作')
        if timing=='pending':
            paused.get_by_role('button',name='暂停后续写入').click()
        else:
            expect(paused.get_by_role('button',name='暂停后续写入')).to_be_hidden()
            paused.get_by_role('button',name='发送选项').click()
            paused.get_by_role('menuitem',name='暂停后续写入').click()
        if timing=='late':
            expect(gate).to_contain_text('单独发起的操作')
            paused.evaluate("""() => window.dispatchEvent(new CustomEvent('qy:workbook-approval-resolved',{detail:{
              id:'different',chat:fixture.pendingCheck.chat
            }}))""")
            paused.evaluate('fixture.releaseCheck()')
        expect(paused.locator('#qy-feed')).to_contain_text('已暂停后续写入')
        expect(gate).to_be_hidden()
        assert paused.evaluate("fixture.pauseReply.allow===false && fixture.pauseReply.reply===false && !fixture.pauseReply.hostExecution && !fixture.checkEffects")
        paused.close()
    browser.close()

print('PASS coding delegation, automatic progress windows, paused review, per-child continuation, deduplicated check and batch apply')
