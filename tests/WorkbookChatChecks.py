"""Verify the workbook attachment, Pi tool flow, inline approval, and result panel."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


transport = NATIVE.replace("case 'ai.chat':", r"""
      case 'file.pickWorkbook':
        return {name:'项目.xlsx',reference:'workbook-'+'a'.repeat(32)};
      case 'local.run':
        if(a.operation!=='workbookRead'||a.parameters.path!=='workbook-'+'a'.repeat(32)||a.parameters.range!=='B2')
          throw Error('Expected an authorized workbook read');
        return {revision:'b'.repeat(64),cells:[{address:'B2',type:'text',value:'准备中'}]};
      case 'workbook.write': {
        const id=crypto.randomUUID();
        if(a.parameters.revision!=='b'.repeat(64)||a.parameters.destination!=='核对.xlsx')throw Error('Wrong save proposal');
        const approved=await new Promise(resolve=>{
          f.workbookApproval={id,chat:a.chat,resolve};
          listener({data:{event:'workbook-approval-request',id,chat:a.chat,title:'保存 Excel 工作簿副本？',body:'核对.xlsx\n项目 · B2\n原值 准备中\n新值 完成'}});
        });
        listener({data:{event:'workbook-approval-resolved',id,chat:a.chat}});
        if(!approved)return {denied:true};
        f.files.push(a.parameters);
        return {name:'核对.xlsx',path:'C:/fixture/核对.xlsx',change:'created'};
      }
      case 'workbook.approval.respond':
        if(a.id!==f.workbookApproval?.id||a.chat!==f.workbookApproval?.chat)return false;
        f.workbookApproval.resolve(a.allow);return true;
      case 'preview.layout': return true;
      case 'preview.taskFile':
        if(a.path!=='C:/fixture/核对.xlsx'||f.files.length!==1)throw Error('Wrong result file');
        return {name:'核对.xlsx',kind:'xlsx',body:{sheets:[{name:'项目',rows:[['完成']]}]}};
      case 'ai.chat':
        if(a.piTurn){
          const last=a.messages.at(-1),path='workbook-'+'a'.repeat(32),sheet='项目';
          const tool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
          if(last.role==='user'){
            if(!last.content.includes(path)||!a.tools.some(t=>t.name==='write_workbook_cells'))throw Error('Missing workbook context');
            return tool('read','read_workbook_range',{path,sheet,range:'B2'});
          }
          if(last.tool_call_id==='read')return tool('save','write_workbook_cells',{path,sheet,revision:JSON.parse(last.content).revision,
            destination:'核对.xlsx',changes:'[{"address":"B2","type":"text","value":"完成"}]'});
          if(last.tool_call_id==='save')return {model:'fixture',text:'保存完成，已打开 Excel 核对。'};
        }
""")

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1320, 'height': 860}, locale='zh-CN')
    page.set_default_timeout(9000)
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + transport)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')

    def propose():
        page.locator('#qy-plus').click()
        page.get_by_role('menuitem', name='添加资料').click()
        page.get_by_role('menuitem', name='Excel 工作簿', exact=True).click()
        expect(page.get_by_role('button', name='移除引用 项目.xlsx')).to_be_visible()
        page.locator('#qy-prompt').fill('请把工作表项目的 B2 改为完成，并另存核对.xlsx。')
        page.locator('#qy-send').click()
        approval = page.get_by_role('region', name='待确认的 Excel 修改', exact=True)
        expect(approval).to_contain_text('原值 准备中')
        expect(approval).to_contain_text('新值 完成')
        return approval

    approval = propose()
    approval.get_by_role('button', name='取消').click()
    expect(approval).not_to_be_visible()
    page.wait_for_function('!QyApp.busy()')
    assert page.evaluate('fixture.files.length') == 0
    approval = propose()
    approval.get_by_role('button', name='确认保存').click()
    expect(approval).not_to_be_visible()
    expect(page.get_by_role('region', name='右侧预览').get_by_role('cell', name='完成', exact=True)).to_be_visible()
    assert page.evaluate('fixture.files.length') == 1
    assert not errors, errors
    browser.close()

print('PASS: Excel chat attachment, Pi read/write, inline cancel/approve, and result preview')
