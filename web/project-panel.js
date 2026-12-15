(() => {
  'use strict';

  const request=(method,args)=>window.qy.call(method,args);
  const node=(tag,cls,text)=>{
    const e=document.createElement(tag);
    if(cls)e.className=cls;
    if(text!==undefined)e.textContent=text;
    return e;
  };
  function button(label,run,cls='qp-small'){
    const b=node('button',cls,label);b.type='button';b.onclick=run;return b;
  }
  const note=text=>node('p','qp-note',text);
  const field=(id,method,args={})=>QyTaskAccess.project(id,method,args);
  function shortBranch(branch){
    const characters=Array.from(branch);
    return characters.length>36?characters.slice(0,22).join('')+'…'+characters.slice(-11).join(''):branch;
  }
  const locationParts=path=>(path||'').split(/[\\/]/).filter(Boolean);
  const repoName=git=>locationParts(git.worktrees?.[0]?.path||git.root).at(-1)||'Git 与工作树';
  function anchoredPopover(trigger,cls,label){
    const popover=node('div','qpr-popover '+cls);
    popover.popover='auto';popover.setAttribute('aria-label',label);
    trigger.popoverTargetElement=popover;
    trigger.setAttribute('aria-expanded','false');
    popover.addEventListener('beforetoggle',event=>{
      const open=event.newState==='open';
      trigger.setAttribute('aria-expanded',String(open));
      if(open){
        const anchor=trigger.getBoundingClientRect();
        popover.style.setProperty('--qpr-anchor-top',Math.round(anchor.bottom+5)+'px');
        popover.style.setProperty('--qpr-anchor-right',Math.round(innerWidth-anchor.right)+'px');
      }
    });
    return popover;
  }
  function gitAction(id,project,open,icon){
    const wrapper=node('div','qpr-git-action'),trigger=button('',null,'qy-thread-tool qpr-git-trigger');
    trigger.setAttribute('aria-label','查看改动');trigger.title='查看改动';trigger.append(icon('git'));
    const popover=anchoredPopover(trigger,'qpr-git-summary','改动摘要');
    popover.setAttribute('role','region');
    let generation=0;
    function row(title,detail,stat,symbol,showTrees=false){
      const item=button('',()=>{popover.hidePopover();open(showTrees,trigger);},'qpr-summary-row');
      const wording=node('span','qpr-row-labels');
      wording.append(node('strong','qpr-path',title));
      if(detail)wording.append(node('small','qpr-path',detail));
      item.append(icon(symbol),wording);
      if(stat)item.append(node('small','qpr-summary-count',stat));
      item.append(icon('next'));return item;
    }
    async function load(){
      const current=++generation,live=node('p','qpr-summary-note','正在读取改动…');
      live.setAttribute('role','status');popover.replaceChildren(live);
      try{
        const git=await field(id,'project.git');
        if(current!==generation||!popover.isConnected)return;
        popover.replaceChildren(node('h2','','改动摘要'));
        if(git.available){
          const branch=git.branch||'分离 HEAD';
          const repo=row(repoName(git),shortBranch(branch),git.total?git.total+' 个文件':'无改动','git');
          repo.title=branch;
          popover.append(repo,row('工作树','',String(git.worktrees.length),'folder',true));
        }else{
          popover.append(node('p','qpr-summary-note',git.error),row('打开项目面板',null,null,'folder'));
        }
      }catch(error){
        if(current!==generation||!popover.isConnected)return;
        popover.replaceChildren(node('p','qpr-summary-note',error.message),
          button('重试',load),row('打开项目面板',project?.knownPath?locationParts(project.knownPath).at(-1):'',null,'folder'));
      }
    }
    popover.addEventListener('beforetoggle',event=>{
      if(event.newState==='open')void load();else generation++;
    });
    wrapper.append(trigger,popover);return wrapper;
  }
  const statusNames={added:'新建',deleted:'删除',modified:'修改'};
  function fileButton(path,detail,run,active=false){
    const row=button('',run,'qpr-file');
    row.setAttribute('aria-label',path);row.setAttribute('aria-pressed',String(active));
    row.append(node('span','qpr-path',path),node('small','qpr-badge',detail));
    return row;
  }
  function diffView(file){
    const out=node('div','qpr-diff');
    if(file.binary){out.append(note('这是二进制文件或超出预览长度。仍可按原始内容回退。'));return out;}
    const rows=QyProjectDiff.diff(file.before,file.after);
    if(rows.approximate)out.append(note('改动较多。差异较大的区段按整段显示。'));
    if(!rows.approximate){
      let added=0,removed=0;
      for(const row of rows){
        if(row.kind==='+')added++;
        else if(row.kind==='-')removed++;
      }
      if(added>0||removed>0){
        const summary=note('新增 '+added+' 行 · 删除 '+removed+' 行');
        summary.setAttribute('role','status');
        out.append(summary);
      }
    }
    const altered=[];
    rows.forEach((row,index)=>{if(row.kind!==' ')altered.push(index);});
    if(!altered.length){
      out.append(note('文本行相同。改动可能是换行符或文件编码。'));
      return out;
    }
    if((file.before||'').endsWith('\n')!==(file.after||'').endsWith('\n'))
      out.append(note('文件末尾的换行有变化。'));
    const rendered=node('div','qpr-lines'),parts=[];
    for(const index of altered){
      const start=Math.max(0,index-3),end=Math.min(rows.length,index+4),part=parts.at(-1);
      if(part&&part.end>=start)part.end=end;else parts.push({start,end});
    }
    const visible=[];
    for(const part of parts){
      visible.push({heading:'第 '+(rows[part.start].newLine||rows[part.start].oldLine)+' 行附近'});
      for(let i=part.start;i<part.end;i++)visible.push(rows[i]);
    }
    let renderedRows=0;
    const more=button('显示更多行',draw,'qp-small');
    function draw(){
      const stop=Math.min(visible.length,renderedRows+500);
      for(const row of visible.slice(renderedRows,stop)){
        if(row.heading){rendered.append(node('div','qpr-hunk',row.heading));continue;}
        const line=node('div','qpr-line');line.dataset.kind=row.kind;
        line.append(node('span','qpr-number',row.oldLine==null?'':String(row.oldLine)),
          node('span','qpr-number',row.newLine==null?'':String(row.newLine)),
          node('span','qpr-symbol',row.kind),node('code','',row.text||' '));
        rendered.append(line);
      }
      renderedRows=stop;more.hidden=renderedRows>=visible.length;
    }
    out.append(rendered,more);draw();return out;
  }
  function reviewLocation(root,tab,delivery){
    const parts=locationParts(root);
    const legacyGroup=parts.at(-2)?.match(/^(.+)\.qiyao-worktrees$/i);
    const managedPath=parts.at(-3)?.toLowerCase()==='worktrees'&&
      /^w-[0-9a-f]{16}$/i.test(parts.at(-2))&&/^task-[0-9a-f]{32}$/i.test(parts.at(-1));
    const sameTask=QyTaskAccess.samePath(delivery?.root,root);
    const projectName=sameTask?locationParts(delivery.project).at(-1):null;
    const worktree=sameTask||legacyGroup||managedPath;
    const name=node('h2','',projectName||legacyGroup?.[1]||(!worktree&&parts.at(-1))||'项目变更');
    const heading=node('div'),details=node('details','qpr-review-location');
    details.open=!!tab.reviewLocationOpen;
    details.ontoggle=()=>{if(details.isConnected)tab.reviewLocationOpen=details.open;};
    details.append(node('summary','',worktree?'工作树目录':'项目目录'),node('p','qpr-review-path',root));
    heading.append(name,details);
    return heading;
  }
  function renderReview(tab,id,options){
    const panel=node('div','qp-scroll qpr-panel'),status=note('正在载入项目变更…');
    panel.append(status);
    async function paint(){
      try{
        const review=await request('project.review',{chat:id,task:tab.task});
        panel.replaceChildren();
        if(!review){panel.append(note('这次任务还没有记录到文件改动。'));return;}
        const title=node('header','qpr-heading');
        const all=button('回退整次任务',()=>revert(''),'qpr-undo');
        const locked=options.busy||review.pending||review.incomplete;
        const live=review.files.filter(file=>!file.restored);
        all.disabled=locked||!live.length||live.some(file=>file.conflict||file.commandObserved);
        const scope=await QyTaskAccess.scope(id);
        const delivery=await QyTaskAccess.delivery(id).catch(()=>null);
        title.append(reviewLocation(review.root,tab,delivery),all);
        panel.append(title);
        const wrongRoot=!QyTaskAccess.samePath(scope.root,review.root);
        if(wrongRoot){
          all.disabled=true;
          const attach=button('使用任务目录',async()=>{
            attach.disabled=true;
            try{
              const result=await field(id,'project.attach',{path:review.root});
              if(!result.denied)await paint();
            }catch(error){options.notify(error.message);}
            finally{attach.disabled=false;}
          },'qpr-primary');
          attach.disabled=options.busy;panel.append(attach);
        }
        if(review.pending||review.incomplete)panel.append(note('有尚未核对完成的文件操作，暂不能回退。'));
        if(live.some(file=>file.commandObserved))
          panel.append(note('命令运行期间检测到文件变化，请逐个核对后回退。'));
        if(!review.files.length){panel.append(note('本次任务没有留下文件改动。'));return;}
        panel.append(node('p','qpr-caption',live.length+' 个待审查文件'+(live.length===review.files.length?'':' · '+(review.files.length-live.length)+' 个已回退')));
        const body=node('div','qpr-review-body'),files=node('div','qpr-files'),detail=node('section','qpr-detail');
        body.append(files,detail);panel.append(body);
        let selection=tab.file&&review.files.find(file=>file.path===tab.file)||live[0]||review.files[0];
        let generation=0;
        async function select(file){
          selection=file;tab.file=file.path;
          const idOfRead=++generation;
          files.replaceChildren(...review.files.map(entry=>fileButton(entry.path,entry.restored?'已回退':entry.conflict?'有冲突':entry.commandObserved?'待核对':entry.related?'重命名':statusNames[entry.status],
            ()=>select(entry),entry===file)));
          const bar=node('div','qpr-detail-head');
          bar.append(node('strong','qpr-path',file.path));
          const single=button('回退此文件',()=>revert(file.path),'qpr-undo');
          single.disabled=locked||wrongRoot||file.restored||file.conflict;bar.append(single);
          detail.replaceChildren(bar);
          if(file.conflict)detail.append(note('此文件在任务期间还有外部修改。请先核对。'));
          if(file.commandObserved)detail.append(note('在 PowerShell 运行前后检测到此变化。请核对差异后再决定是否回退。'));
          if(file.related)detail.append(note('重命名涉及 '+file.related+'，回退时会同时恢复两个路径。'));
          if(file.restored)detail.append(note('已恢复到任务修改前，以下为历史变更。'));
          try{
            const result=await request('project.review',{chat:id,task:tab.task,path:file.path});
            if(generation===idOfRead)detail.append(diffView(result));
          }catch(error){if(generation===idOfRead)detail.append(note(error.message));}
        }
        await select(selection);
      }catch(error){panel.replaceChildren(note(error.message));}
    }
    async function revert(path){
      const buttons=[...panel.querySelectorAll('.qpr-undo:not([disabled])')];
      buttons.forEach(b=>{b.disabled=true;});
      try{
        const result=await field(id,'project.revert',{task:tab.task,path});
        if(!result?.denied)options.notify('已回退 '+result.restored+' 个文件。');
      }catch(error){options.notify(error.message);}
      await paint();
    }
    void paint();return panel;
  }
  const gitTags={M:'修改',A:'新建',D:'删除',R:'重命名',C:'复制',U:'冲突',T:'类型变更','?':'未跟踪',' ':'无变更'};
  function gitDiff(text){
    const code=node('div','qpr-git-diff');
    for(const value of text.split('\n').slice(0,1500)){
      const row=node('pre','',value||' ');
      if(value.startsWith('+')&&!value.startsWith('+++'))row.dataset.kind='+';
      else if(value.startsWith('-')&&!value.startsWith('---'))row.dataset.kind='-';
      else if(value.startsWith('@@'))row.dataset.kind='header';
      code.append(row);
    }
    return code;
  }
  function renderGit(tab,id,options){
    const panel=node('div','qp-scroll qpr-panel qpr-git-panel');
    const {icon}=options;
    function focusOpenedSection(element,reveal=false){
      const from=tab.gitFocus;tab.gitFocus=null;
      if(!from||!element)return;
      if(reveal)panel.scrollTop+=Math.floor(element.getBoundingClientRect().top-panel.getBoundingClientRect().top);
      if(document.activeElement===from||document.activeElement===document.body)element.focus({preventScroll:true});
    }
    function attachControl(close){
      const form=node('form','qpr-attach'),input=node('input','qp-address');
      input.placeholder='粘贴本机项目目录';input.setAttribute('aria-label','项目路径');
      input.value=tab.projectPath??options.knownPath??'';
      const apply=button('使用目录',null,'qpr-primary');apply.type='submit';
      apply.disabled=options.busy;
      form.append(input,apply);
      if(close)form.append(button('取消',close));
      form.onsubmit=async event=>{
        event.preventDefault();if(!input.value.trim()||options.busy)return;
        apply.disabled=true;tab.projectPath=input.value.trim();
        try{
          const result=await field(id,'project.attach',{path:tab.projectPath});
          if(!result.denied){
            tab.projectPath='';tab.gitFile=null;tab.gitDirectory=false;
            options.notify('已切换工作目录。');
            if(panel.isConnected)await paint('actions');
          }
        }catch(error){options.notify(error.message);}
        finally{apply.disabled=false;}
      };
      return form;
    }
    async function open(path,trigger,expectedRoot){
      trigger.disabled=true;
      try{
        const result=await field(id,'project.worktree',{path,newChat:crypto.randomUUID(),expectedRoot});
        if(result?.denied)return;
        await options.openWorktree(result);
      }catch(error){options.notify(error.message);}
      finally{trigger.disabled=false;}
    }
    async function indexChange(file,action,trigger,expectedRoot){
      trigger.disabled=true;
      try{
        const result=await field(id,'project.gitIndex',{path:file.path,action,expectedRoot});
        if(!result.denied){options.notify(action==='stage'?'已暂存文件。':'已取消暂存。');await paint('file');}
      }catch(error){options.notify(error.message);}
      finally{trigger.disabled=false;}
    }
    function commitForm(count,expectedRoot){
      const form=node('form','qpr-attach'),input=node('input','qp-address');
      input.setAttribute('aria-label','提交说明');input.placeholder='填写本地提交说明';input.maxLength=500;
      input.value=tab.commitMessage||'';input.oninput=()=>{tab.commitMessage=input.value;};
      const submit=button('提交 '+count+' 个暂存文件',null,'qpr-primary');submit.type='submit';submit.disabled=options.busy;
      form.append(input,submit);
      form.onsubmit=async event=>{
        event.preventDefault();
        if(!input.value.trim()||options.busy)return;
        submit.disabled=true;
        try{
          const result=await field(id,'project.gitCommit',{message:input.value,expectedRoot});
          if(!result.denied){tab.commitMessage='';options.notify('已创建本地提交 '+result.commit.slice(0,8)+'。');await paint();}
        }catch(error){options.notify(error.message);}
        finally{submit.disabled=false;}
      };
      return form;
    }
    async function paint(focusTarget=''){
      panel.replaceChildren(note('正在读取 Git 项目…'));
      try{
        const git=await field(id,'project.git');
        const scope=git.available?await QyTaskAccess.scope(id):null;
        if(!panel.isConnected)return;
        const head=node('header','qpr-git-header'),heading=node('div','qpr-git-repo');
        const headingText=node('div','qpr-git-repo-text');
        headingText.append(node('h2','',git.available?repoName(git):'工作目录'));
        heading.append(icon('folder'),headingText);
        const trigger=button('⋯',null,'qp-icon qpr-more');
        trigger.setAttribute('aria-label','更多 Git 操作');trigger.title='更多操作';
        const actions=anchoredPopover(trigger,'qpr-operations','Git 操作');
        actions.setAttribute('role','group');
        const setDirectory=open=>{tab.gitDirectory=open;directory.hidden=!open;(open?directory.querySelector('input'):trigger).focus();};
        const directory=attachControl(git.available?()=>setDirectory(false):null);
        directory.hidden=git.available&&!tab.gitDirectory;
        function action(label,handler,disabled=false){
          const choice=button(label,()=>{actions.hidePopover();return handler(choice);},'qpr-menu-row');
          choice.disabled=disabled;actions.append(choice);
        }
        async function copyBranch(){
          try{
            await navigator.clipboard.writeText(git.branch);options.notify('已复制分支名。');
          }catch(error){options.notify('复制分支名失败。');}
        }
        action('刷新',()=>paint('actions'));
        if(git.branch)action('复制分支名',copyBranch);
        if(git.available){
          action('创建工作树',()=>open('',trigger,git.root),options.busy);
          action('切换项目目录',()=>setDirectory(true),options.busy);
        }
        head.append(heading,trigger,actions);
        panel.replaceChildren(head);
        if(focusTarget==='actions')trigger.focus({preventScroll:true});
        if(!git.available){panel.append(note(git.error),directory);focusOpenedSection(directory.querySelector('input'));return;}

        const branch=git.branch||'分离 HEAD',properties=node('details','qpr-git-properties');
        properties.open=!!tab.gitProperties;
        properties.ontoggle=()=>{if(properties.isConnected)tab.gitProperties=properties.open;};
        const branchToggle=node('summary','qpr-disclosure qpr-branch-toggle');
        branchToggle.title=branch;branchToggle.setAttribute('aria-label',branch+'，查看提交与目录');
        branchToggle.append(node('span','qpr-path',shortBranch(branch)),icon('next'));
        const branchData=node('div','qpr-branch-data'),facts=node('dl');
        for(const [label,value] of [['分支',branch],['提交',git.head||'尚无提交'],['目录',git.root]])
          facts.append(node('dt','',label),node('dd','',value));
        branchData.append(facts);
        if(git.branch)branchData.append(button('复制分支名',copyBranch));
        properties.append(branchToggle,branchData);headingText.append(properties);
        panel.append(directory);

        const changes=node('section','qpr-git-section'),changesTitle=node('h3','','改动');
        changesTitle.append(node('span','qpr-section-count',String(git.total)));changes.append(changesTitle);
        if(!git.files.length){
          const clean=node('p','qpr-git-clean');clean.append(icon('check'),document.createTextNode('工作区干净。'));
          changes.append(clean);
        }
        const list=node('div','qpr-files'),detail=node('section','qpr-detail');
        if(git.files.length)changes.append(list,detail);
        let reading=0;
        const rows=new Map();
        async function select(file,side){
          const mark=++reading;
          tab.gitFile={path:file.path,side};
          rows.forEach((row,path)=>row.setAttribute('aria-pressed',String(path===file.path)));
          const bar=node('div','qpr-detail-head');
          const name=node('strong','qpr-path',file.path);name.title=file.path;bar.append(name);
          const close=button('',()=>{
            reading++;tab.gitFile=null;detail.replaceChildren();
            const row=rows.get(file.path);row.setAttribute('aria-pressed','false');row.focus();
          },'qp-icon');
          close.title='关闭文件差异';close.setAttribute('aria-label',close.title);close.append(icon('x'));
          for(const [value,title,enabled] of [['working','工作区',file.worktree!==' '],['staged','暂存区',file.index!==' '&&file.index!=='?']]){
            if(enabled){
              const b=button(title,()=>select(file,value),'qp-small');b.setAttribute('aria-pressed',String(side===value));bar.append(b);
            }
          }
          bar.append(close);
          const indexActions=node('div','qpr-index-actions');
          if(file.worktree!==' '){
            const b=button('暂存文件',()=>indexChange(file,'stage',b,git.root),'qpr-primary');b.disabled=options.busy;indexActions.append(b);
          }
          if(file.index!==' '&&file.index!=='?'){
            const b=button('取消暂存',()=>indexChange(file,'unstage',b,git.root),'qp-small');b.disabled=options.busy;indexActions.append(b);
          }
          detail.replaceChildren(bar);
          if(indexActions.childElementCount)detail.append(indexActions);
          if(file.worktree==='?'){
            const absolute=git.root.replace(/[\\/]+$/,'')+'\\'+file.path;
            detail.append(note('未跟踪文件'),button('预览文件',()=>options.openFile(id,{...file,path:absolute},true),'qp-small'));return;
          }
          try{
            const result=await field(id,'project.gitDiff',{path:file.path,side,expectedRoot:git.root});
            if(mark!==reading)return;
            detail.append(result.diff?gitDiff(result.diff):note('这一侧没有文本差异。'));
            if(result.truncated||result.diff.split('\n').length>1500)detail.append(note('差异仅显示开头部分。'));
          }catch(error){if(mark===reading)detail.append(note(error.message));}
        }
        for(const file of git.files){
          const tags=['index','worktree'].filter(key=>file[key]!==' '&&file[key]!=='?')
            .map(key=>(key==='index'?'暂存':'工作区')+' '+(gitTags[file[key]]||file[key]));
          const row=button('',()=>select(file,file.worktree===' '?'staged':'working'),'qpr-file qpr-git-file');
          const status=tags.join(' · ')||'未跟踪';
          row.title=file.path;row.setAttribute('aria-label',file.path);row.setAttribute('aria-description',status);
          row.setAttribute('aria-pressed','false');
          const labels=node('span','qpr-row-labels'),parts=locationParts(file.path);
          labels.append(node('strong','qpr-path',parts.pop()||file.path));
          if(parts.length)labels.append(node('small','qpr-path',parts.join('/')+'/'));
          row.append(icon('file'),labels,node('small','qpr-badge',status));
          rows.set(file.path,row);list.append(row);
        }
        panel.append(changes);
        if(git.staged>0){
          if(scope.taskActive)changes.append(note('从对话的「检查并合入」提交任务并验证本地目标分支的合入候选。'));
          else changes.append(commitForm(git.staged,git.root));
        }
        if(git.total>git.files.length)changes.append(note('仅显示前 '+git.files.length+' 个文件。'));
        const trees=node('details','qpr-git-trees'),summary=node('summary','qpr-disclosure');
        trees.open=!!tab.gitTreesOpen;
        trees.ontoggle=()=>{if(trees.isConnected)tab.gitTreesOpen=trees.open;};
        summary.append(icon('next'),document.createTextNode('工作树'),node('span','qpr-section-count',String(git.worktrees.length)));
        trees.append(summary);
        const isCurrent=tree=>QyTaskAccess.samePath(tree.path,git.root);
        const worktrees=git.worktrees.slice().sort((left,right)=>Number(isCurrent(right))-Number(isCurrent(left)));
        for(const tree of worktrees){
          const branch=tree.branch||tree.head?.slice(0,8)||'分离 HEAD';
          const current=isCurrent(tree),line=node(current?'div':'button','qpr-tree-row');
          if(current)line.setAttribute('aria-current','true');
          else{
            line.type='button';line.disabled=scope.taskActive||options.busy;
            line.onclick=()=>open(tree.path,line,git.root);
            line.setAttribute('aria-label','打开工作树 '+branch+'，'+tree.path);
          }
          line.title=tree.path;
          const parts=locationParts(tree.path),labels=node('span','qpr-row-labels');
          labels.append(node('strong','qpr-path',shortBranch(branch)),
            node('small','qpr-path',(parts.length>2?'…/':'')+parts.slice(-2).join('/')));
          line.append(icon('git'),labels);
          if(current)line.append(node('small','qpr-current-tree','当前'));
          trees.append(line);
        }
        panel.append(trees);
        const selected=git.files.find(file=>file.path===tab.gitFile?.path);
        if(selected){
          const side=selected.worktree===' '?'staged':tab.gitFile.side==='staged'&&selected.index!==' '&&selected.index!=='?'?'staged':'working';
          void select(selected,side);
          if(focusTarget==='file'&&document.activeElement===document.body)rows.get(selected.path).focus({preventScroll:true});
        }else tab.gitFile=null;
        focusOpenedSection(tab.gitTreesOpen?summary:(rows.values().next().value||branchToggle),tab.gitTreesOpen);
      }catch(error){
        const retry=button('重试',()=>paint());
        panel.replaceChildren(note(error.message),retry,attachControl());focusOpenedSection(retry);
      }
    }
    void paint();return panel;
  }

  globalThis.QyProjectPanel=Object.freeze({renderReview,renderGit,gitAction});
})();
