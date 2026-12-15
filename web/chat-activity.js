(() => {
  'use strict';

  const labels = {
    run_project_ui_audit:'验收桌面和手机网页',run_project_command:'运行本机命令',read_text_file:'读取文件',write_text_file:'新建文件',
    edit_text_file:'修改文件',find_files:'查找文件',list_files:'查看目录',
    preview_project_patch:'预检批量修改',apply_project_patch:'批量修改文件',
    search_project_text:'搜索项目正文',read_project_lines:'读取源码行',project_diagnostics:'检查源码语法',
    list_workbook_sheets:'查看 Excel 工作表',read_workbook_range:'读取 Excel 单元格',preview_workbook:'预览 Excel 工作簿',
    write_workbook_cells:'保存 Excel 工作簿',
    read_feishu_meeting_document:'读取飞书会议材料',append_feishu_weekly_report:'核对并写回飞书周报',
    file_info:'核对路径',rename_file:'重命名文件',create_folder:'创建文件夹',web_search:'搜索网页',
    search_web_images:'搜索配图',search_web_image_batch:'批量搜索配图',download_web_image:'保存配图和署名',
    download_web_image_batch:'批量保存配图',deliver_web_images:'核对配图和生成署名',
    browser_open_url:'打开浏览器',browser_preview_html:'预览本机网页',browser_snapshot:'读取网页',
    browser_click:'点击网页控件',browser_fill:'填写网页控件',browser_close_session:'结束助理网页操作',
    desktop_snapshot:'读取桌面窗口',desktop_click:'操作桌面控件',desktop_fill:'填写桌面控件',desktop_release:'撤销桌面授权',
    search_workspace:'搜索工作区',search_documents:'查找资料库文档',
    read_document:'读取文档',propose_edit:'起草文档修改',read_coding_skill:'读取编程方法',delegate_project_work:'分派编码子任务',
    delegate_project_review:'分派只读子任务',inspect_project_git:'检查 Git 状态',
    inspect_coding_delivery:'核对编程交付',prepare_coding_task:'打开任务工作树',
    apply_coding_child_changes:'请求应用子任务改动',continue_coding_child:'继续编码子任务',
    integrate_coding_task:'请求检查并合入',validate_project_spec:'校验项目规格',
    call_approved_mcp:'调用已授权工具',run_child_check:'检查编码子任务'
  };
  const toolIcons = {
    run_project_ui_audit:'globe',run_project_command:'terminal',run_child_check:'terminal',list_files:'folder',create_folder:'folder',
    find_files:'search',search_project_text:'search',project_diagnostics:'search',search_workspace:'search',search_documents:'search',
    web_search:'globe',browser_open_url:'globe',browser_preview_html:'globe',browser_snapshot:'globe',
    write_text_file:'edit',edit_text_file:'edit',apply_project_patch:'edit',rename_file:'edit',propose_edit:'edit',
    inspect_project_git:'git',prepare_coding_task:'git',integrate_coding_task:'git',
    delegate_project_work:'skill',delegate_project_review:'skill',continue_coding_child:'skill'
  };
  const iconsByLabel = Object.fromEntries(Object.entries(toolIcons).map(([name,icon])=>[labels[name],icon]));
  const kindIcons = {phase:'history',image:'image',node:'list',subagent:'skill','coding-work':'skill'};
  const stateLabels = {running:'进行中',done:'已完成',failed:'失败',cancelled:'已停止',waiting:'等待确认',skipped:'已跳过',paused:'已暂停'};
  const starts = new WeakMap();
  const views = new WeakMap();
  const maximum = 36;

  function text(value){
    if(typeof value!=='string')return '';
    const line=value.replace(/[\r\n\t]+/g,' ').trim();
    if(!line||!window.QyMemory.safe(line)||/\b(?:secret|password|token|authorization|credentials?|api[-_ ]?key|bearer)\b|\b(?:sk|ghp|github_pat)[-_][\w-]{10,}/i.test(line))return '';
    return line.length>180?line.slice(0,177)+'…':line;
  }

  function add(items,item){
    if(!starts.has(items))starts.set(items,performance.now());
    if(items.length>=maximum)items.shift();
    items.push(item);
    refresh(items);
    return item;
  }
  function finish(items,item,status='done'){
    if(item?.status==='running'){item.status=status;refresh(items);}
  }
  function phase(items,label){
    const current=items.at(-1);
    if(current?.kind==='phase'&&current.status==='running'){
      current.label=label;refresh(items);return current;
    }
    return add(items,{kind:'phase',label,status:'running'});
  }
  function tool(items,event){
    if(event.type==='tool_execution_start'){
      finish(items,items.at(-1));
      const args=event.args||{}, name=event.toolName;
      const connector=typeof event.toolLabel==='string';
      const detail=connector?text(event.toolLabel):text(args.command||args.path||args.query||args.title);
      const label=connector?labels.call_approved_mcp:Object.hasOwn(labels,name)?labels[name]:'';
      const toolName=label?'':text(name);
      return add(items,{kind:'tool',id:event.toolCallId,label:label||'调用工具',toolName,detail,status:'running'});
    }
    const item=items.find(row=>row.kind==='tool'&&row.id===event.toolCallId);
    let exitCode;
    if(event.toolName==='run_project_command'){
      try{exitCode=JSON.parse(event.result?.content?.[0]?.text).exitCode;}catch{}
      if(item&&Number.isInteger(exitCode))item.exitCode=exitCode;
    }
    finish(items,item,event.isError||Number.isInteger(exitCode)&&exitCode!==0?'failed':'done');
  }
  function node(items,event){
    const title=text(event.title);
    if(!title)return;
    const id=JSON.stringify([event.path||[],event.nodeId]);
    const previous=items.find(row=>row.kind==='node'&&row.id===id);
    const status={running:'running',success:'done',failed:'failed',waiting:'waiting',cancelled:'cancelled',skipped:'skipped'}[event.status];
    if(!status)return;
    const last=items.at(-1);
    if(last?.kind==='phase')finish(items,last);
    if(previous){previous.status=status; refresh(items);}
    else add(items,{kind:'node',id,label:title,status});
  }
  function work(items,id,name,status){
    const item=items.find(row=>row.kind==='coding-work'&&row.id===id);
    if(item){item.status=status;refresh(items);}
    else add(items,{kind:'coding-work',id,label:text(name)||'编码子任务',status});
  }
  function subagent(items,id,label,status,detail,report){
    const item=items.find(row=>row.kind==='subagent'&&row.id===id);
    if(!item){add(items,{kind:'subagent',id,label,status,detail:text(detail)});return;}
    item.status=status;
    if(detail)item.detail=text(detail);
    if(typeof report==='string'&&window.QyMemory.safe(report)){
      const safeLines=report.split(/\r?\n/).map(text).filter(Boolean);
      if(safeLines.length)item.report=safeLines.join('\n').slice(0,1800);
    }
    refresh(items);
  }
  function elapsed(items){
    const start=starts.get(items);
    return start===undefined?undefined:Math.round(performance.now()-start);
  }
  function durationText(ms){
    if(!Number.isFinite(ms)||ms<0)return '';
    const seconds=Math.floor(ms/1000),minutes=Math.floor(seconds/60),hours=Math.floor(minutes/60);
    if(hours)return '用时 '+hours+' 小时 '+minutes%60+' 分钟';
    if(minutes)return '用时 '+minutes+' 分钟 '+seconds%60+' 秒';
    return seconds?'用时 '+seconds+' 秒':'用时不足 1 秒';
  }
  function element(tag,className){
    const node=document.createElement(tag);
    if(className)node.className=className;
    return node;
  }
  function setText(node,value){
    if(node.textContent!==value)node.textContent=value;
    node.hidden=!value;
  }
  function stepView(){
    const row=element('li'),head=element('span','qy-activity-step-head'),glyph=element('span','qy-activity-glyph'),
      label=element('span','qy-activity-label'),preview=element('code','qy-activity-preview'),status=element('small','qy-activity-state'),
      disclosure=element('details','qy-activity-step'),summary=element('summary'),
      evidence=element('div','qy-activity-evidence'),toolName=element('code'),detail=element('code'),
      exit=element('span'),report=element('p','qy-subagent-report');
    head.append(glyph,label,preview,status);
    evidence.append(toolName,detail,exit,report);
    disclosure.append(summary,evidence);
    return {row,head,glyph,label,preview,status,disclosure,summary,toolName,detail,exit,report};
  }
  function updateStep(step,item,icon){
    const label=item.label||'执行操作', detail=item.detail||'', toolName=item.toolName||'', report=item.report||'';
    const exit=Number.isInteger(item.exitCode)?'退出码 '+item.exitCode:'';
    const symbol=kindIcons[item.kind]||iconsByLabel[label]||(toolName?'terminal':'file');
    if(icon&&step.glyph.dataset.icon!==symbol){
      step.glyph.replaceChildren(icon(symbol));step.glyph.dataset.icon=symbol;
    }
    step.row.dataset.status=item.status;
    setText(step.label,label);
    setText(step.preview,detail||toolName);
    setText(step.status,item.status==='done'?'':stateLabels[item.status]||'');
    setText(step.toolName,toolName);
    setText(step.detail,detail);
    setText(step.exit,exit);
    setText(step.report,report);
    if(detail||toolName||exit||report){
      if(step.head.parentNode!==step.summary){
        step.summary.append(step.head);
        step.row.replaceChildren(step.disclosure);
      }
      if(report)step.summary.setAttribute('aria-label',label+'，查看只读子任务结果');
      else step.summary.removeAttribute('aria-label');
    }else if(step.head.parentNode!==step.row)step.row.replaceChildren(step.head);
  }
  function refresh(items){
    const view=views.get(items);if(!view)return;
    const visible=items.filter(item=>item.kind!=='phase'||item.status!=='done');
    const current=visible.findLast(item=>item.status==='running');
    const states=['failed','waiting','paused','cancelled'];
    const attention=states.find(state=>visible.some(item=>item.status===state));
    const duration=durationText(view.duration);
    view.root.hidden=!visible.length;
    view.root.dataset.running=String(!!current);
    view.root.dataset.status=current?'running':attention||'done';
    setText(view.title,current?.label||(visible.length===1&&visible[0].kind==='image'?visible[0].label:
      (duration||'执行过程')+' · '+visible.length+' 步'));
    setText(view.status,!current&&attention?stateLabels[attention]:'');
    if(!view.root.open)return;
    const liveItems=new Set(visible);
    for(const [item,step] of view.steps){
      if(liveItems.has(item))continue;
      if(step.row.contains(document.activeElement))view.summary.focus({preventScroll:true});
      step.row.remove();view.steps.delete(item);
    }
    let next=view.list.firstElementChild;
    for(const item of visible){
      let step=view.steps.get(item);
      if(!step){step=stepView();view.steps.set(item,step);}
      updateStep(step,item,view.icon);
      if(step.row!==next)view.list.insertBefore(step.row,next);
      next=step.row.nextElementSibling;
    }
  }
  function view(items,{icon,duration}={}){
    if(!views.has(items)){
      const root=element('details','qy-activity'),summary=element('summary'),title=element('span','qy-activity-title'),
        status=element('small','qy-activity-state'),list=element('ol','qy-activity-list');
      if(icon)summary.append(icon('history'));
      summary.append(title,status);root.append(summary,list);
      views.set(items,{root,summary,title,status,list,icon,steps:new Map()});
      root.ontoggle=()=>refresh(items);
    }
    views.get(items).duration=duration;
    refresh(items);
    return views.get(items).root;
  }
  window.QyChatActivity=Object.freeze({phase,tool,node,work,subagent,finish,elapsed,view});
})();
