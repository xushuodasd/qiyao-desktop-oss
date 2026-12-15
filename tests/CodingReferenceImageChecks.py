"""Exercise reference images through coding intake, confirmation and execution recovery."""
import base64
import json
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from CodingWorkflowChecks import native


NATIVE = native.replace(
    "case 'ai.chat':",
    """
      case 'image.store': {
        if(!a.dataUrl.startsWith('data:image/jpeg;base64,'))throw Error('fixture expected a stored image');
        const next=Number(localStorage.referenceCount||0)+1;
        localStorage.referenceCount=String(next);
        return {id:next.toString(16).padStart(64,'0')};
      }
      case 'ai.chat':
""",
).replace(
    "const task=JSON.parse(a.messages[1].content);",
    """
          const parts=a.messages[1].content;
          (f.intakeRequests??=[]).push(structuredClone(parts));
          const task=JSON.parse(Array.isArray(parts)?parts[0].text:parts);
""",
).replace(
    "if(f.breakExecution)throw Error('模拟首轮执行断线');",
    """
        if(f.breakExecution){
          f.failedExecution=structuredClone(a);
          throw Error('模拟首轮执行断线');
        }
""",
)

OFFICIAL_NATIVE = NATIVE.replace(
    "case 'expert.profile':",
    """
      case 'cloud.session':
        return {endpoint:'https://mock.invalid',user:{id:'operator',orgId:'personal'}};
      case 'cloud.models':
        return {models:[{id:'vision-official',displayName:'官方视觉验收模型',enabled:true,default:true,
          contextTokens:65536,maxOutputTokens:4096,capabilities:['chat','tools','image_understanding']}]};
      case 'cloud.pilot':return {status:'active',wallet:{availablePoints:100}};
      case 'expert.profile':
""",
).replace(
    "if(f.breakExecution){",
    """
        if(a.officialModel){
          (f.officialExecution??=[]).push(structuredClone(a));
          if(!a.piTurn)return {text:'登录按钮为红色。'};
          const last=a.messages.at(-1);
          if(last.role==='tool')return {text:'已按参考图完成官方编程验收。'};
          return {text:'',toolCalls:[{id:'skill-test',function:{name:'read_coding_skill',
            arguments:'{"name":"verification-before-completion"}'}}]};
        }
        if(f.breakExecution){
""",
)


def image_ref(number):
    return {'type': 'image', 'id': f'{number:064x}'}


def verify_parts(parts, images):
    assert isinstance(parts, list), 'reference images are missing from the model message'
    assert parts[0]['type'] == 'text'
    assert parts[1:] == [image_ref(number) for number in images]
    return json.loads(parts[0]['text'])


def attach(page, name):
    encoded = page.evaluate("""() => {
      const canvas=document.createElement('canvas');
      canvas.width=canvas.height=24;
      const ctx=canvas.getContext('2d');ctx.fillStyle='red';ctx.fillRect(0,0,24,24);
      return canvas.toDataURL('image/png').split(',')[1];
    }""")
    page.locator('#qy-plus').click()
    page.get_by_role('menuitem', name='添加资料').click()
    with page.expect_file_chooser() as chooser:
        page.get_by_role('menuitem', name='添加图片', exact=True).click()
    chooser.value.set_files({'name': name, 'mimeType': 'image/png', 'buffer': base64.b64decode(encoded)})
    expect(page.locator('#qy-refs').get_by_role('button', name=f'查看图片 {name}')).to_be_visible()


def open_coding(page, web, official=False):
    config = {'ai': {'baseUrl': 'http://localhost:12345/v1', 'model': 'workflow-test', 'hasKey': False, 'vision': True}}
    fixture = OFFICIAL_NATIVE if official else 'if(!localStorage.config)localStorage.config=' + json.dumps(json.dumps(config)) + ';\n' + NATIVE
    page.add_init_script(fixture)
    page.goto((web / 'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.get_by_role('button', name='编程', exact=True).click()


def send(page, text):
    page.locator('#qy-prompt').fill(text)
    page.get_by_role('button', name='发送消息', exact=True).click()


def run(page, web):
    open_coding(page, web)
    attach(page, '主页参考.png')
    send(page, '从零搭建一个登录系统，按参考图实现')
    card = page.get_by_role('region', name='需求确认')
    expect(card).to_contain_text('登录采用本机账号还是企业单点登录')
    first = verify_parts(page.evaluate('fixture.intakeRequests[0]'), [1])
    assert first['request'] == '从零搭建一个登录系统，按参考图实现'
    page.reload()
    expect(card).to_contain_text('登录采用本机账号还是企业单点登录')
    attach(page, '表单参考.png')
    card.get_by_role('button', name='本机账号', exact=True).click()
    expect(card).to_contain_text('离线时是否允许进入系统')
    second = verify_parts(page.evaluate('fixture.intakeRequests[0]'), [1, 2])
    assert second['decisions'][0]['answer'] == '本机账号'
    card.get_by_role('button', name='禁止离线', exact=True).click()
    expect(card).to_contain_text('验收条件')
    verify_parts(page.evaluate('fixture.intakeRequests[1]'), [1, 2])
    attach(page, '错误状态参考.png')
    attach(page, '暂不发送.png')
    attach(page, '请勿截断.png')
    card.get_by_role('button', name='确认需求并开始', exact=True).click()
    expect(page.get_by_text('一次编程任务最多可使用 4 张参考图。', exact=False)).to_be_visible()
    assert page.evaluate('fixture.requests.length===0')
    for name in ('暂不发送.png', '请勿截断.png'):
        page.locator('#qy-refs').get_by_role('button', name=f'移除引用 {name}').click()
    page.evaluate('fixture.breakExecution=true')
    card.get_by_role('button', name='确认需求并开始', exact=True).click()
    expect(page.locator('#qy-feed')).to_contain_text('模拟首轮执行断线')
    verify_parts(page.evaluate('fixture.failedExecution.messages.at(-1).content'), [1, 2, 3])
    page.reload()
    page.locator('#qy-feed').get_by_role('button', name='继续任务', exact=True).click()
    expect(page.locator('#qy-feed')).to_contain_text('界面回归回复')
    execution = verify_parts(page.evaluate('fixture.requests.at(-1).messages.at(-1).content'), [1, 2, 3])
    assert execution['checks'] == ['离线时拒绝登录']
    print('PASS reference images survive clarification, app reload, confirmation and execution resume')


def run_model_change(page, web):
    open_coding(page, web)
    attach(page, '仅能用图片模型查看.png')
    send(page, '从零实现一个带参考图的登录系统')
    card = page.get_by_role('region', name='需求确认')
    expect(card).to_contain_text('登录采用本机账号还是企业单点登录')
    card.get_by_role('button', name='本机账号', exact=True).click()
    expect(card).to_contain_text('离线时是否允许进入系统')
    card.get_by_role('button', name='禁止离线', exact=True).click()
    expect(card).to_contain_text('验收条件')
    page.evaluate("""() => {
      const config=JSON.parse(localStorage.config);
      config.ai.vision=false;
      localStorage.config=JSON.stringify(config);
    }""")
    page.reload()
    card.get_by_role('button', name='确认需求并开始', exact=True).click()
    expect(page.get_by_text('请选择支持图片输入的模型。', exact=True)).to_be_visible()
    assert page.evaluate('fixture.requests.length===0')
    print('PASS confirmed references wait for a vision-capable model without dispatch')


def run_official_tool_path(page, web):
    open_coding(page, web, official=True)
    expect(page.locator('#qy-model-name')).to_have_text('官方视觉验收模型')
    attach(page, '官方编程参考.png')
    send(page, '从零实现一个带参考图的登录系统')
    card = page.get_by_role('region', name='需求确认')
    expect(card).to_contain_text('登录采用本机账号还是企业单点登录')
    verify_parts(page.evaluate('fixture.intakeRequests[0]'), [1])
    card.get_by_role('button', name='本机账号', exact=True).click()
    expect(card).to_contain_text('离线时是否允许进入系统')
    card.get_by_role('button', name='禁止离线', exact=True).click()
    expect(card).to_contain_text('验收条件')
    card.get_by_role('button', name='确认需求并开始', exact=True).click()
    expect(page.locator('#qy-feed')).to_contain_text('已按参考图完成官方编程验收。')
    observation, first, continuation = page.evaluate('fixture.officialExecution')
    assert 'piTurn' not in observation
    assert verify_parts(observation['messages'][-1]['content'], [1])['imageReferences'] == ['官方编程参考.png']
    assert first['piTurn'] and continuation['piTurn']
    assert '登录按钮为红色。' in first['messages'][-1]['content']
    assert '登录按钮为红色。' in [m['content'] for m in continuation['messages'] if m['role'] == 'user'][-1]
    assert continuation['messages'][-1]['tool_call_id'] == 'skill-test'
    print('PASS official tool continuation retains an observation from the confirmed image')


if __name__ == '__main__':
    exe = os.environ.get('QIYAO_TEST_APP_PATH')
    web = Path(exe).parent / 'web' if exe else Path(__file__).resolve().parents[1] / 'web'
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=chrome)
        for check in (run, run_model_change, run_official_tool_path):
            page = browser.new_page(viewport={'width': 1280, 'height': 800})
            page.set_default_timeout(8000)
            check(page, web)
            page.close()
        browser.close()
