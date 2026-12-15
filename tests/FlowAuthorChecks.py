"""Run assistant authoring through chat, preview, and the persisted editor."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


WEB = Path(__file__).resolve().parents[1] / 'web'
MODEL = r"""
window.authorModel = args => {
  fixture.requests.push(args);
  const system = args.messages[0].content;
  if (!system.includes('工作流编排器')) return {text:'请复核订单号和空值。',model:'fixture'};
  if (args.messages.length === 2) return {text:'{"nodes": []}'};
  const expert = 'expert-project-management-meeting-notes-specialist';
  if (!system.includes(expert)) throw Error('missing meeting expert in the shortlist');
  return {text:JSON.stringify({
    name:'会后行动清单',mode:'task',sample:'姓名,分工\n小李,发纪要\n小李,发纪要',
    nodes:[
      {id:'start',type:'start',title:'接收原表'},
      {id:'audit',type:'tool',title:'检查表格',tool:'csv-audit'},
      {id:'expert',type:'agent',title:'分析会后分工',expert,source:'{{#audit.text#}}',instruction:'阅读表格检查结果，写复核建议。'},
      {id:'end',type:'output',title:'交付结论'}
    ],edges:[{from:'start',to:'audit'},{from:'audit',to:'expert'},{from:'expert',to:'end'}]
  })};
};
localStorage.config=JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});
"""

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width':1440,'height':900}, locale='zh-CN')
    page.expose_function('readExpertProfile', lambda key: (WEB / 'experts/profiles' / (key[7:] + '.txt')).read_text(encoding='utf-8'))
    page.add_init_script(MODEL + NATIVE.replace("case 'ai.chat':", "case 'ai.chat':return window.authorModel(a);case 'unused':"))
    page.goto((WEB / 'index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.locator('#qy-rail').get_by_role('button',name='助理',exact=True).click()
    page.locator('#qy-prompt').fill('每次我贴会后分工的 CSV，先检查表格，再整理会议待办、负责人和截止时间。')
    page.locator('#qy-send').click()
    open_draft = page.get_by_role('button',name='打开工作流画板',exact=True)
    expect(open_draft).to_be_visible()
    assert page.evaluate('fixture.requests.length') == 3
    draft = page.evaluate("JSON.parse(localStorage.workspace).studio.employees.find(item => item.assistantPreview)")
    assert not draft['releases']
    assert all(row['status']=='success' for row in draft['assistantPreview']['trial']['nodeRuns'])
    audit = next(row for row in draft['assistantPreview']['trial']['nodeRuns'] if row['nodeId']=='audit')
    assert '重复行：1' in audit['text']
    assert not page.evaluate("QyStudio.enabled('csv-audit')")
    assert not page.evaluate("QyStudio.enabled('expert-project-management-meeting-notes-specialist')")
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.locator('#qy-rail').get_by_role('button',name='助理',exact=True).click()
    open_draft.click()
    expect(page.locator('.fx-node')).to_have_count(4)
    expect(page.get_by_label('任务材料',exact=True)).to_have_value(draft['assistantPreview']['sample'])
    expect(page.locator('.fx-result .fx-result-title')).to_have_text('运行结果')
    page.locator('.fx-node').filter(has_text='检查表格').click()
    expect(page.get_by_label('工具输入',exact=True)).to_be_visible()
    browser.close()

print('PASS: direct assistant request, one repair, real CSV check, persisted preview, and editable canvas')
