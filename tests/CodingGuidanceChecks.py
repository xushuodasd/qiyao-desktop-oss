"""Run project rule and built-in skill paths through the real desktop Agent."""
import os
from pathlib import Path
from playwright.sync_api import expect, sync_playwright
from AppUiChecks import NATIVE


TRANSPORT = NATIVE.replace("case 'local.status':return", r"""
      case 'local.status': return {folder:'C:/fixture',root:'C:/fixture',taskMain:'C:/target',version:'scoped',mode:'review'};
      case 'unused-local-status': return
""", 1).replace("case 'ai.chat':", r"""
      case 'project.read': {
        if(a.expectedRoot!=='C:/fixture'||a.version!=='scoped')throw Error('Project scope was not pinned');
        if(a.operation==='read')return {text:'source file'};
        if(a.operation==='searchText'){
          if(a.parameters.path!=='.'||a.parameters.query!=='needle')throw Error('Invalid project search arguments');
          return {matches:[{path:'right/task.js',line:3,snippet:'needle',truncated:false}],limited:false};
        }
        if(a.operation==='readLines'){
          if(a.parameters.path!=='right/task.js'||a.parameters.startLine!=='3'||a.parameters.lineCount!=='1')
            throw Error('Invalid project line-read arguments');
          return {lines:[{line:3,text:'needle',truncated:false}],nextLine:4};
        }
        if(a.operation!=='rule')throw Error('Unexpected project rule operation');
        const rules={'AGENTS.md':'root verification convention',
          'left/AGENTS.md':'left package verification convention',
          'left/deep/AGENTS.md':'deep package verification convention',
          'right/AGENTS.md':'right package verification convention'};
        const path=a.parameters.path.replaceAll('\\','/'),text=rules[path];
        (f.ruleReads??=[]).push(path);
        return {rule:text?{path,scope:path.split('/').slice(0,-1).join('/')||'.',text,bytes:text.length,sha256:'a'.repeat(64)}:null};
      }
      case 'local.run':
        if(a.operation!=='write'||a.parameters.path!=='C:/target/left/deep/task.js'||!f.acknowledgedRules)
          throw Error('Write was dispatched before the model saw its directory rules');
        f.files.push('left/deep/task.js');
        return {path:'C:/fixture/left/deep/task.js',name:'task.js'};
      case 'coding.start': {
        const jobs=JSON.parse(a.jobs).map((job,i)=>({...job,id:i===0?'left':'right'}));
        return {id:'batch',jobs};
      }
      case 'coding.file': {
        const owner=a.job,path=a.parameters.path.replaceAll('\\','/');
        if(a.operation==='searchText'){
          if(path!=='.'||a.parameters.query!=='needle')throw Error('Invalid child search arguments');
          return {matches:[{path:owner+'/task.js',line:3,snippet:'needle'}]};
        }
        if(a.operation==='readLines'){
          if(path!==owner+'/task.js'||a.parameters.startLine!=='3')throw Error('Invalid child line-read arguments');
          return {lines:[{line:3,text:'needle'}],nextLine:null};
        }
        if(a.operation==='rule'){
          if(path==='AGENTS.md')return {rule:{path,scope:'.',text:'root verification convention',bytes:28,sha256:'a'.repeat(64)}};
          if(path===owner+'/AGENTS.md')return {rule:{path,scope:owner,text:owner+' package verification convention',bytes:32,sha256:'b'.repeat(64)}};
          throw Error('Child loaded rules outside its allocated area: '+path);
        }
        if(a.operation!=='write'||path!==owner+'/task.js')throw Error('Invalid child mutation');
        f.files.push(path);
        return {path};
      }
      case 'coding.checkpoint': case 'coding.close': return true;
      case 'coding.finish': return {status:a.status,files:[],checkSummary:{executionCount:0,exitCodes:[],reusedReceiptCount:0}};
      case 'ai.chat': {
        const system=a.messages[0].content,last=a.messages.at(-1);
        const input=a.messages.findLast(m=>m.role==='user')?.content;
        const tool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
        if(system.startsWith('你是七曜编程子智能体')){
          if(!system.includes('root verification convention')||!system.includes(input+' package verification convention')||
             system.includes((input==='left'?'right':'left')+' package verification convention'))
            throw Error('Child rule inheritance was not correctly scoped');
          if(!a.tools.some(t=>t.name==='read_coding_skill'))throw Error('Child skill catalog is missing');
          if(last.role==='user')return tool('skill','read_coding_skill',{name:'test-driven-development',resource:'writing-good-tests.md'});
          if(last.tool_call_id==='skill'){
            if(!JSON.parse(last.content).guide.includes('Every test exercises the real thing'))throw Error('Bundled skill resource is missing');
            return tool('child-search','search_project_text',{query:'needle'});
          }
          if(last.tool_call_id==='child-search'){
            if(JSON.parse(last.content).matches?.[0]?.path!==input+'/task.js')throw Error('Missing scoped child search');
            return tool('child-lines','read_project_lines',{path:input+'/task.js',startLine:'3'});
          }
          if(last.tool_call_id==='child-lines'){
            if(JSON.parse(last.content).lines?.[0]?.line!==3)throw Error('Missing child line read');
            return tool('child-write','write_text_file',{path:input+'/task.js',text:'child output'});
          }
          return {text:'child done'};
        }
        if(system.startsWith('你是七曜编程模式的独立只读子智能体')){
          if(!system.includes('root verification convention'))throw Error('Reviewer root rules missing');
          if(last.role==='user')return tool('review-search','search_project_text',{query:'needle'});
          if(last.tool_call_id==='review-search'){
            if(JSON.parse(last.content).matches?.[0]?.line!==3)throw Error('Missing reviewer search');
            return tool('review-read','read_project_lines',{path:'right/task.js',startLine:'3',lineCount:'1'});
          }
          if(JSON.parse(last.content).lines?.[0]?.text!=='needle')throw Error('Missing reviewer line read');
          if(!system.includes('right package verification convention')||system.includes('left package verification convention'))
            throw Error('Reviewer did not receive only relevant directory rules');
          return {text:'review done'};
        }
        if(system.startsWith('你是七曜的编程模式')){
          if(!system.includes('root verification convention'))throw Error('Main Agent root rules missing');
          if(input.includes('只读查找代码')){
            if(a.tools.some(t=>t.name==='write_text_file'))throw Error('Read-only mode exposed a mutation tool');
            if(last.role==='user')return tool('main-search','search_project_text',{query:'needle'});
            if(last.tool_call_id==='main-search'){
              if(JSON.parse(last.content).matches?.[0]?.line!==3)throw Error('Missing main search');
              return tool('main-lines','read_project_lines',{path:'right/task.js',startLine:'3',lineCount:'1'});
            }
            if(JSON.parse(last.content).nextLine!==4||!system.includes('right package verification convention'))
              throw Error('Missing main line read or rules');
            return {text:'在第 3 行找到正文。'};
          }
          if(last.role==='user'&&input.includes('验证范围外路径'))return tool('outside','write_text_file',{path:'../outside.js',text:'forbidden'});
          if(last.tool_call_id==='outside'){
            if(!last.content.includes('范围内的项目相对路径'))throw Error('Unexpected failure for outside path');
            return {text:'未写入范围外的路径。'};
          }
          if(last.role==='user'&&input.includes('独立审查'))return tool('delegate-read','delegate_project_review',
            {tasks:JSON.stringify([{role:'review',task:'核对右侧文件'}])});
          if(last.tool_call_id==='delegate-read'){
            if(JSON.parse(last.content).results?.[0]?.status!=='done')throw Error('Readonly rule delivery failed');
            return {text:'只读审查已完成。'};
          }
          if(last.role==='user'&&input.includes('并行编辑'))return tool('delegate','delegate_project_work',
            {jobs:JSON.stringify(['left','right'].map(name=>({label:name,prompt:name,paths:[name+'/task.js']})))});
          if(last.tool_call_id==='delegate'){
            if(JSON.parse(last.content).jobs?.some(job=>job.status!=='done'))throw Error('Child rule delivery failed');
            return {text:'两个子任务已完成。'};
          }
          if(last.role==='user')return tool('first','write_text_file',{path:'C:/target/left/deep/task.js',text:'checked'});
          if(last.tool_call_id==='first'){
            if(!system.includes('left package verification convention')||!system.includes('deep package verification convention')||
               system.indexOf('root verification convention')>system.indexOf('left package verification convention')||
               system.includes('right package verification convention')||f.files.length)
              throw Error('The relevant root-to-leaf rules must reach the model before writing');
            f.acknowledgedRules=true;
            return tool('second','write_text_file',{path:'C:/target/left/deep/task.js',text:'checked'});
          }
          if(last.tool_call_id==='second')return {text:'项目规则已应用。'};
        }
        return {text:'普通对话'};
      }
      case 'unused-ai-chat':
""", 1)


with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1300, 'height': 850})
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + TRANSPORT)
    page.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    page.get_by_role('group',name='工作模式').get_by_role('button',name='编程').click()
    prompt=page.locator('#qy-prompt')
    answer=page.locator('#qy-feed article').last
    for text, reply in [
        ('请写入 left/deep/task.js，先别合入。','项目规则已应用。'),
        ('请并行编辑已有两个文件，先别合入。','两个子任务已完成。'),
        ('请独立审查右侧文件。','只读审查已完成。'),
        ('请验证范围外路径不会写入，先别合入。','未写入范围外的路径。'),
        ('只读查找代码中的 needle。','在第 3 行找到正文。'),
    ]:
        prompt.fill(text)
        page.locator('#qy-send').click()
        expect(answer).to_contain_text(reply)
    assert sorted(page.evaluate('fixture.files'))==['left/deep/task.js','left/task.js','right/task.js']
    assert all('..' not in path for path in page.evaluate('fixture.ruleReads'))
    page.evaluate('QyApp.flush()')
    observed=page.evaluate("""() => JSON.parse(localStorage.workspace).threads.flatMap(t=>t.messages)
        .find(m=>m.content==='项目规则已应用。').projectRules""")
    assert [entry['scope'] for entry in observed]==['.','left','left/deep']
    assert all(len(entry['sha256'])==64 and 'text' not in entry for entry in observed)
    browser.close()
    print('PASS scoped source tools and guidance reach main Agent, isolated worktree children and readonly reviewer')
