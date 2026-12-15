(() => {
  'use strict';
  const threads=new Map();
  let renderApp,notify,icon,side,owner,root,pane,drawn='',lastLayout='',frame=0,dragging=false;
  let revision=Date.now()*1000;
  const call=(method,args)=>window.qy.call(method,args);
  const node=(tag,cls,text)=>{const e=document.createElement(tag);if(cls)e.className=cls;if(text!==undefined)e.textContent=text;return e;};
  function button(label,fn,cls='',aria=label){
    const b=node('button',cls,label);b.type='button';b.title=aria;b.setAttribute('aria-label',aria);b.onclick=fn;return b;
  }
  function glyphButton(symbol,label,fn){
    const b=button('',fn,'qp-icon',label);b.append(icon(symbol));return b;
  }
  function state(id){if(!threads.has(id))threads.set(id,{open:false,wide:false,tabs:[],active:null});return threads.get(id);}
  function selected(id){const s=state(id);return s.tabs.find(t=>t.id===s.active);}
  function refresh(){drawn='';renderApp();}
  function reject(error){notify(error?.message||'预览暂时无法打开。');}
  function release(tab){if(tab?.file?.id)call('preview.release',{id:tab.file.id}).catch(()=>{});}
  function openTab(id,tab){
    const s=state(id),index=s.tabs.findIndex(item=>item.key===tab.key);
    if(index>=0){
      if(s.tabs[index].officeDirty||s.tabs[index].officeSaving){release(tab);s.active=s.tabs[index].id;s.open=true;refresh();return true;}
      release(s.tabs[index]);s.tabs[index]=tab;
    }
    else{
      if(s.tabs.length>=12){release(tab);notify('请先关闭一个预览标签。');return false;}
      s.tabs.push(tab);
    }
    s.active=tab.id;s.open=true;refresh();return true;
  }
  function openFile(id,file,key=crypto.randomUUID()){
    return !!file?.kind&&openTab(id,{id:crypto.randomUUID(),key,type:file.kind,title:file.name,file});
  }
  function activeTaskFile(id){
    const s=threads.get(id),key=s?.open?selected(id)?.key:'';
    return key?.startsWith('task/')?key.slice(5):'';
  }
  async function pick(id,onOpen){
    try{const file=await call('preview.pickFile');if(file){onOpen?.();openFile(id,file);}}
    catch(e){reject(e);}
  }
  function address(raw){
    const text=String(raw).trim();if(!text)return '';
    const url=new URL(/^[a-z][\w+.-]*:\/\//i.test(text)?text:'https://'+text);
    if(!['https:','http:'].includes(url.protocol)||url.username||url.password||url.href.length>4096)throw Error('请输入有效的网站地址。');
    return url.href;
  }
  function surface(id,type,title,{unique=true,...initial}={}){
    const s=state(id),existing=unique&&s.tabs.find(t=>t.type===type);
    if(existing){s.active=existing.id;s.open=true;refresh();return existing;}
    const key=crypto.randomUUID(),tab={id:key,key,type,title,...initial};
    openTab(id,tab);return s.active===key?tab:null;
  }
  function addLaunch(id){return surface(id,'launch','新标签页');}
  function openProjectGit(id,gitTreesOpen,gitFocus){
    const existing=state(id).tabs.find(tab=>tab.type==='project-git');
    const view={gitTreesOpen,gitFocus};
    if(existing&&gitTreesOpen!==undefined)Object.assign(existing,view);
    return surface(id,'project-git','Git 与工作树',view);
  }
  function gitAction(id,project,onOpen){
    return QyProjectPanel.gitAction(id,project,(showTrees,trigger)=>{onOpen?.();openProjectGit(id,showTrees,trigger);},icon);
  }
  function openProjectReview(id,task){
    const key='project-review/'+task,existing=state(id).tabs.find(tab=>tab.key===key);
    if(existing){const s=state(id);s.active=existing.id;s.open=true;refresh();return true;}
    return openTab(id,{id:crypto.randomUUID(),key,type:'project-review',title:'项目变更',task});
  }
  function openWeb(id,url='',tab){
    try{
      const s=state(id),next=address(url);
      if(tab&&s.tabs.includes(tab)){
        Object.assign(tab,{url:next,title:'浏览器',navigation:++revision,error:''});
        s.active=tab.id;s.open=true;refresh();return true;
      }
      return !!surface(id,'web','浏览器',{unique:false,url:next,navigation:++revision});
    }catch(e){reject(e);return false;}
  }
  function stopTerminal(tab){
    if(tab?.terminal?.running)call('preview.cancelCommand',{requestId:tab.terminal.running}).catch(reject);
  }
  function closeTab(id,tab,discard=false){
    const s=state(id),index=s.tabs.indexOf(tab);if(index<0)return;
    if(tab.officeSaving){notify('文档正在保存，请稍候。');return;}
    if(tab.officeDirty&&!discard){tab.officeClose=true;s.active=tab.id;refresh();return;}
    s.tabs.splice(index,1);release(tab);stopTerminal(tab);
    if(tab.type==='web')call('preview.closeWeb',{id:tab.id}).catch(()=>{});
    if(s.active===tab.id)s.active=s.tabs[Math.min(index,s.tabs.length-1)]?.id||null;
    if(!s.tabs.length)addLaunch(id);else refresh();
  }
  function toggle(id,show=false){
    const s=state(id);s.open=show||!s.open;
    if(s.open&&!s.tabs.length)addLaunch(id);else refresh();
  }
  function clear(id){
    for(const tab of threads.get(id)?.tabs||[]){
      release(tab);stopTerminal(tab);if(tab.type==='web')call('preview.closeWeb',{id:tab.id}).catch(()=>{});
    }
    threads.delete(id);
  }

  function table(rows,header=false){
    const t=node('table','qp-table');
    for(const [i,row] of rows.entries()){
      const tr=node('tr');for(const item of row)tr.append(node(i===0&&header?'th':'td','',item??''));t.append(tr);
    }return t;
  }
  function delimited(text,separator){
    const out=[];let row=[],value='',quoted=false;
    function field(){if(row.length<35)row.push(value.slice(0,600));value='';}
    for(let i=0;i<text.length&&out.length<160;i++){
      const c=text[i];
      if(c==='"'&&(quoted||!value)){
        if(quoted&&text[i+1]==='"'){value+='"';i++;}else quoted=!quoted;
      }else if(!quoted&&(c===separator||c==='\r'||c==='\n')){
        field();if(c!==separator){out.push(row);row=[];if(c==='\r'&&text[i+1]==='\n')i++;}
      }else value+=c;
    }
    if((value||row.length)&&out.length<160){field();out.push(row);}
    return out;
  }
  function inline(parent,text,id){
    const re=/(\*\*[^*]{1,1000}\*\*|`[^`]{1,1000}`|\[[^\]\r\n]{1,200}\]\(https?:\/\/[^\s)]{1,1600}\))/g;
    let i=0;
    for(const m of String(text).matchAll(re)){
      parent.append(document.createTextNode(text.slice(i,m.index)));const raw=m[0];
      if(raw.startsWith('[')){
        const end=raw.indexOf('](');parent.append(button(raw.slice(1,end),()=>openWeb(id,raw.slice(end+2,-1)),'qp-link'));
      }else parent.append(node(raw.startsWith('`')?'code':'strong','',raw.startsWith('`')?raw.slice(1,-1):raw.slice(2,-2)));
      i=m.index+raw.length;
    }
    parent.append(document.createTextNode(text.slice(i)));
  }
  function markdown(text,id){
    const out=node('article','qp-paper qp-markdown'),lines=text.split(/\r?\n/).slice(0,2200);
    const cells=s=>s.trim().replace(/^\||\|$/g,'').split('|',35).map(x=>x.trim().slice(0,600));
    for(let i=0;i<lines.length;i++){
      const line=lines[i];
      if(!line.trim())continue;
      if(/^\s*```/.test(line)){
        const code=[];while(i+1<lines.length&&!/^\s*```/.test(lines[i+1]))code.push(lines[++i]);
        if(i+1<lines.length)i++;out.append(node('pre','qp-code',code.join('\n')));continue;
      }
      if(line.includes('|')&&lines[i+1]&&/^\s*\|?\s*:?-{3,}/.test(lines[i+1])){
        const rows=[cells(line)];i++;
        while(i+1<lines.length&&lines[i+1].includes('|')&&lines[i+1].trim()){
          i++;if(rows.length<160)rows.push(cells(lines[i]));
        }
        out.append(table(rows,true));continue;
      }
      const heading=line.match(/^(#{1,6})\s+(.+)$/);
      if(heading){const el=node('h'+heading[1].length);inline(el,heading[2],id);out.append(el);continue;}
      const marker=line.match(/^\s*(-|\*|\d+\.)\s+/);
      if(marker){
        const list=node(/\d/.test(marker[1])?'ol':'ul');
        do{const li=node('li');inline(li,lines[i].replace(/^\s*(?:-|\*|\d+\.)\s+/,''),id);list.append(li);}
        while(i+1<lines.length&&/^\s*(?:-|\*|\d+\.)\s+/.test(lines[i+1])&&(i++,true));
        out.append(list);continue;
      }
      const el=node(line.startsWith('> ')?'blockquote':'p');inline(el,line.replace(/^> /,''),id);out.append(el);
    }
    return out;
  }

  function fileContent(tab,id){
    const body=tab.file?.body||{},view=node('div','qp-scroll');
    if(tab.type==='image'){
      const image=node('img','qp-image');image.alt=tab.title;image.src=tab.image;view.append(image);
    }else if(tab.type==='markdown')view.append(markdown(body.text||'',id));
    else if(tab.type==='text')view.append(node('pre','qp-code qp-source',body.text||''));
    else if(tab.type==='table')view.append(table(delimited(body.text||'',body.separator||','),true));
    else if(tab.type==='docx'){
      const paper=node('article','qp-paper');
      for(const block of body.blocks||[])paper.append(block.kind==='table'?table(block.rows):node(block.heading?'h2':'p','',block.text));
      if(!paper.childElementCount)paper.append(node('p','qp-note','文档中没有可预览的正文。'));view.append(paper);
    }else if(tab.type==='xlsx'){
      const sheets=body.sheets||[],control=node('select','qp-sheets'),area=node('div');control.setAttribute('aria-label','工作表');
      sheets.forEach((sheet,i)=>{const opt=node('option','',sheet.name||`工作表 ${i+1}`);opt.value=String(i);control.append(opt);});
      if(sheets.length){
        control.value=String(tab.sheet||0);const paint=()=>area.replaceChildren(table(sheets[tab.sheet||0].rows));
        control.onchange=()=>{tab.sheet=Number(control.value);paint();};paint();view.append(control,area);
      }else view.append(node('p','qp-note','没有可预览的工作表。'));
    }else if(tab.type==='pptx'){
      for(const [i,slide] of (body.slides||[]).entries()){
        const card=node('section','qp-slide');card.append(node('small','',`第 ${i+1} 页`));
        for(const [j,line] of slide.lines.entries())card.append(node(j===0?'h2':'p','',line));view.append(card);
      }
    }else view.append(node('div','qp-empty','此文件格式暂时无法在右侧预览。'));
    if(body.truncated)view.append(node('p','qp-note','预览仅显示文件开头。'));
    return view;
  }

  function sync(){
    frame=0;
    const layout=document.getElementById('qy-layout');
    const tab=owner&&selected(owner),visible=side&&!side.hidden&&root?.isConnected&&pane?.isConnected&&!dragging&&
      !layout.hidden&&!layout.hasAttribute('data-preview-moving')&&!document.querySelector('dialog[open], :popover-open, #nv-task-menu:not([hidden])');
    const rect=visible&&(tab?.type==='web'||tab?.type==='native')&&pane.getBoundingClientRect();
    const dpr=window.devicePixelRatio||1;
    const payload=rect&&rect.width>1&&rect.height>1?{mode:tab.officeEdit?'office':tab.type,id:tab.file?.id||tab.id,url:tab.type==='web'?tab.url||'':'',
      navigation:tab.navigation||0,x:Math.round(rect.x*dpr),y:Math.round(rect.y*dpr),width:Math.round(rect.width*dpr),height:Math.round(rect.height*dpr)}:{mode:'hidden'};
    const stamp=JSON.stringify(payload);if(stamp===lastLayout)return;lastLayout=stamp;
    call('preview.layout',{...payload,revision:++revision}).catch(error=>{
      if(stamp===lastLayout&&payload.mode!=='hidden'&&pane){
        pane.textContent=error?.message||'无法加载右侧预览。';pane.classList.add('qp-empty');
      }
    });
  }
  function queue(){if(!frame)frame=requestAnimationFrame(sync);}
  const resize=new ResizeObserver(queue);

  function toolbar(tab,id){
    const bar=node('div','qp-browserbar');
    const navigate=action=>()=>call('preview.history',{id:tab.id,action}).catch(reject);
    const back=button('‹',navigate('back'),'qp-icon','返回'),forward=button('›',navigate('forward'),'qp-icon','前进');
    back.dataset.nav='back';forward.dataset.nav='forward';back.disabled=!tab.back;forward.disabled=!tab.forward;
    const input=node('input','qp-address');input.setAttribute('aria-label','网址');input.placeholder='输入网址';input.value=tab.url||'';
    const form=node('form','qp-addressbox');form.append(input);
    form.onsubmit=e=>{e.preventDefault();if(input.value.trim())openWeb(id,input.value,tab);};
    bar.append(back,forward,button('↻',navigate('reload'),'qp-icon','刷新'),form);
    const status=node('div','qp-browser-status',tab.error||'');status.hidden=!tab.error;return [bar,status];
  }
  const typeIcons={launch:'studio',web:'globe',folder:'folder',changes:'changes','project-review':'changes','project-git':'git',terminal:'terminal',image:'image'};
  const changeNames={created:'新建',modified:'修改',renamed:'重命名'};
  function item(label,symbol,fn,detail=''){
    const row=button('',fn,'qp-entry',label),name=node('span','qp-entry-name',label);
    row.append(icon(symbol),name);
    if(detail)row.append(node('small','qp-entry-detail',detail));
    row.append(icon('next'));
    return row;
  }
  function workspaceFile(id,file,scoped=false){
    if(file.body!==undefined){
      return openFile(id,{name:file.name,kind:'markdown',body:{text:file.body}},'document/'+file.id);
    }
    return QyTaskAccess.preview(id,file.path,scoped).then(value=>{
      if(threads.has(id))return openFile(id,value,'task/'+QyChatFiles.pathKey(file.path));
      else if(value?.id)call('preview.release',{id:value.id}).catch(()=>{});
      return false;
    }).catch(error=>{reject(error);return false;});
  }
  function fileIcon(file){
    return /\.(png|jpe?g|webp|gif|bmp|ico)$/i.test(file.name)?'image':/\.html?$/i.test(file.name)?'globe':'file';
  }
  function launch(id,files,project){
    const home=node('div','qp-scroll qp-launch'),menu=node('div','qp-launch-menu');
    menu.append(
      item('打开浏览器','globe',()=>openWeb(id)),
      item('查看文件夹','folder',()=>surface(id,'folder','工作文件夹',{path:'.'})),
      item('查看变更','changes',()=>project?.task?openProjectReview(id,project.task):surface(id,'changes','对话文件变更')),
      item('打开终端','terminal',()=>surface(id,'terminal','PowerShell 命令',{terminal:{draft:'',lines:[]}}))
    );
    if(project)menu.append(item('Git 与工作树','git',()=>openProjectGit(id)));
    home.append(menu);
    const list=node('section','qp-launch-files'),head=node('header','qp-list-head');
    head.append(node('h2','',files.length?'产物（'+files.length+'）':'产物'),button('打开本机文件',()=>pick(id),'qp-small'));
    list.append(head);
    if(!files.length)list.append(node('p','qp-note','本次对话生成的文件会出现在这里。'));
    for(const file of files)list.append(item(file.name,fileIcon(file),()=>workspaceFile(id,file)));
    home.append(list);return home;
  }
  function folderView(tab,id){
    const area=node('div','qp-scroll qp-workarea'),head=node('header','qp-view-head'),entries=node('div','qp-file-list');
    const label=node('strong','','工作文件夹');
    const up=glyphButton('back','上一级文件夹',()=>load(tab.path.split('\\').slice(0,-1).join('\\')||'.'));
    head.append(up,label,glyphButton('refresh','刷新文件夹',()=>load(tab.path)),button('打开本机文件',()=>pick(id),'qp-small'));
    area.append(head,entries);
    async function load(path){
      const request=tab.folderRequest=(tab.folderRequest||0)+1;
      entries.replaceChildren(node('p','qp-note','正在读取文件夹…'));
      try{
        const result=await QyTaskAccess.listPreview(id,path);
        if(tab.folderRequest!==request)return;
        tab.path=path;label.textContent=result.path;label.title=result.path;
        up.disabled=path==='.';entries.replaceChildren();
        const list=[...(result.entries||[])].sort((a,b)=>Number(b.directory)-Number(a.directory)||a.name.localeCompare(b.name,'zh-CN'));
        for(const entry of list){
          const target=path==='.'?entry.name:path+'\\'+entry.name;
          const absolute=result.path.replace(/[\\/]+$/,'')+'\\'+entry.name;
          entries.append(item(entry.name,entry.directory?'folder':fileIcon(entry),()=>entry.directory?load(target):workspaceFile(id,{...entry,path:absolute},true)));
        }
        if(!list.length)entries.append(node('p','qp-note','此文件夹为空。'));
        if(result.limited)entries.append(node('p','qp-note','已显示前 150 项。'));
      }catch(error){
        if(tab.folderRequest===request)entries.replaceChildren(node('p','qp-note',error.message));
      }
    }
    up.disabled=tab.path==='.';void load(tab.path);return area;
  }
  function folderChanged(id){
    const tab=threads.get(id)?.tabs.find(entry=>entry.type==='folder');
    if(tab){tab.path='.';tab.folderRequest=(tab.folderRequest||0)+1;}
    if(owner===id&&['folder','terminal','project-git','project-review'].includes(selected(id)?.type))refresh();
  }
  function changesView(files,id){
    const list=node('div','qp-scroll qp-workarea'),changes=files.filter(file=>changeNames[file.change]);
    list.append(node('h2','qp-view-title','本次对话的文件变更'));
    for(const file of changes)list.append(item(file.name,fileIcon(file),()=>{
      if(file.patch)openTab(id,{id:crypto.randomUUID(),key:'change/'+file.path,type:'patch',title:file.name+' · 变更',change:file});
      else workspaceFile(id,file);
    },changeNames[file.change]));
    if(!changes.length)list.append(node('p','qp-note','本次对话还没有已记录的文件变更。'));
    return list;
  }
  function patchView(file,id){
    const view=node('div','qp-scroll qp-workarea'),header=node('header','qp-view-head'),grid=node('div','qp-diff');
    header.append(node('strong','',file.name),button('查看文件',()=>workspaceFile(id,file),'qp-small'));
    for(const [key,label] of [['before','修改前'],['after','修改后']]){
      const block=node('section','qp-diff-'+key);
      block.append(node('h2','',label),node('pre','',file.patch[key]||'（空）'));grid.append(block);
    }
    view.append(header,grid);
    if(file.patch.truncated)view.append(node('p','qp-note','显示最近一次文本替换的前 3000 字。'));
    return view;
  }
  function terminalView(tab,id){
    const t=tab.terminal,area=node('div','qp-terminal'),head=node('header','qp-view-head'),log=node('div','qp-terminal-log');
    const directory=node('strong','','PowerShell'),form=node('form','qp-terminal-form'),input=node('textarea','qp-command');
    log.setAttribute('role','log');log.setAttribute('aria-label','命令输出');
    input.rows=2;input.maxLength=4096;input.placeholder='输入 PowerShell 命令';input.value=t.draft;
    input.setAttribute('aria-label','PowerShell 命令');
    input.oninput=()=>{t.draft=input.value;};
    const run=button('运行',null,'qp-small qp-run'),stop=button('停止',()=>stopTerminal(tab),'qp-small');
    run.type='submit';
    head.append(icon('terminal'),directory,button('清空输出',()=>{t.lines=[];paint();},'qp-small'));
    form.append(input,run,stop);area.append(head,log,form);
    QyTaskAccess.scope(id).then(grant=>{directory.textContent=grant.root||'PowerShell';directory.title=directory.textContent;}).catch(()=>{});
    function paint(){
      log.replaceChildren();
      for(const line of t.lines){
        const entry=node('div','qp-command-result');
        entry.append(node('pre','qp-command-echo','PS › '+line.command));
        if(line.text)entry.append(node('pre','',line.text));
        log.append(entry);
      }
      log.scrollTop=log.scrollHeight;run.disabled=!!t.running;stop.hidden=!t.running;
    }
    form.onsubmit=async e=>{
      e.preventDefault();const command=input.value.trim();
      if(!command||t.running)return;
      const requestId=crypto.randomUUID(),line={command,text:'等待确认…'};
      t.running=requestId;t.lines.push(line);if(t.lines.length>30)t.lines.shift();paint();
      try{
        const result=await QyTaskAccess.previewCommand(id,requestId,command);
        line.text=result.denied?'已取消。':[result.stdout,result.stderr,result.timedOut?'运行超时。':'退出代码 '+result.exitCode].filter(Boolean).join('\n').trim();
        if(!result.denied&&t.draft===command){t.draft='';input.value='';}
      }catch(error){line.text=error.message||'运行已停止。';}
      finally{t.running=null;paint();if(selected(id)===tab)refresh();}
    };
    input.onkeydown=e=>{if(!e.isComposing&&e.key==='Enter'&&(e.ctrlKey||e.metaKey)){e.preventDefault();form.requestSubmit();}};
    paint();return area;
  }
  function render(outlet,id,files=[],project=null){
    const s=state(id);owner=id;side=outlet;
    if(!s.open){suspend();return false;}
    const tab=selected(id),stamp=JSON.stringify([id,s.wide,tab?.id,tab?.navigation,s.tabs.map(t=>t.id),
      ['launch','changes',undefined].includes(tab?.type)?files.map(file=>[file.id||file.path,file.name,file.change]):null,
      project&&[project.task,['project-review','project-git'].includes(tab?.type)?project.busy:false]]);
    if(stamp===drawn&&root?.isConnected){queue();return true;}
    drawn=stamp;resize.disconnect();root=node('section','qp-panel');root.setAttribute('aria-label','右侧预览');
    const header=node('header','qp-head'),strip=node('div','qp-tabs');strip.setAttribute('role','tablist');strip.setAttribute('aria-label','预览标签');
    for(const entry of s.tabs){
      const slot=node('div','qp-tab');slot.toggleAttribute('data-current',tab===entry);
      const activate=button('',()=>{s.active=entry.id;refresh();},'qp-tab-title');activate.dataset.tab=entry.id;
      activate.setAttribute('aria-label',entry.title);activate.title=entry.title;
      activate.append(icon(typeIcons[entry.type]||'file'),node('span','',entry.title));
      if(entry.officeDirty){const dirty=node('i','qp-dirty');dirty.title='未保存';dirty.setAttribute('aria-label','未保存');activate.append(dirty);}
      activate.setAttribute('role','tab');activate.setAttribute('aria-selected',String(tab===entry));
      slot.append(activate,button('×',()=>closeTab(id,entry),'qp-tab-close','关闭 '+entry.title));strip.append(slot);
    }
    if(!s.tabs.length)strip.append(node('strong','qp-title','右侧面板'));
    const actions=node('div','qp-head-actions');
    actions.append(glyphButton(s.wide?'shrink':'expand',s.wide?'还原侧栏宽度':'扩大侧栏',()=>{s.wide=!s.wide;refresh();}));
    header.append(strip,glyphButton('plus','新建预览标签',()=>addLaunch(id)),actions);root.append(header);pane=null;
    if(tab?.type==='web')root.append(...toolbar(tab,id));
    if(tab?.file?.officeFormat){
      const tools=node('div','qp-browserbar qp-officebar');
      function toggleOffice(edit){tab.officeEdit=edit;tab.officeClose=false;tab.asset=null;refresh();}
      if(tab.officeClose){
        tools.append(node('span','','有未保存的修改'),button('继续编辑',()=>toggleOffice(true),'qp-small'),
          button('放弃修改',()=>closeTab(id,tab,true),'qp-small qp-discard'));
      }else{
        tools.append(node('span','',tab.officeSaving?'正在保存…':tab.officeEdit?'编辑中':tab.officeDirty?'预览已保存的版本':'预览'),
          button(tab.officeEdit?'返回预览':'编辑文档',()=>toggleOffice(!tab.officeEdit),'qp-small qp-office-toggle'));
      }
      root.append(tools);
    }
    if((tab?.type==='web'&&tab.url)||tab?.type==='native'){
      pane=node('div','qp-native');pane.setAttribute('aria-label',tab.type==='web'?'网页内容':'文件内容');root.append(pane);resize.observe(pane);
      if(tab.officeEdit)pane.toggleAttribute('data-ready',!!tab.officeReady);
      else if(tab.type==='native')paintAsset(tab);
    }else if(tab?.type==='web'){
      const empty=node('div','qp-empty qp-web-empty');empty.append(icon('globe'),node('p','','在上方输入网址'));
      root.append(empty);
      requestAnimationFrame(()=>root?.querySelector('.qp-address')?.focus());
    }else if(!tab||tab.type==='launch')root.append(launch(id,files,project));
    else if(tab.type==='project-review')root.append(QyProjectPanel.renderReview(tab,id,{busy:project?.busy,notify}));
    else if(tab.type==='project-git')root.append(QyProjectPanel.renderGit(tab,id,{busy:project?.busy,knownPath:project?.knownPath,
      notify,icon,openWorktree:project?.openWorktree,openFile:workspaceFile}));
    else if(tab.type==='folder')root.append(folderView(tab,id));
    else if(tab.type==='changes')root.append(changesView(files,id));
    else if(tab.type==='patch')root.append(patchView(tab.change,id));
    else if(tab.type==='terminal')root.append(terminalView(tab,id));
    else root.append(fileContent(tab,id));
    const handle=node('div','qp-resize');handle.title='拖动调整预览宽度';
    handle.onpointerdown=e=>{
      if(e.button!==0)return;const start=e.clientX,width=outlet.getBoundingClientRect().width;dragging=true;handle.setPointerCapture(e.pointerId);queue();
      handle.onpointermove=move=>{
        const total=document.getElementById('qy-layout').clientWidth;
        document.getElementById('qy-layout').style.setProperty('--qp-width',Math.max(320,Math.min(Math.max(320,total-320),width+start-move.clientX))+'px');
      };
      handle.onlostpointercapture=()=>{dragging=false;handle.onpointermove=null;queue();};
    };
    outlet.classList.toggle('qp-wide',s.wide);
    if(!s.wide)root.append(handle);
    outlet.replaceChildren(root);
    strip.querySelector('[data-current]')?.scrollIntoView({block:'nearest',inline:'nearest'});
    queue();return true;
  }
  function suspend(){drawn='';pane=null;root=null;resize.disconnect();queue();}
  function paintAsset(tab){
    if(!pane||!tab.asset)return;
    pane.toggleAttribute('data-ready',!!tab.asset.ready);pane.dataset.title=tab.asset.title||'';
    pane.classList.toggle('qp-empty',!!tab.asset.error);pane.textContent=tab.asset.error||'';
  }
  function mount(render,notice,createIcon){
    renderApp=render;notify=notice;icon=createIcon;
    window.addEventListener('resize',queue);
    document.addEventListener('toggle',queue,true);
    window.addEventListener('qy:preview-file-state',({detail})=>{
      for(const s of threads.values()){
        const tab=s.tabs.find(item=>item.file?.id===detail.id);
        if(tab&&!tab.officeEdit){tab.asset=detail;if(selected(owner)===tab)paintAsset(tab);break;}
      }
    });
    window.addEventListener('qy:office-state',({detail})=>{
      for(const s of threads.values()){
        const tab=s.tabs.find(item=>item.file?.id===detail.id);
        if(!tab)continue;
        const changed=(detail.ready&&!tab.officeReady)||
          (typeof detail.dirty==='boolean'&&detail.dirty!==tab.officeDirty)||
          (typeof detail.saving==='boolean'&&detail.saving!==tab.officeSaving)||
          (detail.dirty===false&&tab.officeClose)||!!detail.name;
        if(detail.ready)tab.officeReady=true;
        if(typeof detail.dirty==='boolean')tab.officeDirty=detail.dirty;
        if(typeof detail.saving==='boolean')tab.officeSaving=detail.saving;
        if(detail.name){tab.file.name=tab.title=detail.name;tab.asset=null;}
        if(detail.dirty===false)tab.officeClose=false;
        if(changed&&s===threads.get(owner))refresh();
        break;
      }
    });
    new MutationObserver(queue).observe(document.body,{attributes:true,subtree:true,attributeFilter:['open','hidden','data-preview-moving']});
    window.addEventListener('qy:preview-state',({detail})=>{
      for(const s of threads.values()){
        const tab=s.tabs.find(t=>t.id===detail.id&&t.navigation===detail.navigation);if(!tab)continue;
        if(detail.url&&detail.url!=='about:blank')tab.url=detail.url;
        tab.title=detail.title&&detail.url!=='about:blank'?detail.title.slice(0,120):'浏览器';
        Object.assign(tab,{back:!!detail.back,forward:!!detail.forward,error:detail.error||''});
        if(root?.isConnected){
          const label=[...root.querySelectorAll('[data-tab]')].find(e=>e.dataset.tab===tab.id);
          if(label){
            label.querySelector('span').textContent=tab.title;label.title=tab.title;label.setAttribute('aria-label',tab.title);
            const close=label.nextElementSibling;if(close){close.title='关闭 '+tab.title;close.setAttribute('aria-label',close.title);}
          }
          if(selected(owner)===tab){
            const input=root.querySelector('.qp-address');if(input&&document.activeElement!==input)input.value=tab.url||'';
            for(const [action,enabled] of [['back',tab.back],['forward',tab.forward]]){
              const button=root.querySelector('[data-nav="'+action+'"]');if(button)button.disabled=!enabled;
            }
            const status=root.querySelector('.qp-browser-status');if(status){status.textContent=tab.error;status.hidden=!tab.error;}
          }
        }break;
      }
    });
  }
  const hasEdits=id=>(id?[threads.get(id)]:[...threads.values()]).some(s=>s?.tabs.some(tab=>tab.officeDirty||tab.officeSaving));
  globalThis.QyPreview=Object.freeze({mount,render,suspend,toggle,pick,openWeb,openFile,openTab,openTaskFile:workspaceFile,activeTaskFile,clear,folderChanged,openProjectReview,gitAction,hasEdits});
})();
