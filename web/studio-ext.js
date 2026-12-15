(function ext(){
 'use strict';
 const catalog=Object.create(null);
 const builtIn=id=>id===QyFoundation.id||id===QyCodingWorkflow.id;
 const bundled={
  'team-weekly':{type:'Skill',name:'团队周报',summary:'把零散工作记录写成进展、下周计划和阻碍，交给已配置的模型起草。',engine:'model',permission:'Anthropic · internal-comms（Apache 2.0）',placeholder:'粘贴本周工作记录，可附上团队名称和日期…'},
  'csv-audit':{type:'插件',name:'表格体检',summary:'粘贴 CSV 或从 Excel 复制表格，在本机找出空值、重复行和列数异常。',permission:'Papa Parse 5.5.3（MIT）· 本机运行',placeholder:'粘贴含表头的表格，或用 + 添加 CSV 文件…'},
  'crossref-search':{type:'连接器',name:'论文检索',group:'信息检索',summary:'输入论文标题或关键词，在线查找作者、发表年份和 DOI 链接。',permission:'Crossref 公共元数据 API · 查询词发送至 api.crossref.org',placeholder:'输入论文标题或关键词，查询 Crossref…'},
  'feishu-docx':{type:'连接器',name:'飞书文档',group:'协作文档',summary:'在对话中读取指定的会议文档，核对后将周报追加到指定飞书文档。',permission:'读取已共享给应用的文档，写回前需要确认。'},
  'cloudflare-docs':{type:'MCP',name:'Cloudflare 文档',group:'开发工具',summary:'输入 Workers、DNS 或 R2 的使用问题，在线查找官方说明和原文链接。',endpoint:'https://docs.mcp.cloudflare.com/mcp',permission:'Cloudflare 官方文档 MCP · 只读查询',placeholder:'输入要查的 Cloudflare 问题…'},
  'qiyao-local-json':{type:'MCP',name:'本机 JSON 校验',group:'开发工具',summary:'检查 JSON 格式，返回根类型和项目数。',transport:'stdio',permission:'七曜内置 MCP · 本机只读校验',placeholder:'在对话中提供要校验的 JSON 文本…'}
 };
 window.studioExtensionCatalog=catalog;
 const retired=new Set(['feishu','wecom','local-search','brief-skill']);
 window.isRetiredExtension=id=>retired.has(id);
 function restore(records){
   for(const k of Object.keys(catalog))delete catalog[k];
   Object.assign(catalog,QyFoundation.definitions,{[QyCodingWorkflow.id]:QyCodingWorkflow.definition},bundled,QyAdapters.definitions,QyContentPlugins.definitions);
   for(const item of records||[]){
     if(typeof item.name!=='string'||typeof item.id!=='string'||Object.hasOwn(catalog,item.id))continue;
     if(item.id.startsWith('custom-skill-')&&item.type==='Skill')catalog[item.id]={...item,permission:item.engine==='model'?'发送输入至已配置模型':'本机执行'};
     if(item.id.startsWith('custom-mcp-')&&item.type==='MCP')catalog[item.id]={...item,permission:'连接已登记的远程服务'};
     if(item.id.startsWith('custom-table-')&&item.type==='插件'&&item.table)catalog[item.id]={...item,permission:'本机只读查询'};
     const def=catalog[item.id];
     if(!def)continue;
     if(item.intro)def.summary=item.intro;
     else if(item.type==='MCP')def.summary='连接指定的 MCP 服务，选择工具并核对参数，取得执行结果。';
     else if(item.type==='插件')def.summary='输入关键词，从「'+item.table.name+'」中找出匹配记录。';
     else if(item.engine==='model')def.summary='输入待处理的材料，由已配置的模型按你的工作方法生成结果。';
     else def.summary='粘贴文本，在本机去重并整理成'+({check:'待办清单',paragraph:'一个段落',list:'分条清单'}[item.outputStyle]||'分条清单')+'。';
   }
 }
 window.restoreStudioExtensions=restore;
 function el(tag,cls,txt){const n=document.createElement(tag);if(cls)n.className=cls;if(txt!==undefined)n.textContent=txt;return n}
 function btn(txt,fn,cls='ws-btn'){const b=el('button',cls,txt);b.type='button';b.onclick=async()=>{try{await fn()}catch(e){window.QyApp.notify(e.message)}};return b}
 customElements.define('qy-field-strip',class extends HTMLElement{
   connectedCallback(){
     const track=this.querySelector('nav');
     const move=direction=>track.scrollBy({
       left:direction*Math.max(120,track.clientWidth-100),
       behavior:matchMedia('(prefers-reduced-motion: reduce)').matches?'instant':'smooth'
     });
     const arrow=(direction,label)=>{
       const b=btn('',()=>move(direction),'ec-field-arrow');
       b.dataset.edge=direction<0?'start':'end';b.setAttribute('aria-label',label);this.append(b);return b;
     };
     const back=arrow(-1,'向左浏览领域'),next=arrow(1,'向右浏览领域');
     const edges=()=>{
       back.hidden=track.scrollLeft<=2;
       next.hidden=track.scrollLeft+track.clientWidth>=track.scrollWidth-2;
     };
     track.onscroll=edges;this.resize=new ResizeObserver(edges);this.resize.observe(track);edges();
   }
   disconnectedCallback(){this.resize?.disconnect();this.querySelectorAll('.ec-field-arrow').forEach(b=>b.remove());}
 });
 const categories=['专家','技能','插件','连接器'];
 const featuredExperts=['会议纪要专家','小红书运营专家','UI 设计师','产品经理','数据分析师','简历定制师'];
 function showCardDetails(card,item,tags,extra){
   const dialog=el('dialog','qy-dialog ec-detail');
   dialog.setAttribute('aria-label',item.name);
   const header=el('header'),close=btn('×',()=>dialog.close(),'ws-x');
   close.setAttribute('aria-label','关闭详情');header.append(el('h2','',item.name),close);
   const body=el('div','ec-detail-body');
   body.append(el('p','',item.summary||item.description));
   if(tags.length)body.append(el('p','ws-note',tags.join(' · ')));
   if(item.permission)body.append(el('p','ws-note',item.permission));
   if(extra)body.append(extra);
   dialog.append(header,body);card.append(dialog);
   dialog.addEventListener('close',()=>dialog.remove(),{once:true});dialog.showModal();
 }
 function cardShell(id,item,type,art,tags){
   const card=el('article',type==='专家'?'ec-row ec-expert':'ec-row');
   card.dataset.extension=id;card.dataset.kind=type;card.setAttribute('aria-label',item.name);
   const copy=el('div','xc-titles'),heading=el('h3');
   const name=btn(item.name,()=>showCardDetails(card,item,tags),'ec-name');
   name.setAttribute('aria-haspopup','dialog');heading.append(name);
   copy.append(heading,el('p','xc-description',item.summary||item.description));
   const footer=el('footer','ec-card-foot'),labels=el('div','ec-tags');
   for(const label of tags)labels.append(el('span','',label));
   const actions=el('div','ec-actions');footer.append(labels,actions);card.append(art,copy,footer);
   card.addEventListener('click',e=>{
     if(!e.target.closest('button,dialog'))name.focus({preventScroll:true});
   });
   return {card,actions};
 }
 window.renderExtensionStudio=function(container,api,category=''){
  const s=api.state;
  let flowId=typeof category==='object'?category?.flowId:'',workflow=!!flowId&&api.workflowEnabled(),limit=12,department='';
  const last=sessionStorage.getItem('qy-extension-category');
  let kind=categories.includes(category)?category:categories.includes(last)?last:'专家';
  let search='',installedOnly=true,showDlc=category==='DLC'||!!flowId&&!workflow;
  const previewPackages=new Map();
  sessionStorage.setItem('qy-extension-category',kind);
  const typeName=item=>item.type==='Skill'?'技能':item.type==='MCP'?'连接器':item.type;
  const glyphs={
   '专家':'M16 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0ZM4 21v-2a6 6 0 0 1 6-6h4a6 6 0 0 1 6 6v2',
   '技能':'m12 3 2.3 6.7L21 12l-6.7 2.3L12 21l-2.3-6.7L3 12l6.7-2.3Z',
   '插件':'M4 5h16v14H4zM4 10h16m-10 0v9',
   '连接器':'m8 15-1 1a3 3 0 0 1-4-4l4-4a3 3 0 0 1 4 0m2 1 1-1a3 3 0 0 1 4 4l-4 4a3 3 0 0 1-4 0m-2-3 6-4',
  };
  const groupIcons={
   '笔记与推文':'M6 3h12v18H6zM9 8h6m-6 4h6m-6 4h3',
   '视频与故事':'M3 6h18v13H3zM3 10h18M7 6l2 4m3-4 2 4m3-4 2 4',
   '演示与设计':'M3 4h18v13H3zM12 17v4m-4 0 4-4 4 4',
   '内容运营':'m3 10 12-5v14L3 14zm3 6 1 4h3l-1-3m9-8 3-2m-3 6h3',
   '产品工作':'M4 4h16v16H4zM4 9h16m-10 0v11'
  };
  function markFor(type,group){
   const mark=el('span','ec-mark'),ns='http://www.w3.org/2000/svg';
   const svg=document.createElementNS(ns,'svg'),p=document.createElementNS(ns,'path');
   mark.dataset.type=type;mark.setAttribute('aria-hidden','true');svg.setAttribute('viewBox','0 0 24 24');
   if(group)mark.dataset.group=group;
   p.setAttribute('d',groupIcons[group]||glyphs[type]);svg.append(p);mark.append(svg);return mark;
  }
  function view(mine){flowId='';workflow=false;showDlc=false;department='';limit=12;installedOnly=mine;search='';render();}
  async function commit(patch){
   container.inert=true;
   try{await api.changeExtensions(patch);}
   finally{container.inert=false;}
  }
  function render(){
   if(workflow&&!api.workflowEnabled()){workflow=false;showDlc=true;}
   restore(s.customExtensions);
   const hasCatalog=window.QyExpertCatalog.length>0||Object.keys(catalog).length>0;
   const wrap=el('section','ws-pane ec-hub'),head=el('header','ec-head');
   const scope=el('div','ec-types');scope.setAttribute('role','group');scope.setAttribute('aria-label','筛选扩展');
   for(const type of categories){
    const b=btn(type,()=>{kind=type;sessionStorage.setItem('qy-extension-category',type);department='';search='';limit=12;render();scopeFocus();},'ec-type');
    b.setAttribute('aria-pressed',String(kind===type));scope.append(b);
   }
   function scopeFocus(){container.querySelector('.ec-type[aria-pressed=true]')?.focus({preventScroll:true});}
   const switcher=el('nav','ec-tabs');switcher.setAttribute('aria-label','扩展视图');
   for(const [name,mine] of [['已安装',true],['扩展市场',false]]){
    const b=btn(name,()=>view(mine),'ec-tab');b.setAttribute('aria-pressed',String(!workflow&&!showDlc&&mine===installedOnly));switcher.append(b);
   }
   const flow=btn('工作流',()=>{workflow=true;showDlc=false;render();},'ec-tab');
   const dlc=btn('DLC',()=>{workflow=false;showDlc=true;render();},'ec-tab');
   flow.setAttribute('aria-pressed',String(workflow));dlc.setAttribute('aria-pressed',String(showDlc));
   flow.hidden=!api.workflowEnabled();
   switcher.append(flow,dlc);head.append(switcher);wrap.append(head);
   if(showDlc){
     const preview=el('section','dlc-preview');wrap.append(preview);container.replaceChildren(wrap);
     window.QyDlcPreview.mount(preview,async text=>{
       flowId=await api.importWorkflow(text);
       if(!preview.isConnected)return;
       showDlc=false;workflow=true;render();
     },previewPackages,{
       enabled:api.workflowEnabled,
       installed:()=>s.installedDlc,
       install:api.installDlc,
       setInstalledEnabled:api.setDlcEnabled,
       async setEnabled(value){
         await api.setWorkflowEnabled(value);
         flow.hidden=!api.workflowEnabled();
       }
     });
     return;
   }
   if(workflow){
     const editor=el('div','ec-workflow');wrap.append(editor);container.replaceChildren(wrap);
     window.renderFlowStudio(editor,api,flowId);flowId='';return;
   }
   const searchbox=el('input','ws-input');searchbox.value=search;searchbox.required=false;searchbox.type='search';searchbox.placeholder='搜索'+kind;searchbox.setAttribute('aria-label',searchbox.placeholder);
   const bar=el('div','ec-bar');bar.append(scope,searchbox);wrap.append(bar);
   const expert=kind==='专家';
   const records=expert?QyExpertCatalog.map(item=>[item.id,item]):Object.entries(catalog).filter(([,item])=>!item.gateway && typeName(item)===kind);
   if(expert){
     const rank=name=>{const index=featuredExperts.indexOf(name);return index===-1?featuredExperts.length:index;};
     records.sort(([,a],[,b])=>rank(a.name)-rank(b.name));
   }
   const groupOf=item=>item.group||(kind==='连接器'?'应用连接':'工作工具');
   const domains=[...new Set(records.map(([,item])=>groupOf(item)).filter(Boolean))];
   if(domains.length>1&&!installedOnly){
    const strip=el('qy-field-strip','ec-field-strip');
    const groups=el('nav','ec-disciplines');groups.setAttribute('aria-label',kind+'领域');
    for(const value of ['',...domains]){
     const chip=btn(value||'全部领域',()=>{
       department=value;limit=12;
       for(const sibling of groups.children)sibling.setAttribute('aria-pressed',String(sibling===chip));
       chip.scrollIntoView({block:'nearest',inline:'nearest'});draw();
     },'ec-field');
     chip.setAttribute('aria-pressed',String(value===department));groups.append(chip);
    }
    strip.append(groups);wrap.append(strip);
   }
   const list=el('div',installedOnly?'ec-owned':'ec-market');
   function draw(){
    list.replaceChildren();
    const words=search.trim().normalize('NFKC').toLowerCase().split(/\s+/);
    const matches=records.filter(([id,item])=>{
     if(builtIn(id)&&!installedOnly)return false;
     if(installedOnly&&!builtIn(id)&&!s.installedExtensions.includes(id))return false;
     if(department&&groupOf(item)!==department)return false;
     const text=[item.name,item.summary||item.description,item.aliases,groupOf(item),...(item.tags||[])].join(' ').normalize('NFKC').toLowerCase();
     return words.every(word=>text.includes(word));
    });
    for(const [id,item] of (expert?matches.slice(0,limit):matches)){
     const installed=s.installedExtensions.includes(id),active=s.enabledExtensions.includes(id),pinned=s.extensionPins.includes(id);
     let art;
     if(expert)art=QyExperts.portrait(item);
     else if(builtIn(id)||id.startsWith('custom-'))art=markFor(kind,item.group);
     else{
       art=el('img','ec-art');art.alt='';art.width=48;art.height=48;art.loading='lazy';art.decoding='async';
       art.onerror=()=>art.replaceWith(markFor(kind,item.group));
       art.src='extensions/art/'+(item.contentPackage||id)+'.webp';
     }
     const tags=[...new Set([groupOf(item),...(item.tags||[])].filter(Boolean))];
     const {card,actions}=cardShell(id,item,kind,art,tags);
     list.append(card);
     if(builtIn(id))continue;
     if(expert){
       actions.append(btn(installed?'开始对话':'试用',()=>api.useExpert(id),'ec-command ec-manage'));
       if(!installed)actions.append(btn('加入我的智能体',async()=>{await api.toggleExpert(id,true);draw();api.toast('已加入我的智能体');},'xc-text'));
       else if(installedOnly){
         const toggle=btn('',async()=>{await commit({enabledExtensions:active?s.enabledExtensions.filter(key=>key!==id):[...s.enabledExtensions,id]});draw();},'ec-toggle');
         toggle.setAttribute('role','switch');toggle.setAttribute('aria-label','允许助理调用'+item.name);toggle.setAttribute('aria-checked',String(active));
         actions.append(toggle,btn('移除',async()=>{await api.toggleExpert(id,false);draw();},'xc-text'));
       }
       continue;
     }
     if(!installedOnly){
      actions.append(btn(installed?'管理':'安装',async()=>{
       if(installed){
         view(true);
         container.querySelector('[data-extension="'+CSS.escape(id)+'"] .xc-more')?.click();
         return;
       }
       await commit({installedExtensions:[...s.installedExtensions,id],enabledExtensions:[...new Set([...s.enabledExtensions,id])]});draw();api.toast('已安装，可从对话框的 + 使用。');
      },installed?'ec-command ec-manage':'ec-command ec-install'));
     }else{
      const toggle=btn('',async()=>{
       await commit({enabledExtensions:active?s.enabledExtensions.filter(k=>k!==id):[...s.enabledExtensions,id]});draw();
       list.querySelector('[data-extension="'+CSS.escape(id)+'"] [role=switch]')?.focus({preventScroll:true});
      },'ec-toggle');
      toggle.setAttribute('role','switch');toggle.setAttribute('aria-label','启用'+item.name);toggle.setAttribute('aria-checked',String(active));toggle.title=active?'已开启':'已关闭';
      if(active)actions.append(btn('在对话中用',async()=>{document.querySelector('#qy-studio-dialog[open]')?.close();await window.QyApp.useCapability(id,item.name);},'xc-text'));
      actions.append(toggle);
     }
     if(installedOnly||id.startsWith('custom-')){
       const details=btn('···',()=>{
         const extra=el('div','xc-extra');
         if(item.gateway)extra.append(btn('配置应用网关',()=>QySettings.open('gateway'),'xc-text'));
         if(id==='feishu-docx')extra.append(btn('配置飞书连接',()=>QySettings.open('feishu'),'xc-text'));
         if(item.endpoint)extra.append(el('p','ws-note',item.endpoint));
         if(active&&item.type==='MCP')extra.append(btn('查看工具',()=>window.QyConnectors.open(id)));
         if(installed){
           const pin=btn(pinned?'取消固定':'固定到左栏',async()=>{
             await commit({extensionPins:pinned?s.extensionPins.filter(k=>k!==id):[...s.extensionPins,id]});draw();
           },'xc-text');pin.setAttribute('aria-pressed',String(pinned));extra.append(pin);
           extra.append(btn('卸载',async()=>{
             await commit({installedExtensions:s.installedExtensions.filter(k=>k!==id),enabledExtensions:s.enabledExtensions.filter(k=>k!==id),extensionPins:s.extensionPins.filter(k=>k!==id)});draw();
           }));
         }else extra.append(btn('删除定义',async()=>{
           if(await window.qy.call('native.confirm',{title:'删除自定义扩展？',action:'删除扩展',danger:true,message:'「'+item.name+'」的本地定义和导入数据将被永久删除。'})){
             await commit({customExtensions:s.customExtensions.filter(i=>i.id!==id)});render();
           }
         }));
         showCardDetails(card,item,tags,extra);
       },'xc-more');
       details.setAttribute('aria-label','更多操作');details.setAttribute('aria-haspopup','dialog');actions.append(details);
     }
    }
    if(expert&&matches.length>limit)list.append(btn('显示更多专家',()=>{limit+=12;draw();},'ws-btn ec-more-experts'));
    if(!list.children.length){
      const empty=el('div','ec-empty',search||department?'没有匹配的'+kind:installedOnly?'还没有安装'+kind:'暂无可用'+kind);
      if(installedOnly&&hasCatalog)empty.append(btn('浏览扩展市场',()=>view(false)));
      list.append(empty);
    }
   }
   searchbox.oninput=()=>{search=searchbox.value;limit=12;draw();};
   wrap.append(list);draw();container.replaceChildren(wrap);
  }render();
 };
})();
