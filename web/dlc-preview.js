(function(){
 'use strict';
 const maxBundle=12*1024*1024,maxFiles=8*1024*1024;
 const kinds={page:'页面',workflow:'工作流',template:'模板',agent:'Agent',asset:'资源',tool:'工具'};
 const acts={read:'读取',write:'写入',send:'发送',run:'执行',background:'后台运行'};
 const resources={file:'文件',task:'任务',connector:'连接器',model:'模型'};
 const idLike=value=>typeof value==='string'&&/^[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*$/.test(value)&&value.length<=96;
 const pathLike=value=>typeof value==='string'&&value.length<=180&&value.split('/').every(part=>
   /^[a-zA-Z0-9_-][a-zA-Z0-9._-]*$/.test(part)&&!part.endsWith('.')&&!/^(con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\.|$)/i.test(part));
 const named=(value,limit)=>typeof value==='string'&&value.trim()&&value.length<=limit;
 const versionPattern=/^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9a-z-]+(?:\.[0-9a-z-]+)*))?$/i;
 const decoder=new TextDecoder('utf-8',{fatal:true});
 const packageIcon='m12 3 8 4.5v9L12 21l-8-4.5v-9zm0 9 8-4.5M12 12v9m0-9L4 7.5';
 const pendingDownloads=new Set();
 let updateDirectory;
 const el=(name,cls,text)=>{const node=document.createElement(name);if(cls)node.className=cls;if(text!==undefined)node.textContent=text;return node};
 const button=(text,fn,cls='dlc-action')=>{const node=el('button',cls,text);node.type='button';node.onclick=fn;return node};
 function icon(path){
   const ns='http://www.w3.org/2000/svg',svg=document.createElementNS(ns,'svg'),line=document.createElementNS(ns,'path');
   svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('class','dlc-icon');svg.setAttribute('aria-hidden','true');
   line.setAttribute('d',path);svg.append(line);return svg;
 }
 function isNewerVersion(candidate,current){
   const next=versionPattern.exec(candidate),previous=versionPattern.exec(current);
   if(!next||!previous)return false;
   for(let index=1;index<=3;index++){
     const a=BigInt(next[index]),b=BigInt(previous[index]);
     if(a!==b)return a>b;
   }
   if(!next[4]||!previous[4])return !next[4]&&!!previous[4];
   const nextParts=next[4].split('.'),previousParts=previous[4].split('.');
   for(let index=0;index<Math.min(nextParts.length,previousParts.length);index++){
     const a=nextParts[index],b=previousParts[index];
     if(a===b)continue;
     const aNumber=/^\d+$/.test(a),bNumber=/^\d+$/.test(b);
     if(aNumber!==bNumber)return !aNumber;
     if(!aNumber)return a>b;
     const aValue=BigInt(a),bValue=BigInt(b);
     if(aValue!==bValue)return aValue>bValue;
   }
   return nextParts.length>previousParts.length;
 }

 async function read(text){
   if(typeof text!=='string'||text.length>maxBundle)throw Error('DLC 套件超过 12 MiB。');
   let raw;try{raw=JSON.parse(text)}catch{throw Error('套件文件不是有效的 JSON。')}
   const m=raw?.manifest;
   if(raw?.format!=='qiyao.dlc/1'||m?.schemaVersion!==1||!idLike(m.id)||!idLike(m.publisher)||
      !named(m.name,160)||!named(m.description,2000)||!named(m.version,64)||
      !Array.isArray(m.content)||m.content.length>128||!Array.isArray(raw.files)||raw.files.length>128||
      !Array.isArray(m.permissions)||m.permissions.length>64||!Array.isArray(m.entrypoints)||m.entrypoints.length>24){
     throw Error('套件清单或版本不受支持。');
   }
   const items=new Map(),expected=new Set(),foldedPaths=new Set();
   for(const item of m.content){
     if(!idLike(item?.id)||items.has(item.id)||!Object.hasOwn(kinds,item.kind))throw Error('套件内容清单无效。');
     items.set(item.id,item);
     if(item.kind==='tool')continue;
     if(!pathLike(item.path)||foldedPaths.has(item.path.toLowerCase()))throw Error('套件文件路径无效或重复。');
     expected.add(item.path);foldedPaths.add(item.path.toLowerCase());
   }
   if(!m.entrypoints.length||new Set(m.entrypoints).size!==m.entrypoints.length||
       m.entrypoints.some(id=>!['workflow','page'].includes(items.get(id)?.kind))||
       m.permissions.some(p=>!p||!Object.hasOwn(acts,p.action)||!Object.hasOwn(resources,p.resource)||
         !named(p.scope,160)||!named(p.destination,160)||!['desktop','node'].includes(p.execution)))throw Error('套件入口或权限声明无效。');
   const files=new Map(),hashes=new Map();let total=0;
   for(const entry of raw.files){
     if(!entry||!expected.delete(entry.path)||typeof entry.data!=='string'||!/^[0-9a-f]{64}$/.test(entry.sha256))throw Error('套件包含未声明的文件。');
     let bytes;
     try{const binary=atob(entry.data);if(btoa(binary)!==entry.data)throw Error();bytes=Uint8Array.from(binary,char=>char.charCodeAt(0))}
     catch{throw Error('套件包含无效的文件内容。')}
     total+=bytes.length;if(total>maxFiles)throw Error('套件内容超过 8 MiB。');
     const hash=new Uint8Array(await crypto.subtle.digest('SHA-256',bytes));
     if(Array.from(hash,b=>b.toString(16).padStart(2,'0')).join('')!==entry.sha256)throw Error('文件校验失败：'+entry.path);
     files.set(entry.path,bytes);
     hashes.set(entry.path,entry.sha256);
   }
   if(expected.size)throw Error('缺少套件清单中的文件。');
   return {m,items,files,hashes};
 }

 async function downloadRelease({id,version,sha256}){
   const text=await qy.call('cloud.package',{id,version,sha256});
   const bundle=await read(text);
   if(bundle.m.id!==id||bundle.m.version!==version)throw Error('套件清单与云端发布信息不一致，请刷新版本列表。');
   return bundle;
 }
 const hasPage=({m,items})=>m.entrypoints.some(id=>items.get(id).kind==='page');

 const pageTags=new Set('ARTICLE ASIDE BLOCKQUOTE BR CAPTION CODE DD DETAILS DIV DL DT EM FIGCAPTION FIGURE FOOTER H1 H2 H3 H4 H5 H6 HEADER HR LI MAIN MARK OL P PRE SECTION SMALL SPAN STRONG SUMMARY TABLE TBODY TD TH THEAD TR UL'.split(' '));
 function pagePreview(source,title){
   const template=el('template');template.innerHTML=source;
   for(const element of template.content.querySelectorAll('*')){
     if(element.namespaceURI!=='http://www.w3.org/1999/xhtml'||!pageTags.has(element.tagName)){element.remove();continue}
     for(const attr of Array.from(element.attributes))if(!['lang','dir','colspan','rowspan','open'].includes(attr.name))element.removeAttribute(attr.name);
   }
   const surface=el('section','dlc-page');surface.setAttribute('aria-label',title);
   const style=el('style','','h1,h2,h3,h4,h5,h6{line-height:1.3;margin:0 0 8px}h1{font-size:23px}p,ul,ol,pre,table{margin:0 0 12px}pre{white-space:pre-wrap}table{border-collapse:collapse}td,th{border:1px solid var(--settings-line);padding:6px 9px}');
   surface.attachShadow({mode:'open'}).append(style,template.content);
   return surface;
 }

 function mount(root,importDraft,previewPackages,workflow){
   const head=el('header','dlc-head'),title=el('h2','','DLC'),status=el('p','dlc-status');
   const localButton=button('打开本地 DLC',openLocal);
   localButton.prepend(icon('M3 7h6l2 2h10l-2 10H3z'));
   status.setAttribute('role','status');
   const installed=group('已安装',false),online=group('官网 DLC',false);
   const local=group('本地文件');
   const views=el('div','ec-tabs dlc-views');
   views.setAttribute('role','group');views.setAttribute('aria-label','DLC 视图');
   const installedView=el('div','dlc-view'),catalogView=el('div','dlc-view');
   installedView.id='dlc-installed-'+crypto.randomUUID();
   catalogView.id='dlc-catalog-'+crypto.randomUUID();
   const showInstalled=button('已安装',()=>showView('installed'),'ec-tab');
   const showCatalog=button('可下载',()=>showView('catalog'),'ec-tab');
   showInstalled.setAttribute('aria-controls',installedView.id);
   showCatalog.setAttribute('aria-controls',catalogView.id);
   views.append(showInstalled,showCatalog);
   installedView.append(installed.section,local.section);
   catalogView.append(online.section);
   const directoryActions=el('div','dlc-directory-actions');
   const directoryStatus=el('p','dlc-status'),refresh=button('刷新目录',loadReleases,'dlc-action dlc-directory-refresh');
   const visit=button('打开官网 DLC',async()=>{
     try{await qy.call('web.openResult',{url:website});}
     catch(error){directoryStatus.textContent=error.message;}
   });
   visit.hidden=true;
   directoryStatus.setAttribute('aria-live','polite');
   directoryActions.append(refresh,visit);
   head.append(title,localButton,directoryActions);
   online.section.prepend(directoryStatus);
   root.append(head,views,status,installedView,catalogView);
   let selected=null,website,loading=false,catalogRequested=false;
   const renderedInstalled=new Map();
   const installedPackage=id=>workflow.installed().find(item=>item.id===id);
   const canInstall=({id,version,kind})=>{
     if(kind!=='dlc')return false;
     const item=installedPackage(id);
     return !item||isNewerVersion(version,item.version);
   };
   const canPreview=({id,version,kind})=>{
     if(kind==='extension')return true;
     const item=installedPackage(id);
     return kind==='dlc'&&item?.hasPage&&item.version===version;
   };
   function releaseAction(release){
     const item=installedPackage(release.id);
     if(release.kind==='extension'||!item)return '下载';
     return canInstall(release)?'更新':'预览';
   }
   installed.list.append(moduleRow({
     name:'工作流',description:'搭建、发布工作流，并在对话或定时任务中运行。',
     path:'M4 4h6v6H4zM14 14h6v6h-6zM7 10v7h7',label:'工作流 DLC',
     enabled:workflow.enabled,setEnabled:workflow.setEnabled,onChange:()=>{
       syncWorkflowImports(local.list,workflow.enabled());
       syncWorkflowImports(online.list,workflow.enabled());
     }
   }));
   updateDirectory=(id,origin,error,completion)=>{
     if(!root.isConnected)return;
     const installedItem=installedPackage(id);
     if(installedItem){
       drawInstalled();
       if(completion&&root===origin&&!catalogView.hidden)status.textContent=completion+'「'+installedItem.name+'」。';
     }
     const row=Array.from(online.list.children).find(item=>item.dataset.releaseId===id);
     if(row){
       const release={id,version:row.dataset.releaseVersion,kind:row.dataset.releaseKind};
       if(!canInstall(release)&&!canPreview(release)){
         row.remove();
         if(!online.list.childElementCount)directoryStatus.textContent='当前组织暂无可下载的 DLC。';
       }else{
         const control=row.querySelector('.dlc-release-download');
         control.disabled=pendingDownloads.has(id);
         control.textContent=releaseAction(release);
         row.querySelector('.dlc-status').textContent=error||(pendingDownloads.has(id)?'正在下载…':'');
       }
     }
     refresh.disabled=loading||pendingDownloads.size>0;
   };
   showView('installed');
   drawInstalled();
   drawPackages();

   function showView(view){
     const catalog=view==='catalog';
     installedView.hidden=catalog;
     catalogView.hidden=!catalog;
     localButton.hidden=catalog;
     directoryActions.hidden=!catalog;
     showInstalled.setAttribute('aria-pressed',String(!catalog));
     showCatalog.setAttribute('aria-pressed',String(catalog));
     status.textContent='';
     if(catalog&&!catalogRequested)void loadReleases();
   }
   function group(name,showHeading=true){
     const section=el('section','dlc-group'),list=el('ul','dlc-list');
     const heading=showHeading?el('h3','',name):null;
     if(heading){
       heading.id='dlc-group-'+crypto.randomUUID();
       section.setAttribute('aria-labelledby',heading.id);
       section.append(heading);
     }else section.setAttribute('aria-label',name);
     section.append(list);
     return {section,list};
   }
   async function loadReleases(){
     if(loading)return;
     catalogRequested=true;
     loading=true;
     refresh.disabled=true;
     visit.hidden=true;
     online.list.replaceChildren();
     directoryStatus.textContent='正在读取目录…';
     try{
       const session=await qy.call('cloud.session');
       if(!root.isConnected)return;
       if(!session){
         directoryStatus.textContent='登录后可下载当前组织可见的 DLC。';
         return;
       }
       website=new URL('/dlc',session.endpoint).href;
       visit.hidden=false;
       if(session.offline){
         directoryStatus.textContent='联网后可下载当前组织可见的 DLC。';
         return;
       }
       const result=await qy.call('cloud.releases');
       if(!root.isConnected)return;
       const releases=(Array.isArray(result?.items)?result.items:[]).filter(release=>
         release&&(canInstall(release)||canPreview(release)));
       online.list.replaceChildren(...releases.map(releaseRow));
       directoryStatus.textContent=releases.length?'':'当前组织暂无可下载的 DLC。';
     }catch(error){
       if(root.isConnected)directoryStatus.textContent=error.message;
     }finally{loading=false;refresh.disabled=pendingDownloads.size>0;}
   }
   function releaseRow(release){
     const notice=el('p','dlc-status');
     notice.setAttribute('aria-live','polite');
     const actions=el('div','dlc-module-actions');
     const preview=button('预览',()=>setPreviewExpanded(detail.hidden),'dlc-action dlc-module-download');
     preview.hidden=true;
     let detail,verifiedPreview;
     const download=button(releaseAction(release),async()=>{
       if(!canInstall(release)&&!canPreview(release)){
         updateDirectory?.(release.id,root);return;
       }
       if(pendingDownloads.has(release.id))return;
       status.textContent='';
       pendingDownloads.add(release.id);
       updateDirectory?.(release.id,root);
       let issue,completion;
       try{
         const bundle=verifiedPreview||await downloadRelease(release);
         const install=canInstall(release)&&bundle.m.entrypoints.some(id=>bundle.items.get(id).kind==='workflow');
         if(!detail&&entry.isConnected&&(hasPage(bundle)||release.kind==='extension')){
           detail=el('div','dlc-detail');
           detail.id='dlc-detail-'+crypto.randomUUID();
           fillDetails(detail,bundle,release.kind==='dlc');
           entry.append(detail);
           verifiedPreview=bundle;
           preview.setAttribute('aria-controls',detail.id);
           preview.hidden=false;
           setPreviewExpanded(!install);
         }
         if(install){
           if(!workflow.enabled())throw Error('启用工作流 DLC 后可安装。');
           const upgrade=!!installedPackage(release.id);
           notice.textContent=upgrade?'正在更新…':'正在安装…';
           const item=await workflow.install(bundle);
           if(item.version===release.version)completion=upgrade?'已更新':'已安装';
         }
         if(detail&&(!install||completion)){
           const focused=document.activeElement===download;
           download.hidden=true;
           if(focused)preview.focus({preventScroll:true});
         }
       }catch(error){
         issue=error.message;
         if(detail)setPreviewExpanded(true);
       }finally{
         pendingDownloads.delete(release.id);
         updateDirectory?.(release.id,root,issue,completion);
       }
     },'dlc-action dlc-module-download dlc-release-download');
     actions.append(preview,download);
     function setPreviewExpanded(expanded){
       detail.hidden=!expanded;
       preview.textContent=expanded?'收起预览':'预览';
       preview.setAttribute('aria-expanded',String(expanded));
     }
     download.disabled=pendingDownloads.has(release.id);
     download.title='版本 '+release.version;
     if(download.disabled)notice.textContent='正在下载…';
     const {entry,text}=compactRow({name:release.name,description:release.description},actions);
     entry.dataset.releaseId=release.id;
     entry.dataset.releaseVersion=release.version;
     entry.dataset.releaseKind=release.kind;
     text.append(notice);
     return entry;
   }
   function drawInstalled(){
     for(const item of workflow.installed()){
       let row=renderedInstalled.get(item.id);
       if(!row){
         row=moduleRow({
           name:item.name,description:item.description,
           label:item.name+' DLC',enabled:()=>installedPackage(item.id).enabled,
           setEnabled:value=>workflow.setInstalledEnabled(item.id,value)
         });
         installed.list.append(row);
         renderedInstalled.set(item.id,row);
       }else{
         row.querySelector('.dlc-name').textContent=item.name;
         const description=row.querySelector('.dlc-description');
         if(description)description.textContent=item.description;
         else if(item.description)row.querySelector('.dlc-row-text').append(el('p','dlc-description',item.description));
         row.querySelector('[role="switch"]').setAttribute('aria-label',item.name+' DLC');
       }
       row.title='版本 '+item.version;
     }
   }
   function moduleRow({name,description,path,label,enabled,setEnabled,onChange}){
     const toggle=button('',async()=>{
       if(toggle.getAttribute('aria-disabled')==='true')return;
       status.textContent='';toggle.setAttribute('aria-disabled','true');
       try{await setEnabled(!enabled());}
       catch(error){status.textContent=error.message;}
       finally{toggle.setAttribute('aria-checked',String(enabled()));onChange?.();toggle.removeAttribute('aria-disabled');}
     },'ec-toggle dlc-module-toggle');
     toggle.setAttribute('role','switch');toggle.setAttribute('aria-label',label);
     toggle.setAttribute('aria-checked',String(enabled()));
     return compactRow({name,description,path},toggle).entry;
   }
   function compactRow({name,description,path=packageIcon},action){
     const entry=el('li','dlc-entry'),row=el('div','dlc-row dlc-module'),text=el('div','dlc-row-text');
     const mark=el('span','dlc-module-icon');
     mark.append(icon(path));
     text.append(el('h4','dlc-name',name));
     if(description)text.append(el('p','dlc-description',description));
     row.append(mark,text,action);
     entry.append(row);
     return {entry,text};
   }
   function syncWorkflowImports(container,enabled){
     for(const entry of container.querySelectorAll('[data-workflow-import]')){
       entry.querySelector('button').disabled=!enabled||entry.dataset.workflowImport==='invalid';
       entry.querySelector('.dlc-status').hidden=enabled;
     }
   }
   async function openLocal(){
     localButton.disabled=true;status.textContent='';
     try{
       const file=await qy.call('file.open',{kind:'dlc'});
       if(!file)return;
       status.textContent='正在检查 DLC…';
       const bundle=await read(file.text);
       previewPackages.set(bundle.m.id,{bundle,filename:file.name});
       status.textContent='';drawPackages(bundle.m.id);
     }catch(error){status.textContent=error.message}
     finally{localButton.disabled=false}
   }
   function drawPackages(focusId){
     selected=null;
     local.list.replaceChildren();
     for(const [id,{bundle,filename}] of previewPackages){
       const {entry,control}=packageRow(bundle,filename);
       local.list.append(entry);
       if(id===focusId&&root.isConnected){
         control.scrollIntoView({block:'nearest'});control.focus({preventScroll:true});
       }
     }
     local.section.hidden=!local.list.childElementCount;
   }
   function packageRow(bundle,filename){
     const {m}=bundle,entry=el('li','dlc-entry'),detail=el('div','dlc-detail');
     const row=el('div','dlc-row'),text=el('div','dlc-row-text');
     const control=button('详情',()=>{
       if(selected===entry){collapse(entry);selected=null;return}
       if(selected)collapse(selected);
       if(!detail.hasChildNodes())fillDetails(detail,bundle,false);
       detail.hidden=false;setDisclosure(control,m.name,true);selected=entry;
     },'dlc-action dlc-row-action');
     detail.id='dlc-detail-'+crypto.randomUUID();detail.hidden=true;
     setDisclosure(control,m.name,false);control.setAttribute('aria-controls',detail.id);
     const name=el('h4','dlc-name',m.name);name.title=m.name;
     text.append(name,el('p','dlc-description',m.description));
     if(filename){const file=el('p','dlc-filename',filename);file.title=filename;text.append(file);}
     row.append(icon('m12 3 8 4.5v9L12 21l-8-4.5v-9zm0 9 8-4.5M12 12v9m0-9L4 7.5'),text,el('span','dlc-version','v'+m.version),control);
     entry.append(row,detail);return {entry,control};
   }
   function collapse(entry){
     entry.querySelector('.dlc-detail').hidden=true;
     setDisclosure(entry.querySelector('.dlc-row-action'),entry.querySelector('.dlc-name').textContent,false);
   }
   function setDisclosure(control,name,expanded){
     control.textContent=expanded?'收起':'详情';
     control.setAttribute('aria-label',expanded?'收起'+name:name+'详情');
     control.setAttribute('aria-expanded',String(expanded));
   }
   function fillDetails(detail,bundle,fromCatalog){
     const {m,items,files}=bundle;
     const entries=el('ul','dlc-entries'),severalPages=m.entrypoints.filter(id=>items.get(id).kind==='page').length>1;
     for(const id of m.entrypoints){
       const item=items.get(id),entry=el('li','dlc-component');
       if(item.kind==='page'){
         const target=el('div','dlc-page-slot'),row=el('div','dlc-component-row');
         target.hidden=true;
         const view=button('查看页面',()=>{
           if(!target.hasChildNodes()){
             try{target.append(pagePreview(decoder.decode(files.get(item.path)),m.name+'页面预览'))}
             catch{target.append(el('p','dlc-status','无法读取页面。'))}
           }
           target.hidden=!target.hidden;view.textContent=target.hidden?'查看页面':'收起页面';
           view.setAttribute('aria-expanded',String(!target.hidden));
         });
         target.id='dlc-page-'+crypto.randomUUID();view.setAttribute('aria-controls',target.id);
         view.setAttribute('aria-expanded','false');row.append(el('span','',severalPages?'页面 '+item.id:'页面'),view);entry.append(row,target);
       }else{
         let name=item.id,source=null;
         try{
           const text=decoder.decode(files.get(item.path)),draft=JSON.parse(text);
           source=text;if(named(draft?.workflow?.name,160))name=draft.workflow.name;
         }catch{}
         const row=el('div','dlc-component-row');row.append(el('span','',name));entry.append(row);
         if(!fromCatalog){
           const action=button('导入工作流',async()=>{
             action.disabled=true;status.textContent='';
             try{await importDraft(source)}catch(error){status.textContent=error.message}
             finally{action.disabled=source===null||!workflow.enabled()}
           });
           entry.dataset.workflowImport=source===null?'invalid':'ready';
           row.append(action);entry.append(el('p','dlc-status','启用工作流 DLC 后可导入。'));
         }
       }
       entries.append(entry);
     }
     const access=el('div','dlc-access');
     if(!m.permissions.length)access.append(el('p','','无额外权限'));
     else{
       const list=el('ul','dlc-permissions');access.append(el('h4','','声明的权限'),list);
       for(const p of m.permissions){
         const item=el('li','');
         item.append(el('strong','',acts[p.action]+resources[p.resource]),el('span','',p.scope),el('span','',(p.execution==='node'?'Node':'本机')+'，数据去向：'+p.destination));
         list.append(item);
       }
     }
     const info=el('details','dlc-manifest'),inventory=el('ul','dlc-permissions');
     for(const item of items.values()){
       const row=el('li');row.append(el('span','',kinds[item.kind]),el('span','',item.id));inventory.append(row);
     }
     info.append(el('summary','','包信息'),el('p','','包标识 '+m.id),inventory);
     detail.append(el('p','dlc-description-full',m.description),entries,access,info);
     syncWorkflowImports(detail,workflow.enabled());
   }
 }
 window.QyDlcPreview=Object.freeze({mount,isNewerVersion});
})();
