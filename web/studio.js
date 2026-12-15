(function studio(){
 'use strict';
 const state={employees:[],employeeId:'',automations:[],customExtensions:[],installedExtensions:[],enabledExtensions:[],extensionPins:[],installedDlc:[]};
 const call=window.qy.call;
 const dialog=document.createElement('dialog');dialog.id='qy-studio-dialog';dialog.className='qy-work-dialog';dialog.setAttribute('aria-labelledby','ws-title');
 dialog.innerHTML='<header class="ws-modal-head"><h2 id="ws-title">工作室</h2><nav class="ws-tabs" aria-label="工作室功能"><button type="button" data-tab="employees">数字员工</button><button type="button" data-tab="automations">自动化</button><button type="button" data-tab="extensions">扩展</button></nav><button type="button" class="ws-x" aria-label="关闭工作室">×</button></header><div class="ws-main"></div>';
 document.body.append(dialog);
 const body=dialog.querySelector('.ws-main');
 let tab='employees',readyOk=false,lastWrite=Promise.resolve(),ticking=false,schedulesHeld=false;
 let assistantReleases=[],workflowChange=null,packageChange=null;
 const running=new Map(),queuedSlots=new Map(),autoResume=new Set(),startTime=Date.now();
 const dlc=window.QyWorkflowDlc;
 const workflowConfigured=()=>state.workflowDlcEnabled!==false&&dlc.loaded();
 const workflowEnabled=()=>!workflowChange&&workflowConfigured();
 const workflowUnavailable='工作流 DLC 已停用或未加载。请到「扩展中心 → DLC」开启工作流。';
 const packageUnavailable='此工作流所属 DLC 已停用。请到「扩展中心 → DLC」开启。';
 const workflowPackageDisabled=(id,packages=state.installedDlc)=>packages.some(item=>
   !item.enabled&&item.workflows.some(flow=>flow.id===id));
 const workflowBlockReason=id=>!workflowEnabled()?workflowUnavailable:workflowPackageDisabled(id)?packageUnavailable:'';
 const scheduleAssistant={id:'qy-schedule-assistant',name:'七曜助理'};
 const needsWorkflow=(plan,run)=>run?.requiresWorkflow??(run?.status==='waiting'||run?.status==='review'||
   (run?.snapshot?.employee?.id??plan.employeeId)!==scheduleAssistant.id);
 const planBlockReason=(plan,run,id=run?.snapshot?.employee?.id??plan.employeeId)=>
   needsWorkflow(plan,run)?workflowBlockReason(id):'';
 const planHeld=(plan,run)=>!!planBlockReason(plan,run);
 const syncNativeSchedule=(plans,allowWorkflow=workflowEnabled(),packages=state.installedDlc)=>call('native.schedule.state',{
   enabled:plans.some(plan=>plan.enabled&&(!needsWorkflow(plan)||(allowWorkflow&&!workflowPackageDisabled(plan.employeeId,packages)))&&
     ['daily','weekdays','weekly'].includes(plan.trigger))
 }).catch(()=>{});
 const toast=text=>{if(window.QyApp?.notify)window.QyApp.notify(text);else{let n=document.getElementById('qy-studio-status');if(!n){n=document.createElement('p');n.id='qy-studio-status';n.setAttribute('role','status');body.prepend(n)}n.textContent=text}};
 function syncAssistantReleases(employees){
   assistantReleases=!workflowEnabled()?[]:employees.flatMap(flow=>{
     if(workflowPackageDisabled(flow.id))return [];
     const release=flow.releases?.find(item=>item.id===flow.activeReleaseId),workflow=release?.snapshot;
     if(!workflow?.features?.assistantRouting||!QyFlowRouting.compatible(workflow))return [];
     return [{id:flow.id,releaseId:release.id,name:String(workflow.name||'').slice(0,80),description:String(workflow.description||'').slice(0,120)}];
   });
 }
 function save(){
   const change=workflowChange||packageChange;
   return change?change.catch(()=>{}).then(save):persistStudio();
 }
 function persistStudio(stage,commit){
   if(!readyOk){const e=Promise.reject(new Error('工作区未就绪，不能写入。'));e.catch(()=>{});return e}
   const snapshot=structuredClone(state);
   if(stage)stage(snapshot);
   const includeWorkflows=workflowConfigured();
   if(includeWorkflows)QyFlowVersions.syncSchedules(snapshot);
   const current=lastWrite.catch(()=>{}).then(async()=>{
     await call('workspace.update',{section:'studio',value:snapshot});
     if(commit)commit();
     syncAssistantReleases(snapshot.employees);
     // A rejected workspace write must never arm a new timer.
     const committed=snapshot.employees.filter(p=>p.scheduledReleaseId&&
       state.employees.some(live=>live.id===p.id&&live.activeReleaseId===p.scheduledReleaseId));
     if(includeWorkflows&&workflowConfigured())QyFlowVersions.syncSchedules({employees:state.employees.filter(p=>committed.some(saved=>saved.id===p.id)),automations:state.automations});
     await syncNativeSchedule(snapshot.automations,includeWorkflows,snapshot.installedDlc);
   });
   lastWrite=current;current.catch(e=>toast('保存工作室失败：'+e.message));return current;
 }
 const ready=call('workspace.load').then(async ws=>{
   if(ws.studio && Object.keys(ws.studio).length){
     if(!Array.isArray(ws.studio.employees)||!Array.isArray(ws.studio.automations))throw new Error('工作室数据结构无法读取，请从备份恢复。');
     Object.assign(state,ws.studio);
   }
   if(state.workflowDlcEnabled!==false){
     try{await dlc.load();for(const person of state.employees)QyFlowVersions.prepare(person);}
     catch(error){toast(error.message);}
   }
   syncAssistantReleases(state.employees);
   window.restoreStudioExtensions(state.customExtensions);
   const oldPins=Array.isArray(ws.settings?.navigation?.pins)?ws.settings.navigation.pins:[];
   if(!Array.isArray(ws.studio?.extensionPins)){
     const legacyPins=oldPins.filter(id=>Object.hasOwn(window.studioExtensionCatalog,id));
     state.enabledExtensions=[...new Set([...state.enabledExtensions,...legacyPins])];
     state.extensionPins=oldPins.filter(id=>state.enabledExtensions.includes(id));
   }
   if(!Array.isArray(ws.studio?.installedExtensions))state.installedExtensions=[...state.enabledExtensions];
   let removed=false;
   for(const key of ['installedExtensions','enabledExtensions','extensionPins']){
     const kept=state[key].filter(id=>!window.isRetiredExtension(id));
     if(kept.length!==state[key].length){state[key]=kept;removed=true;}
   }
   state.enabledExtensions=state.enabledExtensions.filter(id=>state.installedExtensions.includes(id));
   readyOk=true;let interrupted=false;
   for(const plan of state.automations)for(const record of plan.runs||[]){
     if(record.status!=='running')continue;
     interrupted=true;
     if(!record.durable){
       Object.assign(record,{status:'uncertain',text:'上次执行在保存检查点前中断。请先核对结果。'});
       continue;
     }
     try{
       const journal=await readRun(record);
       if(record.requiresWorkflow===undefined&&journal?.snapshot?.employee?.id){
         record.requiresWorkflow=journal.snapshot.employee.id!==scheduleAssistant.id;
       }
       if(journal?.result){applyRunResult(record,journal.result);continue;}
       interruptRun(record,journal);
       if(record.resumable&&record.origin==='schedule'&&!planHeld(plan,record))autoResume.add(record.id);
     }catch{interruptRun(record,null);}
   }
   if(removed||interrupted||!Array.isArray(ws.studio?.extensionPins))return save();
   await syncNativeSchedule(state.automations);
 });
 ready.catch(e=>toast('工作室未能打开：'+e.message));
 window.addEventListener('qiyao:ready',()=>{ready.then(()=>tick()).catch(()=>{});},{once:true});
 async function runCapability(id,input,context={}){
   await ready;
   const def=window.studioExtensionCatalog[id];
   const fail=text=>({text,trace:[],blocked:true});
   if(window.isRetiredExtension(id))return fail('这项扩展已下架，请在流程中替换该节点。');
   if(!def||(!state.enabledExtensions.includes(id)&&!(id==='csv-audit'&&context.previewTableAudit)))return fail('该扩展未启用，请在扩展中心安装并开启后再试。');
   if(!String(input||'').trim())return fail('请先提供要处理的内容。');
   const done=(text,trace=def.name)=>({text,trace:[trace],blocked:false});
   if(id==='find-skills')return QyAdapters.find(context,state,changeExtensions);
   if(def.gateway){
     if(!(await call('config.get')).gateway?.baseUrl)return fail('请在「设置 → 应用网关」填写 OpenConnector 地址，再运行查询。');
     return done(QyAdapters.format(def.gateway,await call('gateway.read',{service:def.gateway,query:input.trim()})));
   }
   if(def.contentPackage)return QyContentPlugins.run(def.contentPackage,input,context,()=>state.enabledExtensions.includes(id));
   if(id==='csv-audit')return done(await QyMarketTools.audit(context.file?.text??input),'Papa Parse · 本机检查');
   if(id==='crossref-search')return done(await QyMarketTools.papers(input.trim()),'Crossref · 在线检索');
   if(id==='cloudflare-docs')return done(await QyMarketTools.docs(input.trim(),def.endpoint,()=>state.enabledExtensions.includes(id)),'Cloudflare · 官方文档');
   if(id==='feishu-docx')return fail('请在对话中粘贴飞书文档链接并说明需要完成的任务。');
   if(id.startsWith('custom-table-'))return done(window.QyTable.query(def.table,input),'已在本机查询 '+def.table.name);
   if(def.type==='MCP'){
     if(def.transport==='stdio')return fail('请在连接面板批准本机工具，再在对话中使用。');
     const found=await call('mcp.discover',{url:def.endpoint});
     return done(`${found.serverName} 提供 ${found.count} 个工具。\n`+found.tools.map(t=>t.name+'　'+(t.description||'')).join('\n'),'已连接指定 MCP 服务');
   }
   if(def.engine==='model'){
     let guide=def.description;
     if(id==='team-weekly')guide=await call('skill.weeklyGuide')+'\n用用户的语言起草。只依据本次提供的材料，不发起外部搜索。缺失的信息标为待补充，不编造数字、日期、进度。';
     guide=(guide||'')+QyFoundation.instructions(context.userQuery??input,{document:id==='team-weekly'});
     if(context.stopped?.()||!state.enabledExtensions.includes(id))return fail('本次执行已停止。');
     const messages=[{role:'system',content:guide},{role:'user',content:input}];
     const result=await (context.ask?context.ask(messages):call('ai.chat',{requestId:context.requestId||crypto.randomUUID(),messages}));
     return done(result.text,'通过 '+result.model+' 执行 Skill');
   }
   const lines=[...new Set(input.split(/[\r\n。！？；;]+/u).map(l=>l.replace(/^[\s•☐-]+/u,'').trim()).filter(Boolean))];
   return done(def.outputStyle==='paragraph'?lines.join('；'):lines.map(l=>(def.outputStyle==='check'?'☐ ':'• ')+l).join('\n'),'本机整理 '+lines.length+' 项');
 }
 window.runStudioCapability=async(id,text,context)=>{
   const r=await runCapability(id,text,context);return {ok:!r.blocked,text:r.text,trace:r.trace.join(' · ')};
 };
 function capabilityContext(employee,preview=false){
   const fromSteps=(employee?.steps||[]).flatMap(step=>step?.type==='tool'?[step.toolId]:step?.type==='expert'?[step.expertId]:[]);
   const ids=new Set(fromSteps);
   function collect(graph){
     for(const node of graph?.nodes||[]){
       const data=node?.data||{};
       if(data.provider_id)ids.add(data.provider_id);
       if(data.expert_id)ids.add(data.expert_id);
       for(const id of data.tool_ids||[])ids.add(id);
       collect(data.subgraph||data.graph);
     }
   }
   collect(employee?.graph);
   const setup=preview?employee?.assistantPreview:null;
   const previewTableAudit=!!setup&&ids.has('csv-audit');
   return {
     enabledExtensions:[...ids].filter(id=>state.enabledExtensions.includes(id)||(id==='csv-audit'&&previewTableAudit)),
     trialExpertIds:Array.isArray(setup?.expertIds)?setup.expertIds.filter(id=>ids.has(id)):[],
     previewTableAudit
   };
 }
 async function authorDraft(input,{ask,modelTarget,signal,onPhase,onEvent}){
   await ready;
   if(!workflowEnabled())throw Error(workflowUnavailable);
   return dlc.use(()=>createDraft(input,{ask,modelTarget,signal,onPhase,onEvent}));
 }
 async function createDraft(input,{ask,modelTarget,signal,onPhase,onEvent}){
   signal.throwIfAborted();
   const choices=QyFlowAuthor.candidates(input,state.enabledExtensions,window.studioExtensionCatalog);
   const {draft,sample}=await QyFlowAuthor.plan(input,choices,ask);
   signal.throwIfAborted();
   const experts=[...new Set(draft.graph.nodes.map(n=>n.data.expert_id).filter(Boolean))];
   draft.assistantPreview={sample,expertIds:experts};
   onPhase('正在试跑工作流…');
   const result=await window.runStudioEmployee(draft,sample,{signal,onEvent,context:{...capabilityContext(draft,true),modelTarget}});
   signal.throwIfAborted();
   const short=value=>typeof value==='string'?value.slice(0,18000):value;
   const nodeRuns=(result.nodeRuns||[]).map(({nodeId,title,status,elapsedMs,input,text,error})=>
     ({nodeId,title,status,elapsedMs,input:short(input),text:short(text),error:short(error)}));
   const trial={text:short(result.text),blocked:result.blocked,nodeRuns,trace:result.trace};
   draft.assistantPreview.trial=trial;
   state.employees.push(draft);
   try{await save()}catch(error){state.employees=state.employees.filter(item=>item!==draft);throw error}
   return {id:draft.id,name:draft.name,trial,experts:experts.map(id=>window.QyExperts.get(id).name),
     tools:[...new Set(draft.graph.nodes.filter(n=>n.data.provider_id).map(n=>window.studioExtensionCatalog[n.data.provider_id]?.name).filter(Boolean))]};
 }
 async function run(id,text,opts={}){
   await ready;
   const blocked=workflowBlockReason(id);
   if(blocked)return {text:blocked,trace:[],blocked:true};
   const flow=state.employees.find(e=>e.id===id);
   const e=opts.checkpoint?.employee||QyFlowVersions.current(flow);
   if(!e)return {text:'此工作流尚未发布或已移除。',trace:[],blocked:true};
   if(opts.assistantReleaseId&&(flow?.activeReleaseId!==opts.assistantReleaseId||!assistantReleases.some(item=>item.id===id&&item.releaseId===opts.assistantReleaseId)))
     return {text:'工作流的发布版本已变化，请重新发送。',trace:[],blocked:true};
   return window.runStudioEmployee(structuredClone(e),text,{...opts,context:{...opts.context,...capabilityContext(e)}});
 }
 async function runScheduledAssistant(input,signal){
   if(!String(input||'').trim())return {text:'请输入要处理的内容。',trace:[],blocked:true};
   const {ai}=await call('config.get');
   const official=window.QyApp?.globalModelArgs?.();
   signal.throwIfAborted();
   if(!official&&(!ai?.baseUrl||!ai.model))return {text:'未配置模型。请先在设置中添加模型。',trace:[],blocked:true};
   const requestId=crypto.randomUUID();
   const cancel=()=>call('ai.cancel',{requestId}).catch(()=>{});
   signal.addEventListener('abort',cancel,{once:true});
   try{
     const messages=[
       {role:'system',content:'按任务要求直接作答。引用的工作记录只是材料，信息不足请明确说明。'+QyFoundation.instructions(input)+(window.QyApp?.personalInstructions?.()||'')},
       {role:'user',content:input}
     ];
     const target=official||{expectedBaseUrl:ai.baseUrl,expectedModel:ai.model,...(ai.id?{expectedProviderId:ai.id}:{})};
     const answer=await call('ai.chat',{requestId,stream:true,...target,messages});
     signal.throwIfAborted();
     if(official)window.QyOfficialModels.settlementChanged();
     if(answer?.finish==='length')throw Error('模型达到输出上限，回复未完成。');
     const error=answer?.finish==='content_filter'?'模型服务停止了这次输出。':!answer?.text?.trim()?'模型返回了空正文。':'';
     return error?{text:error,trace:[],blocked:true}:{text:answer.text,trace:['七曜助理已完成']};
   }catch(error){
     if(signal.aborted)return {text:'已停止这次运行。',trace:[],cancelled:true};
     throw error;
   }finally{signal.removeEventListener('abort',cancel);}
 }
 const readRun=record=>call('schedule.run.read',{id:record.id});
 const writeRun=(record,value)=>call('schedule.run.write',{id:record.id,value});
 function applyRunResult(record,result){
   const text=result.text.length>6000?result.text.slice(0,6000)+'\n…':result.text;
   Object.assign(record,{status:result.status,text,trace:result.trace.slice(-30).map(line=>line.slice(0,180)),artifact:!!result.artifact});
   if(result.status==='waiting')record.waiting=result.waiting;
   else delete record.waiting;
   if(result.status==='review')record.resumable=true;
   else delete record.resumable;
 }
 function interruptRun(record,journal,reason=''){
   if(journal?.pending||!journal?.snapshot){
     record.status='uncertain';delete record.resumable;
     const title=journal?.pending?.title;
     record.text=title?'「'+title+'」的结果尚未确认。请先核对外部结果。':'无法确认上次执行的位置，请先核对结果。';
   }else{
     record.status='interrupted';record.resumable=true;
     record.text=reason||'上次执行中断，可以从保存的位置继续。';
   }
 }
 async function executePlan(plan,prior,origin,slot='',review={}){
   await ready;
   if(running.has(plan.id))throw Error('这个任务已在执行。');
   if(!plan.enabled)throw Error('请先恢复这个计划。');
   const blocked=planBlockReason(plan,prior);
   if(blocked)throw Error(blocked);
   if(prior&&(!plan.runs.includes(prior)||(prior.status!=='waiting'&&!prior.resumable)))throw Error('这次执行已经变更，请重新打开记录。');
   const controller=new AbortController();running.set(plan.id,controller);
   let release=needsWorkflow(plan,prior)?dlc.hold():null;
   try{
     const stored=prior?.durable?await readRun(prior):null;
     if(prior?.durable&&(!stored?.snapshot||stored.pending))throw Error('上次执行的结果尚未确认，请先核对外部结果。');
     const previous=stored?.snapshot||prior?.snapshot;
     const isWorkflow=previous?previous.employee?.id!==scheduleAssistant.id:needsWorkflow(plan);
     const blockedAfterRestore=isWorkflow&&workflowBlockReason(previous?.employee?.id??plan.employeeId);
     if(blockedAfterRestore)throw Error(blockedAfterRestore);
     if(isWorkflow&&!release)release=dlc.hold();
     const person=previous?.employee||(isWorkflow?QyFlowVersions.current(state.employees.find(e=>e.id===plan.employeeId)):scheduleAssistant);
     if(!person)throw Error('这位数字员工已不存在，请编辑计划并重新选择。');
     const record=prior||{id:crypto.randomUUID(),date:new Date().toISOString(),employee:person.name,origin,trace:[],text:'',status:'running',durable:true};
     const snapshot=previous||{employee:structuredClone(person),entryId:plan.entryId,markdownArtifact:!!plan.markdownArtifact,inputs:{...structuredClone(plan.inputs||{}),trigger_time:new Date().toISOString()},input:(plan.input||'')+(plan.source==='today'?'\n当天任务对话：\n'+(window.QyApp?.scheduleContext()||'今天暂无相关记录。'):'')};
     const claim=stored?.claim||(slot?{plan:plan.id,slot:slot.key}:null);
     let journal=stored||{snapshot,claim,checkpoint:prior?.checkpoint||null,...(prior?.status==='waiting'?{result:{status:'waiting',text:prior.text,trace:prior.trace,waiting:prior.waiting,confirmIndex:prior.confirmIndex}}:{})};
     const old=structuredClone(record),oldSlot=plan.lastSlot,oldSlotAt=plan.lastSlotAt,oldRuns=plan.runs||[];
     if(!prior?.durable)await writeRun(record,journal);
     if(slot){plan.lastSlot=slot.key;plan.lastSlotAt=slot.at;}
     if(!prior)plan.runs=[record,...oldRuns].slice(0,25);
     Object.assign(record,{status:'running',durable:true,requiresWorkflow:isWorkflow});
     delete record.snapshot;delete record.checkpoint;delete record.confirmIndex;delete record.resumable;
     try{await save()}catch(e){
       for(const key of Object.keys(record))delete record[key];Object.assign(record,old);
       plan.lastSlot=oldSlot;plan.lastSlotAt=oldSlotAt;plan.runs=oldRuns;
       if(!prior?.durable)await call('schedule.run.remove',{id:record.id}).catch(()=>{});
       throw e;
     }
     for(const expired of oldRuns.slice(24))if(!prior&&expired.durable)call('schedule.run.remove',{id:expired.id}).catch(()=>{});
     if(review.onStart)review.onStart(record);
     else window.dispatchEvent(new Event('qy:plan-started'));
     const persist=async next=>{const payload={...next,claim};await writeRun(record,payload);journal=payload;};
     if(claim){
       try{
         if(!await call('schedule.run.claim',{id:record.id,...claim})){
           const result={status:'skipped',text:'本机已有同一时点的运行，本次已跳过。',trace:[]};
           await persist({result});applyRunResult(record,result);
         }
       }catch(e){interruptRun(record,journal,e.message);}
       if(record.status!=='running'){await save();return record;}
     }
     try{
       const r=isWorkflow?await window.runStudioEmployee(snapshot.employee,snapshot.input,{entryId:snapshot.entryId,inputs:snapshot.inputs,signal:controller.signal,
         approvedThrough:journal.result?.confirmIndex??-1,checkpoint:journal.checkpoint,action:review.action,formValues:review.formValues,
         recoverModel:true,context:capabilityContext(snapshot.employee),isForeground:()=>call('native.schedule.foreground'),
         onProgressCheckpoint:(checkpoint,pending)=>persist({snapshot,checkpoint,pending})}):
         await runScheduledAssistant(snapshot.input,controller.signal);
       if(r.foregroundRequired){
         if(journal.result?.status==='waiting')applyRunResult(record,journal.result);
         else{
           const result={status:'review',text:r.text,trace:r.trace};
           await persist({snapshot,checkpoint:journal.checkpoint,result});
           applyRunResult(record,result);
         }
       }else if(!r.needsConfirmation&&(journal.pending||r.checkpointError||r.checkpoint?.resumeKind==='model'))interruptRun(record,journal,r.text);
       else{
         const status=r.cancelled?'stopped':r.blocked?'blocked':r.needsConfirmation?'waiting':'complete';
         const artifact=status==='complete'&&snapshot.markdownArtifact&&!!r.text.trim();
         if(artifact)await call('schedule.run.artifact',{id:record.id,text:r.text});
         const result={text:r.text,trace:r.trace,status,artifact,...(r.needsConfirmation?{waiting:r.waiting,confirmIndex:r.confirmIndex}:{})};
         await persist(r.needsConfirmation?{snapshot,checkpoint:r.checkpoint,result}:{result});
         applyRunResult(record,result);
       }
     }catch(e){interruptRun(record,journal,e.message);}
     await save();return record;
   }finally{release?.();running.delete(plan.id)}
 }
 async function tick(){
   if(!readyOk||schedulesHeld)return;
   const now=new Date();
   for(const plan of state.automations){
     if(planHeld(plan)){queuedSlots.delete(plan.id);continue;}
     const slot=QyScheduleTiming.due(plan,now,startTime);
     if(slot)queuedSlots.set(plan.id,{...slot,plan,armedAt:plan.armedAt});
   }
   if(ticking)return;ticking=true;
   try{
     while(!schedulesHeld){
       const plan=state.automations.find(item=>!running.has(item.id)&&
         (queuedSlots.has(item.id)&&!planHeld(item)||item.enabled&&item.runs?.some(run=>autoResume.has(run.id)&&!planHeld(item,run))));
       if(!plan)break;
       const pending=plan.enabled&&plan.runs?.find(run=>autoResume.has(run.id)&&!planHeld(plan,run));
       if(pending)autoResume.delete(pending.id);
       const slot=queuedSlots.get(plan.id);
       if(!pending){
         queuedSlots.delete(plan.id);
         if(slot.plan!==plan||slot.armedAt!==plan.armedAt||!plan.enabled||slot.at<=(plan.lastSlotAt||0)||slot.key===plan.lastSlot)continue;
       }
       try{
         const r=await executePlan(plan,pending||null,'schedule',pending?'':slot);
         const statusText={complete:'已完成',waiting:'待确认',blocked:'需要处理',interrupted:'可以继续',uncertain:'请核对外部结果',skipped:'已跳过'}[r.status]||r.status;
         toast(plan.name+' · '+statusText);
         window.QyNotify?.event('schedule','定时任务 · '+plan.name,statusText);
       }
       catch(e){
         toast('计划未能完成：'+e.message);
         window.QyNotify?.event('schedule','定时任务 · '+plan.name,'执行失败：'+e.message);
       }
       if(dialog.open&&tab==='automations'&&!body.querySelector('form'))view(tab);
       window.dispatchEvent(new Event('qy:plan-finished'));
     }
   }finally{ticking=false}
 }
 async function setWorkflowEnabled(enabled){
   await ready;
   if(workflowChange||packageChange)throw Error('DLC 设置正在保存。');
   if(enabled===workflowEnabled()&&(enabled||state.workflowDlcEnabled===false))return;
   if(!enabled&&dlc.busy())throw Error('有工作流正在运行。请结束运行后再停用。');
   workflowChange=commitWorkflowPreference(enabled);
   try{await workflowChange;}
   finally{workflowChange=null;syncAssistantReleases(state.employees);}
 }
 async function commitWorkflowPreference(enabled){
   const previous=state.workflowDlcEnabled,armed=[];
   try{
     if(enabled){
       await dlc.load();
       for(const workflow of state.employees)QyFlowVersions.prepare(workflow);
       for(const plan of state.automations)if(needsWorkflow(plan)&&plan.enabled){
         armed.push([plan,plan.armedAt]);plan.armedAt=Date.now();
       }
     }
     state.workflowDlcEnabled=enabled;
     await persistStudio();
     if(!enabled)for(const plan of state.automations){
       if(needsWorkflow(plan))queuedSlots.delete(plan.id);
       for(const run of plan.runs||[])if(needsWorkflow(plan,run))autoResume.delete(run.id);
     }
   }catch(error){
     if(previous===undefined)delete state.workflowDlcEnabled;else state.workflowDlcEnabled=previous;
     for(const [plan,at] of armed){if(at===undefined)delete plan.armedAt;else plan.armedAt=at;}
     throw error;
   }
 }
 let changingExtensions=false;
 async function changeExtensions(patch){
   if(changingExtensions)throw Error('上一项更改正在保存。');
   changingExtensions=true;
   const previous={};for(const k of Object.keys(patch))previous[k]=state[k];
   Object.assign(state,patch);
   try{await save();window.restoreStudioExtensions(state.customExtensions);window.dispatchEvent(new Event('qy:extensions-changed'));}
   catch(e){Object.assign(state,previous);throw e;}
   finally{changingExtensions=false;}
 }
 function toggleExpert(id,add){
   if(!QyExperts.get(id))throw Error('找不到专家。');
   const update=items=>add?[...new Set([...items,id])]:items.filter(key=>key!==id);
   return changeExtensions({installedExtensions:update(state.installedExtensions),enabledExtensions:update(state.enabledExtensions)});
 }
 function useExpert(id){
   if(dialog.open)dialog.close();
   window.QyApp.useExpert(id);
 }
 async function importWorkflow(text){
   if(!workflowEnabled())throw Error(workflowUnavailable);
   return dlc.use(()=>saveImportedWorkflow(text));
 }
 async function saveImportedWorkflow(text){
   const draft=window.QyFlowVersions.importDraft(text);
   state.employees.push(draft);
   try{await save()}
   catch(error){state.employees.splice(state.employees.indexOf(draft),1);throw error}
   return draft.id;
 }
 async function changeInstalledDlc(operation){
   await ready;
   while(workflowChange||packageChange)await (workflowChange||packageChange).catch(()=>{});
   packageChange=Promise.resolve().then(operation).finally(()=>{packageChange=null;});
   return packageChange;
 }
 function installDlc({m,items,files,hashes}){
   return changeInstalledDlc(async()=>{
     const existing=state.installedDlc.find(item=>item.id===m.id);
     if(existing&&!QyDlcPreview.isNewerVersion(m.version,existing.version))return existing;
     if(!workflowEnabled())throw Error(workflowUnavailable);
     const entries=m.entrypoints.filter(key=>items.get(key).kind==='workflow');
     if(!entries.length)throw Error('此套件没有可安装的工作流。');
     const decoder=new TextDecoder('utf-8',{fatal:true});
     const workflows=[...(existing?.workflows||[])],drafts=[];
     const employeeIds=new Set(state.employees.map(item=>item.id));
     const names=new Set(state.employees.map(item=>item.name));
     if(existing)for(const employee of state.employees){
       const publishedName=employee.releases?.find(release=>release.id===employee.activeReleaseId)?.snapshot?.name;
       if(publishedName)names.add(publishedName);
     }
     // Keep edited drafts and published workflows at their existing IDs.
     for(const entry of entries){
       const path=items.get(entry).path,sha256=hashes.get(path);
       if(workflows.some(flow=>flow.entry===entry&&flow.sha256===sha256&&employeeIds.has(flow.id)))continue;
       const draft=QyFlowVersions.importDraft(decoder.decode(files.get(path)));
       if(existing&&names.has(draft.name))draft.name+='（DLC '+m.version+'）';
       names.add(draft.name);
       workflows.push({entry,id:draft.id,sha256});
       drafts.push(draft);
     }
     const installed={id:m.id,version:m.version,name:m.name,description:m.description,enabled:existing?.enabled??true,
       hasPage:m.entrypoints.some(key=>items.get(key).kind==='page'),workflows};
     const install=studio=>{
       const index=studio.installedDlc.findIndex(item=>item.id===m.id);
       if(index<0)studio.installedDlc.push(installed);
       else studio.installedDlc[index]=installed;
       studio.employees.push(...drafts);
     };
     await persistStudio(install,()=>install(state));
     return installed;
   });
 }
 function setDlcEnabled(id,enabled){
   return changeInstalledDlc(async()=>{
     const item=state.installedDlc.find(pkg=>pkg.id===id);
     if(!item||item.enabled===enabled)return;
     const changedAt=Date.now(),includesFlow=plan=>item.workflows.some(flow=>flow.id===plan.employeeId);
     const change=studio=>{
       studio.installedDlc.find(pkg=>pkg.id===id).enabled=enabled;
       if(enabled)for(const plan of studio.automations)if(plan.enabled&&includesFlow(plan))plan.armedAt=changedAt;
     };
     await persistStudio(change,()=>change(state));
     if(!enabled)for(const plan of state.automations.filter(includesFlow)){
       queuedSlots.delete(plan.id);
       for(const run of plan.runs||[])autoResume.delete(run.id);
     }
   });
 }
 const api={state,scheduleAssistant,workflowEnabled,workflowBlockReason,setWorkflowEnabled,planHeld,planBlockReason,installDlc,setDlcEnabled,createPlanChat(){if(dialog.open)dialog.close();window.QyApp.startPlanChat();},useExpert,toggleExpert,save,toast,executePlan,changeExtensions,capabilityContext,importWorkflow,stopPlan:id=>running.get(id)?.abort(),
   useEmployee(id){const blocked=workflowBlockReason(id);if(blocked)return toast(blocked);const e=state.employees.find(p=>p.id===id);if(!QyFlowVersions.isLive(e))return toast("请先发布这个工作流。");if(dialog.open)dialog.close();window.QyApp?.useEmployee(id,QyFlowVersions.current(e).name)}
 };
 function view(t,category=''){
   tab=['employees','automations','extensions'].includes(t)?t:'employees';
   if(tab==='employees'&&!workflowEnabled()){tab='extensions';category='DLC';}
   dialog.querySelector('[data-tab=employees]').hidden=!workflowEnabled();
   dialog.querySelectorAll('[data-tab]').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.tab===tab)));
   const renderer={employees:window.renderFlowStudio,automations:window.renderAutomationStudio,extensions:window.renderExtensionStudio}[tab];
   renderer(body,api,category);body.scrollTop=0;
 }
 async function open(t='employees',category=''){
   try{await ready;view(t,category);if(!dialog.open)dialog.showModal()}
   catch(e){toast(e.message)}
 }
 dialog.querySelector('.ws-x').onclick=()=>dialog.close();
 dialog.querySelectorAll('[data-tab]').forEach(b=>b.onclick=()=>view(b.dataset.tab));
 async function mountPage(key,container,category){
   await ready;if(!container.isConnected)return;
   if(key==='assistant'&&workflowEnabled())window.renderFlowStudio(container,api);
   else if(key==='automations')window.renderAutomationStudio(container,api);
   else window.renderExtensionStudio(container,api,key==='assistant'?'DLC':category);
 }
 window.QyStudio={ready,workflowEnabled,workflowUnavailable,workflowBlockReason,authorDraft,toggleExpert,chooseExpert:(question,previous)=>QyExperts.choose(question,state.enabledExtensions,previous),open,mountPage,run,runCapability,
   plan(d){const blocked=d.employeeId&&d.employeeId!==scheduleAssistant.id&&workflowBlockReason(d.employeeId);if(blocked)return toast(blocked);api.automationDraft=d;if(dialog.open)dialog.close();return window.QyApp.openPlans()},
   workflowHandles:()=>!workflowEnabled()?[]:state.employees.filter(e=>!workflowPackageDisabled(e.id)&&QyFlowVersions.isLive(e)).map(e=>{
     const flow=QyFlowVersions.current(e),start=flow.graph?.nodes?.find(n=>n.data.type==='start'),end=flow.graph?.nodes?.find(n=>n.data.type==='end'||n.data.type==='answer');
     const inputs=(start?.data.variables||[]).map(field=>({variable:field.variable,label:field.label||field.variable,type:field.type||'paragraph',required:field.required!==false}));
     const outputs=end?.data.type==='end'?(end.data.outputs||[]).map(field=>({variable:field.variable,type:'string'})):[{variable:'text',type:'string'}];
     return {id:flow.id,name:flow.name,description:flow.description||'',mode:flow.flowMode==='chat'?'chatflow':'workflow',inputs,outputs};
   }),
   workspaceSummary:()=>[
     {page:'extensions',title:'已安装扩展',text:'已启用扩展：'+[QyFoundation.id,...state.enabledExtensions].map(id=>window.studioExtensionCatalog[id]?.name).filter(Boolean).join('、')},
     {page:'extensions',title:'已发布工作流',text:window.QyStudio.workflowHandles().map(flow=>[flow.id,flow.mode,flow.name,'输入:'+(flow.inputs.map(field=>field.variable+':'+field.type).join(',')||'text'),'输出:'+flow.outputs.map(field=>field.variable).join(',')].join(' ')).join('\n')||'无'},
     ...state.automations.map(a=>({page:'automations',title:a.name,text:'定时任务 '+a.name+'，'+(planHeld(a)?'工作流 DLC 停用':a.enabled?'已启用':'已暂停')+'，最近运行状态 '+(a.runs?.[0]?.status||'未运行')}))
   ],
   taskInputFields(id){
     if(workflowBlockReason(id))return [];
     const flow=QyFlowVersions.current(state.employees.find(p=>p.id===id));
     if(flow?.flowMode!=='task')return [];
     const fields=flow.graph?.nodes?.find(n=>n.data.type==='start')?.data.variables||[];
     // Single text inputs are already supplied by the conversation composer.
     return fields.length===1&&['text','string','text-input','paragraph'].includes(fields[0].type)?[]:fields;
   },
   listEmployees:()=>window.QyStudio.workflowHandles().map(({id,name,description,mode,inputs,outputs})=>({id,name,description,mode,inputs,outputs})),
   workflowCandidates:input=>workflowEnabled()?QyFlowRouting.candidates(input,assistantReleases):null,
   listCapabilities:()=>state.enabledExtensions.filter(k=>window.studioExtensionCatalog[k]&&!window.studioExtensionCatalog[k].gateway).map(id=>{
     const item=window.studioExtensionCatalog[id];
     return {id,name:item.name,type:item.type,description:item.summary||item.description};
   }),
   listPinned:()=>state.extensionPins.filter(k=>state.enabledExtensions.includes(k)&&window.studioExtensionCatalog[k]&&!window.studioExtensionCatalog[k].gateway).map(id=>({id,...window.studioExtensionCatalog[id]})),
   installed:id=>id===QyFoundation.id||id===QyCodingWorkflow.id||state.installedExtensions.includes(id),
   enabled:id=>id===QyFoundation.id||id===QyCodingWorkflow.id||state.enabledExtensions.includes(id),
   listMCP:()=>Object.entries(window.studioExtensionCatalog).filter(([id,i])=>i.type==='MCP'&&state.enabledExtensions.includes(id)).map(([id,i])=>({...i,id})),
   mcpAvailable:url=>{
     const services=Object.entries(window.studioExtensionCatalog).filter(([,item])=>{
       if(item.type!=='MCP')return false;
       try{return new URL(item.endpoint).href===url}catch{return false}
     });
     return !services.length||services.some(([id])=>state.enabledExtensions.includes(id));
   },
   busy:()=>running.size>0||ticking,holdSchedules(value){schedulesHeld=value;},async flush(){await workflowChange;await packageChange;await lastWrite;}
 };
 window.addEventListener('qy:clock',tick);
 window.addEventListener('online',()=>{
   for(const plan of state.automations)for(const run of plan.runs||[]){
     if(run.status==='interrupted'&&run.resumable&&run.origin==='schedule'&&!planHeld(plan,run))autoResume.add(run.id);
   }
   void tick();
 });
 setInterval(tick,20000);
})();
