"""Exercise the coding chat journal, its right-side panel, and read-only child delegation."""
import os
import sys
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


BRANCH = 'qiyao/task-27cbf3e8f2454945a04591cc770e1028-extra-long-checkout'
transport = NATIVE.replace("case 'local.status':", r"""
      case 'local.status':
        return {folder:f.scopeRoot||'C:/fixture',root:f.scopeRoot||'C:/fixture',mode:'review',version:'fixture'};
      case 'local.run': {
        f.reviewTask=a.reviewTask;
        if(a.operation!=='write'||!a.reviewTask||a.parameters.path!=='task.js')throw Error('Write not attributed to the task');
        return {path:'C:/fixture/task.js',name:'task.js',change:'modified'};
      }
      case 'project.read':
        if(a.operation==='rule')return {rule:null};
        if(a.operation!=='read'||a.expectedRoot!=='C:/fixture'||a.version!=='fixture'||a.parameters.path!=='task.js')throw Error('Unsafe child scope');
        (f.readOnlyRequests??=[]).push(a);
        return {path:'C:/fixture/task.js',text:'const value = 2;',next:null};
      case 'project.attach':
        if(a.path!==f.reviewRoot)throw Error('Expected the exact task directory');
        f.scopeRoot=a.path;return {folder:a.path,root:a.path,mode:'review',version:'fixture',
          taskRoot:f.taskProject?a.path:null,taskProject:f.taskProject};
      case 'project.review': {
        const task=f.reviewTask||ws.threads.flatMap(t=>t.messages).find(m=>m.projectTask)?.projectTask;
        if(a.task!==task)throw Error('Unknown review task');
        if(a.path)return {path:a.path,before:'const value = 1;\n',after:'const value = 2;\n',binary:false};
        return {root:f.reviewRoot||'C:/fixture',pending:false,incomplete:false,files:[{path:'task.js',status:'modified',restored:!!f.reverted}]};
      }
      case 'project.revert':
        if(a.path!=='task.js'||a.task!==f.reviewTask||a.version!=='fixture')throw Error('Wrong single-file rollback');
        f.reverted=true;return {restored:1};
      case 'project.git': {
        const branch=f.detached?'':window.fixtureBranch;
        const files=f.committed?[]:[{path:'task.js',index:f.staged?'M':' ',worktree:f.staged?' ':'M'},
          ...Array.from({length:f.extraChangedFiles||0},(_,i)=>({path:'web/fixture-'+i+'.js',index:' ',worktree:'M'}))];
        return {available:true,root:'C:/fixture',branch,head:'a1b2c3d',total:files.length,staged:f.staged?1:0,files,
          worktrees:[{path:'C:/primary/fixture-repo',branch:'main'},
            {path:'c:\\fixture',branch,head:'a1b2c3d'},{path:'C:/another/historical-checkout',branch:'feat/settings'}]};
      }
      case 'project.gitDiff': return {diff:'@@\n-const value = 1;\n+const value = 2;',truncated:false};
      case 'project.gitIndex':
        if(a.path!=='task.js'||!['stage','unstage'].includes(a.action)||a.expectedRoot!=='C:/fixture')throw Error('Wrong staging selection');
        f.staged=a.action==='stage';return {done:true};
      case 'project.gitCommit':
        if(!f.staged||a.message!=='Fixture staged change'||a.expectedRoot!=='C:/fixture')throw Error('Wrong commit');
        f.committed=true;f.staged=false;return {commit:'e87654321'};
      case 'project.worktree':
        if(a.path!==''||!a.newChat||a.expectedRoot!=='C:/fixture')throw Error('Wrong worktree');
        f.newWorktree=a.newChat;return {root:'C:\\fixture-worktrees\\task-two',chat:a.newChat};
      case 'project-panel-unhandled-local':
""", 1)
transport = transport.replace("case 'ai.chat':", r"""
      case 'ai.chat': {
        const last=a.messages.at(-1),first=a.messages[0].content;
        const tool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
        if(first.startsWith('你是七曜编程模式的独立只读子智能体')){
          const names=a.tools?.map(tool=>tool.name).sort();
          if(names&&names.join(',')!=='find_files,list_files,project_diagnostics,read_project_lines,read_text_file,search_project_text')throw Error('Child received non-read-only tools');
          if(last.role==='user')return tool('child-read','read_text_file',{path:'task.js',offset:'0'});
          return {model:'fixture',text:'只读结果：task.js 中的数值是 2。'};
        }
        if(first.startsWith('你是七曜的编程模式')){
          if(last.role==='user'&&last.content.includes('修改'))return tool('tracked-write','write_text_file',{path:'task.js',text:'const value = 2;'});
          if(last.tool_call_id==='tracked-write')return {model:'fixture',text:'项目文件已修改。'};
          if(last.role==='user'&&last.content.includes('只读'))return tool('read-only','delegate_project_review',
            {tasks:JSON.stringify([{role:'review',task:'核对数值'}])});
          if(last.tool_call_id==='read-only')return {model:'fixture',text:'已检查，只读报告完成。'};
        }
        throw Error('Unexpected model request');
      }
      case 'project-panel-unhandled-ai':
""", 1)


with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1400, 'height': 920}, locale='zh-CN')
    page.add_init_script(f"window.fixtureBranch={BRANCH!r};" +
        "localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" +
        transport + """Object.defineProperty(navigator,'clipboard',{value:{async writeText(value){
          if(fixture.clipboardDenied)throw Error('Clipboard is unavailable');fixture.copiedBranch=value;
        }}});""")
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    web = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else Path(__file__).resolve().parents[1] / 'web'
    page.goto((web / 'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    summary_button = page.get_by_role('button', name='查看改动', exact=True)
    expect(summary_button).to_have_count(0)
    page.get_by_role('group', name='工作模式').get_by_role('button', name='编程').click()
    expect(summary_button).to_have_text('')
    expect(summary_button.locator('svg')).to_have_count(1)
    page.locator('#qy-prompt').fill('请修改 task.js 中的数值。')
    page.locator('#qy-send').click()
    page.get_by_role('button', name='审查项目变更').click()
    panel = page.get_by_role('region', name='右侧预览')
    expect(panel.get_by_role('heading', name='fixture', exact=True)).to_be_visible()
    directory = panel.get_by_text('C:/fixture', exact=True)
    expect(directory).to_be_hidden()
    disclosure = panel.get_by_text('项目目录', exact=True)
    disclosure.press('Enter')
    expect(directory).to_be_visible()
    assert directory.evaluate("element => getComputedStyle(element).userSelect === 'text'")
    disclosure.press('Enter')
    expect(directory).to_be_hidden()
    expect(panel.get_by_role('button', name='task.js')).to_be_visible()
    expect(panel.locator('.qpr-lines')).to_contain_text('const value = 1;')
    expect(panel.locator('.qpr-lines')).to_contain_text('const value = 2;')
    expect(panel.get_by_role('status').filter(has_text='新增 1 行 · 删除 1 行')).to_be_visible()
    panel.get_by_role('button', name='回退此文件').click()
    expect(panel.get_by_text('已恢复到任务修改前', exact=False)).to_be_visible()
    assert page.evaluate('fixture.reverted')

    page.locator('#qy-prompt').fill('请用只读子任务核对 task.js。')
    page.locator('#qy-send').click()
    reply = page.locator('#qy-feed article').last
    expect(reply).to_contain_text('已检查，只读报告完成。')
    reply.locator('.qy-activity > summary').click()
    reply.locator('.qy-activity-step > summary[aria-label$="查看只读子任务结果"]').click()
    expect(reply.get_by_text('只读结果：task.js 中的数值是 2。')).to_be_visible()
    assert page.evaluate('fixture.readOnlyRequests.length===1')

    legacy_worktree = 'C:/repos/backend-deadbeef.qiyao-worktrees/task-' + 'c' * 32
    page.evaluate("(path) => { fixture.reviewRoot=path; }", legacy_worktree)
    page.get_by_role('button', name='审查项目变更').click()
    expect(panel.get_by_role('heading', name='backend-deadbeef', exact=True)).to_be_visible()

    worktree = 'C:/custom/suite-repo-a0b1c2d3.qiyao-worktrees/task-' + 'c' * 32
    page.evaluate("(path) => { fixture.reviewRoot=path; fixture.reverted=false; }", worktree)
    page.locator('#qy-layout').evaluate("element => element.style.setProperty('--qp-width', '320px')")
    page.get_by_role('button', name='审查项目变更').click()
    expect(panel.get_by_role('heading', name='suite-repo-a0b1c2d3', exact=True)).to_be_visible()
    task_directory = panel.get_by_text(worktree, exact=True)
    expect(task_directory).to_be_hidden()
    expect(panel.get_by_role('button', name='回退此文件')).to_be_disabled()
    panel.get_by_text('工作树目录', exact=True).click()
    expect(task_directory).to_be_visible()
    assert panel.locator('.qpr-panel').evaluate('element => element.scrollWidth <= element.clientWidth + 1')
    page.evaluate("fixture.taskProject='C:/primary/suite-repo';")
    panel.get_by_role('button', name='使用任务目录').click()
    expect(panel.get_by_role('heading', name='suite-repo', exact=True)).to_be_visible()
    expect(panel.get_by_role('button', name='使用任务目录')).to_have_count(0)
    expect(panel.get_by_role('button', name='回退此文件')).to_be_enabled()
    assert page.evaluate('fixture.scopeRoot') == worktree

    managed_worktree = 'C:/account/profile/worktrees/w-0123456789abcdef/task-' + 'd' * 32
    page.evaluate("(path) => { fixture.reviewRoot=path; }", managed_worktree)
    page.get_by_role('button', name='审查项目变更').click()
    expect(panel.get_by_role('heading', name='项目变更', exact=True)).to_be_visible()
    expect(panel.get_by_role('heading', name='suite-repo', exact=True)).to_have_count(0)
    expect(panel.get_by_text('工作树目录', exact=True)).to_be_visible()
    page.evaluate("fixture.taskProject='C:/primary/managed-repo';")
    panel.get_by_role('button', name='使用任务目录').click()
    expect(panel.get_by_role('heading', name='managed-repo', exact=True)).to_be_visible()
    expect(panel.get_by_role('button', name='使用任务目录')).to_have_count(0)
    expect(panel.get_by_role('button', name='回退此文件')).to_be_enabled()

    page.evaluate("fixture.reviewRoot='C:/fixture'; fixture.taskProject=null;")
    page.get_by_role('button', name='审查项目变更').click()
    panel.get_by_role('button', name='使用任务目录').click()
    expect(panel.get_by_role('button', name='使用任务目录')).to_have_count(0)
    page.locator('#qy-layout').evaluate("element => element.style.removeProperty('--qp-width')")

    panel.get_by_role('button', name='新建预览标签').click()
    panel.get_by_role('button', name='Git 与工作树').click()
    expect(panel.get_by_role('heading', name='fixture-repo')).to_be_visible()
    trees = panel.locator('.qpr-git-trees')
    expect(trees).not_to_have_attribute('open', '')
    expect(panel.get_by_role('textbox', name='项目路径')).to_be_hidden()

    summary = page.get_by_role('region', name='改动摘要')
    summary_button.press('Enter')
    expect(summary.get_by_role('button', name='fixture-repo', exact=False)).to_contain_text('1 个文件')
    assert summary.evaluate('element => element.getBoundingClientRect().right <= innerWidth')
    expect(summary_button).to_have_attribute('aria-expanded', 'true')
    page.keyboard.press('Escape')
    expect(summary).to_be_hidden()
    expect(summary_button).to_be_focused()

    page.set_viewport_size({'width': 1400, 'height': 360})
    page.evaluate('fixture.extraChangedFiles = 40')
    summary_button.click()
    expect(summary.get_by_role('button', name='fixture-repo', exact=False)).to_contain_text('41 个文件')
    summary.get_by_role('button', name='工作树 3').click()
    expect(summary).to_be_hidden()
    expect(trees).to_have_attribute('open', '')
    expect(trees.locator('summary')).to_be_focused()
    expect(trees.locator('summary')).to_be_in_viewport(ratio=1)
    assert panel.locator('.qpr-git-panel').evaluate('element => element.scrollTop > 0')
    first_tree = trees.locator('.qpr-tree-row').first
    expect(first_tree).to_have_attribute('aria-current', 'true')
    expect(first_tree).to_contain_text('当前')
    expect(first_tree).to_be_in_viewport(ratio=1)

    page.evaluate('fixture.extraChangedFiles = 0')
    page.set_viewport_size({'width': 1400, 'height': 920})
    summary_button.click()
    summary.get_by_role('button', name='fixture-repo', exact=False).click()
    expect(trees).not_to_have_attribute('open', '')

    page.locator('#qy-layout').evaluate("element => element.style.setProperty('--qp-width', '320px')")
    pane = panel.locator('.qpr-git-panel')
    branch = panel.get_by_text(BRANCH, exact=True)
    expect(branch).to_be_hidden()
    panel.locator('.qpr-branch-toggle').click()
    expect(branch).to_be_visible()
    expect(panel.get_by_text('a1b2c3d', exact=True)).to_be_visible()
    assert pane.evaluate('element => element.scrollWidth <= element.clientWidth + 1')
    panel.locator('.qpr-branch-toggle').click()

    more = panel.get_by_role('button', name='更多 Git 操作')
    more.click()
    assert panel.get_by_role('group', name='Git 操作').evaluate('element => element.getBoundingClientRect().right <= innerWidth')
    panel.get_by_role('button', name='复制分支名').click()
    assert page.evaluate('fixture.copiedBranch') == BRANCH
    page.evaluate('fixture.clipboardDenied = true')
    more.click()
    panel.get_by_role('button', name='复制分支名').click()
    expect(page.get_by_text('复制分支名失败。', exact=True)).to_be_visible()
    more.click()
    panel.get_by_role('button', name='切换项目目录').click()
    expect(panel.get_by_role('textbox', name='项目路径')).to_be_focused()
    panel.get_by_role('button', name='取消', exact=True).click()
    expect(panel.get_by_role('textbox', name='项目路径')).to_be_hidden()
    expect(more).to_be_focused()

    panel.get_by_role('button', name='task.js').click()
    expect(panel.locator('.qpr-git-diff')).to_contain_text('+const value = 2;')
    panel.get_by_role('button', name='暂存文件').click()
    expect(panel.get_by_role('button', name='暂存区')).to_have_attribute('aria-pressed', 'true')
    panel.get_by_role('button', name='取消暂存').click()
    expect(panel.get_by_role('button', name='工作区', exact=True)).to_have_attribute('aria-pressed', 'true')
    panel.get_by_role('button', name='暂存文件').click()
    panel.get_by_role('textbox', name='提交说明').fill('Fixture staged change')
    panel.get_by_role('button', name='提交 1 个暂存文件').click()
    page.wait_for_function('fixture.committed')
    expect(panel.get_by_text('工作区干净。')).to_be_visible()
    summary_button.click()
    expect(summary.get_by_role('button', name='fixture-repo', exact=False)).to_contain_text('无改动')
    page.keyboard.press('Escape')
    page.evaluate('fixture.detached = true')
    more.click()
    panel.get_by_role('button', name='刷新', exact=True).click()
    expect(panel.locator('.qpr-branch-toggle')).to_have_text('分离 HEAD')
    more.click()
    expect(panel.get_by_role('button', name='复制分支名')).to_have_count(0)
    panel.get_by_role('button', name='创建工作树').click()
    page.wait_for_function("""fixture.newWorktree &&
      JSON.parse(localStorage.workspace).threads.some(thread=>thread.id===fixture.newWorktree && thread.profile==='coding')""")
    assert not errors, errors
    browser.close()

print('PASS coding chat review/rollback, read-only children, compact Git summary/details, index/commit and linked worktrees')
