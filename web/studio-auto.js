(function automationStudio() {
  'use strict';

  const triggers = {daily:'每天', weekdays:'工作日', weekly:'每周', manual:'手动'};
  const templates = [
    ['每日工作小结','汇总当天对话中的进展、决定和待办。','work','weekdays','17:30','根据提供的工作记录写一份每日小结，区分已完成、待跟进与未确认事项。'],
    ['面试热身','每天练一道情景题，附追问和回答思路。','practice','daily','08:30','设计一道面试情景题，给出两道追问和简短的回答思路。'],
    ['项目风险清单','从当天工作记录中提取阻碍和待确认事项。','work','weekdays','16:00','仅从提供的记录提取阻碍和待确认事项，给出下一步建议。'],
    ['英语晨练','生成一段职场对话和三道口语练习题。','practice','weekdays','08:00','写一段简短的职场英语对话，附中文对照和三道口语练习题。'],
    ['会议待办','整理对话中明确约定的负责人和期限。','work','weekdays','18:00','提取记录中明确承诺的事项、负责人和期限。缺失信息写待确认。'],
    ['写作练习','给出当天的写作题目、素材提示和自评问题。','practice','daily','19:00','设计一道十分钟写作练习，提供题目、素材提示和两个自评问题。']
  ];
  function nextOccurrence(trigger, time, weekday = 1, now = new Date()) {
    return QyScheduleTiming.next({trigger,time,weekday},now);
  }
  function dateLabel(date) {
    return date.toLocaleString('zh-CN', {month:'numeric', day:'numeric', weekday:'short', hour:'2-digit', minute:'2-digit', hour12:false});
  }
  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = 'at3-' + className;
    if (text !== undefined) node.textContent = text;
    return node;
  }
  function button(label, cls, fn, glyph) {
    const b = el('button', cls); b.type = 'button'; b.addEventListener('click', fn);
    if(glyph)b.append(lineIcon(glyph));
    b.append(document.createTextNode(label));return b;
  }
  function field(label, control) {
    const item = el('label','field'); control.setAttribute('aria-label',label);
    item.append(el('span','field-label',label));
    if(control.tagName==='SELECT'){
      const picker=el('span','picker');picker.append(control,lineIcon('down'));item.append(picker);
    }else item.append(control);
    return item;
  }
  function pick(options, value) {
    const s = el('select', 'input');
    for (const [v, name] of options) {
      const o = el('option','',name); o.value = v; s.append(o);
    }
    s.value = value; return s;
  }
  function ids() {
    return (window.crypto && typeof window.crypto.randomUUID === 'function') ? window.crypto.randomUUID() : String(Date.now()) + '-' + Math.random().toString(36).slice(2,8);
  }
  function lineIcon(type) {
    const motifs={
      clock:'<circle cx="12" cy="12" r="8"/><path d="M12 7.5V12l3.5 2"/>',
      plus:'<path d="M12 5v14M5 12h14"/>',
      chat:'<path d="M4 4h16v12H9l-5 4zM8 8h8M8 12h5"/>',
      play:'<path d="M8 5l11 7-11 7z"/>',
      down:'<path d="m6 9 6 6 6-6"/>',
      next:'<path d="m9 6 6 6-6 6"/>',
      calendar:'<path d="M4 6h16v14H4zM4 10h16M8 4v4M16 4v4m-7 6 2 2 4-4"/>',
      history:'<path d="M3 4v5h5M4 9a8 8 0 1 1-.5 5M12 8v4l3 2"/>',
      edit:'<path d="m4 16-1 5 5-1L20 8l-4-4zM14 6l4 4"/>',
      '每日工作小结':'<path d="M5 5h14v14H5zM8 9h8M8 12h8M8 15h4"/>',
      '面试热身':'<path d="M4 5h16v11H9l-5 4zM8 9h8M8 12h5"/>',
      '项目风险清单':'<path d="M12 3l9 17H3zM12 9v5m0 2v.3"/>',
      '英语晨练':'<path d="M3 6c4-1 6 0 9 2 3-2 5-3 9-2v12c-4-1-6 0-9 2-3-2-5-3-9-2zM12 8v12"/>',
      '会议待办':'<path d="M4 7l2 2 3-4m3 2h8M4 15l2 2 3-4m3 2h8"/>',
      '写作练习':'<path d="M4 19l4-1L20 6l-3-3L5 15zM14 6l3 3"/>'
    };
    const wrap = el('span', 'ico');
    wrap.setAttribute('aria-hidden','true');
    wrap.innerHTML = '<svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' + motifs[type] + '</svg>';
    return wrap;
  }
  function formPanel(title,name){
    const panel=el('section','panel');panel.classList.add('at3-'+name);
    panel.append(el('h3','panel-title',title));
    return panel;
  }
  window.renderAutomationStudio = function(container, api) {
    const state = api.state;
    if (!Array.isArray(state.automations)) state.automations = [];
    let edit = null, openRun = null, section = api.automationTab || (state.automations.length?'已配置':'任务模板');
    const employees = [api.scheduleAssistant,...(api.workflowEnabled()?state.employees.filter(p=>!api.workflowBlockReason(p.id)&&QyFlowVersions.isLive(p)).map(p=>QyFlowVersions.current(p)):[])];
    const employee = id => employees.find(e => String(e.id) === String(id));
    const tz = Intl.DateTimeFormat().resolvedOptions().timeZone || '本地时间';
    function showSection(next=section){
      edit=null;section=api.automationTab=next;draw();container.closest('#qy-page')?.scrollTo(0,0);
    }
    function startEdit(a, draft) {
      edit = a ? {...a} : {id:null, name:'', employeeId:api.scheduleAssistant.id, trigger:'weekdays', time:'09:00', input:'', enabled:true, runs:[]};
      if(draft){
        edit.name=String(draft.name??'').slice(0,60);
        edit.input=String(draft.input??'').slice(0,4000);
        edit.employeeId=employee(draft.employeeId)?.id || edit.employeeId;
        if(Object.hasOwn(triggers,draft.trigger))edit.trigger=draft.trigger;
        if(draft.time)edit.time=draft.time;
        if(Number.isInteger(draft.weekday))edit.weekday=draft.weekday;
        edit.source=draft.source==='today'?'today':'input';
      }
      draw();container.closest('#qy-page')?.scrollTo(0,0);
      container.querySelector('.at3-name')?.focus({preventScroll:true});
    }
    function buildForm(header) {
      const a = edit;
      const form=el('form','form'),task=formPanel('任务内容','task'),schedule=formPanel('执行计划','schedule'),delivery=formPanel('结果保存','delivery');
      const name = el('input','input'); name.classList.add('at3-name');
      name.placeholder = '例如，晨间待办整理'; name.maxLength = 60; name.required = true; name.value = a.name;
      const emp = pick(employees.map(e=>[String(e.id), e.name]),String(a.employeeId));
      const source=pick([['input','仅任务输入'],['today','任务输入和当天的任务对话']],a.source||'input');
      const markdown=el('input');markdown.type='checkbox';markdown.checked=!!a.markdownArtifact;
      const artifactField=el('label','artifact-setting'),artifactCopy=el('span','artifact-copy');
      artifactCopy.append(el('strong','','将结果保存为 Markdown 文件'),el('small','','运行成功后，可在执行历史中打开文件。'));
      artifactField.append(artifactCopy,markdown);
      emp.required = true;
      const trig = pick(Object.entries(triggers), a.trigger);
      const at = el('input','input'); at.type = 'time'; at.value = a.time || '09:00'; at.required = true;
      const day=pick(['日','一','二','三','四','五','六'].map((name,n)=>[String(n),'星期'+name]),String(a.weekday??1));
      const weekday=field('执行日期',day);
      const when = field('执行时间', at);
      const recovery=pick([['skip','跳过错过的时间'],['latest','补跑最近一次']],a.missedPolicy||'skip');
      const missed=field('错过计划时',recovery);
      const pair=el('div','pair');pair.classList.add('at3-recurrence');
      const cadence=field('触发方式',trig);cadence.classList.add('at3-cadence');
      weekday.classList.add('at3-weekday');
      when.classList.add('at3-when');
      pair.append(cadence,weekday,when);
      const hint=el('div','planhint'),date=el('span','planhint-date'),hintTime=el('strong','planhint-time'),zone=el('small','planhint-zone',tz);
      const hintLabel=el('span','planhint-label','下次运行'),hintFallback=el('p','planhint-fallback');
      hint.setAttribute('role','status');
      hint.append(hintLabel,hintTime,date,zone,hintFallback);
      const note=el('p','notice','关闭窗口后，七曜会留在托盘中继续执行。完全退出时错过的任务按上面的设置处理。');
      const updatePreview = () => {
        const manual = trig.value === 'manual'; when.hidden = manual; at.disabled = manual;
        missed.hidden=note.hidden=manual;
        weekday.hidden=trig.value!=='weekly';
        const next = nextOccurrence(trig.value, at.value, Number(day.value));
        hintLabel.textContent=manual?'手动运行':'下次运行';
        hintTime.hidden=date.hidden=zone.hidden=!next;
        hintFallback.hidden=!!next;
        hintTime.textContent=next?next.toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit',hourCycle:'h23'}):'';
        date.textContent=next?next.toLocaleDateString('zh-CN',{month:'long',day:'numeric',weekday:'short'}):'';
        hintFallback.textContent=manual?'保存后可随时运行。':'请选择有效时间。';
      };
      trig.addEventListener('change',updatePreview); at.addEventListener('input',updatePreview); day.addEventListener('change',updatePreview); updatePreview();
      const prompt = el('textarea','input'); prompt.rows = 6; prompt.required = true; prompt.maxLength = 4000;
      prompt.placeholder = '写下每次运行时要处理的任务和材料'; prompt.value = a.input;
      const plainInput=field('任务输入',prompt),params=el('div','params'),inputsError=el('p','error');
      inputsError.setAttribute('role','alert');inputsError.hidden=true;
      let fieldSet=null;
      function updateInputs(){
        params.replaceChildren();fieldSet=null;
        const person=employee(emp.value),entry=person?.graph?.nodes.find(n=>n.data?.type==='start'||n.data?.type==='trigger-schedule');
        const schema=person?.flowMode==='task'?entry?.data.variables||[]:[];
        if(schema.length){
          const existing=emp.value===String(a.employeeId)?{...a.inputs}:{};
          if(a.input&&schema.length===1&&!Object.hasOwn(existing,schema[0].variable)&&['text','text-input','string','paragraph'].includes(schema[0].type))existing[schema[0].variable]=a.input;
          fieldSet=window.QyFlowReview.fields(schema,existing);
          params.append(fieldSet.element);
        }
        params.hidden=!fieldSet;plainInput.hidden=!!fieldSet;prompt.disabled=!!fieldSet;
        inputsError.hidden=true;
      }
      emp.onchange=updateInputs;updateInputs();
      const contextFields=el('div','pair');contextFields.append(field('数字员工',emp),field('材料范围',source));
      task.append(field('自动化名称',name),contextFields,plainInput,params);
      schedule.append(pair,missed,note);
      delivery.append(artifactField);
      const options=el('div','form-options');options.append(schedule,delivery);
      const body=el('div','form-body');body.append(task,options);
      const ends=el('div','form-actions');
      const cancel = button('取消','button',()=>showSection());
      const save = el('button','primary','保存计划'); save.type = 'submit';
      ends.append(cancel,save);header.append(ends);form.append(header,inputsError,hint,body);
      save.setAttribute('aria-describedby','at3-save-error');
      inputsError.id='at3-save-error';
      [name,prompt].forEach(x=>x.addEventListener('input',()=>x.setCustomValidity('')));
      form.addEventListener('submit',async e=>{
        e.preventDefault();
        if(save.disabled)return;
        if(!name.value.trim() || !fieldSet&&!prompt.value.trim()){
          const empty = !name.value.trim() ? name : prompt; empty.setCustomValidity('请输入内容。'); empty.reportValidity(); return;
        }
        const selectedEmployee = employee(emp.value);
        if (!selectedEmployee) return;
        const id=a.id||ids(),prior=state.automations.find(x=>x.id===id);
        const values={name:name.value.trim(),employeeId:selectedEmployee.id,trigger:trig.value,weekday:Number(day.value),time:at.value||'09:00',input:prompt.value.trim(),source:source.value,missedPolicy:recovery.value,markdownArtifact:markdown.checked,armedAt:Date.now()};
        if(prior?.employeeId!==selectedEmployee.id)values.entryId=null;
        const locked=[...form.elements].filter(control=>!control.disabled);
        inputsError.hidden=true;save.textContent='保存中…';form.setAttribute('aria-busy','true');
        locked.forEach(control=>control.disabled=true);
        try{
          values.inputs=fieldSet?await fieldSet.read():null;
          if(values.inputs){
            const first=Object.values(values.inputs).find(v=>typeof v==='string'&&v.trim());
            values.input=first||values.name;
          }
          const previous=prior&&Object.fromEntries(Object.keys(values).map(k=>[k,prior[k]]));
          const plan=prior||{id,enabled:true,runs:[]};Object.assign(plan,values);
          if(!prior)state.automations.unshift(plan);
          try{await api.save()}catch(error){
            if(prior)Object.assign(prior,previous);else state.automations=state.automations.filter(x=>x!==plan);
            throw error;
          }
          showSection('已配置');api.toast?.('计划已保存到本机');
        }catch(error){inputsError.hidden=false;inputsError.textContent=error.message;}
        finally{
          save.textContent='保存计划';form.removeAttribute('aria-busy');
          locked.forEach(control=>control.disabled=false);
        }
      });
      return form;
    }
    const runLabels = {complete:'已完成',waiting:'待确认',review:'待确认',blocked:'受阻',failed:'执行失败',running:'执行中',interrupted:'可继续',uncertain:'待核对结果',stopped:'已停止',skipped:'已跳过'};
    async function tryRun(a,button,prior,review) {
      if(button?.disabled || a.enabled===false) return;
      if(button){button.disabled=true;button.textContent='处理中…'}
      try {
        const record=await api.executePlan(a, prior || null, 'manual','',{...review,onStart(record){
          openRun=record.id;section=api.automationTab='执行历史';if(container.isConnected)draw();
        }});
        openRun=record.id;section=api.automationTab='执行历史';
        api.toast(record.status==='waiting'?'员工正在等待确认。':record.status==='complete'?'任务已完成。':'请查看运行记录。');
        window.QyNotify?.event('schedule', a.name, record.status==='waiting'?'员工正在等待确认。':record.status==='complete'?'任务已完成。':'请查看运行记录。');
      } catch(e) { api.toast(e.message); }
      if(container.querySelector('.at3-root')) draw();
    }
    function runDetails(a,run) {
      const details=el('details','history');details.open=openRun===run.id;
      const status=runLabels[run.status]||(run.ok?'已完成':'执行失败');
      const summary=el('summary','history-title');
      const identity=el('span','history-name'),flag=el('span','run-flag',status);
      flag.dataset.status=run.status||'';
      identity.append(lineIcon('history'),el('strong','',a.name));
      const time=el('time','',dateLabel(new Date(run.date)));time.dateTime=run.date;
      summary.append(identity,flag,time,lineIcon('next'));
      details.append(summary);
      details.addEventListener('toggle',()=>{if(details.open)openRun=run.id;});
      const row=el('div','run'), info=el('div','run-meta');
      info.append(el('span','',run.origin==='schedule'?'定时执行':'手动执行'),el('span','',run.employee));row.append(info);
      row.append(el('p','run-text',run.text));
      if(run.artifact)row.append(button('在右侧查看产物','button',async()=>{
        try{window.QyApp.openPlanArtifact(await window.qy.call('schedule.run.preview',{id:run.id}),run.id);}
        catch(error){api.toast(error.message);}
      }));
      if(run.trace?.length){const trace=el('details','trace');trace.append(el('summary','','查看流程记录'));const ol=el('ol','');run.trace.forEach(t=>ol.append(el('li','',t)));trace.append(ol);row.append(trace);}
      if(api.planHeld(a,run)&&(run.status==='waiting'||run.resumable)){
        row.append(el('p','notice',api.planBlockReason(a,run)));
      }else if(run.status==='waiting' && (run.durable||run.snapshot)){
        row.append(window.QyFlowReview.form(run.waiting||{},{
          disabled:a.enabled===false,
          onSubmit:(action,formValues)=>tryRun(a,null,run,{action,formValues})
        }));
      }
      if(run.resumable&&!api.planHeld(a,run)){
        const resume=button(run.status==='review'?'继续并确认':'继续这次运行','button',()=>tryRun(a,resume,run));resume.disabled=!a.enabled;row.append(resume);
      }
      if(run.status==='running')row.append(button('停止运行','button',()=>api.stopPlan(a.id)));
      details.append(row);
      return details;
    }
    function card(a) {
      const item=el('article','item'),row=el('div','item-top'),body=el('div','item-copy'),name=el('h3','',a.name);
      const isOn=a.enabled!==false,held=api.planHeld(a);
      const status=el('span','flag',held?'工作流已停用':isOn?(a.trigger==='manual'?'手动':'已启用'):'已暂停');status.dataset.active=String(isOn&&!held);
      const t=el('div','item-title');t.append(name,status);body.append(t);
      const assignee=employee(a.employeeId)?.name||state.employees.find(p=>p.id===a.employeeId)?.name||'未选择员工';
      const subtitle=el('p','subtitle'),cadence=triggers[a.trigger]+(a.trigger==='weekly'?'日一二三四五六'[a.weekday??1]:'')+(a.trigger==='manual'?'':' '+a.time);
      subtitle.append(el('span','',assignee),el('span','',cadence));body.append(subtitle);
      const mark=el('span','item-icon');mark.append(lineIcon('calendar'));
      const editButton=button('编辑','text',()=>startEdit(a),'edit');editButton.disabled=held;
      row.append(mark,body,editButton);item.append(row);
      if(held)item.append(el('p','next',api.planBlockReason(a)));
      else if(isOn && a.trigger!=='manual'){
        const n=nextOccurrence(a.trigger,a.time,a.weekday);if(n)item.append(el('p','next','下次计划　'+dateLabel(n)));
      }
      const last=a.runs?.[0];
      const actions=el('div','row-actions');
      const run=button('立即运行','mini-primary',()=>tryRun(a,run),'play');run.disabled=!isOn||held;
      const toggle=button(isOn?'暂停':'恢复','button',async()=>{
        const previous=a.armedAt;
        toggle.disabled=true;a.enabled=!isOn;a.armedAt=Date.now();
        try{await api.save()}catch{a.enabled=isOn;a.armedAt=previous}
        draw();
      });actions.append(run,toggle);
      if(last?.status==='running'){
        run.disabled=true;
        actions.append(button('停止运行','button',()=>api.stopPlan(a.id)));
      }
      item.append(actions);
      if(last){
        const label=runLabels[last.status]||'执行失败';
        const recent=button('最近运行','last-run',()=>{openRun=last.id;showSection('执行历史');},'history');
        recent.setAttribute('aria-label','最近运行 · '+label);recent.append(el('span','last-run-status',label));
        item.append(recent);
      }
      return item;
    }
    function draw() {
      const root = el('section','root');
      const header = el('header','head');
      const title = el('h2','heading',edit?(edit.id?'编辑自动化':'新建自动化'):'自动化');
      const identity=el('div','identity'),mark=el('span','page-icon');mark.append(lineIcon('clock'));
      if(!edit)identity.append(mark);
      identity.append(title);header.append(identity);
      if(!edit){
        const actions=el('div','head-actions');
        actions.append(button('手动新建','primary',()=>startEdit(),'plus'),button('在对话中创建','button',()=>api.createPlanChat(),'chat'));
        header.append(actions);
      }
      if(edit){
        root.append(buildForm(header));
      }else{
        root.append(header);
        const tabs=el('nav','tabs');tabs.setAttribute('aria-label','定时任务视图');
        for(const name of ['已配置','执行历史','任务模板']){
          const tab=button(name,'tab',()=>{showSection(name);container.querySelector('.at3-tab[aria-pressed=true]')?.focus({preventScroll:true});});
          tab.setAttribute('aria-pressed',String(section===name));tabs.append(tab);
        }
        root.append(tabs);
        if(section==='任务模板'){
          const grid=el('div','templates');
          for(const [name,summary,kind,trigger,time,input] of templates){
            const tile=button('','template',()=>startEdit(null,{name,trigger,time,input,source:kind==='work'?'today':'input'}));
            tile.dataset.kind=kind;
            const icon=el('span','template-icon'),top=el('span','template-top');
            icon.append(lineIcon(name));top.append(icon,el('strong','',name),lineIcon('next'));
            tile.append(top,el('span','template-summary',summary),el('span','template-time',triggers[trigger]+' '+time));grid.append(tile);
          }
          root.append(grid);
        }else if(section==='已配置'){
          const cards=el('div','items');state.automations.forEach(a=>cards.append(card(a)));
          if(cards.childElementCount)root.append(cards);
          else{
            const empty=el('div','empty');empty.append(lineIcon('calendar'),el('p','','还没有定时任务。'),button('浏览模板','button',()=>showSection('任务模板')));
            root.append(empty);
          }
        }else{
          const history=state.automations.flatMap(plan=>(plan.runs||[]).map(run=>({plan,run}))).sort((a,b)=>new Date(b.run.date)-new Date(a.run.date));
          const records=el('div','records');
          for(const {plan,run} of history)records.append(runDetails(plan,run));
          if(history.length)root.append(records);
          else{
            const empty=el('div','empty');empty.append(lineIcon('history'),el('p','','任务首次运行后，结果会显示在这里。'));root.append(empty);
          }
        }
      }
      container.replaceChildren(root);
    }
    const draft=api.automationDraft;
    if(draft){api.automationDraft=null;startEdit(null,draft);}
    else draw();
  };
})();
