"""Exercise the shipping web UI in an isolated Chromium context with a native transport fixture.

Run with Python Playwright and an installed Chrome, e.g. python tests/AppUiChecks.py.
Use --web ../some-release/web to check the exact unpacked client assets.
"""
import argparse
import json
import os
import re
import tempfile
from pathlib import Path
from playwright.sync_api import expect, sync_playwright


NATIVE = r"""(() => {
  window.chrome ??= {};
  let listener;
  let ws=JSON.parse(localStorage.getItem("workspace")||'null') ||
    {schemaVersion:1,version:'0.1.0',revision:0,threads:[],documents:[],studio:{},settings:{}};
  let cfg=JSON.parse(localStorage.getItem("config")||'null') ||
    {ai:{baseUrl:'',model:'',hasKey:false},feishu:{appId:'',hasSecret:false},wecom:{corpId:'',hasSecret:false}};
  let libraryRoot=localStorage.getItem('libraryRoot')||'C:/Users/Test/Documents/七曜资料库';
  let libraryFiles=JSON.parse(localStorage.getItem('libraryFiles')||'{}');
  function librarySave(){localStorage.setItem('libraryFiles',JSON.stringify(libraryFiles));localStorage.setItem('libraryRoot',libraryRoot)}
  function libraryHash(text){let h=2166136261;for(let i=0;i<text.length;i++)h=Math.imul(h^text.charCodeAt(i),16777619);return (h>>>0).toString(16).padStart(8,'0')}
  let documentResponse={documentId:'test-doc-id',title:'飞书回归文档',revision:2,blocks:[
    {id:'block-a',type:2,text:'飞书原文',editable:true},{id:'block-b',type:12,text:'只读段落',editable:false}]};
  let deferrals=new Map();
  window.fixture={requests:[],updates:[],files:[],confirmations:[],cancels:[],nextConfirmation:true,openedFolder:'',update:null,openedUrl:'',clearedCache:false,autostart:false,
    git:{branch:'main',authorName:'',authorEmail:'',worktreeRoot:'',checkCommand:''},cleanedWorktree:false,
    oauth:[{url:'https://mcp.example.test/mcp',connected:true,refreshable:true,issuer:'https://login.example.test',scope:'tools:read'}],
    failWrites:false,hold:false,release(result){
      for(const [id,entry] of deferrals){deferrals.delete(id);f.hold=false;entry.resolve({model:cfg.ai?.model||'fixture',...result});return true;}
      f.hold=false;return false;
    },changeRemote(){documentResponse.revision++;}};
  const f=window.fixture;
  async function dispatch(method,a) {
    switch(method) {
      case 'expert.profile': (f.profileReads??=[]).push(a.id);return window.readExpertProfile(a.id);
      case 'skill.contentGuide': return window.readContentGuide(a.id);
      case 'skill.weeklyGuide': return window.readWeeklyGuide();
      case 'crossref.search': return [{title:['检索回归'],published:{'date-parts':[[2024]]},DOI:'10.1234/example'}];
      case 'local.status':return (f.grants??={})[a.chat]??={folder:'',mode:'review',version:'v1'};
      case 'local.folder':{const g=f.grants[a.chat];g.folder=a.action==='pick'?'C:/资料':'';g.mode='review';return g;}
      case 'local.mode':{const g=f.grants[a.chat];g.mode=a.mode;return g;}
      case 'native.navigation': f.chrome=a;return false;
      case 'native.theme': f.theme=a.theme;return true;
      case 'native.zoom': f.zoom=a.factor;return true;
      case 'native.schedule.state': f.backgroundSchedule=a.enabled; return true;
      case 'native.schedule.foreground': return f.scheduleForeground??true;
      case 'native.autostart.get': return {enabled:f.autostart};
      case 'native.autostart.set': f.autostart=a.enabled===true; return {enabled:f.autostart};
      case 'workspace.load': return ws;
      case 'workspace.export': return JSON.stringify({threads:[],documents:[],studio:{},settings:{},schemaVersion:1});
      case 'schedule.run.read': return JSON.parse(localStorage.getItem('scheduled-run-'+a.id)||'null');
      case 'schedule.run.write': localStorage.setItem('scheduled-run-'+a.id,JSON.stringify(a.value));return true;
      case 'schedule.run.claim': {
        const key='scheduled-claim-'+JSON.stringify([a.plan,a.slot]);
        if(!localStorage.getItem(key))localStorage.setItem(key,a.id);
        return localStorage.getItem(key)===a.id;
      }
      case 'schedule.run.remove': localStorage.removeItem('scheduled-run-'+a.id);return true;
      case 'schedule.run.artifact': {
        const previous=localStorage.getItem('scheduled-artifact-'+a.id);
        if(previous!==null&&previous!==a.text)throw Error('测试产物已改变');
        localStorage.setItem('scheduled-artifact-'+a.id,a.text);return true;
      }
      case 'schedule.run.preview': return {kind:'markdown',name:'定时任务结果.md',body:{text:localStorage.getItem('scheduled-artifact-'+a.id)}};
      case 'mcp.discover': return {serverName:'工单工具',count:1,tools:[{name:'lookup',description:'查工单',inputSchema:{type:'object'}}]};
      case 'mcp.oauth.list': return (f.oauth||[]).map(x=>({...x}));
      case 'mcp.oauth.forget': f.oauth=(f.oauth||[]).filter(x=>x.url!==a.url); return {connected:false};
      case 'mcp.call':
        if(a.confirmed&&a.name==='search_cloudflare_documentation')return {text:'<result><title>Workers 文档</title><text>参考正文</text></result>',isError:false};
        if(!a.confirmed||a.name!=='lookup')throw Error('unconfirmed tool');return {text:'工单回归结果',isError:false};
      case 'workspace.update':
        if(f.failWrites)throw Error('测试磁盘错误');
        ws[a.section]=structuredClone(a.value);ws.revision++;
        localStorage.setItem('workspace',JSON.stringify(ws));return {revision:ws.revision};
      case 'workspace.info': return {version:'0.1.0',dataDir:'test',schemaVersion:1};
      case 'diagnostics.info': return {version:'1.0.0',runtime:'.NET Framework 4.8',os:'Windows 10',os64:true,process64:true,webView2:'120.0.0.0',culture:'zh-CN',timezone:'Asia/Shanghai',appDir:'C:\\app',dataDir:'C:\\data',logsDir:'C:\\data\\logs',configFile:'C:\\data\\connections.v1.dpapi',configExists:true,workspaceBytes:1024,logBytes:512};
      case 'diagnostics.openFolder': f.openedFolder=a.target;return true;
      case 'storage.info': return {workspaceDir:'C:\\data',webViewDir:'C:\\data\\WebView',workspaceBytes:2048,configBytes:1024,ledgerBytes:512,logBytes:256,webViewBytes:f.clearedCache?0:1048576,taskWorktrees:{count:2,bytes:2048,partial:false}};
      case 'storage.clearCache': f.clearedCache=true; return {freedBytes:1048576,failed:0};
      case 'git.defaults.get': return {...f.git};
      case 'git.defaults.set': Object.assign(f.git,a); return {...f.git};
      case 'git.worktrees.info': return f.cleanedWorktree?{count:0,paths:[],partial:false}:{count:1,paths:['C:\\repo.qiyao-worktrees\\orphan'],partial:false};
      case 'git.worktrees.clean': f.cleanedWorktree=true; return {deleted:a.paths.length,failed:0};
      case 'update.check': return f.update || {configured:false,current:'0.1.0'};
      case 'web.openResult': f.openedUrl=a.url; return true;
      case 'config.get': return cfg;
      case 'gateway.test': return {ok:true};
      case 'ai.test': return {ok:true,vision:!!a.vision};
      case 'ai.models': return [{id:'text-from-catalog',name:'目录文本',vision:false,contextWindow:16384},
        {id:'vision-from-catalog',name:'目录视觉',vision:true,contextWindow:32768,maxOutputTokens:4096}];
      case 'gateway.read':
        if(a.service==='github' && a.query==='roadmap')return {repositories:[{full_name:'sample/roadmap',html_url:'https://github.com/sample/roadmap'}]};
        throw Error('未知查询');
      case 'feishu.test':return {ok:true};
      case 'config.set':
        if(a.gateway)cfg.gateway={baseUrl:a.gateway.baseUrl,hasSecret:!!a.gateway.secret};
        if(a.feishu){cfg.feishu={appId:a.feishu.appId,region:a.feishu.region||'feishu',hasSecret:a.feishu.clearSecret?false:!!a.feishu.secret||cfg.feishu.hasSecret};}
        if(a.provider){
          const p=a.provider;
          cfg.modelProviders??=[];
          if(p.action==='save'){
            const models=p.models||[{id:p.model,vision:!!p.vision}];
            const index=cfg.modelProviders.findIndex(item=>item.id===p.id);
            const old=cfg.modelProviders[index];
            const preferred=p.id===cfg.activeProviderId?cfg.activeModel:old?.model;
            const model=models.find(m=>m.id===(p.modelEdit&&p.modelEdit.from===preferred?p.modelEdit.to:preferred))||models[0];
            const entry={id:p.id||crypto.randomUUID(),name:p.name,baseUrl:p.baseUrl,model:model.id,vision:model.vision,models,preset:p.preset,
              hasKey:!p.clearKey&&(!!p.key||old?.baseUrl===p.baseUrl&&old.hasKey)};
            if(index<0)cfg.modelProviders.push(entry);else cfg.modelProviders[index]=entry;
            cfg.activeProviderId ||= entry.id;
            if(cfg.activeProviderId===entry.id)cfg.activeModel=model.id;
          }
          if(p.action==='select'){cfg.activeProviderId=p.id;cfg.activeModel=p.model;}
          if(p.action==='remove'){
            cfg.modelProviders=cfg.modelProviders.filter(item=>item.id!==p.id);
            if(cfg.activeProviderId===p.id)cfg.activeProviderId=cfg.modelProviders[0]?.id||'';
          }
          const active=cfg.modelProviders.find(item=>item.id===cfg.activeProviderId);
          const model=active?.models.find(m=>m.id===cfg.activeModel)||active?.models[0];
          cfg.ai=active?{...active,model:model?.id,vision:!!model?.vision}:{};
          cfg.activeModel=cfg.ai.model;
        }
        if(a.ai){cfg.ai={baseUrl:a.ai.baseUrl,model:a.ai.model,hasKey:!!a.ai.key};}
        localStorage.setItem('config',JSON.stringify(cfg));return cfg;
      case 'file.open': return f.nextFile || {name:'引用测试.txt',text:'测试附件唯一内容，仅在发送时引用。'};
      case 'file.save': f.files.push(a);return {saved:true};
      case 'native.confirm':
        f.confirmations.push(a);let answer=f.nextConfirmation;f.nextConfirmation=true;return answer;
      case 'ai.chat':
        f.requests.push(structuredClone(a));if(f.hold){if(a.stream)listener({data:{event:'ai-delta',requestId:a.requestId,text:'已收到的片段'}});return new Promise((resolve,reject)=>deferrals.set(a.requestId,{resolve,reject}));}
        if(a.messages[0].content.includes('正在七曜中制作一份可编辑作品'))return {model:cfg.ai.model,text:JSON.stringify({title:'回归作品',body:'## 概览\n首例 & 说明\n## 下一步\n准备材料'})};
        if(f.answerAgent && a.piTurn && a.tools.length)return {model:cfg.ai.model,...f.answerAgent(a)};
        if(a.messages[0].content.includes('段落修改')){
          const data=JSON.parse(a.messages[1].content);
          return {model:cfg.ai.model,text:JSON.stringify({changes:data.document.blocks.map(b=>({id:b.id,text:b.text+'修订'}))})};
        }
        if(a.messages[0].content.includes('本轮需要起草文档'))return {model:cfg.ai.model,text:f.draftReply||JSON.stringify({type:'document',title:'项目周报',body:'本周结论与进展'})};
        return {model:cfg.ai.model,text:'界面回归回复 '+f.requests.length};
      case 'ai.cancel':
        f.cancels.push(a.requestId);
        const cb=deferrals.get(a.requestId);if(cb){deferrals.delete(a.requestId);cb.reject(Error('cancelled'));}
        return {cancelled:!!cb};
      case 'feishu.read': return structuredClone(documentResponse);
      case 'library.info': return {root:libraryRoot,fallback:false};
      case 'library.reveal': f.reveals=(f.reveals||0)+1;return true;
      case 'library.pick': return f.nextFolder||null;
      case 'library.relocate': libraryRoot=a.destination;librarySave();return {root:libraryRoot};
      case 'library.list': return Object.keys(libraryFiles).map(relativePath=>({relativePath,hash:libraryHash(libraryFiles[relativePath])}));
      case 'library.read': {
        if(!Object.prototype.hasOwnProperty.call(libraryFiles,a.relativePath))return {relativePath:a.relativePath,missing:true,hash:'',text:''};
        const text=libraryFiles[a.relativePath];
        return {relativePath:a.relativePath,missing:false,hash:libraryHash(text),text};
      }
      case 'library.write': {
        const ext=a.extension==='.txt'?'.txt':'.md';
        let path=String(a.relativePath||'').replace(/\\/g,'/');
        const readOnly=!!a.readOnly;
        if(!path){
          let base=String(a.title||'未命名').replace(/[\\/:*?"<>|]/g,'_').trim().replace(/[. ]+$/,'').slice(0,80)||'未命名';
          const folder=readOnly?'只读/':'';
          path=folder+base+ext;let n=2;
          while(Object.prototype.hasOwnProperty.call(libraryFiles,path))path=folder+base+' '+(n++)+ext;
        }
        const exists=Object.prototype.hasOwnProperty.call(libraryFiles,path);
        const hash=exists?libraryHash(libraryFiles[path]):'';
        if(path.startsWith('只读/')&&exists)throw Error('这份文档只能查阅。');
        if(exists&&(a.expectedHash||'')!==hash)throw Error('文件已在磁盘上更新。');
        if(!exists&&a.expectedHash)throw Error('文件已不在资料库文件夹中。');
        libraryFiles[path]=String(a.text??'');librarySave();
        return {relativePath:path,hash:libraryHash(libraryFiles[path])};
      }
      case 'feishu.update':
        if(!a.confirmed||a.revision!==documentResponse.revision)throw Error('文档版本已变化');
        for(const c of a.changes){const b=documentResponse.blocks.find(b=>b.id===c.id);
          if(!b.editable||b.text!==c.oldText)throw Error('原文已变化');b.text=c.text;}
        f.updates.push(structuredClone(a));documentResponse.revision++;
        return structuredClone(documentResponse);
      default:
        if(method==='project.read'&&a.operation==='rule')return {rule:null};
        throw Error('未实现的测试调用 '+method);
    }
  }
  window.chrome.webview={
    addEventListener(type,cb){if(type==='message')listener=cb;},
    async postMessage({id,method,args}){
      try{const result=await dispatch(method,args);
        queueMicrotask(()=>listener({data:{id,ok:true,result:structuredClone(result)}}));
      }catch(e){queueMicrotask(()=>listener({data:{id,ok:false,error:e.message}}));}
    }
  };
})();"""


def run(page, web, shots):
    errors = []
    page.on('pageerror', lambda e: errors.append(str(e)))
    page.goto((web / 'index.html').as_uri())
    prompt, send = page.locator('#qy-prompt'), page.locator('#qy-send')
    dialog, doc = page.locator('#qy-dialog'), page.locator('#qy-doc')

    def ready():
        expect(page.locator('body')).to_have_attribute('data-ready', 'true')
        page.evaluate('QyStudio.ready')

    def click(scope, name):
        if hasattr(scope,'element_handle') and scope.get_attribute('data-extension'):
            scope.hover()
        scope.get_by_role('button', name=name, exact=True).click()

    def palette(name):
        page.keyboard.press('Control+k')
        search = dialog.get_by_role('searchbox')
        search.fill(name)
        dialog.locator('.qy-row').filter(has=page.get_by_text(name, exact=True)).click()

    def submit(text):
        page.wait_for_function("!QyApp.busy()")
        prompt.fill(text)
        send.click()

    def assert_note(text):
        expect(page.locator('#qy-alert')).to_contain_text(text)

    def check_home_width():
        assert page.evaluate('document.documentElement.scrollWidth<=innerWidth')

    def capture(name):
        if shots:
            shots.mkdir(parents=True, exist_ok=True)
            page.screenshot(path=str(shots / (name+'.png')))

    ready()
    folder=page.locator('#qy-folder');access=page.locator('#qy-access')
    folder.click()
    page.get_by_role('menuitem',name='打开本机文件夹…',exact=False).click()
    expect(folder).to_contain_text('资料')
    access.click()
    page.get_by_role('menuitemradio',name='自动审核',exact=False).click()
    expect(access).to_contain_text('自动审核')
    access.click()
    page.keyboard.press('Escape')
    expect(page.locator('#qy-access-menu')).not_to_be_visible()
    folder.click()
    page.get_by_role('menuitem',name='切回对话沙箱').click()
    expect(folder).to_contain_text('对话沙箱')
    assert page.evaluate("QyStudio.listCapabilities().length===0 && !QyStudio.installed('feishu')")
    # An existing workspace without extension records used to receive the entire built-in catalog.
    page.evaluate("""() => {const ws=JSON.parse(localStorage.workspace);
        delete ws.studio.installedExtensions;delete ws.studio.enabledExtensions;delete ws.studio.extensionPins;
        ws.revision=9;localStorage.workspace=JSON.stringify(ws);}""")
    page.reload()
    ready()
    assert page.evaluate("Object.keys(studioExtensionCatalog).filter(QyStudio.installed).sort().join()===[QyCodingWorkflow.id,QyFoundation.id].sort().join()")
    capture('home')
    expect(page.locator('.qy-top, #nv-crumb')).to_have_count(0)
    check_home_width()
    rail=page.locator('#qy-rail')
    expect(page.locator('body')).to_have_class(re.compile('motion-ready'))
    assert rail.evaluate("e=>getComputedStyle(e).transitionProperty.includes('transform') && parseFloat(getComputedStyle(e).transitionDuration)>0")
    page.emulate_media(reduced_motion='reduce')
    assert rail.evaluate("e=>parseFloat(getComputedStyle(e).transitionDuration)===0")
    page.emulate_media(reduced_motion='no-preference')
    expect(rail.locator('.nv-brandrow,.qy-brandmark,#nv-home')).to_have_count(0)
    profiles = rail.get_by_role('group', name='工作模式').bounding_box()
    assert 0 <= profiles['y'] - rail.bounding_box()['y'] <= 16
    assert 0 <= rail.locator('#qy-new').bounding_box()['y'] - profiles['y'] - profiles['height'] <= 18
    click(rail,'收起侧栏')
    expect(rail).to_be_hidden()
    layout=page.locator('#qy-layout')
    expect(layout).to_have_css('margin-left','0px')
    assert layout.bounding_box()['x']==0
    page.reload()
    ready()
    expect(rail).to_be_hidden()
    click(page,'展开侧栏')
    page.set_viewport_size({'width':375,'height':700})
    click(page,'展开侧栏')
    expect(rail).to_be_visible()
    click(rail,'扩展中心')
    expect(rail).to_be_hidden()
    expect(page.locator('#qy-page')).to_be_visible()
    page.keyboard.press('Control+b')
    click(rail,'新建任务')
    expect(rail).to_be_hidden()
    plus=page.locator('#qy-plus')
    menu=page.locator('#qy-composer-menu')
    plus.click()
    expect(menu).to_be_in_viewport(ratio=1)
    expect(menu.get_by_role('menuitem',name='连接器')).to_have_count(0)
    menu.get_by_role('menuitem',name='模式').focus()
    page.keyboard.press('ArrowRight')
    expect(menu.get_by_role('menuitemradio',name='通用对话')).to_be_checked()
    page.keyboard.press('ArrowLeft')
    expect(menu.get_by_role('menuitem',name='模式')).to_be_focused()
    page.keyboard.press('Escape')
    expect(plus).to_be_focused()
    page.set_viewport_size({'width':1280,'height':800})
    expect(rail).to_be_visible()
    prompt.fill('切换页面后要保留的草稿')
    click(rail,'扩展中心')
    center=page.locator('#qy-page')
    expect(center.get_by_role('article')).to_have_count(0)
    click(center,'扩展市场')
    categories=center.get_by_role('group',name='筛选扩展')
    assert categories.get_by_role('button').all_text_contents()==['专家','技能','插件','连接器']
    for kind in ['技能','插件','连接器','专家']:
        click(categories,kind)
        cards=center.get_by_role('article')
        expect(cards.first).to_be_visible()
        assert cards.evaluate_all("(cards,kind)=>cards.every(card=>card.dataset.kind===kind && card.querySelector('footer.ec-card-foot .ec-actions'))",kind)
        expect(center.locator('.ec-subhead')).to_have_count(0)
    expect(center.locator('.ec-expert')).to_have_count(12)
    expect(center.get_by_role('searchbox')).to_be_visible()
    expect(center.get_by_role('button',name='显示更多专家')).to_be_visible()
    capture('extensions')
    page.evaluate('QyApp.flush()')
    page.evaluate("""() => {const ws=JSON.parse(localStorage.workspace);
        const retired=['feishu','wecom','local-search','brief-skill'];
        for(const k of ['enabledExtensions','installedExtensions','extensionPins'])ws.studio[k]=retired;
        ws.documents.push({id:'archive',kind:'feishu',title:'旧版飞书副本',revision:2,blocks:[
          {id:'first',text:'已经保存的正文',editable:true}]});
        ws.threads[0].mode={kind:'capability',id:'local-search',name:'在文件中找原句'};
        localStorage.workspace=JSON.stringify(ws);}""")
    page.reload()
    ready()
    assert page.evaluate("['enabledExtensions','installedExtensions','extensionPins'].every(k=>JSON.parse(localStorage.workspace).studio[k].length===0)")
    assert page.evaluate("!Object.keys(studioExtensionCatalog).some(isRetiredExtension) && QyStudio.listCapabilities().length===0 && QyStudio.listPinned().length===0")
    assert page.evaluate("JSON.parse(localStorage.workspace).threads[0].mode.kind==='chat'")
    assert page.evaluate("""async()=> (await runStudioEmployee({steps:[{type:'tool',toolId:'feishu'}]},'检查',
        {context:{enabledExtensions:['feishu']}})).blocked""")
    def title_command(command):
        page.evaluate("key=>dispatchEvent(new CustomEvent('qy:window-command',{detail:{command:key}}))",command)
    expect(prompt).to_have_value('切换页面后要保留的草稿')
    title_command('docs')
    expect(center).to_contain_text('旧版飞书副本')
    assert page.evaluate('fixture.chrome.back && !fixture.chrome.forward')
    title_command('back')
    expect(prompt).to_be_visible()
    expect(prompt).to_have_value('切换页面后要保留的草稿')
    title_command('forward')
    expect(center).to_contain_text('旧版飞书副本')
    title_command('back')
    title_command('sidebar')
    expect(rail).to_be_hidden()
    title_command('sidebar')
    expect(rail).to_be_visible()
    plus.click()
    expect(menu.get_by_role('menuitem',name='连接器')).to_have_count(0)
    capture('composer-menu')
    page.keyboard.press('Escape')
    submit('本机保密任务；确认采购；确认采购')
    expect(dialog).to_contain_text('选择处理方式')
    dialog.get_by_text('用本地清单处理', exact=True).click()
    expect(prompt).to_have_value('本机保密任务；确认采购；确认采购')
    send.click()
    expect(page.locator('article .qy-msg')).to_have_text('☐ 本机保密任务☐ 确认采购')
    assert page.evaluate('fixture.requests.length') == 0

    palette('资料库')
    click(center, '新建')
    click(center, '新建文档')
    dialog.get_by_label('文档名称').fill('编辑回归')
    dialog.get_by_label('正文').fill('第一段\n第二段')
    click(dialog, '保存文档')
    reader=center.locator('.lib-reader')
    expect(reader.get_by_role('heading', name='编辑回归')).to_be_visible()
    expect(page.locator('#qy-layout')).to_be_hidden()
    click(reader, '编辑')
    click(reader, '编辑第 1 段')
    dialog.get_by_label('第 1 段').fill('修改后的第一段')
    click(dialog, '预览修改')
    expect(reader.locator('.before')).to_have_text('第一段')
    expect(reader.locator('.after')).to_have_text('修改后的第一段')
    capture('review')
    expect(rail.locator('#qy-new')).to_be_in_viewport()
    click(reader, '写入选中 1 段')
    expect(reader.locator('.qy-par').first).to_have_text('修改后的第一段')
    click(reader, '撤回上次写入')
    expect(reader.locator('.qy-par').first).to_have_text('第一段')
    click(reader, '导出文本')
    assert page.evaluate('fixture.files[0].text') == '第一段\n第二段'

    for width in (375, 760, 860):
        page.set_viewport_size({'width':width,'height':700})
        check_home_width()
        close=reader.get_by_role('button', name='关闭文档')
        close.scroll_into_view_if_needed()
        expect(close).to_be_in_viewport()
    page.set_viewport_size({'width':1280,'height':800})
    click(reader,'关闭文档')

    expect(rail.locator('#qy-history')).to_have_count(0)
    task=rail.locator('.nv-task-row').first
    task.hover()
    task.click(button='right')
    task_menu=page.get_by_role('menu',name='任务操作')
    expect(task_menu).to_be_visible()
    if shots:page.screenshot(path=str(shots/'task-menu.png'),animations='disabled')
    expect(task_menu).to_be_visible()
    assert rail.locator('.nv-recents').evaluate('e=>e.scrollWidth===e.clientWidth')
    page.keyboard.press('Escape')
    expect(task_menu).not_to_be_visible()
    task.click(button='right')
    task_menu.get_by_role('menuitem',name='重命名').click()
    dialog.get_by_label('对话名称').fill('我的项目')
    click(dialog, '保存')
    expect(dialog).not_to_be_visible()
    task.click(button='right')
    page.evaluate('fixture.nextConfirmation=false')
    task_menu.get_by_role('menuitem',name='删除任务').click()
    expect(task).to_contain_text('我的项目')
    assert page.evaluate("fixture.confirmations.at(-1).title==='删除「我的项目」？' && fixture.confirmations.at(-1).danger && fixture.confirmations.at(-1).action==='删除任务'")
    task.get_by_role('button',name='我的项目',exact=True).click()
    expect(page.locator('#qy-title h1')).to_have_text('我的项目')
    page.evaluate('QyApp.flush()')
    page.reload()
    ready()
    expect(page.locator('#qy-title h1')).to_have_text('我的项目')
    palette('资料库')
    center.locator('.lib-doc-card',has_text='编辑回归').click()
    expect(center.locator('.lib-reader')).to_contain_text('第一段')
    click(center.locator('.lib-reader'),'关闭文档')

    rail=page.locator('#qy-rail')
    studio=page.locator('#qy-page')
    for tab in ('资料库','扩展中心','定时任务','助理'):
        click(rail,tab)
        expect(rail.get_by_role('button',name=tab,exact=True)).to_have_attribute('aria-current','page')
    expect(prompt).to_be_visible()
    expect(rail.locator('[data-route][title]')).to_have_count(0)
    expect(rail.locator('kbd')).to_have_count(0)
    expect(page.get_by_text('用本地清单开始',exact=True)).to_have_count(0)
    click(rail,'扩展中心')
    click(studio,'工作流')
    expect(studio.get_by_text('旧版示例',exact=True)).to_have_count(0)
    expect(studio.get_by_role('button',name='编辑资料整理员')).to_be_visible()
    assert studio.locator('.fx-card').first.bounding_box()['width']<=365
    if shots:page.screenshot(path=str(shots/'agents.png'))
    click(studio,'创建工作流')
    studio.get_by_label('名称',exact=True).fill('验收助理')
    studio.get_by_label('职责').fill('提取第一项验收事项')
    studio.get_by_label('起始流程').select_option('extract')
    click(studio,'创建并编辑节点')
    studio.get_by_label('整理方式').select_option('first')
    click(studio,'保存设置')
    click(studio,'在接收输入之后插入节点')
    click(studio,'添加条件分支')
    studio.get_by_label('匹配文字').fill('验收')
    click(studio,'保存设置')
    click(studio,'预览')
    studio.get_by_label('用户输入',exact=True).fill('验收界面。整理纪要。')
    click(studio,'开始试跑')
    expect(studio.locator('.fx-result > .fx-output')).to_have_text('验收界面')
    click(studio,'在条件分支的否分支插入节点')
    studio.get_by_role('searchbox',name='查找节点').fill('模板')
    click(studio,'添加模板转换')
    studio.get_by_label('文本模板',exact=True).fill('待审核：{{输入}}')
    click(studio,'保存设置')
    click(studio,'预览')
    studio.get_by_label('用户输入',exact=True).fill('其他')
    click(studio,'开始试跑')
    expect(studio.locator('.fx-result > .fx-output')).to_have_text('待审核：其他')
    studio.get_by_label('用户输入',exact=True).fill('验收通过。第二条。')
    click(studio,'开始试跑')
    expect(studio.locator('.fx-result > .fx-output')).to_have_text('验收通过')
    click(studio,'编辑节点 模板转换')
    click(studio,'删除节点')
    expect(studio.get_by_role('button',name='编辑节点 模板转换')).to_have_count(0)
    click(studio,'撤销')
    expect(studio.get_by_role('button',name='编辑节点 模板转换')).to_be_visible()
    source=studio.get_by_role('button',name='连接接收输入的下游',exact=True)
    destination=studio.get_by_role('button',name='编辑节点 模板转换',exact=True)
    source.drag_to(destination)
    click(studio,'预览')
    studio.get_by_label('用户输入',exact=True).fill('验收通过')
    click(studio,'开始试跑')
    expect(studio.locator('.fx-result > .fx-output')).to_have_text('验收通过')
    expect(destination).to_have_attribute('data-run','success')
    expect(studio.get_by_role('button',name='编辑节点 条件分支',exact=True)).to_have_attribute('data-run','success')
    click(studio,'撤销')
    click(studio,'返回我的工作流')
    click(studio,'编辑资料整理员')
    nodes=studio.locator('.fx-node')
    original=nodes.all_inner_texts()
    target=nodes.nth(1)
    target.scroll_into_view_if_needed()
    target_box=target.bounding_box()
    start=(target_box['x']+25,target_box['y']+24)
    page.mouse.move(*start);page.mouse.down();page.mouse.move(start[0]+50,start[1]+72,steps=10);page.mouse.up()
    moved=target.evaluate('(n)=>[n.style.left,n.style.top]')
    assert int(moved[1][:-2])>110
    target.click()
    expect(studio.get_by_label('整理方式')).to_have_value('list')
    page.evaluate('QyStudio.flush()')
    page.reload()
    ready()
    click(rail,'扩展中心')
    click(studio,'工作流')
    click(studio,'编辑验收助理')
    expect(studio.get_by_role('button',name='编辑节点 条件分支')).to_contain_text('验收')
    expect(studio.get_by_role('button',name='编辑节点 按句整理')).to_contain_text('保留首条')
    click(studio,'返回我的工作流')
    click(studio,'编辑资料整理员')
    expect(nodes.nth(2)).to_contain_text('请你核对')
    assert nodes.nth(1).evaluate('(n)=>[n.style.left,n.style.top]')==moved
    assert nodes.all_inner_texts()==original
    nodes.nth(1).click()
    if shots:page.screenshot(path=str(shots/'workflow.png'),animations='disabled')
    studio.locator('.fx-more > summary').click()
    click(studio,'在对话中使用')
    submit('周五交付；组织验收')
    expect(page.get_by_role('button',name='确认并继续')).to_be_visible()
    page.evaluate('QyApp.flush()')
    page.reload()
    ready()
    click(page, '确认并继续')
    expect(page.get_by_role('button',name='确认并继续')).to_have_count(0)
    assert page.evaluate('fixture.requests.length') == 0

    palette('模型设置')
    settings=page.locator('#qy-settings')
    expect(settings).to_be_visible()
    expect(settings.locator('nav button')).to_have_count(21)
    click(settings,'快捷键')
    shortcut_rows=settings.locator('.qs-shortcut')
    expect(shortcut_rows).to_have_count(6)
    for name,key in [('搜索命令','Ctrl + K'),('新建对话','Ctrl + N'),('复制最近回复','Ctrl + Alt + C'),
      ('复制最近提问','Ctrl + Alt + Shift + C'),('收起或展开侧栏','Ctrl + B'),('打开或关闭右侧面板','Ctrl + Shift + B')]:
        row=shortcut_rows.filter(has_text=name)
        expect(row).to_contain_text(name)
        expect(row.locator('kbd')).to_have_text(key)
    new_chat=shortcut_rows.filter(has_text='新建对话')
    new_chat.get_by_role('button',name='修改',exact=True).click()
    expect(new_chat.locator('kbd')).to_have_text('按下快捷键…')
    page.keyboard.press('Control+Alt+N')
    page.wait_for_function("QyApp.preferences().shortcuts.newChat==='Ctrl+Alt+N'")
    expect(new_chat.locator('kbd')).to_have_text('Ctrl + Alt + N')
    new_chat.get_by_role('button',name='修改',exact=True).click()
    page.keyboard.press('Control+k')
    expect(settings.get_by_role('status')).to_contain_text('与「搜索命令」冲突，请换一个组合。')
    assert page.evaluate("QyApp.preferences().shortcuts.newChat") == 'Ctrl+Alt+N'
    page.keyboard.press('Escape')
    assert page.evaluate("QyApp.preferences().shortcuts.newChat") == 'Ctrl+Alt+N'
    expect(new_chat.locator('kbd')).to_have_text('Ctrl + Alt + N')
    assert page.evaluate("QyKeys.matches({ctrlKey:true,altKey:true,shiftKey:false,metaKey:false,key:'n'},'newChat')")
    assert not page.evaluate("QyKeys.matches({ctrlKey:true,altKey:false,shiftKey:false,metaKey:false,key:'n'},'newChat')")
    click(settings,'恢复默认快捷键')
    page.wait_for_function("QyApp.preferences().shortcuts.newChat==='Ctrl+N'")
    expect(new_chat.locator('kbd')).to_have_text('Ctrl + N')
    click(settings,'模型')
    settings.get_by_role('button',name='＋ 添加模型',exact=True).click()
    settings.get_by_label('提供商名称').fill('测试模型')
    settings.get_by_label('服务根地址').fill('http://localhost:12345/v1')
    settings.get_by_label('手动添加模型 ID').fill('ui-test-model')
    click(settings,'保存')
    expect(settings.get_by_role('status')).to_contain_text('已保存')
    click(settings,'飞书文档')
    service_region=settings.get_by_label('服务区域')
    expect(service_region).to_have_value('feishu')
    service_region.select_option('lark')
    settings.get_by_label('应用 App ID').fill('cli_fixture')
    settings.get_by_label('应用 App Secret').fill('fixture-secret')
    click(settings,'保存')
    expect(settings.get_by_role('status')).to_contain_text('已保存')
    assert page.evaluate("JSON.parse(localStorage.config).feishu.region")=='lark'
    click(settings,'凭据与密钥')
    expect(settings).to_contain_text('测试模型')
    expect(settings).to_contain_text('cli_fixture')
    expect(settings).to_contain_text('已授权')
    click(settings,'为 测试模型 添加密钥')
    secret_modal=page.locator('#qy-credentials-secret')
    secret_modal.get_by_label('新密钥').fill('sk-ui-fixture')
    click(secret_modal,'保存')
    page.wait_for_function("JSON.parse(localStorage.config).modelProviders[0].hasKey===true")
    click(settings,'删除 测试模型 的密钥')
    page.wait_for_function("JSON.parse(localStorage.config).modelProviders[0].hasKey===false")
    assert 'sk-ui-fixture' not in settings.inner_text()
    click(settings,'解除 https://mcp.example.test/mcp 的绑定')
    page.wait_for_function("fixture.oauth.length===0")
    expect(settings).to_contain_text('暂无已授权的 MCP 连接。')
    click(settings,'高级与诊断')
    expect(settings).to_contain_text('1.0.0')
    expect(settings).to_contain_text('C:\\data')
    expect(settings).to_contain_text('WebView2')
    click(settings,'打开日志目录')
    page.wait_for_function("fixture.openedFolder==='logs'")
    files_before=page.evaluate('fixture.files.length')
    click(settings,'导出诊断信息')
    page.wait_for_function(f'fixture.files.length>{files_before}')
    assert page.evaluate("fixture.files.at(-1).kind==='diagnostic'")
    assert '1.0.0' in page.evaluate("fixture.files.at(-1).text")
    assert '七曜诊断信息' in page.evaluate("fixture.files.at(-1).text")
    page.evaluate('fixture.nextConfirmation=true')
    click(settings,'重置本机偏好')
    page.wait_for_function("QyApp.preferences().font==='14'")
    assert page.evaluate("QyApp.preferences().name===''")
    click(settings,'关于与更新')
    expect(settings).to_contain_text('0.1.0')
    expect(settings).to_contain_text('Windows 桌面版')
    expect(settings).to_contain_text('AGPL-3.0-only')
    click(settings,'查看源码')
    page.wait_for_function("fixture.openedUrl==='https://github.com/xushuodasd/qiyao-desktop-oss'")
    click(settings,'检查更新')
    expect(settings).to_contain_text('未配置更新清单')
    page.evaluate("fixture.update={configured:true,current:'0.1.0',version:'0.22.0',notes:'新增更新检查。',url:'https://example.test/download',releasesUrl:'https://example.test/releases'}")
    click(settings,'检查更新')
    expect(settings).to_contain_text('发现新版本 0.22.0')
    expect(settings).to_contain_text('新增更新检查')
    click(settings,'下载新版本')
    page.wait_for_function("fixture.openedUrl==='https://example.test/download'")
    settings.get_by_role('button',name='发布说明',exact=True).first.click()
    page.wait_for_function("fixture.openedUrl==='https://example.test/releases'")
    settings.get_by_label('更新通道').select_option('beta')
    page.wait_for_function("QyApp.preferences().updateChannel==='beta'")
    click(settings,'设备存储与清理')
    expect(settings).to_contain_text('2 个任务工作树')
    expect(settings).to_contain_text('1.0 MB')
    page.evaluate('fixture.nextConfirmation=true')
    click(settings,'清理缓存')
    page.wait_for_function('fixture.clearedCache===true')
    expect(settings.get_by_role('status')).to_contain_text('已清理')
    cache_region=settings.get_by_role('region',name='缓存')
    expect(cache_region).not_to_contain_text('1.0 MB')
    expect(cache_region).to_contain_text('0 B')
    click(settings,'数据控制')
    expect(settings).to_contain_text('数据用途')
    expect(settings).to_contain_text('当前版本尚未接入统计服务')
    settings.get_by_label('使用统计').select_option('on')
    page.wait_for_function("QyApp.preferences().usageStats==='on'")
    settings.get_by_label('使用统计').select_option('off')
    page.wait_for_function("QyApp.preferences().usageStats==='off'")
    files_before=page.evaluate('fixture.files.length')
    click(settings,'导出全部数据')
    page.wait_for_function(f'fixture.files.length>{files_before}')
    assert page.evaluate("fixture.files.at(-1).kind==='backup'")
    assert 'threads' in page.evaluate("fixture.files.at(-1).text")
    click(settings,'删除全部本机数据')
    delete_modal=page.locator('#qy-data-delete')
    expect(delete_modal).to_be_visible()
    expect(delete_modal).to_contain_text('输入')
    expect(delete_modal).to_contain_text('删除')
    delete_modal.get_by_role('button',name='取消',exact=True).click()
    expect(delete_modal).not_to_be_visible()
    click(settings,'Git 与工作树')
    expect(settings).to_contain_text('孤立工作树')
    expect(settings).to_contain_text('C:\\repo.qiyao-worktrees\\orphan')
    settings.get_by_label('默认分支').fill('develop')
    settings.get_by_label('提交作者名称').fill('七曜测试')
    settings.get_by_label('提交作者邮箱').fill('qiyao@example.invalid')
    settings.get_by_label('默认检查命令').fill('python tests/checks.py')
    settings.get_by_label('工作树存放目录').fill('C:\\worktrees')
    click(settings,'保存 Git 设置')
    page.wait_for_function("fixture.git.branch==='develop'")
    assert page.evaluate("fixture.git.authorName==='七曜测试'")
    assert page.evaluate("fixture.git.authorEmail==='qiyao@example.invalid'")
    assert page.evaluate("fixture.git.checkCommand==='python tests/checks.py'")
    assert page.evaluate("fixture.git.worktreeRoot==='C:\\\\worktrees'")
    click(settings,'清理孤立工作树')
    page.wait_for_function('fixture.cleanedWorktree===true')
    expect(settings).to_contain_text('没有发现孤立工作树')
    click(settings,'启动与工作模式')
    expect(settings).to_contain_text('当前默认模型')
    settings.get_by_label('开机自启').select_option('on')
    page.wait_for_function('fixture.autostart===true')
    settings.get_by_label('启动页').select_option('new')
    settings.get_by_label('默认工作模式').select_option('coding')
    settings.get_by_label('关闭窗口').select_option('on')
    click(settings,'保存启动设置')
    page.wait_for_function("QyApp.preferences().startPage==='new'")
    assert page.evaluate("QyApp.preferences().defaultWorkbench==='coding'")
    assert page.evaluate("QyApp.preferences().closeToTray==='on'")
    page.evaluate("QyApp.savePreferences({startPage:'last',defaultWorkbench:'general',closeToTray:'off'})")
    page.wait_for_function("QyApp.preferences().startPage==='last'")
    click(settings,'导入')
    expect(settings).to_contain_text('导入只在本机进行')
    def chatgpt_conversation(title,cid,created,updated):
        mapping,parent={},None
        for index,(role,text) in enumerate([('user',title+'：第一个问题'),('assistant',title+'：第一个回答')]):
            node_id=f'{cid}-{index}'
            mapping[node_id]={'id':node_id,'parent':parent,'children':[],'message':{
                'author':{'role':role},'content':{'content_type':'text','parts':[text]},'create_time':created+index}}
            if parent:mapping[parent]['children'].append(node_id)
            parent=node_id
        return {'title':title,'create_time':created,'update_time':updated,'current_node':parent,'mapping':mapping}
    payload=[chatgpt_conversation('路线规划','route',1760000000,1760000100),
        chatgpt_conversation('读书笔记','books',1760000200,1760000300)]
    with tempfile.TemporaryDirectory() as tmp:
        tmp_path=Path(tmp)
        json_file=tmp_path/'conversations.json'
        json_text=json.dumps(payload,ensure_ascii=False)
        json_file.write_text(json_text,encoding='utf8')
        file_input=settings.get_by_label('选择导入文件')
        file_input.set_input_files(str(json_file))
        items=settings.locator('.qs-import-item')
        expect(items).to_have_count(2)
        expect(settings.locator('.qs-import-badge').filter(has_text='可导入')).to_have_count(2)
        boxes=settings.locator('.qs-import-item input[type=checkbox]')
        expect(boxes).to_have_count(2)
        for index in range(2):
            expect(boxes.nth(index)).to_be_checked()
        capture('settings-import')
        page.evaluate("document.documentElement.dataset.theme='dark'")
        capture('settings-import-dark')
        page.evaluate("document.documentElement.dataset.theme='mist'")
        before=page.evaluate("JSON.parse(localStorage.workspace).threads.length")
        click(settings,'导入所选')
        page.evaluate('QyApp.flush()')
        threads=page.evaluate("JSON.parse(localStorage.workspace).threads")
        assert len(threads)==before+2
        imported=[thread for thread in threads if thread.get('title') in ('路线规划','读书笔记')]
        assert len(imported)==2
        assert {thread['title'] for thread in imported}=={'路线规划','读书笔记'}
        assert all(message.get('local') is True for thread in imported for message in thread['messages'])
        assert all(len(thread['messages'])==2 for thread in imported)
        expect(settings.get_by_role('status')).to_contain_text('已导入 2 个对话、0 条记忆。')
        copy_file=tmp_path/'conversations-copy.json'
        copy_file.write_text(json_text,encoding='utf8')
        file_input.set_input_files(str(copy_file))
        expect(settings.locator('.qs-import-item')).to_have_count(2)
        expect(settings.locator('.qs-import-badge').filter(has_text='已存在')).to_have_count(2)
        expect(settings.get_by_role('button',name='导入所选')).to_be_disabled()
        memory_file=tmp_path/'memories.txt'
        memory_file.write_text('- 每周五整理本周进展\n* 默认使用简体中文\n1. 项目截止日期是 12 月 20 日\n',encoding='utf8')
        file_input.set_input_files(str(memory_file))
        memory_row=settings.locator('.qs-import-item').filter(has_text='记忆')
        expect(memory_row).to_have_count(1)
        expect(memory_row).to_contain_text('新增 3 条')
        expect(memory_row.get_by_role('checkbox')).to_be_checked()
        click(settings,'导入所选')
        page.evaluate('QyApp.flush()')
        threads=page.evaluate("JSON.parse(localStorage.workspace).threads")
        memory_thread=next(thread for thread in threads if thread.get('title')=='导入的记忆')
        assert len([message for message in memory_thread['messages'] if message.get('memoryText')])==3
        expect(settings.get_by_role('status')).to_contain_text('已导入 0 个对话、3 条记忆。')
        file_input.set_input_files(str(memory_file))
        memory_row=settings.locator('.qs-import-item').filter(has_text='记忆')
        expect(memory_row).to_contain_text('新增 0 条')
        expect(settings.get_by_role('button',name='导入所选')).to_be_disabled()
        click(settings,'清空')
        expect(settings.locator('.qs-import-item')).to_have_count(0)
    click(settings,'关闭设置')
    palette('通用对话')
    plus.click()
    menu.get_by_role('menuitem',name='添加资料').click()
    menu.get_by_role('menuitem',name='本地文本文件').click()
    expect(page.locator('#qy-refs')).to_contain_text('引用测试.txt')
    assert page.evaluate('fixture.requests.length') == 0
    submit('分析我选的附件')
    expect(page.get_by_text('界面回归回复 1',exact=True)).to_be_visible()
    submit('继续')
    expect(page.get_by_text('界面回归回复 2',exact=True)).to_be_visible()
    msgs=page.evaluate('fixture.requests[1].messages')
    assert [m['role'] for m in msgs] == ['system','user','assistant','user']
    assert '测试附件唯一内容' in msgs[1]['content']
    assert '本机保密任务' not in json.dumps(msgs, ensure_ascii=False)
    assert '飞书文档' not in json.dumps(msgs, ensure_ascii=False)
    click(rail,'设置')
    settings.get_by_label('聊天字号').select_option('16')
    settings.get_by_label('发送快捷键').select_option('ctrl')
    capture('settings')
    click(settings,'外观')
    assert page.evaluate("QyApp.preferences().theme")=='mist'
    theme_card=lambda name: settings.locator('.qs-theme-option').filter(has_text=name)
    theme_card('夜间').click()
    page.wait_for_function("QyApp.preferences().theme==='dark'&&document.documentElement.dataset.theme==='dark'")
    assert page.evaluate("fixture.theme")=='dark'
    colors=page.evaluate("""() => {
      const el=document.querySelector('#qy-layout');
      const sum=value=>value.match(/\\d+/g).slice(0,3).reduce((total,part)=>total+Number(part),0);
      const style=getComputedStyle(el);
      return {background:sum(style.backgroundColor),text:sum(style.color)};
    }""")
    assert colors['background']+200<colors['text'], colors
    page.wait_for_timeout(260)
    capture('settings-dark')
    theme_card('跟随系统').click()
    page.wait_for_function("QyApp.preferences().theme==='system'")
    page.emulate_media(color_scheme='dark')
    page.wait_for_function("document.documentElement.dataset.theme==='dark'")
    page.emulate_media(color_scheme='light')
    page.wait_for_function("document.documentElement.dataset.theme==='mist'")
    settings.get_by_label('界面缩放').select_option('1.1')
    page.wait_for_function("QyApp.preferences().scale==='1.1'&&document.documentElement.dataset.scale==='1.1'&&fixture.zoom===1.1")
    settings.get_by_label('减少动效').select_option('reduce')
    page.wait_for_function("QyApp.preferences().motion==='reduce'&&document.documentElement.dataset.motion==='reduce'")
    settings.get_by_label('侧栏密度').select_option('compact')
    page.wait_for_function("QyApp.preferences().density==='compact'&&document.documentElement.dataset.density==='compact'")
    saved=page.evaluate("JSON.parse(localStorage.workspace).settings.preferences")
    assert saved['scale']=='1.1' and saved['motion']=='reduce' and saved['density']=='compact'
    theme_card('晨雾').click()
    page.wait_for_function("QyApp.preferences().theme==='mist'&&document.documentElement.dataset.theme==='mist'")
    settings.get_by_label('界面缩放').select_option('1')
    settings.get_by_label('减少动效').select_option('system')
    settings.get_by_label('侧栏密度').select_option('comfortable')
    page.wait_for_function("QyApp.preferences().scale==='1'&&QyApp.preferences().motion==='system'&&QyApp.preferences().density==='comfortable'&&document.documentElement.dataset.density==='comfortable'")
    click(settings,'个性化')
    settings.get_by_label('称呼').fill('小七')
    settings.get_by_label('回复风格').select_option('concise')
    settings.get_by_label('自定义指令').fill('回答先给结论，再列风险。')
    click(settings,'保存')
    page.wait_for_function("QyApp.preferences().name==='小七'")
    saved=page.evaluate("JSON.parse(localStorage.workspace).settings.preferences")
    assert saved['name']=='小七' and saved['style']=='concise' and saved['instructions']=='回答先给结论，再列风险。'
    settings.get_by_label('记忆').select_option('off')
    page.wait_for_function("QyApp.preferences().memory==='off'")
    settings.get_by_label('记忆').select_option('on')
    page.wait_for_function("QyApp.preferences().memory==='on'")
    click(settings,'通知')
    settings.get_by_label('桌面通知').select_option('off')
    page.wait_for_function("QyApp.preferences().notify==='off'")
    settings.get_by_label('桌面通知').select_option('on')
    page.wait_for_function("QyApp.preferences().notify==='on'")
    settings.get_by_label('关闭窗口').select_option('on')
    page.wait_for_function("QyApp.preferences().closeToTray==='on'")
    settings.get_by_label('关闭窗口').select_option('off')
    page.wait_for_function("QyApp.preferences().closeToTray==='off'")
    settings.get_by_label('提示音').select_option('off')
    page.wait_for_function("QyApp.preferences().notifySound==='off'")
    settings.get_by_label('安静时段').select_option('on')
    page.wait_for_function("QyApp.preferences().quietHours==='on'")
    settings.get_by_label('开始时间').fill('22:00')
    settings.get_by_label('结束时间').fill('07:30')
    page.wait_for_function("QyApp.preferences().quietStart==='22:00'&&QyApp.preferences().quietEnd==='07:30'")
    assert page.evaluate("QyNotify.quiet(new Date(2026,0,1,23,0))")
    assert not page.evaluate("QyNotify.quiet(new Date(2026,0,1,12,0))")
    assert not page.evaluate("QyNotify.sound(new Date(2026,0,1,12,0))")
    settings.get_by_label('提示音').select_option('on')
    page.wait_for_function("QyApp.preferences().notifySound==='on'")
    assert page.evaluate("QyNotify.sound(new Date(2026,0,1,12,0))")
    assert not page.evaluate("QyNotify.sound(new Date(2026,0,1,23,0))")
    settings.get_by_label('安静时段').select_option('off')
    page.wait_for_function("QyApp.preferences().quietHours==='off'")
    click(settings,'语音')
    assert page.evaluate("QyApp.preferences().voiceAutoRead")=='off'
    assert page.evaluate("QyApp.preferences().voiceInput")=='off'
    assert page.evaluate("QyApp.preferences().voiceRate")=='1'
    assert page.evaluate("QyApp.preferences().voiceName")==''
    expect(settings.get_by_label('朗读音色')).to_be_visible()
    settings.get_by_label('自动朗读回复').select_option('on')
    page.wait_for_function("QyApp.preferences().voiceAutoRead==='on'")
    settings.get_by_label('语速').select_option('1.2')
    page.wait_for_function("QyApp.preferences().voiceRate==='1.2'")
    settings.get_by_label('语音输入').select_option('on')
    page.wait_for_function("QyApp.preferences().voiceInput==='on'")
    click(settings,'关闭设置')
    expect(page.locator('#qy-voice')).to_be_visible()
    click(rail,'设置')
    click(settings,'语音')
    settings.get_by_label('语音输入').select_option('off')
    page.wait_for_function("QyApp.preferences().voiceInput==='off'")
    click(settings,'关闭设置')
    expect(page.locator('#qy-voice')).to_be_hidden()
    wav=page.evaluate("Array.from(QyVoice.encodeWav(new Float32Array([0,0.5,-0.5]),48000,16000).slice(0,12))")
    assert wav[:4]==[82,73,70,70]
    assert wav[8:12]==[87,65,86,69]
    assert page.evaluate("QyVoice.encodeWav(new Float32Array([0,0.5,-0.5]),48000,16000).length")==44+3*2
    click(rail,'设置')
    settings.get_by_role('searchbox').fill('隐私')
    click(settings,'上下文')
    settings.get_by_label('对话历史').select_option('none')
    page.wait_for_function("QyApp.preferences().history==='none'")
    click(settings,'关闭设置')
    page.evaluate('fixture.hold=true')
    prompt.fill('取消这条')
    prompt.press('Enter')
    assert page.evaluate('fixture.requests.length')==2
    prompt.press('Control+Enter')
    page.wait_for_function('fixture.requests.length===3')
    assert [m['role'] for m in page.evaluate('fixture.requests[2].messages')]==['system','user']
    assert page.evaluate('QyApp.busy()')
    expect(page.locator('.qy-stream')).to_have_text('已收到的片段')
    click(page, '停止回复')
    expect(page.locator('#qy-feed article').last).to_contain_text('已收到的片段')
    expect(page.get_by_text('这次请求已停止。', exact=True)).to_be_visible()
    page.evaluate('fixture.hold=false')

    palette('资料库')
    expect(center.get_by_role('button',name='读取飞书')).to_have_count(0)
    center.locator('.lib-doc-card',has_text='旧版飞书副本').click()
    opened=center.locator('.lib-reader')
    expect(opened).to_contain_text('已经保存的正文')
    expect(opened).to_contain_text('只读副本')
    expect(opened.get_by_role('button',name='重新读取')).to_have_count(0)
    expect(opened.get_by_role('button',name='让七曜修订')).to_have_count(0)
    click(opened,'编辑')
    expect(opened.get_by_role('button',name='让七曜修订')).to_have_count(0)
    click(opened,'导出文本')
    assert page.evaluate('fixture.files.at(-1).text')=='已经保存的正文'
    click(opened,'关闭文档')
    page.locator('#qy-new').click()
    page.evaluate('fixture.failWrites=true')
    prompt.fill('恢复磁盘后保存的草稿')
    expect(page.locator('#qy-save-error')).to_contain_text('测试磁盘错误')
    assert page.evaluate("QyApp.flush().then(()=>false,()=>true)")
    page.evaluate('fixture.failWrites=false')
    click(page.locator('#qy-save-error'),'重试')
    expect(page.locator('#qy-save-error')).to_be_hidden()
    page.evaluate('QyApp.flush()')
    page.reload()
    ready()
    expect(prompt).to_have_value('恢复磁盘后保存的草稿')
    click(rail,'扩展中心')
    expect(studio.get_by_role('button',name='＋ 自定义扩展')).to_have_count(0)
    expect(rail.get_by_role('button',name='自定义侧栏')).to_have_count(0)
    # Compatibility with already-installed extensions from earlier clients.
    page.evaluate(r"""() => {const ws=JSON.parse(localStorage.workspace);
      const table=QyTable.parse({name:'台账.csv',text:'编码,备注\nA12,"包装,外盒"\nB34,样品'});
      ws.studio.customExtensions.push({id:'custom-table-legacy',name:'测试台账',type:'插件',table,description:'查询业务台账'},
        {id:'custom-mcp-legacy',name:'工单连接器',type:'MCP',endpoint:'http://localhost:1234/mcp',description:'查询工单'});
      ws.studio.installedExtensions.push('custom-table-legacy','custom-mcp-legacy');
      ws.studio.enabledExtensions.push('custom-table-legacy');
      ws.studio.extensionPins.push('custom-table-legacy');
      localStorage.workspace=JSON.stringify(ws);}""")
    page.reload()
    ready()
    table=studio.get_by_role('article',name='测试台账',exact=True)
    click(rail,'测试台账')
    submit('A12')
    expect(page.locator('#qy-feed')).to_contain_text('包装,外盒')
    click(rail,'扩展中心')
    click(studio,'插件')
    table.hover()
    table.get_by_role('switch').click()
    expect(rail.get_by_role('button',name='测试台账',exact=True)).to_have_count(0)
    assert page.evaluate("QyStudio.listCapabilities().every(c=>c.name!=='测试台账')")
    page.reload()
    ready()
    click(rail,'扩展中心')
    expect(table.get_by_role('switch')).not_to_be_checked()
    table.hover()
    table.get_by_role('switch').click()
    expect(rail.get_by_role('button',name='测试台账',exact=True)).to_be_visible()
    capture('installed')
    click(table,'更多操作')
    click(page.locator('dialog.ec-detail[open]'),'卸载')
    expect(table).to_have_count(0)
    expect(rail.get_by_role('button',name='测试台账',exact=True)).to_have_count(0)
    click(studio,'扩展市场')
    click(table,'安装')
    expect(rail.get_by_role('button',name='测试台账',exact=True)).to_have_count(0)
    click(studio,'已安装')
    click(studio,'连接器')
    studio.get_by_role('article',name='工单连接器',exact=True).hover()
    studio.get_by_role('article',name='工单连接器',exact=True).get_by_role('switch').click()
    click(studio.get_by_role('article',name='工单连接器',exact=True),'在对话中用')
    tool=page.locator('#qy-connector')
    click(tool,'发现工具')
    click(tool,'核对并调用')
    expect(page.locator('#qy-feed')).to_contain_text('工单回归结果')
    click(rail,'扩展中心')
    studio.get_by_role('article',name='工单连接器',exact=True).hover()
    studio.get_by_role('article',name='工单连接器',exact=True).get_by_role('switch').click()
    assert not page.evaluate("QyStudio.mcpAvailable('http://localhost:1234/mcp')")
    # Reopen a 0.2 workspace whose pinned service used to be independent of enablement.
    page.evaluate("""() => {const ws=JSON.parse(localStorage.workspace);
      const m=ws.studio.customExtensions.find(e=>e.type==='MCP');
      ws.studio.enabledExtensions=ws.studio.enabledExtensions.filter(i=>i!==m.id);
      delete ws.studio.extensionPins;
      delete ws.studio.installedExtensions;
      ws.settings.navigation={order:['assistant','skills','plugins','connections','docs'],hidden:['plugins'],pins:[m.id]};
      localStorage.workspace=JSON.stringify(ws);}""")
    page.reload()
    ready()
    expect(rail.get_by_role('button',name='工单连接器',exact=True)).to_be_visible()
    click(rail,'扩展中心')
    expect(studio.get_by_role('article',name='工单连接器',exact=True).get_by_role('button',name='在对话中用')).to_be_visible()

    click(rail,'定时任务')
    click(studio,'任务模板')
    expect(studio.locator('.at3-template')).to_have_count(6)
    if shots:page.screenshot(path=str(shots/'automation-templates.png'),animations='disabled')
    studio.get_by_role('button',name=re.compile('每日工作小结')).click()
    expect(studio.get_by_label('材料范围')).to_have_value('today')
    click(studio,'取消')
    click(studio,'在对话中创建')
    submit('每个工作日 17:45 整理待办')
    expect(studio.get_by_label('执行时间')).to_have_value('17:45')
    expect(studio.get_by_label('触发方式')).to_have_value('weekdays')
    click(studio,'取消')
    click(studio,'手动新建')
    task_panel=studio.get_by_role('heading',name='任务内容',exact=True)
    schedule_panel=studio.get_by_role('heading',name='执行计划',exact=True)
    expect(task_panel).to_be_visible()
    expect(schedule_panel).to_be_visible()
    assert schedule_panel.bounding_box()['x']>task_panel.bounding_box()['x']
    hint=studio.locator('.at3-planhint')
    studio.get_by_label('触发方式').select_option('weekly')
    expect(studio.get_by_label('执行日期')).to_be_visible()
    studio.get_by_label('执行日期').select_option('5')
    studio.get_by_label('执行时间').fill('17:45')
    expect(hint).to_contain_text('17:45')
    expect(hint).to_contain_text('周五')
    studio.get_by_label('自动化名称').fill('回归计划')
    studio.get_by_label('数字员工',exact=True).select_option('organizer')
    if shots:page.screenshot(path=str(shots/'automation-editor.png'),animations='disabled')
    page.set_viewport_size({'width':740,'height':720})
    assert schedule_panel.bounding_box()['y']>task_panel.bounding_box()['y']
    when=studio.get_by_label('执行时间')
    when.scroll_into_view_if_needed()
    assert 0<=hint.bounding_box()['y']-when.bounding_box()['y']<168
    assert studio.evaluate('e=>e.scrollWidth<=e.clientWidth+1')
    page.set_viewport_size({'width':1280,'height':800})
    studio.get_by_label('触发方式').select_option('manual')
    expect(studio.get_by_label('执行时间')).to_be_hidden()
    expect(studio.get_by_label('错过计划时')).to_be_hidden()
    expect(hint).to_contain_text('保存后可随时运行')
    studio.get_by_label('任务输入').fill('核对交付时间。更新说明。')
    click(studio,'保存计划')
    click(studio,'立即运行')
    expect(studio.get_by_text('待确认',exact=True)).to_be_visible()
    click(studio,'确认并继续')
    expect(studio.get_by_text('已完成',exact=True)).to_be_visible()
    if shots:page.screenshot(path=str(shots/'automation-history.png'),animations='disabled')
    click(studio,'已配置')
    click(studio,'暂停')
    expect(studio.get_by_role('button',name='立即运行')).to_be_disabled()
    page.evaluate('QyStudio.flush()')
    page.reload()
    ready()
    click(rail,'定时任务')
    expect(studio.get_by_text('已暂停',exact=True)).to_be_visible()
    click(studio,'执行历史')
    expect(studio.locator('.at3-history-title')).to_contain_text('回归计划')
    # Use the browser clock to cross a local scheduled time twice within the same slot.
    next_time = page.evaluate("new Date(Date.now()+120000).toTimeString().slice(0,5)")
    page.clock.install()
    click(studio,'手动新建')
    studio.get_by_label('自动化名称').fill('定时回归')
    studio.get_by_label('数字员工',exact=True).select_option('checklist')
    studio.get_by_label('触发方式').select_option('daily')
    studio.get_by_label('执行时间').fill(next_time)
    studio.get_by_label('任务输入').fill('只执行一次')
    click(studio,'保存计划')
    expect(studio.get_by_text('定时回归',exact=True)).to_be_visible()
    page.clock.fast_forward(125000)
    page.evaluate("window.dispatchEvent(new CustomEvent('qy:clock'))")
    page.wait_for_function("JSON.parse(localStorage.workspace).studio.automations.find(p=>p.name==='定时回归').runs[0]?.status==='complete'")
    page.evaluate("window.dispatchEvent(new CustomEvent('qy:clock'))")
    assert page.evaluate("JSON.parse(localStorage.workspace).studio.automations.find(p=>p.name==='定时回归').runs.length") == 1
    # Separate local records. Attachments saved in payload and an unrelated
    # conversation must stay out of every remote request.
    page.evaluate("""() => {const ws=JSON.parse(localStorage.workspace);
      for(const [id,title,body] of [['p1','北辰合同','北辰合同验收由田青负责。'],['p2','北辰日期','北辰交付日为周四。'],['p3','北辰清单','北辰交付需要签收单。'],['p4','旅行','完全无关的私人行程'],['p5','北辰内部记录','北辰内部编号禁止发出']]){
        ws.threads.push({id,title,memoryEdits:id==='p5'?{[id+'-m']:{hidden:true}}:{},createdAt:new Date().toISOString(),updatedAt:new Date().toISOString(),draft:'',refs:[],
          messages:[{id:id+'-m',role:'user',content:body,payload:'仅附件保存的绝密字串',at:new Date().toISOString()}]});
      }localStorage.workspace=JSON.stringify(ws);}""")
    page.reload()
    ready()
    click(rail,'助理')
    capture('assistant')
    page.evaluate("QyApp.savePreferences({history:'auto'})")
    submit('哈喽！')
    page.wait_for_function('fixture.requests.length===1 && !QyApp.busy()')
    greeting=page.evaluate('fixture.requests[0].messages')
    assert len(greeting)==2 and greeting[-1]['content']=='哈喽！'
    page.evaluate('fixture.requests.length=0')
    page.evaluate("""() => {fixture.answerAgent = a => a.messages.at(-1).role==='tool'
      ? {text:'已找到约定 '+JSON.parse(a.messages.at(-1).content)[0].text}
      : {text:'',toolCalls:[{id:'call_1',function:{name:'search_workspace',arguments:JSON.stringify({query:'北辰'})}}]};}""")
    submit('北辰')
    expect(dialog).not_to_be_visible()
    expect(page.locator('#qy-feed')).to_contain_text('已找到约定')
    requests=page.evaluate('fixture.requests')
    assert len(requests)==2 and requests[0]['expectedModel']=='ui-test-model'
    encoded=json.dumps(requests,ensure_ascii=False)
    assert '完全无关的私人行程' not in encoded and '仅附件保存的绝密字串' not in encoded and '北辰内部' not in encoded
    expect(page.locator('#qy-feed article').last).not_to_contain_text('[S')
    expect(page.locator('#qy-feed .qy-trace')).to_have_count(0)
    page.evaluate('fixture.answerAgent=null')
    page.evaluate("QyApp.savePreferences({history:'none'})")
    submit('让多智能体协作讨论茶的冲泡方法')
    page.wait_for_function('fixture.requests.length===5 && !QyApp.busy()')
    assert '分析员' in page.evaluate('fixture.requests[2].messages[0].content')
    assert '复核员' in page.evaluate('fixture.requests[3].messages[0].content')
    expect(page.locator('#qy-feed .qy-trace')).to_have_count(0)
    page.evaluate('fixture.hold=true')
    submit('测试助理停止本次回复')
    expect(page.locator('#qy-feed .qy-stream')).to_contain_text('已收到')
    click(page,'停止回复')
    page.wait_for_function('!QyApp.busy()')
    expect(page.locator('#qy-feed article').last).to_contain_text('已停止')
    page.evaluate('fixture.hold=false')
    # Removing an inactive task must leave the current conversation open.
    disposable=rail.locator('.nv-task-row').filter(has_text='旅行')
    disposable.click(button='right')
    page.get_by_role('menuitem',name='删除任务').click()
    expect(disposable).to_have_count(0)
    page.evaluate('QyApp.flush()')
    assert not page.evaluate("JSON.parse(localStorage.workspace).threads.some(t=>t.id==='p4')")
    expect(page.locator('#qy-feed .qy-trace')).to_have_count(0)
    assert not errors, errors


def steering_checks(page,web):
    errors=[]
    page.on('pageerror',lambda e:errors.append(str(e)))
    page.goto((web/'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    prompt,send=page.locator('#qy-prompt'),page.locator('#qy-send')
    queue=page.locator('#qy-steer-queue')
    feed=page.locator('#qy-feed')

    def submit(text):
        prompt.fill(text)
        prompt.press('Enter')

    page.evaluate('fixture.hold=true')
    submit('整理项目依赖')
    page.wait_for_function('fixture.requests.length===1 && QyApp.busy()')
    assert send.get_attribute('aria-label')=='插入消息'
    submit('先只检查，不要修改文件')
    page.wait_for_function('QyApp.steerQueue().length===1')
    assert page.evaluate('fixture.requests.length')==1
    assert page.evaluate('fixture.cancels.length')==0
    expect(queue).to_be_visible()
    expect(queue).to_contain_text('先只检查')
    assert prompt.input_value()==''
    assert page.evaluate("fixture.requests[0].messages.some(m=>String(m.content).includes('先只检查'))") is False
    page.evaluate("fixture.release({text:'第一轮完成'})")
    page.wait_for_function('fixture.requests.length===2')
    assert page.evaluate("fixture.requests[1].messages.some(m=>String(m.content).includes('先只检查'))")
    page.wait_for_function('!QyApp.busy()')
    assert page.evaluate('QyApp.steerQueue().length')==0
    expect(queue).to_be_hidden()
    expect(feed.get_by_text('先只检查，不要修改文件',exact=True)).to_be_visible()
    expect(feed.get_by_text('插话 · 生成中发送',exact=True)).to_be_visible()

    # Withdrawing a queued message puts its text back into the composer.
    page.evaluate('fixture.hold=true')
    submit('第二个任务')
    page.wait_for_function('fixture.requests.length===3 && QyApp.busy()')
    submit('这条要撤回')
    page.wait_for_function('QyApp.steerQueue().length===1')
    queue.locator('.qy-ic').last.click()
    page.wait_for_function('QyApp.steerQueue().length===0')
    assert prompt.input_value()=='这条要撤回'
    page.evaluate("fixture.release({text:'完成'})")
    page.wait_for_function('!QyApp.busy()')

    # Stopping restores the queued interjection instead of silently dropping it.
    page.evaluate('fixture.hold=true')
    submit('停止测试')
    page.wait_for_function('fixture.requests.length===4 && QyApp.busy()')
    submit('停止前的插话')
    page.wait_for_function('QyApp.steerQueue().length===1')
    page.locator('#qy-stop').click()
    page.wait_for_function('!QyApp.busy()')
    assert page.evaluate('QyApp.steerQueue().length')==0
    assert prompt.input_value()=='停止前的插话'
    assert page.evaluate('fixture.cancels.length')==1

    # A newer unsent draft and the withdrawn interjection both survive a stop.
    page.evaluate('fixture.hold=true')
    submit('有草稿时停止')
    page.wait_for_function('fixture.requests.length===5 && QyApp.busy()')
    submit('另外一条排队补充')
    prompt.fill('正在编辑的独立草稿')
    page.locator('#qy-stop').press('Enter')
    page.wait_for_function('!QyApp.busy()')
    expect(prompt).to_have_value('正在编辑的独立草稿')
    expect(queue).to_contain_text('另外一条排队补充')
    prompt.fill('')
    queue.get_by_role('button',name='恢复到输入框').click()
    expect(prompt).to_have_value('另外一条排队补充')

    # A reload restores both the text and the original text-file reference.
    page.evaluate('fixture.hold=true')
    submit('重载测试')
    page.wait_for_function('fixture.requests.length===6 && QyApp.busy()')
    page.locator('#qy-plus').click()
    page.get_by_role('menuitem',name='添加资料').click()
    page.get_by_role('menuitem',name='本地文本文件').click()
    expect(page.locator('#qy-refs')).to_contain_text('引用测试.txt')
    submit('重载前的插话')
    page.wait_for_function('QyApp.steerQueue().length===1')
    page.wait_for_function("JSON.parse(localStorage.workspace).threads.some(t=>Array.isArray(t.steerQueue)&&t.steerQueue.some(i=>i.text==='重载前的插话'))")
    page.reload()
    page.wait_for_function("document.body.dataset.ready==='true'")
    assert '重载前的插话' in page.locator('#qy-prompt').input_value()
    expect(page.locator('#qy-refs')).to_contain_text('引用测试.txt')
    assert not errors, errors


def steering_ownership_checks(page,web):
    page.goto((web/'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')

    def submit(text):
        prompt=page.locator('#qy-prompt')
        prompt.fill(text)
        prompt.press('Enter')

    page.evaluate('fixture.hold=true')
    submit('任务甲')
    page.wait_for_function('fixture.requests.length===1 && QyApp.busy()')
    submit('仅属于任务甲的补充')
    page.evaluate("fixture.release({text:'',toolCalls:[{}]})")
    page.wait_for_function('!QyApp.busy()')
    expect(page.locator('#qy-steer-queue')).to_contain_text('仅属于任务甲的补充')

    page.evaluate('fixture.hold=true')
    submit('任务乙')
    page.wait_for_function('fixture.requests.length===2 && QyApp.busy()')
    assert not page.evaluate("fixture.requests[1].messages.some(m=>m.content==='仅属于任务甲的补充')")
    submit('仅属于任务乙的补充')
    page.evaluate("fixture.release({text:'任务乙的初稿'})")
    page.wait_for_function('fixture.requests.length===3 && !QyApp.busy()')

    page.get_by_role('button',name='继续任务',exact=True).click()
    page.wait_for_function('fixture.requests.length===4 && !QyApp.busy()')
    assert page.evaluate("fixture.requests[3].messages.some(m=>m.content==='仅属于任务甲的补充')")
    assert not page.evaluate("fixture.requests[3].messages.some(m=>m.content==='仅属于任务乙的补充')")
    expect(page.locator("#qy-feed .qy-user .qy-msg")).to_have_text([
        "任务甲","仅属于任务甲的补充","任务乙","仅属于任务乙的补充"
    ])

    page.locator('#qy-new').click()
    page.evaluate('fixture.hold=true')
    submit('重载继续执行的任务')
    page.wait_for_function('fixture.requests.length===5 && QyApp.busy()')
    submit('需要在恢复答复之前出现的补充')
    page.evaluate("fixture.release({text:'中间答复'});fixture.hold=true")
    page.wait_for_function('fixture.requests.length===6 && QyApp.busy()')
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    feed=page.locator('#qy-feed')
    recovery=feed.get_by_role('button',name='继续任务',exact=True)
    expect(recovery).to_be_visible()
    assert feed.inner_text().index('需要在恢复答复之前出现的补充') < feed.inner_text().index('上次执行中断')
    recovery.click()
    expect(feed).to_contain_text('界面回归回复 1')
    transcript=feed.inner_text()
    assert transcript.index('需要在恢复答复之前出现的补充') < transcript.index('界面回归回复 1')


def library_checks(page,web,shots):
    page.goto((web/'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    def button(scope,name):
        return scope.get_by_role('button',name=name,exact=True)
    def send(text):
        page.locator('#qy-prompt').fill(text)
        page.locator('#qy-send').click()
    rail=page.locator('#qy-rail')
    library=page.locator('#qy-page')
    button(rail,'资料库').click()
    expect(library.get_by_role('heading',name='资料库')).to_have_count(0)
    expect(button(library,'新建文档')).to_be_visible()
    expect(button(library,'导入文本')).to_be_visible()
    if shots:page.screenshot(path=str(shots/'library-empty.png'))
    button(rail,'新建任务').click()
    send('记住：以后周报先写结论，再列本周进展。')
    expect(page.locator('#qy-feed')).to_contain_text('已记入资料库')
    send('维护《周报模板》：本周结论\n交付进展\n下周安排')
    expect(page.locator('#qy-doc')).to_contain_text('周报模板')
    button(rail,'资料库').click()
    expect(library).to_contain_text('周报模板')
    button(library,'对话记忆').click()
    expect(library).to_contain_text('已记住')
    expect(library.get_by_text('本周待办',exact=False)).to_have_count(0)
    page.evaluate('QyApp.flush()')
    assert page.evaluate("!JSON.parse(localStorage.workspace).documents.some(d=>Array.isArray(d.blocks))")
    assert '本周结论' in page.evaluate("JSON.parse(localStorage.libraryFiles)['周报模板.md']")
    page.reload()
    button(rail,'资料库').click()
    button(library,'对话记忆').click()
    note=library.locator('details').filter(has=page.locator('summary',has_text='已记住')).locator('.lib-entry').first
    button(note,'维护').click()
    page.get_by_label('记忆内容').fill('默认周报先写结论，再列风险。')
    button(page.locator('#qy-dialog'),'保存').click()
    expect(library).to_contain_text('默认周报先写结论，再列风险。')
    if shots:page.screenshot(path=str(shots/'library-memory.png'))
    button(library,'文档').click()
    library.locator('.lib-doc-card',has_text='周报模板').click()
    expect(library.locator('.lib-reader')).to_contain_text('本周结论')
    expect(page.locator('#qy-layout')).to_be_hidden()
    button(rail,'设置').click()
    settings=page.locator('#qy-settings')
    button(settings,'模型').click()
    settings.get_by_role('button',name='＋ 添加模型',exact=True).click()
    settings.get_by_label('提供商名称').fill('测试模型')
    settings.get_by_label('服务根地址').fill('http://localhost:12345/v1')
    settings.get_by_label('手动添加模型 ID').fill('fixture')
    button(settings,'保存').click()
    expect(settings.get_by_role('status')).to_contain_text('已保存')
    button(settings,'关闭设置').click()
    page.evaluate("QyApp.savePreferences({name:'小七',style:'concise',instructions:'回答先给结论，再列风险。'})")
    page.wait_for_function("QyApp.preferences().name==='小七'")
    button(rail,'新建任务').click()
    send('起草一份周报')
    expect(page.locator('#qy-feed')).to_contain_text('查看文档')
    assert '默认周报先写结论' in page.evaluate('fixture.requests.at(-1).messages.at(-1).content')
    personal=page.evaluate('fixture.requests.at(-1).messages[0].content')
    assert '小七' in personal and '回答先给结论' in personal
    button(rail,'资料库').click()
    expect(library).to_contain_text('项目周报')
    button(rail,'新建任务').click()
    page.evaluate("fixture.draftReply='请补充本周的交付记录。'")
    send('起草一份周报')
    expect(page.locator('#qy-feed')).to_contain_text('请补充本周的交付记录')
    expect(page.locator('#qy-feed').get_by_text('查看文档',exact=True)).to_have_count(0)
    button(rail,'资料库').click()
    expect(library.locator('.lib-doc-card')).to_have_count(2)
    search=library.get_by_role('searchbox')
    search.fill('找不到的标题')
    expect(library).to_contain_text('没有找到相关文档')
    button(library,'清除搜索').click()
    expect(library.locator('.lib-doc-card')).to_have_count(2)
    if shots:
        page.screenshot(path=str(shots/'library-documents.png'))
        page.evaluate("QyApp.savePreferences({theme:'dark'})")
        page.wait_for_function("document.documentElement.dataset.theme==='dark'")
        page.wait_for_timeout(260)
        page.screenshot(path=str(shots/'library-documents-dark.png'))
        page.evaluate("QyApp.savePreferences({theme:'mist'})")
        page.wait_for_function("document.documentElement.dataset.theme==='mist'")

    button(rail,'设置').click()
    button(settings,'个性化').click()
    expect(settings).to_contain_text('已有')
    page.evaluate('fixture.nextConfirmation=true')
    button(settings,'清理记忆').click()
    page.wait_for_function('QyApp.memoryCount()===0')
    expect(settings).to_contain_text('暂无记忆')
    button(settings,'关闭设置').click()

    button(library,'新建').click()
    button(library,'新建文档').click()
    dialog=page.locator('#qy-dialog')
    dialog.get_by_label('文档名称').fill('资料库阅读回归')
    body='# 阅读回归\n\n| 事项 | 状态 |\n| --- | --- |\n| 汇总 | 完成 |\n\n'+'\n\n'.join(f'正文 {index}' for index in range(80))
    dialog.get_by_label('正文').fill(body)
    button(dialog,'保存文档').click()
    reader=library.locator('.lib-reader')
    expect(reader.get_by_role('heading',name='资料库阅读回归')).to_be_visible()
    expect(reader.get_by_role('cell',name='完成')).to_be_visible()
    expect(library.locator('.lib-file[aria-current=true]')).to_have_attribute('aria-label','资料库阅读回归.md')
    preview_menu=reader.locator('.lib-format-menu').filter(has_text='右侧预览')
    preview_menu.locator('summary').click()
    expect(button(preview_menu,'Word (.docx)')).to_be_visible()
    page.keyboard.press('Escape')
    expect(button(preview_menu,'Word (.docx)')).not_to_be_visible()
    export_menu=reader.locator('.lib-format-menu').filter(has_text='导出')
    export_menu.locator('summary').click()
    button(export_menu,'纯文本 (.txt)').click()
    assert page.evaluate('fixture.files.at(-1).text')==body
    if shots:page.screenshot(path=str(shots/'library-reader.png'))
    toolbar=reader.locator('.lib-read-bar')
    top=toolbar.bounding_box()['y']
    library.locator('.lib-main').evaluate('e=>e.scrollTop=e.scrollHeight')
    expect(reader.get_by_text('正文 79',exact=True)).to_be_in_viewport()
    assert abs(toolbar.bounding_box()['y']-top)<=1
    search.fill('项目周报')
    expect(library.get_by_role('heading',name='搜索结果',exact=True)).to_be_visible()
    expect(library.locator('.lib-doc-card')).to_have_count(1)
    library.locator('.lib-doc-card').click()
    expect(reader.get_by_role('heading',name='项目周报',exact=True).first).to_be_visible()
    page.set_viewport_size({'width':375,'height':667})
    assert library.evaluate('e=>e.scrollWidth<=e.clientWidth+1')
    expect(library.locator('.lib-tree')).not_to_be_visible()
    expect(button(reader,'关闭文档')).to_be_in_viewport()
    export_menu.locator('summary').click()
    expect(button(export_menu,'纯文本 (.txt)')).to_be_in_viewport()
    assert export_menu.evaluate("e=>e.scrollWidth<=e.clientWidth+1")
    if shots:page.screenshot(path=str(shots/'library-narrow.png'))


def market_tool_checks(page,web):
    page.goto((web/'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    rail=page.locator('#qy-rail')
    market=page.locator('#qy-page')
    def click(root,name):
        if hasattr(root,'element_handle') and root.get_attribute('data-extension'):
            root.hover()
        root.get_by_role('button',name=name,exact=True).click()
    click(rail,'设置')
    settings=page.locator('#qy-settings')
    click(settings,'应用网关')
    settings.get_by_label('网关地址').fill('http://localhost:3000')
    click(settings,'保存并测试连接')
    expect(settings.get_by_role('status')).to_contain_text('已连通网关动作目录')
    click(settings,'模型')
    settings.get_by_role('button',name='＋ 添加模型',exact=True).click()
    settings.get_by_label('提供商名称').fill('测试模型')
    settings.get_by_label('服务根地址').fill('http://localhost:12345/v1')
    settings.get_by_label('手动添加模型 ID').fill('fixture')
    click(settings,'保存')
    expect(settings.get_by_role('status')).to_contain_text('已保存')
    click(settings,'关闭设置')
    click(rail,'扩展中心')
    click(market,'扩展市场')
    sizes=[]
    for kind in ['专家','技能','插件','连接器']:
        click(market,kind)
        card=market.locator('.ec-row').first
        sizes.append(card.evaluate('(e)=>[e.offsetWidth,e.offsetHeight,e.offsetTop]'))
        actions=card.locator('.ec-actions')
        expect(actions).to_have_css('opacity','0')
        card.hover()
        expect(actions).to_have_css('opacity','1')
        card.locator('.ec-name').click()
        expect(page.locator('dialog.ec-detail[open]')).to_be_visible()
        page.keyboard.press('Escape')
    assert all(abs(w-sizes[0][0])<=1 and h==sizes[0][1] and y==sizes[0][2] for w,h,y in sizes), sizes
    expect(market.get_by_role('article',name='Notion 页面搜索')).to_have_count(0)
    for kind,name,material,result in [
        ('技能','团队周报','本周上线登录页，下周做验收。','界面回归回复'),
        ('插件','表格体检','名称,数量\n"书,蓝",2\n"书,蓝",2\n笔,','重复行：1'),
        ('连接器','论文检索','关键词','10.1234/example'),
        ('连接器','Cloudflare 文档','Workers 定时触发','参考正文')]:
        click(rail,'新建任务')
        click(rail,'扩展中心')
        click(market,'扩展市场')
        click(market,kind)
        card=market.get_by_role('article',name=name,exact=True)
        assert card.locator('img.ec-art').evaluate('(img)=>img.decode().then(()=>img.naturalWidth>0)')
        click(card,'安装')
        click(market,'已安装')
        click(card,'在对话中用')
        page.locator('#qy-prompt').fill(material)
        page.locator('#qy-send').click()
        expect(page.locator('#qy-feed')).to_contain_text(result)
        if kind=='技能':
            assert 'Progress' in page.evaluate('fixture.requests.at(-1).messages[0].content')
            assert '【通用办公】' in page.evaluate('fixture.requests.at(-1).messages[0].content')
    assert page.evaluate('fixture.requests.length')==1
    import base64
    import io
    import zipfile
    from xml.etree import ElementTree
    import struct
    for kind,name,label in [('技能','产品需求文档',None),('插件','PowerPoint 演示稿','PPTX')]:
        click(rail,'新建任务')
        click(rail,'扩展中心')
        click(market,'扩展市场')
        click(market,kind)
        card=market.get_by_role('article',name=name,exact=True)
        click(card,'安装')
        click(market,'已安装')
        click(card,'在对话中用')
        page.locator('#qy-prompt').fill('将访谈素材整理成交付稿')
        page.locator('#qy-send').click()
        expect(page.locator('#qy-feed')).to_contain_text('首例 & 说明')
        if label:
            assert 'PPT 每页表达一个结论' in page.evaluate('fixture.requests.at(-1).messages[0].content')
            click(page.locator('#qy-feed'),'保存 '+label)
            page.wait_for_function("fixture.files.some(f=>f.kind==='pptx')")
            data=page.evaluate("fixture.files.at(-1).base64")
            with zipfile.ZipFile(io.BytesIO(base64.b64decode(data))) as deck:
                pages=[n for n in deck.namelist() if re.fullmatch(r'ppt/slides/slide\d+\.xml',n)]
                assert len(pages)==2
                assert '首例 & 说明' in ''.join(ElementTree.fromstring(deck.read(pages[0])).itertext())
    for fmt in ['cover','article','slides','hyperframes','remotion']:
        result=page.evaluate("(fmt)=>QyContentExports.file(fmt,'测试标题','## 介绍\\n原文 <标记>\\n## 后续\\n第二幕')",fmt)
        if fmt=='cover':
            png=base64.b64decode(result['base64'])
            assert png[:8]==bytes.fromhex('89504e470d0a1a0a') and struct.unpack('>II',png[16:24])==(1080,1440)
        elif fmt in ['article','slides','hyperframes']:
            assert '&lt;标记&gt;' in result['text']
            preview=page.context.new_page()
            preview.set_content(result['text'])
            if fmt=='slides':
                expect(preview.locator('section:visible')).to_have_count(1)
                preview.keyboard.press('ArrowRight')
                expect(preview.locator('section:visible')).to_contain_text('第二幕')
            if fmt=='hyperframes':
                assert preview.locator('.clip').count()==2
                assert preview.locator('.clip').last.get_attribute('data-start')=='5'
            preview.close()
        else:
            assert 'registerRoot(Root)' in result['text'] and '第二幕' in result['text']


def foundation_checks(page, web):
    page.goto((web / 'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.evaluate('QyStudio.ready')
    rail, extension = page.locator('#qy-rail'), page.locator('#qy-page')
    rail.get_by_role('button', name='扩展中心', exact=True).click()
    extension.get_by_role('button', name='插件', exact=True).click()
    card = extension.get_by_role('article', name='基础技能', exact=True)
    expect(card).to_be_visible()
    expect(card.get_by_role('switch')).to_have_count(0)
    assert page.evaluate("QyStudio.installed('foundation-skills') && QyStudio.enabled('foundation-skills')")
    assert page.evaluate("!QyStudio.listCapabilities().some(x=>x.id==='foundation-skills')")
    extension.get_by_role('button', name='扩展市场', exact=True).click()
    expect(card).to_have_count(0)

    rail.get_by_role('button', name='新建任务', exact=True).click()
    page.evaluate("QyApp.savePreferences({history:'auto'})")
    for index, (task, design, office, check) in enumerate([
        ('你好！', False, False, ''),
        ('打开网页看看杭州市的天气', False, False, ''),
        ('帮我优化设置页面的对齐和留白', True, False, '窄视口'),
        ('再紧凑一点', True, False, '键盘焦点'),
        ('帮我写周报。已经交付甲项目，下周跟进验收。', False, True, '只有材料能支持时'),
        ('制作 PPT，介绍仓库盘点结果', False, True, 'PPT 每页表达一个结论'),
        ('整理 Excel 表格里的销售金额', False, True, '核对关键公式'),
        ('写个 React 组件，显示未读数', True, False, '窄视口'),
        ('帮我做一个网页，放上周报摘要', True, True, ''),
    ], 1):
        page.locator('#qy-prompt').fill(task)
        page.locator('#qy-send').click()
        page.wait_for_function('n=>fixture.requests.length===n && !QyApp.busy()', arg=index)
        system = page.evaluate('fixture.requests.at(-1).messages[0].content')
        assert ('【前端 UI 设计】' in system) == design, task
        assert ('【通用办公】' in system) == office, task
        assert check in system, task

    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready', 'true')
    page.evaluate('QyStudio.ready')
    assert page.evaluate("QyStudio.enabled('foundation-skills')")


def expert_checks(page,web,shots):
    page.goto((web/'index.html').resolve().as_uri())
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    rail=page.locator('#qy-rail')
    market=page.locator('#qy-page')
    def button(root,name):
        return root.get_by_role('button',name=name,exact=True)
    def send(text):
        page.locator('#qy-prompt').fill(text)
        page.locator('#qy-send').click()
        page.wait_for_function("!QyApp.busy() && document.querySelector('#qy-feed article:last-child .qy-msg')")
    button(rail,'设置').click()
    settings=page.locator('#qy-settings')
    button(settings,'模型').click()
    settings.get_by_role('button',name='＋ 添加模型',exact=True).click()
    settings.get_by_label('提供商名称').fill('测试模型')
    settings.get_by_label('服务根地址').fill('http://localhost:12345/v1')
    settings.get_by_label('手动添加模型 ID').fill('expert-fixture')
    button(settings,'保存').click()
    expect(settings.get_by_role('status')).to_contain_text('已保存')
    button(settings,'关闭设置').click()
    button(rail,'扩展中心').click()
    button(market,'扩展市场').click()
    expect(market.get_by_label('专家领域')).to_be_visible()
    button(market,'专家').click()
    for width,columns in [(2048,4),(1440,3),(1120,2),(600,1)]:
        page.set_viewport_size({'width':width,'height':850})
        grid=market.locator('.ec-market')
        expect(grid.locator('article').first).to_be_visible()
        assert grid.evaluate("n=>getComputedStyle(n).gridTemplateColumns.split(' ').length")==columns
        assert grid.evaluate("n=>n.getBoundingClientRect().right<=innerWidth")
        if width==2048 and shots:page.screenshot(path=str(shots/'market-wide.png'),animations='disabled')
    forward=button(market,'向右浏览领域')
    forward.click()
    back=button(market,'向左浏览领域')
    expect(back).to_be_visible()
    back.click()
    expect(back).to_be_hidden()
    page.set_viewport_size({'width':1280,'height':800})
    assert page.evaluate('QyExpertCatalog.length')==328
    button(market,'显示更多专家').click()
    expect(market.get_by_role('article')).to_have_count(24)
    assert page.evaluate("QyExpertCatalog.every(x=>x.tags.length>=2) && new Set(QyExpertCatalog.map(x=>x.portrait)).size===328")
    assert page.evaluate("""async () => {
      const names=QyExpertCatalog.map(x=>x.portrait);
      if (!names.some(n=>n.endsWith('.svg')) || !names.some(n=>n.endsWith('.webp'))) return false;
      return (await Promise.all(names.map(async name=>{
        const img=new Image(); img.src='experts/portraits/'+name;
        await img.decode(); return img.naturalWidth>0;
      }))).every(Boolean);
    }""")
    card=market.get_by_role('article',name='会议纪要专家',exact=True)
    expect(card.get_by_text('会后待办',exact=True)).to_be_visible()
    page.wait_for_function("document.querySelector('.ec-portrait').naturalWidth > 0")
    if shots:
        market.locator('.ec-head').scroll_into_view_if_needed()
        page.screenshot(path=str(shots/'expert-cards.png'),animations='disabled')
    market.get_by_role('searchbox').fill('慢查询')
    expect(market.get_by_role('article',name='数据库优化师',exact=True)).to_be_visible()
    market.get_by_role('searchbox').fill('')
    market.get_by_label('专家领域').get_by_role('button',name='内容营销',exact=True).click()
    market.get_by_role('searchbox').fill('小红书')
    expect(market.get_by_role('article')).to_have_count(2)
    card=market.get_by_role('article',name='小红书运营专家',exact=True)
    assert page.evaluate('fixture.profileReads||[]')==[]
    if shots:page.screenshot(path=str(shots/'expert-market.png'),animations='disabled')
    card.hover()
    button(card,'试用').click()
    expect(page.locator('#qy-title')).to_contain_text('小红书运营专家')
    send('把这款旅行水杯写成种草笔记')
    first=page.evaluate('fixture.requests.at(-1).messages[0].content')
    assert '小红书运营专家' in first and '投标策略师' not in first
    assert page.evaluate('fixture.profileReads.length')==1
    assert not page.evaluate("QyStudio.installed('expert-marketing-xiaohongshu-operator')")
    button(page.locator('#qy-hint'),'加入我的智能体').click()
    page.evaluate('QyStudio.flush()')
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    button(rail,'扩展中心').click()
    button(market,'工作流').click()
    expect(market.locator('.fx-card')).to_have_count(1)
    button(market,'创建工作流').click()
    market.get_by_label('名称',exact=True).fill('新品文案')
    market.get_by_label('起始流程').select_option('blank')
    button(market,'创建并编辑节点').click()
    button(market,'在接收输入之后插入节点').click()
    button(market,'添加Agent').click()
    market.get_by_label('角色',exact=True).select_option(label='小红书运营专家')
    market.get_by_role('textbox',name='任务目标',exact=True).fill('只给一个标题')
    button(market,'保存设置').click()
    if shots:page.screenshot(path=str(shots/'expert-workflow.png'),animations='disabled')
    button(market,'预览').click()
    market.get_by_label('用户输入',exact=True).fill('80克折叠杯')
    button(market,'开始试跑').click()
    expect(market.locator('.fx-result')).to_contain_text('运行结果')
    assert '只给一个标题' in page.evaluate('fixture.requests.at(-1).messages[0].content')
    assert '小红书运营专家' in page.evaluate('fixture.requests.at(-1).messages[0].content')
    button(rail,'助理').click()
    expect(page.locator('#qy-title')).to_be_hidden()
    composer_y=page.locator('.qy-composer').bounding_box()['y']
    send('帮我写一篇小红书笔记')
    assert abs(page.locator('.qy-composer').bounding_box()['y']-composer_y)<2
    expect(page.locator('#qy-feed .qy-assistant .qy-brandmark').last).to_be_visible()
    expect(page.locator('#qy-feed .qy-assistant small')).to_have_count(0)
    assert '小红书运营专家' in page.evaluate('fixture.requests.at(-1).messages[0].content')
    expect(rail.locator('.nv-thread').filter(has_text='帮我写一篇小红书笔记')).to_have_count(0)
    page.locator('#qy-prompt').fill('助理专属草稿')
    page.evaluate('QyApp.flush()')
    page.reload()
    expect(page.locator('body')).to_have_attribute('data-ready','true')
    button(rail,'助理').click()
    expect(page.locator('#qy-prompt')).to_have_value('助理专属草稿')
    expect(button(rail,'全部任务')).to_have_count(0)
    expect(rail.locator('.nv-thread').filter(has_text='帮我写一篇小红书笔记')).to_have_count(0)
    button(rail,'扩展中心').click()
    installed=market.get_by_role('article',name='小红书运营专家',exact=True)
    installed.hover()
    installed.get_by_role('switch').click()
    button(rail,'助理').click()
    send('帮我写另一篇小红书笔记')
    assert '小红书运营专家' not in page.evaluate('fixture.requests.at(-1).messages[0].content')
    button(rail,'扩展中心').click()
    installed.hover()
    button(installed,'移除').click()
    button(market,'工作流').click()
    expect(button(market,'与小红书运营专家对话')).to_have_count(0)
    button(market,'编辑新品文案').click()
    button(market,'预览').click()
    market.get_by_label('用户输入',exact=True).fill('折叠杯')
    calls=page.evaluate('fixture.requests.length')
    button(market,'开始试跑').click()
    expect(market.locator('.fx-result')).to_contain_text('角色未启用')
    assert page.evaluate('fixture.requests.length')==calls


if __name__ == '__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--web', type=Path, default=Path(__file__).resolve().parents[1]/'web')
    parser.add_argument('--chrome', type=str, default=os.environ.get('QIYAO_TEST_CHROME'))
    parser.add_argument('--screenshots', type=Path)
    args=parser.parse_args()
    chrome=args.chrome
    if not chrome:
        for base, path in [('PROGRAMFILES','Google/Chrome/Application/chrome.exe'),('PROGRAMFILES(X86)','Microsoft/Edge/Application/msedge.exe')]:
            candidate=Path(os.environ.get(base,''))/path
            if candidate.is_file():
                chrome=str(candidate)
                break
    with sync_playwright() as p:
        browser=p.chromium.launch(executable_path=chrome, headless=True)
        ctx=browser.new_context(viewport={'width':1280,'height':800}, locale='zh-CN')
        # Exercise upgrades from an existing installation, including scheduled flows bound to legacy IDs.
        ctx.add_init_script("""if(!localStorage.workspace)localStorage.workspace=JSON.stringify({threads:[],documents:[],settings:{},studio:{automations:[],employees:[
          {id:'organizer',name:'资料整理员',description:'将材料分条整理，等你核对后交付。',steps:[{type:'input',label:'收下材料'},{type:'extract',label:'按句整理',format:'list'},{type:'confirm',label:'请你核对'},{type:'draft',label:'交付草稿',layout:'body'}]},
          {id:'checklist',name:'清单助手',steps:[{type:'input'},{type:'extract'},{type:'draft',layout:'checklist'}]}]}});"""+NATIVE)
        page=ctx.new_page()
        page.set_default_timeout(6000)
        run(page,args.web.resolve(),args.screenshots)
        isolated=browser.new_context(viewport={'width':1180,'height':720},locale='zh-CN')
        isolated.add_init_script(NATIVE)
        library_checks(isolated.new_page(),args.web,args.screenshots)
        tools_ctx=browser.new_context()
        tools_ctx.add_init_script(NATIVE)
        tools_ctx.expose_function('readWeeklyGuide',lambda:(args.web/'extensions/internal-comms/3p-updates.md').read_text(encoding='utf8'))
        tools_ctx.expose_function('readContentGuide',lambda key:(args.web/'extensions/curated/guides'/(key+'.md')).read_text(encoding='utf8'))
        tools_ctx.expose_function('readExpertProfile',lambda key:(args.web/'experts/profiles'/(key[7:]+'.txt')).read_text(encoding='utf8'))
        market_tool_checks(tools_ctx.new_page(),args.web)
        foundation = browser.new_context(viewport={'width':1280,'height':800},locale='zh-CN')
        foundation.add_init_script("""if(!localStorage.config)localStorage.config=JSON.stringify({
          ai:{baseUrl:'http://localhost:12345/v1',model:'foundation-fixture',hasKey:false}
        });"""+NATIVE)
        foundation_checks(foundation.new_page(),args.web)
        experts=browser.new_context(viewport={'width':1280,'height':800},locale='zh-CN')
        experts.add_init_script(NATIVE)
        def read_profile(expert_id):
            assert re.fullmatch(r'expert-[a-z0-9][a-z0-9_-]+',expert_id)
            return (args.web/'experts'/'profiles'/(expert_id[7:]+'.txt')).read_text(encoding='utf8')
        experts.expose_function('readExpertProfile',read_profile)
        expert_checks(experts.new_page(),args.web,args.screenshots)
        steer=browser.new_context(viewport={'width':1280,'height':800},locale='zh-CN')
        steer.add_init_script("""if(!localStorage.config)localStorage.config=JSON.stringify({
          ai:{baseUrl:'http://localhost:12345/v1',model:'steer-fixture',hasKey:false}
        });"""+NATIVE)
        steering_checks(steer.new_page(),args.web)
        ownership=browser.new_context(viewport={'width':1280,'height':800},locale='zh-CN')
        ownership.add_init_script("""if(!localStorage.config)localStorage.config=JSON.stringify({
          ai:{baseUrl:'http://localhost:12345/v1',model:'steer-fixture',hasKey:false}
        });"""+NATIVE)
        steering_ownership_checks(ownership.new_page(),args.web)
        browser.close()
    print('PASS: desktop frontend interaction checks')

