"""Exercise automatic use of a published text workflow via the assistant composer."""
import os
from pathlib import Path
import json
import sys

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


setup = r'''
const provider={id:'test-provider',name:'测试提供商',baseUrl:'http://localhost:1234/v1',models:[{id:'organizer'},{id:'writer'}]};
localStorage.config=JSON.stringify({modelProviders:[provider],activeProviderId:provider.id,ai:{...provider,model:'organizer'}});
const llm=(id,title,model,prompt)=>({id,position:{x:32,y:90},data:{type:'llm',title,model:{name:model,provider_id:provider.id},prompt_template:[{role:'user',text:prompt}]}});
const draft={id:'weekly',name:'试点进展周报',description:'根据会议材料整理试点周报',flowMode:'chat',graph:{nodes:[
  {id:'s',position:{x:32,y:90},data:{type:'start',title:'用户输入',variables:[{variable:'query',label:'用户输入',type:'paragraph'}]}},
  llm('a','整理会议纪要','organizer','{{#s.query#}}'),llm('b','起草项目周报','writer','纪要：{{#a.text#}}'),
  {id:'out',position:{x:930,y:90},data:{type:'answer',title:'直接回复',answer:'{{#b.text#}}'}}
],edges:[{id:'sa',source:'s',target:'a'},{id:'ab',source:'a',target:'b'},{id:'bo',source:'b',target:'out'}]}};
draft.graph.nodes.forEach((n,i)=>n.position.x=32+i*290);
const unsafe=structuredClone(draft);unsafe.id='unsafe';unsafe.name='会议周报联网发送';unsafe.features={assistantRouting:true};
unsafe.graph.nodes[1].data.type='http-request';
unsafe.releases=[{id:'u-release',snapshot:structuredClone(unsafe)}];unsafe.activeReleaseId='u-release';
const optOut=structuredClone(draft);optOut.id='off';optOut.name='其他进展周报';
optOut.releases=[{id:'off-release',snapshot:structuredClone(optOut)}];optOut.activeReleaseId='off-release';
localStorage.workspace=JSON.stringify({schemaVersion:1,revision:1,threads:[],documents:[],settings:{},
  studio:{employees:[draft,unsafe,optOut],automations:[],installedExtensions:[],enabledExtensions:[]}});
'''
native = NATIVE.replace("case 'ai.chat':", r"""
      case 'ai.chat':
        if(a.messages[0].content.includes('为用户本轮的交付目标选择')){
          f.requests.push(structuredClone(a));
          return {text:'1',model:'organizer'};
        }
        if(a.workflowModel){
          f.requests.push(structuredClone(a));
          if(window.cutWriter&&a.expectedModel==='writer'){
            window.cutWriter=false;
            listener({data:{event:'ai-delta',requestId:a.requestId,text:'周报半截'}});
            throw Error('测试断线');
          }
          return new Promise(resolve=>window.finishWorkflowNode=()=>resolve({model:a.expectedModel,
            text:a.expectedModel==='organizer'?'进展：清单已经核对 12 项。':'周报：已完成 12 项清单核对。'}));
        }
        if(a.messages[0].content.includes('修订用户在这段对话中刚收到的稿件')){
          f.requests.push(structuredClone(a));
          const revision=JSON.parse(a.messages.at(-1).content);
          if(revision.draft!=='周报：已完成 12 项清单核对。'||revision.instruction!=='短一点'||a.tools?.length)
            throw Error('修订没有引用刚才的完整周报');
          return {text:'已核对 12 项。',model:a.expectedModel};
        }
""")

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1440,'height':900},locale='zh-CN')
    page.add_init_script('(()=>{'+setup+'})();'+native)
    web = Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path(__file__).resolve().parents[1] / 'web'
    page.goto((web/'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    rail = page.locator('#qy-rail')
    studio = page.locator('.fx-studio')

    def click(scope,text):
        scope.get_by_role('button',name=text,exact=True).click()

    assert page.evaluate("QyStudio.workflowCandidates('帮我写周报')") is None
    click(rail,'扩展中心')
    click(page,'工作流')
    click(studio,'编辑试点进展周报')
    click(studio,'编辑工作流设置')
    studio.get_by_role('checkbox',name='允许助理按需求选用').check()
    click(studio,'保存')
    click(studio,'发布')
    click(studio,'发布当前草稿')
    expect(studio.locator('.fx-editor')).to_contain_text('当前版本')
    assert page.evaluate("QyStudio.workflowCandidates('不用工作流，帮我写周报')") is None
    assert page.evaluate("QyStudio.workflowCandidates('请翻译一段英文')") is None
    assert page.evaluate("QyStudio.workflowCandidates('帮我写周报').matches.map(item=>item.id)")==['weekly']
    assert page.evaluate("QyStudio.workflowCandidates('会议材料\\n帮我写周报\\n- 已核对 12 项').intent")=='帮我写周报'
    click(rail,'助理')
    page.locator('#qy-prompt').fill('帮我写周报\n会议材料\n11 月 30 日拟启动小范围试点。\n'+'演练材料。'*100+'这段只该由工作流接收。')
    page.locator('#qy-send').click()
    activity=page.locator('#qy-feed > .qy-transcript > .qy-activity')
    activity_title=activity.locator(':scope > summary')
    expect(activity_title).to_contain_text('整理会议纪要')
    activity_title.click()
    expect(activity.locator('li').filter(has_text='整理会议纪要')).to_contain_text('进行中')
    page.evaluate('finishWorkflowNode()')
    expect(activity_title).to_contain_text('起草项目周报')
    expect(activity.locator('li').filter(has_text='整理会议纪要')).to_have_attribute('data-status','done')
    expect(activity.locator('li').filter(has_text='起草项目周报')).to_contain_text('进行中')
    page.evaluate('finishWorkflowNode()')
    reply=page.locator('#qy-feed article').last
    expect(reply).to_contain_text('周报：已完成 12 项清单核对。')
    requests=page.evaluate('fixture.requests')
    selection=json.loads(requests[0]['messages'][-1]['content'])
    assert selection['request']=='帮我写周报' and '11 月 30 日' in selection['materialExcerpt']
    assert len(selection['materialExcerpt'])==420 and '这段只该由工作流接收' not in selection['materialExcerpt']
    assert [flow['name'] for flow in selection['choices']]==['试点进展周报']
    assert [item['expectedModel'] for item in requests[1:]]==['organizer','writer']
    assert requests[2]['messages'][-1]['content']=='纪要：进展：清单已经核对 12 项。'
    assert page.evaluate('QyApp.modelConfig().ai.model')=='organizer'
    page.evaluate('window.cutWriter=true')
    page.locator('#qy-prompt').fill('帮我写周报\n会议材料：核对了 12 项。')
    page.locator('#qy-send').click()
    expect(activity_title).to_contain_text('整理会议纪要')
    page.evaluate('finishWorkflowNode()')
    expect(reply).to_contain_text('未完成')
    expect(reply).to_contain_text('周报半截')
    expect(reply).to_contain_text('测试断线')
    click(reply,'继续任务')
    expect(activity_title).to_contain_text('起草项目周报')
    page.evaluate('finishWorkflowNode()')
    expect(reply).to_contain_text('周报：已完成 12 项清单核对。')
    expect(reply).not_to_contain_text('未完成')
    page.locator('#qy-prompt').fill('短一点')
    page.locator('#qy-send').click()
    expect(reply).to_contain_text('已核对 12 项。')
    recovered=page.evaluate('fixture.requests.slice(3)')
    assert [item['expectedModel'] for item in recovered]==['organizer','organizer','writer','writer','organizer']
    assert recovered[2]['messages']==recovered[3]['messages']
    assert page.evaluate('QyApp.modelConfig().ai.model')=='organizer'
    browser.close()

print('PASS published workflow selection, node activity, model interruption recovery and direct draft revision')
