"""Test the Pi batch photo and verified delivery tools through the chat composer."""
import os
from pathlib import Path

from playwright.sync_api import expect, sync_playwright
from AppUiChecks import NATIVE


native = NATIVE.replace("case 'ai.chat':", r"""
      case 'web.image.search':
        (f.imageQueries??=[]).push(a.query);
        return {provider:'fixture',results:[{sourceId:a.query,revision:'v1'}]};
      case 'web.image.save':
        (f.pictures??=[]).push(a.path);
        return {name:a.path.split('/').at(-1),path:'C:/fixture/'+a.path,change:'created'};
      case 'local.run': {
        const {path,text}=a.parameters;
        if(a.operation==='read'&&path==='site.html')
          return {text:'<img src="images/one.jpg"><img src="images/two.jpg"><img src="https://host.invalid/unsafe.php">',next:null};
        if(a.operation==='read')return {notExecuted:true,error:'Not found'};
        if(a.operation==='imageReceipt'&&f.pictures.includes(path))
          return {source:{author:'示例作者',license:'CC BY 4.0',source:'https://example.com/image',licenseUrl:'https://example.com/license'}};
        if(a.operation==='write'&&path==='credits.md')f.creditText=text;
        if(a.operation==='stat'||a.operation==='write')return {name:path,path:'C:/fixture/'+path,change:a.operation==='write'?'created':null};
        throw Error('Unexpected image delivery filesystem operation');
      }
      case 'ai.chat':
        if(a.piTurn){
          const last=a.messages.at(-1);
          const tool=(id,name,args)=>({model:'fixture',toolCalls:[{id,function:{name,arguments:JSON.stringify(args)}}]});
          if(last.role==='user')return tool('search','search_web_image_batch',{items:'[{"query":"一号景点"},{"query":"二号景点"}]'});
          if(last.tool_call_id==='search')return tool('download','download_web_image_batch',{items:JSON.stringify(
            JSON.parse(last.content).map((row,index)=>({title:row.results[0].sourceId,revision:'v1',path:'images/'+(index?'two':'one')+'.jpg'})))});
          if(last.tool_call_id==='download')return tool('deliver','deliver_web_images',{path:'site.html',credits:'credits.md'});
          if(last.tool_call_id==='deliver'){
            const result=JSON.parse(last.content);
            if(result.verified.length!==2||result.missing.length)throw Error('Expected only verified local images');
            return {model:'fixture',text:'已核对两张配图并生成署名。'};
          }
        }
""")

with sync_playwright() as play:
    chrome = os.environ.get('QIYAO_TEST_CHROME') or str(Path(os.environ['ProgramFiles']) / 'Google/Chrome/Application/chrome.exe')
    browser = play.chromium.launch(executable_path=chrome)
    page = browser.new_page(viewport={'width': 1370, 'height': 880}, locale='zh-CN')
    page.add_init_script("localStorage.config ??= JSON.stringify({ai:{baseUrl:'https://example.com/v1',model:'fixture',hasKey:true}});" + native)
    page.goto((Path(__file__).resolve().parents[1] / 'web/index.html').as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.locator('#qy-prompt').fill('给 site.html 补齐配图并生成署名清单。')
    page.locator('#qy-send').click()
    expect(page.get_by_text('已核对两张配图并生成署名。', exact=True)).to_be_visible()
    expect(page.get_by_role('button', name='打开 site.html', exact=True)).to_be_visible()
    expect(page.get_by_role('button', name='打开 credits.md', exact=True)).to_be_visible()
    assert page.evaluate('fixture.imageQueries') == ['一号景点','二号景点']
    text = page.evaluate('fixture.creditText')
    assert 'images/one.jpg' in text and 'images/two.jpg' in text and text.count('CC BY 4.0') == 2
    assert 'host.invalid' not in text
    browser.close()

print('PASS image batches, verified credits and clickable chat deliverables')
