(() => {
  'use strict';
  const nativeTypes=new Set(['start','llm','answer','end','if-else','human-input','human-input-v2','template-transform','tool','iteration','loop','loop-end','trigger-schedule','knowledge-retrieval','question-classifier','parameter-extractor','variable-aggregator','assigner','list-operator','document-extractor','code','http-request','agent']);
  const reserved=new Set(['__proto__','constructor','prototype']);
  const modeOf=p=>p.flowMode||(p.appMode==='chatflow'?'chat':'task');
  function snapshot(p){
    const value={id:p.id,name:p.name,description:p.description||'',flowMode:modeOf(p)};
    for(const key of ['graph','steps','variables','conversationVariables','environmentVariables','variableTypes','features']){
      if(p[key]!==undefined)value[key]=structuredClone(p[key]);
    }
    return value;
  }
  function prepare(p){
    for(const draft of [p,...(p.releases||[]).map(release=>release.snapshot)]){
      if(variableScopes.some(scope=>Array.isArray(draft?.[scope])))normalizeWorkflowVariables(draft,{ignoreInvalidRows:true});
    }
    if(p.flowMode||p.appMode||p.releases)return;
    // Existing callers keep using their last graph while the migrated draft is edited.
    const initial={id:crypto.randomUUID(),number:1,at:null,name:'原有版本',snapshot:snapshot(p)};
    p.releases=[initial];p.activeReleaseId=initial.id;
  }
  function isLive(p){return !!p&&(p.releases?.some(r=>r.id===p.activeReleaseId)||(!p.flowMode&&!p.appMode&&!p.releases));}
  function current(p){
    if(!p)return null;
    const selected=p.releases?.find(r=>r.id===p.activeReleaseId);
    if(selected)return structuredClone(selected.snapshot);
    return !p.flowMode&&!p.appMode&&!p.releases?snapshot(p):null;
  }
  function entries(p){return (p.releases||[]).map(({id,number,at,name})=>({id,number,at,name})).reverse();}

  function graphShape(g){
    if(!g||!Array.isArray(g.nodes)||!Array.isArray(g.edges)||!g.nodes.length)throw Error('画板需要节点与连线列表。');
    if(g.nodes.length>400||g.edges.length>2000)throw Error('单张画板最多支持 400 个节点和 2000 条连线。');
    const ids=new Set();
    for(const n of g.nodes){
      if(typeof n?.id!=='string'||!n.id||reserved.has(n.id)||ids.has(n.id)||typeof n.data?.type!=='string')throw Error('存在重复编号或缺少类型的节点。');
      ids.add(n.id);
    }
    for(const e of g.edges)if(!ids.has(e?.source)||!ids.has(e?.target))throw Error('有连线指向已移除的节点。');
  }
  function renameReference(graph,owner,from,to){
    return renameReferences(graph,owner,new Map([[from,to]]));
  }
  function renameReferences(graph,owner,names,parentData){
    if(!graph||!owner||!names.size)return graph;
    const templateReference=/\{\{#([^.#{}]+)\.([^.#{}]+)((?:\.[^.#{}]+)*)#\}\}/g;
    const ignored=new Set(['graph','code','title','description']);
    function walk(value,key){
      if(typeof value==='string')return value.replace(templateReference,(token,node,field,path)=>
        node===owner&&names.get(field)?'{{#'+owner+'.'+names.get(field)+path+'#}}':token);
      if(Array.isArray(value)){
        if(/selector$/i.test(key)&&value[0]===owner&&names.get(value[1]))value[1]=names.get(value[1]);
        else for(let i=0;i<value.length;i++)value[i]=walk(value[i],/selectors$/i.test(key)?'selector':'');
      }else if(value&&typeof value==='object'){
        for(const [k,v] of Object.entries(value))if(!ignored.has(k))value[k]=walk(v,k);
      }
      return value;
    }
    function apply(target){
      if(!Array.isArray(target?.nodes))return;
      for(const node of target.nodes){
        const data=node?.data;if(!data)continue;
        const child=data.graph;
        const localOwner=Array.isArray(child?.nodes)&&child.nodes.some(n=>n?.id===owner)&&owner!=='conversation'&&owner!=='env';
        const localConversation=owner==='conversation'&&data.type==='loop';
        for(const [key,value] of Object.entries(data)){
          if(ignored.has(key))continue;
          if((localOwner||localConversation)&&['output_selector','break_conditions'].includes(key))continue;
          data[key]=walk(value,key);
        }
        if(child&&!localOwner&&!localConversation)apply(child);
      }
    }
    if(parentData){
      if(parentData.output_selector)walk(parentData.output_selector,'output_selector');
      if(parentData.break_conditions)walk(parentData.break_conditions,'break_conditions');
    }
    apply(graph);return graph;
  }
  function fieldNames(data){
    const names=new Set(['text']);
    if(data.type==='start')for(const field of data.variables||[])if(field.variable)names.add(field.variable);
    if(data.type==='end')for(const field of data.outputs||[])if(field.variable)names.add(field.variable);
    if(data.type==='human-input'||data.type==='human-input-v2')for(const field of data.fields||[])if(field.variable)names.add(field.variable);
    if(data.type==='llm'&&data.structured_output_enabled)names.add('structured_output');
    if(data.type==='question-classifier'){names.add('class_name');names.add('class_id');}
    if(data.type==='parameter-extractor'){names.add('result');for(const field of data.parameters||[])if(field.name)names.add(field.name);}
    if(data.type==='code')for(const field of data.outputs||[])if(field.name)names.add(field.name);
    if(data.type==='http-request'){names.add('body');names.add('status_code');names.add('headers');}
    if(data.type==='document-extractor'||data.type==='knowledge-retrieval')names.add('documents');
    if(data.type==='list-operator'){names.add('result');names.add('first');names.add('last');names.add('count');}
    if(data.type==='variable-aggregator'||data.type==='assigner')names.add('result');
    if(data.type==='iteration'||data.type==='loop')names.add('output');
    if(data.type==='loop'){
      names.add('rounds');names.add('reason');
      for(const variable of data.loop_variables||[])if(variable.variable)names.add(variable.variable);
    }
    return names;
  }
  function fieldRefs(data){
    const refs=[];
    function walk(value,key){
      if(typeof value==='string'){for(const match of value.matchAll(/\{\{#([^.#{}]+)\.([^.#{}]+)(?:\.[^{}#]+)?#\}\}/g))refs.push([match[1],match[2]]);}
      else if(Array.isArray(value)){
        if(/selector$/i.test(key||'')&&value.length>=2)refs.push([String(value[0]),String(value[1])]);
        else value.forEach(item=>walk(item,''));
      }else if(value&&typeof value==='object'){
        for(const [k,v] of Object.entries(value))if(!['graph','code'].includes(k))walk(v,k);
      }
    }
    walk(data,'');return refs;
  }
  function dependencies(data){
    const refs=new Set();
    function walk(value,key){
      if(typeof value==='string'){
        for(const m of value.matchAll(/\{\{#([^.#{}]+)\.[^{}]+?#\}\}/g))refs.add(m[1]);
      }else if(Array.isArray(value)){
        if(/selector$/i.test(key)&&typeof value[0]==='string')refs.add(value[0]);
        else value.forEach(v=>walk(v,''));
      }else if(value&&typeof value==='object'){
        for(const [k,v] of Object.entries(value))if(!['graph','subgraph','code','title','description'].includes(k))walk(v,k);
      }
    }
    walk(data,'');
    return [...refs].filter(id=>!['sys','env','conversation','__incoming__','iteration','loop'].includes(id));
  }
  function issues(p,state={},local=null){
    const g=p.graph,problems=[];
    const add=(nodeId,message)=>problems.push({nodeId,message});
    try{graphShape(g);}catch(e){return [{nodeId:null,message:e.message}];}
    if(!local&&p.features?.assistantRouting&&!window.QyFlowRouting?.compatible(p))add(null,'助理选用适用于只处理文本的对话流。请调整节点，或在设置中关闭助理选用。');
    const nodes=new Map(g.nodes.map(n=>[n.id,n]));
    const next=new Map(),prev=new Map();
    for(const n of g.nodes){next.set(n.id,[]);prev.set(n.id,[]);}
    for(const edge of g.edges){next.get(edge.source).push(edge.target);prev.get(edge.target).push(edge.source);}
    const startTypes=local?['start',local.kind+'-start']:['start','trigger-schedule'];
    const roots=g.nodes.filter(n=>startTypes.includes(n.data.type));
    if(roots.length!==1)add(roots[0]?.id,'选择一个开始节点。');
    function visit(ids,links){
      const seen=new Set(),work=[...ids];
      while(work.length){const id=work.pop();if(!seen.has(id)){seen.add(id);work.push(...links.get(id));}}
      return seen;
    }
    const reachable=visit(roots.map(n=>n.id),next);
    const requiredOutput=modeOf(p)==='chat'?'answer':'end';
    if(!local&&!g.nodes.some(n=>n.data.type===requiredOutput&&reachable.has(n.id)))add(null,requiredOutput==='answer'?'请连接一个直接回复节点。':'请连接一个输出节点。');
    const pending=new Map(g.nodes.map(n=>[n.id,prev.get(n.id).length]));
    const queue=g.nodes.filter(n=>pending.get(n.id)===0).map(n=>n.id);
    for(let i=0;i<queue.length;i++)for(const target of next.get(queue[i])){
      pending.set(target,pending.get(target)-1);if(!pending.get(target))queue.push(target);
    }
    if(queue.length!==nodes.size)add(g.nodes.find(n=>pending.get(n.id)>0)?.id,'普通连线不能形成循环，请使用循环节点。');
    for(const {id,data} of g.nodes){
      if(data.type==='agent')for(const toolId of data.tool_ids||[]){
        if(!state.enabledExtensions?.includes(toolId))add(id,'该智能体使用的工具未启用：'+toolId);
      }
      if(!reachable.has(id))add(id,'此节点未接入执行路径。');
      const branches=[];
      if(data.type==='if-else')branches.push(...(data.cases||[]).map(c=>[c.case_id||'true','条件'] ),['false','否则']);
      if(data.type==='question-classifier')branches.push(...(data.classes||[]).map(c=>[c.id,c.name]));
      if(data.type==='human-input'&&data.actions?.length>1)branches.push(...data.actions.map(a=>[a.id,a.title]));
      if(data.error_strategy==='fail-branch')branches.push(['fail-branch','失败']);
      const connected=new Set(g.edges.filter(e=>e.source===id).map(e=>e.sourceHandle||'source'));
      for(const [port,label] of branches)if(!connected.has(port))add(id,'请连接「'+(label||port)+'」出口。');
      if(connected.has('fail-branch')&&data.error_strategy!=='fail-branch')add(id,'请移除旧失败连线或启用失败分支。');
      if(data.pending)add(id,'此节点来自 Dify，当前运行器尚未实现：'+data.type);
      else if(!startTypes.includes(data.type)&&!nativeTypes.has(data.type)&&!window.QyFlowNodes?.has?.(data.type))add(id,'当前运行器不支持此节点类型：'+data.type);
      const seen=new Set();
      for(const [owner,field] of fieldRefs(data)){
        const mark=owner+'.'+field;if(seen.has(mark))continue;seen.add(mark);
        if(owner==='conversation'){if(!Object.hasOwn(p.conversationVariables||{},field))add(id,'引用了不存在的会话变量：'+field);}
        else if(owner==='env'){if(!Object.hasOwn(p.environmentVariables||{},field))add(id,'引用了不存在的流程常量：'+field);}
        else if(nodes.has(owner)&&!fieldNames(nodes.get(owner).data).has(field))add(id,'引用了不存在的字段：'+(nodes.get(owner).data.title||owner)+' / '+field);
      }
      for(const message of window.QyFlowNodes?.validate?.(data)||[])add(id,message);
      if(data.type==='tool'&&(!data.provider_id||!state.enabledExtensions?.includes(data.provider_id)))add(id,'请选择已启用的工具。');
      if(data.expert_id!==undefined&&(data.type==='llm'||data.expert_id)&&!state.enabledExtensions?.includes(data.expert_id))add(id,'请启用此节点绑定的专家。');
      if(data.type==='trigger-schedule'){
        if(modeOf(p)!=='task')add(id,'定时入口用于任务流。');
        if(!['daily','weekdays','weekly'].includes(data.frequency)||!/^([01]\d|2[0-3]):[0-5]\d$/.test(data.time||''))add(id,'请设置有效的执行频率和本机时间。');
        if(data.frequency==='weekly'&&(!Number.isInteger(Number(data.weekday))||Number(data.weekday)<0||Number(data.weekday)>6))add(id,'请选择每周执行的日期。');
      }
      if((data.type==='end'&&next.get(id).length)||(roots.some(n=>n.id===id)&&prev.get(id).length))add(id,'开始或输出节点的连线方向不正确。');
      const upstream=visit(prev.get(id),prev);
      const scope=new Set([...(local?.sources||[]),...upstream]);
      const check=(refs,allowed)=>{for(const source of refs)if(!allowed.has(source))add(id,'变量来源不可用：'+(nodes.get(source)?.data.title||source))};
      if(data.type==='iteration'||data.type==='loop'){
        const {graph,output_selector,break_conditions,...entry}=data;
        check(dependencies(entry),scope);
        if(local?.depth>=12){add(id,'子画板嵌套超过 12 层。');continue;}
        const childScope=new Set([...scope,id]);
        for(const problem of issues({...p,graph},state,{kind:data.type,sources:childScope,depth:(local?.depth||0)+1})){
          add(id,(data.title||'子画板')+' / '+problem.message);
        }
        const finished=new Set([...childScope,...(Array.isArray(graph?.nodes)?graph.nodes.map(n=>n?.id):[])]);
        check(dependencies({output_selector,break_conditions}),finished);
      }else check(dependencies(data),scope);
    }
    return problems;
  }
  function publish(p,state){
    const errors=issues(p,state);
    if(errors.length)throw Error(errors[0].message);
    prepare(p);
    p.releases||=[];
    const number=(p.releases.at(-1)?.number||0)+1;
    const entry={id:crypto.randomUUID(),number,name:'版本 '+number,at:new Date().toISOString(),snapshot:snapshot(p)};
    p.releases.push(entry);p.activeReleaseId=entry.id;return entry;
  }
  function release(p,id){
    const selected=p.releases?.find(r=>r.id===id);
    if(!selected)throw Error('该版本不存在。');
    return selected;
  }
  function activate(p,id){p.activeReleaseId=release(p,id).id;}
  function restore(p,id){
    const value=structuredClone(release(p,id).snapshot);
    for(const key of ['steps','graph','variables','environmentVariables','conversationVariables','variableTypes','features'])delete p[key];
    Object.assign(p,value);
  }
  function exportDraft(p){
    const item=exportSnapshot(p);
    delete item.steps;delete item.id;
    return JSON.stringify({format:'qiyao.workflow',version:1,workflow:item},null,2);
  }
  function parseYaml(text){
    const yaml=window.jsyaml;
    if(!yaml)throw Error('Dify 文件解析组件未加载。');
    let value;
    try{value=yaml.load(text,{schema:yaml.CORE_SCHEMA,maxAliases:0});}
    catch(err){throw Error('Dify YAML 格式无效'+(err.mark?'（第 '+(err.mark.line+1)+' 行）':'')+'。');}
    return value;
  }
  function validateWorkflowData(value){
    const pending=[value];
    while(pending.length){
      const item=pending.pop();
      if(typeof item==='number'&&!Number.isFinite(item))throw Error('工作流数值无效。');
      if(!item||typeof item!=='object')continue;
      for(const [key,child] of Object.entries(item)){
        if(reserved.has(key))throw Error('工作流字段无效。');
        pending.push(child);
      }
    }
  }
  const variableScopes=['environmentVariables','conversationVariables'];
  const arrayTypes=new Set(['array[string]','array[number]','array[boolean]','array[object]']);
  function normalizeWorkflowVariables(draft,{ignoreInvalidRows=false}={}){
    const variableTypes={};
    for(const scope of variableScopes){
      const source=draft[scope];
      const types=Object.assign(Object.create(null),draft.variableTypes?.[scope]);
      if(Array.isArray(source)){
        const values=Object.create(null);
        for(const row of source){
          const name=row?.name;
          if(typeof name!=='string'||!name||/[.#{}\s]/u.test(name)||reserved.has(name)||Object.hasOwn(values,name)){
            if(!ignoreInvalidRows)throw Error('工作流变量名缺失、无效或重复。');
            continue;
          }
          if(row.value_type==='secret'||arrayTypes.has(row.value_type))types[name]=row.value_type;
          values[name]=row.value??null;
        }
        draft[scope]=values;
      }
      if(!draft[scope]||typeof draft[scope]!=='object')continue;
      for(const [name,type] of Object.entries(types)){
        if(reserved.has(name)||!Object.hasOwn(draft[scope],name))continue;
        if(type==='secret')draft[scope][name]='';
        else if(!arrayTypes.has(type)||!Array.isArray(draft[scope][name]))continue;
        (variableTypes[scope]||=Object.create(null))[name]=type;
      }
    }
    if(Object.keys(variableTypes).length)draft.variableTypes=variableTypes;
    else delete draft.variableTypes;
  }
  function exportSnapshot(p){
    const item=snapshot(p);
    normalizeWorkflowVariables(item);
    const clean=JSON.parse(JSON.stringify(item,(key,value)=>{
      if(/^(?:api[_-]?key|password|access[_-]?token|refresh[_-]?token|client[_-]?secret|authorization)$/i.test(key))return undefined;
      if(value&&typeof value==='object'&&value.value_type==='secret')return {...value,value:''};
      return value;
    }));
    for(const scope of variableScopes)for(const [name,type] of Object.entries(item.variableTypes?.[scope]||{})){
      if(type==='secret'){
        clean[scope][name]='';
        clean.variableTypes[scope][name]=type;
      }
    }
    return clean;
  }
  function difyVariableRows(item,scope,prefix){
    const scalarType=value=>value===null||Array.isArray(value)?null:typeof value;
    return Object.entries(item[scope]||{}).map(([name,value])=>{
      const declared=item.variableTypes?.[scope]?.[name];
      const incompatible='Dify 不支持变量「'+name+'」的当前值类型。';
      let value_type=declared==='secret'?'secret':scalarType(value);
      if(Array.isArray(value)){
        const elementType=scalarType(value.length?value[0]:'');
        if(!elementType||!value.every(element=>scalarType(element)===elementType))throw Error(incompatible);
        value_type=!value.length&&arrayTypes.has(declared)?declared:'array['+elementType+']';
      }else if(typeof value==='number')value_type=Number.isInteger(value)?'integer':'float';
      if(!value_type)throw Error(incompatible);
      return {id:crypto.randomUUID(),name,description:'',selector:[prefix,name],value_type,value};
    });
  }
  function finishImport(p){
    graphShape(p?.graph);
    if(!['chat','task'].includes(p.flowMode)||typeof p.name!=='string'||!p.name.trim())throw Error('工作流名称或类型无效。');
    for(const n of p.graph.nodes)if(!Number.isFinite(n.position?.x)||!Number.isFinite(n.position?.y))n.position={x:32,y:64};
    const value=snapshot(p);delete value.steps;
    normalizeWorkflowVariables(value);
    value.id=crypto.randomUUID();value.releases=[];return value;
  }
  function fromDify(file){
    const graph=file?.workflow?.graph;
    if(file?.kind!=='app'||!graph)throw Error('请选择 Dify 应用文件。');
    const mode=file.app?.mode;
    const nodes=(graph.nodes||[]).map(node=>{
      const data={...(node.data||{})};
      if(!data.type&&node.type&&node.type!=='custom')data.type=node.type;
      delete data.selected;
      if(data.type==='variable-assigner')data.type='assigner';
      if(data.type&&!nativeTypes.has(data.type))data.pending=true;
      return {id:String(node.id),position:node.position||{x:32,y:64},data};
    });
    const edges=(graph.edges||[]).map(edge=>({id:String(edge.id||crypto.randomUUID()),source:String(edge.source),target:String(edge.target),sourceHandle:edge.sourceHandle||'source',targetHandle:edge.targetHandle||'target'}));
    return finishImport({name:file.app?.name||'导入的工作流',description:file.app?.description||'',flowMode:mode==='advanced-chat'||mode==='chat'?'chat':'task',graph:{nodes,edges,viewport:graph.viewport},conversationVariables:file.workflow.conversation_variables||[],environmentVariables:file.workflow.environment_variables||[],features:file.workflow.features||{}});
  }
  function exportDify(p){
    const item=exportSnapshot(p);
    const types=new Map(item.graph.nodes.map(node=>[node.id,node.data.type]));
    const file={
      app:{name:item.name,description:item.description||'',mode:item.flowMode==='chat'?'advanced-chat':'workflow',icon:'🤖',icon_background:'#FFEAD5',use_icon_as_answer_icon:false},
      kind:'app',version:'0.1.5',dependencies:[],
      workflow:{
        conversation_variables:difyVariableRows(item,'conversationVariables','conversation'),
        environment_variables:difyVariableRows(item,'environmentVariables','env'),
        features:item.features||{},
        graph:{
          nodes:item.graph.nodes.map(node=>({id:node.id,type:'custom',position:node.position||{x:0,y:0},width:244,height:80,data:{...node.data,selected:false}})),
          edges:item.graph.edges.map(edge=>({id:edge.id||crypto.randomUUID(),type:'custom',source:edge.source,target:edge.target,sourceHandle:edge.sourceHandle||'source',targetHandle:edge.targetHandle||'target',data:{sourceType:types.get(edge.source)||'',targetType:types.get(edge.target)||'',isInLoop:false}})),
          viewport:item.graph.viewport||{x:0,y:0,zoom:1}
        }
      }
    };
    if(!window.jsyaml)throw Error('Dify 文件解析组件未加载。');
    return window.jsyaml.dump(file,{noRefs:true});
  }
  function importDraft(text){
    if(typeof text!=='string'||text.length>2000000)throw Error('工作流文件过大。');
    const trimmed=text.trim();
    let file,json=false;
    if(trimmed.startsWith('{')){
      try{file=JSON.parse(trimmed);json=true;}catch{}
    }
    if(!json)file=parseYaml(text);
    validateWorkflowData(file);
    if(json&&file?.format==='qiyao.workflow'&&file.version===1)return finishImport(file.workflow);
    if(file?.kind==='app')return fromDify(file);
    throw Error('请选择七曜工作流 JSON（格式版本 1）或 Dify 应用文件。');
  }
  function syncSchedules(state){
    for(const p of state.employees){
      const release=p.releases?.find(r=>r.id===p.activeReleaseId);
      if(!release||p.scheduledReleaseId===release.id)continue;
      const trigger=release.snapshot.graph?.nodes.find(n=>n.data.type==='trigger-schedule');
      let plan=state.automations.find(item=>item.workflowTriggerFor===p.id);
      if(!trigger&&!plan)continue;
      if(trigger){
        if(!plan){
          plan={id:'workflow-timer-'+p.id,workflowTriggerFor:p.id,runs:[],enabled:true};
          state.automations.push(plan);
        }
        Object.assign(plan,{employeeId:p.id,name:release.snapshot.name,trigger:trigger.data.frequency,time:trigger.data.time,
          weekday:Number(trigger.data.weekday??1),input:trigger.data.input||release.snapshot.name,source:'manual',armedAt:Date.now(),entryId:trigger.id});
        if(plan.triggerRemoved){plan.enabled=true;delete plan.triggerRemoved;}
      }else{plan.enabled=false;plan.triggerRemoved=true;}
      p.scheduledReleaseId=release.id;
    }
  }
  window.QyFlowVersions=Object.freeze({syncSchedules,prepare,current,isLive,issues,entries,publish,activate,restore,exportDraft,exportDify,importDraft,renameReference,renameReferences});
})();
