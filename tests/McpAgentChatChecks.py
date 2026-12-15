"""Exercise approved MCP tool discovery, model dispatch and inline consent."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright

from AppUiChecks import NATIVE


seed = """(() => {
  localStorage.config = JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});
  const ids=['qiyao-local-json','custom-mcp-fixture'];
  const connector={id:ids[1],name:'回归工单服务',type:'MCP',endpoint:'https://tickets.example.test/mcp'};
  localStorage.workspace=JSON.stringify({schemaVersion:1,version:'0.20.2',revision:0,threads:[],documents:[],
    studio:{employees:[],automations:[],installedExtensions:ids,enabledExtensions:ids,customExtensions:[connector]},settings:{}});
})();"""

transport = NATIVE.replace("case 'ai.chat':", r"""
      case 'mcp.agent.discover': return {tools:[{name:'validate_json',description:'本机校验 JSON'}]};
      case 'mcp.agent.tools': return f.approved??=[
        {id:'b'.repeat(32),connectorId:'custom-mcp-fixture',name:'update.ticket',description:'修改已有工单状态',direct:false,
          inputSchema:{type:'object',properties:{status:{type:'string',enum:['已完成']},ticket:{type:'integer'},path:{type:'object',
            properties:{labels:{type:'array',items:{type:'string'}},notify:{type:'boolean'}},required:['labels','notify'],additionalProperties:false}},
            required:['status','ticket','path'],additionalProperties:false}},
        {id:'c'.repeat(32),connectorId:'custom-mcp-fixture',name:'update:ticket',inputSchema:{type:'object'},direct:false}
      ];
      case 'mcp.agent.grant': {
        if(a.connectorId!=='qiyao-local-json'||a.name!=='validate_json')throw Error('Unexpected grant');
        const item={id:'a'.repeat(32),connectorId:a.connectorId,name:a.name,description:'本机校验 JSON',
          inputSchema:{type:'object',properties:{text:{type:'string'}},required:['text'],additionalProperties:false},direct:true};
        f.approved.push(item);return item;
      }
      case 'mcp.agent.revoke': f.approved=f.approved.filter(item=>item.id!==a.id);return true;
      case 'mcp.agent.call': {
        const approved=f.approved.some(item=>item.id===a.id);
        if(!approved)throw Error('Tool used without a grant');
        if(a.id==='a'.repeat(32)){
          f.localChecked=a.arguments.text;
          return {text:'JSON 合法',structuredContent:{valid:true,type:'object',items:0}};
        }
        if(a.id!=='b'.repeat(32))throw Error('Sanitized name collision routed to the wrong grant');
        f.connectorArgs=a.arguments;
        const id=crypto.randomUUID();
        const ok=await new Promise(resolve=>{
          f.connectorApproval={id,chat:a.chat,resolve};
          listener({data:{event:'workbook-approval-request',id,chat:a.chat,title:'确认调用连接器',
            body:'工单状态 '+a.arguments.status,confirmLabel:'确认调用'}});
        });
        listener({data:{event:'workbook-approval-resolved',id,chat:a.chat}});
        if(!ok)return {denied:true};
        (f.connectorWrites??=[]).push(a.arguments.status);
        return {text:'已更新工单',content:[{type:'text',text:'已更新工单'}],structuredContent:{ticket:a.arguments.ticket,state:a.arguments.status}};
      }
      case 'workbook.approval.respond':
        if(a.id!==f.connectorApproval?.id||a.chat!==f.connectorApproval?.chat)return false;
        f.connectorApproval.resolve(a.allow);return true;
      case 'ai.chat':
        if(a.piTurn){
          const last=a.messages.at(-1);
          if(last.role!=='user'){
            if(last.content.includes('Validation failed')){f.schemaRejected=true;return {model:'fixture',text:'参数不符'};}
            if(last.content.includes('取消'))return {model:'fixture',text:'已取消'};
            const receipt=JSON.parse(last.content);
            if(receipt.structuredContent?.valid)f.localReceipt=receipt.structuredContent;
            if(receipt.structuredContent?.ticket)f.remoteReceipt=receipt.structuredContent;
            return {model:'fixture',text:'处理完成'};
          }
          if((a.tools||[]).some(tool=>tool.name==='call_approved_mcp'))throw Error('Legacy wrapper exposed on a fresh turn');
          const local=last.content.includes('校验 JSON');
          const name=local?'mcp_validate_json_'+'a'.repeat(32):'mcp_update_ticket_'+'b'.repeat(32);
          const spec=a.tools.find(tool=>tool.name===name);
          if(!spec||spec.parameters.type!=='object'||!spec.description.includes(local?'本机校验 JSON':'修改已有工单状态'))
            throw Error('Expected approved typed tool missing');
          if(!local&&(!a.tools.some(tool=>tool.name==='mcp_update_ticket_'+'c'.repeat(32))||
              spec.parameters.properties.path.properties.labels.items.type!=='string'||spec.parameters.required.length!==3))
            throw Error('Exact nested schema and colliding grants must stay visible');
          return {model:'fixture',toolCalls:[{id:'connector-fixture',function:{name:spec.name,arguments:JSON.stringify(
            local?{text:'{}'}:{status:last.content.includes('非法')?'未知':'已完成',ticket:7,path:{labels:['urgent'],notify:false}}
          )}}]};
        }
""")

with sync_playwright() as playwright:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = playwright.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1320, 'height': 860}, locale='zh-CN')
    page.set_default_timeout(9000)
    page.add_init_script(seed + transport)
    errors = []
    page.on('pageerror', lambda error: errors.append(str(error)))
    page.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.evaluate("QyConnectors.open('qiyao-local-json')")
    panel = page.locator('#qy-connector')
    panel.get_by_role('button', name='允许助理调用').click()
    expect(panel.get_by_role('button', name='撤销助理授权')).to_be_visible()
    panel.get_by_role('button', name='关闭连接面板').click()

    def send(text):
        page.locator('#qy-prompt').fill(text)
        page.locator('#qy-send').click()

    send('请帮我校验 JSON 文本 {}。')
    page.wait_for_function("fixture.localChecked === '{}' && !QyApp.busy()")
    assert page.evaluate('fixture.localReceipt') == {'valid': True, 'type': 'object', 'items': 0}
    assert page.evaluate("async () => (await QyConnectors.agentTools('historical', {controller:new AbortController()}, {legacy:true})).map(t=>t.name)") == ['call_approved_mcp']
    approval = page.get_by_role('region', name='待确认的操作')
    send('传入非法工单状态试试。')
    page.wait_for_function('fixture.schemaRejected && !QyApp.busy()')
    assert page.evaluate('!fixture.connectorApproval && !fixture.connectorArgs')
    send('把这个工单改成已完成。')
    expect(approval).to_contain_text('工单状态 已完成')
    approval.get_by_role('button', name='取消').click()
    page.wait_for_function('!QyApp.busy()')
    assert page.evaluate('(fixture.connectorWrites||[]).length') == 0

    send('现在请确认修改工单状态。')
    approval.get_by_role('button', name='确认调用').click()
    page.wait_for_function('!QyApp.busy()')
    assert page.evaluate('fixture.connectorWrites') == ['已完成']
    assert page.evaluate('fixture.connectorArgs') == {'status': '已完成', 'ticket': 7, 'path': {'labels': ['urgent'], 'notify': False}}
    assert page.evaluate('fixture.remoteReceipt') == {'ticket': 7, 'state': '已完成'}
    assert page.evaluate("async () => { const tools=()=>QyConnectors.agentTools('historical',{controller:new AbortController()}); const before=(await tools()).map(t=>t.name); fixture.approved.reverse(); const after=(await tools()).map(t=>t.name); return before.join()===after.reverse().join(); }")
    assert not errors, errors
    browser.close()

print('PASS: typed MCP schemas, colliding grant names, legacy selection, structured receipts, local read, cancelled and approved remote writes')
