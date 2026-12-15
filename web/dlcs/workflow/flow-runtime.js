// Runs the same graph snapshot for canvas previews, chats and scheduled tasks.
(() => {
  'use strict';
  const own=(object,key)=>object!=null&&Object.hasOwn(object,key);
  const dict=source=>Object.assign(Object.create(null),source);
  const forbidden=new Set(['__proto__','constructor','prototype']);
  const limit=250000;
  function bounded(value){
    if(value.length>limit)throw Error('节点输出过长，请缩短输入或拆分任务。');
    return value;
  }
  function asText(value){
    if(value==null)return '';
    return bounded(typeof value==='string'?value:typeof value==='object'?JSON.stringify(value):String(value));
  }
  function getAt(value,path){
    for(const field of path){
      if(forbidden.has(field)||!own(value,field))return undefined;
      value=value[field];
    }
    return value;
  }
  function substitute(pattern,lookup){
    const refs=/\{\{#([\p{L}\p{N}_-]+(?:\.[\p{L}\p{N}_-]+)+)#\}\}|\{\{([\p{L}\p{N}_]{1,64})\}\}/gu;
    let size=pattern.length;
    return pattern.replace(refs,(token,path,key)=>{
      const value=lookup(path?.split('.'),key);
      if(value===undefined)throw Error('变量「'+token+'」还没有值，请检查上游节点和执行路线。');
      const text=asText(value);
      size+=text.length-token.length;
      if(size>limit)throw Error('模板输出过长，请缩短材料。');
      return text;
    });
  }
  function compare(condition,resolve){
    const left=resolve(condition.variable_selector),right=condition.value_selector?resolve(condition.value_selector):condition.value;
    const empty=left==null||left===''||(Array.isArray(left)&&!left.length);
    const op=condition.comparison_operator||'contains';
    if(op==='empty'||op==='is empty'||op==='null')return op==='null'?left==null:empty;
    if(op==='not empty'||op==='not null')return op==='not null'?left!=null:!empty;
    if(left===undefined)throw Error('条件引用的变量不存在。');
    if(op==='contains'||op==='not contains'){
      const hit=Array.isArray(left)?left.includes(right):asText(left).includes(asText(right));
      return op==='contains'?hit:!hit;
    }
    if(op==='start with'||op==='starts with')return asText(left).startsWith(asText(right));
    if(op==='end with'||op==='ends with')return asText(left).endsWith(asText(right));
    if(['>','<','≥','≤','>=','<='].includes(op)){
      const a=Number(left),b=Number(right);
      if(left===''||right===''||!Number.isFinite(a)||!Number.isFinite(b))throw Error('数值比较需要有效数字。');
      return op==='>'?a>b:op==='<'?a<b:op==='≥'||op==='>='?a>=b:a<=b;
    }
    const equal=left===right||(typeof left==='number'&&typeof right==='string'&&right.trim()!==''&&left===Number(right));
    if(['is','equals','=','=='].includes(op))return equal;
    if(['is not','not equals','!=','≠'].includes(op))return !equal;
    throw Error('无法识别条件运算符「'+op+'」。');
  }
  function matches(conditions,logic,resolve){
    if(!conditions?.length)return false;
    return logic==='or'?conditions.some(c=>compare(c,resolve)):conditions.every(c=>compare(c,resolve));
  }
  function inputFields(schema,provided,fallback){
    const fields=dict();
    for(const def of schema||[]){
      const key=def.variable||def.name;
      if(!key||forbidden.has(key))throw Error('输入字段缺少有效名称。');
      const title=def.label||key;
      let value=own(provided,key)?provided[key]:def.default_value??def.default;
      if(value===undefined&&(key==='user_input'||key==='query'||schema.length===1&&['paragraph','text-input','text','string'].includes(def.type)))value=fallback;
      if(value==null||value===''){
        if(def.required)throw Error('请填写「'+title+'」。');
        fields[key]=value??null;continue;
      }
      if(def.type==='number'){
        value=Number(value);
        if(!Number.isFinite(value))throw Error(title+' 需要数字。');
      }else if(['boolean','checkbox'].includes(def.type)){
        if(value==='true'||value==='false')value=value==='true';
        if(typeof value!=='boolean')throw Error(title+' 需要布尔值。');
      }else if(['object','json','array','files','file-list','file','file_list'].includes(def.type)){
        if(typeof value==='string'){
          try{value=JSON.parse(value)}catch{throw Error(title+' 的数据格式不正确。');}
        }
        const list=['array','files','file-list','file_list'].includes(def.type);
        if(!value||typeof value!=='object'||list!==Array.isArray(value))throw Error(title+' 的数据类型不正确。');
      }else {
        value=String(value);
        if(def.max_length&&value.length>def.max_length)throw Error(title+' 超过长度上限。');
        if(def.type==='select'&&!def.options?.includes(value))throw Error('请选择「'+title+'」的有效选项。');
      }
      fields[key]=value;
    }
    return fields;
  }
  function startFields(data,inputs,raw){
    return {query:raw,...inputs,...inputFields(data.variables,inputs,raw)};
  }
  function compile(graph,startId,single){
    if(!Array.isArray(graph?.nodes)||!graph.nodes.length||graph.nodes.length>400||!Array.isArray(graph.edges)||graph.edges.length>2000)throw Error('流程图为空或已超出规模限制。');
    const byId=new Map(),from=new Map(),to=new Map();
    for(const n of graph.nodes){
      if(typeof n.id!=='string'||!n.id||forbidden.has(n.id)||byId.has(n.id)||!n.data?.type)throw Error('节点编号或类型无效。');
      byId.set(n.id,n);from.set(n.id,[]);to.set(n.id,[]);
    }
    for(const e of graph.edges){
      if(!from.has(e.source)||!to.has(e.target))throw Error('连线引用了不存在的节点。');
      from.get(e.source).push(e);to.get(e.target).push(e);
    }
    if(!byId.has(startId))throw Error('找不到运行入口。');
    const reachable=new Set(),todo=[startId];
    while(todo.length){
      const id=todo.pop();
      if(reachable.has(id))continue;
      reachable.add(id);
      if(!single)for(const e of from.get(id))todo.push(e.target);
    }
    const order=[],pending=new Map(),ready=[];
    for(const id of reachable){
      const count=single?0:to.get(id).filter(e=>reachable.has(e.source)).length;
      pending.set(id,count);if(!count)ready.push(id);
    }
    for(let i=0;i<ready.length;i++){
      const id=ready[i];order.push(id);
      if(!single)for(const e of from.get(id)){
        const count=pending.get(e.target)-1;pending.set(e.target,count);
        if(!count)ready.push(e.target);
      }
    }
    if(order.length!==reachable.size)throw Error('画板中存在回路，请使用循环节点表达重复执行。');
    return {order,byId,from,to,reachable};
  }
  function checkStructure(value,schema,path){
    const actual=value===null?'null':Array.isArray(value)?'array':typeof value;
    const types=Array.isArray(schema.type)?schema.type:[schema.type];
    if(schema.type&&!types.includes(actual)&&!(types.includes('integer')&&Number.isInteger(value)))throw Error(path+' 的类型与 Schema 不一致。');
    if(schema.enum&&!schema.enum.some(candidate=>JSON.stringify(candidate)===JSON.stringify(value)))throw Error(path+' 的值不在选项中。');
    if(actual==='object'){
      for(const key of schema.required||[])if(!own(value,key))throw Error(path+' 缺少字段「'+key+'」。');
      for(const [key,v] of Object.entries(value)){
        if(own(schema.properties,key))checkStructure(v,schema.properties[key],path+'.'+key);
        else if(schema.additionalProperties===false)throw Error(path+' 包含未声明字段「'+key+'」。');
      }
    }
    if(actual==='array'&&schema.items)value.forEach((v,i)=>checkStructure(v,schema.items,path+'['+i+']'));
  }
  async function askModel(messages,ctx){
    const {signal,data}=ctx;
    const config=await window.qy.call('config.get');
    signal?.throwIfAborted();
    const target=ctx.context.modelTarget;
    const active=config.ai||{};
    const choice=data.model?.name,providerId=data.model?.provider_id;
    const official=!choice&&!providerId&&(target?.officialModel?
      {officialModel:target.officialModel,idempotencyKey:crypto.randomUUID()}:
      !target&&window.QyApp?.globalModelArgs?.());
    let connection=active,scopedProvider=providerId;
    if(providerId){
      const provider=config.modelProviders?.find(p=>p.id===providerId&&p.models?.some(m=>m.id===choice));
      if(!provider)throw Error('节点选择的模型已不可用，请重新选择。');
      connection={...provider,model:choice};
    }else if(target&&!target.officialModel){
      const selected=config.modelProviders?.find(p=>p.id===target.id&&p.models?.some(m=>m.id===target.model));
      if(selected?.baseUrl===target.baseUrl){connection={...selected,model:target.model};scopedProvider=selected.id;}
      else if(target.baseUrl!==active.baseUrl||target.model!==active.model||target.id&&target.id!==active.id)
        throw Error('模型配置已变化，请重新试跑。');
    }
    if(!official&&choice&&!providerId&&choice!==connection.model)throw Error('请从已配置的模型中重新选择。');
    if(!official&&(!connection.baseUrl||!connection.model))throw Error('未配置模型。请先在设置中添加模型。');
    const requestId=crypto.randomUUID();
    function receive({detail}){
      if(detail?.requestId!==requestId||signal?.aborted||!detail.text)return;
      ctx.stream(detail.text);
    }
    function cancel(){window.qy.call('ai.cancel',{requestId}).catch(()=>{});}
    window.addEventListener?.('qy:ai-delta',receive);
    signal?.addEventListener('abort',cancel,{once:true});
    try{
      const settings=data.type==='llm'?data.model?.completion_params:undefined;
      const schema=data.type==='llm'&&data.structured_output_enabled?data.structured_output?.schema:undefined;
      if(data.structured_output_enabled&&schema?.type!=='object')throw Error('请配置对象类型的输出 Schema。');
      const wire=official||{expectedBaseUrl:connection.baseUrl,...(connection.id?{expectedProviderId:connection.id}:{}),expectedModel:connection.model,
        ...(scopedProvider?{workflowModel:{providerId:scopedProvider,modelId:connection.model}}:{})};
      let answer;
      try{
        answer=await window.qy.call('ai.chat',{requestId,stream:true,...wire,messages,
          ...(settings?{completionParams:settings}:{}),...(schema?{outputSchema:schema}:{})});
        if(official)window.QyOfficialModels?.settlementChanged();
      }catch(error){
        throw Object.assign(new Error(error?.message||String(error)),{retryableModel:true});
      }
      signal?.throwIfAborted();
      if(answer?.finish==='length')throw Object.assign(new Error('模型达到输出上限，节点回复未完成。'),{retryableModel:true});
      if(answer?.finish==='content_filter')throw Object.assign(new Error('模型服务停止了这次输出。'),{incompleteModel:true});
      if(typeof answer?.text!=='string'||!answer.text.trim())throw Error('模型返回了空正文。');
      return answer;
    }finally{
      window.removeEventListener?.('qy:ai-delta',receive);
      signal?.removeEventListener('abort',cancel);
    }
  }
  function transform(data,ctx,helpers){
    const {incoming,render}=ctx;
    if(data.method==='extract'){
      const lines=helpers.splitLines(incoming);
      return data.format==='first'?lines[0]||incoming:data.format==='compact'?lines.join('；')||incoming:lines.map(x=>'• '+x).join('\n')||incoming;
    }
    if(data.method==='each'){
      const rows=incoming.split(/\r?\n/).map(x=>x.trim()).filter(Boolean);
      let size=0;
      return rows.map((line,i)=>{
        const part=substitute(data.template||'{{序号}}. {{条目}}',(_,key)=>key==='序号'?i+1:key==='条目'?line:undefined);
        size+=part.length+1;if(size>limit)throw Error('逐项排版结果过长。');return part;
      }).join('\n');
    }
    if(data.method==='replace'){
      if(!data.find)throw Error('请填写要查找的文字。');
      const parts=incoming.split(data.find),value=data.replacement||'';
      if(incoming.length+(parts.length-1)*(value.length-data.find.length)>limit)throw Error('替换结果过长。');
      return parts.join(value);
    }
    if((data.variables?.length||/\{%|\{\{[^}]*\|/.test(data.template||''))&&window.QyFlowNodes?.renderTemplate)return window.QyFlowNodes.renderTemplate(data,ctx);
    return render(data.template??'{{上一步}}');
  }
  function delay(ms,signal){
    return new Promise((resolve,reject)=>{
      function abort(){clearTimeout(timer);reject(Error('运行已停止。'));}
      const timer=setTimeout(()=>{signal.removeEventListener('abort',abort);resolve();},ms);
      signal.addEventListener('abort',abort,{once:true});
      if(signal.aborted)abort();
    });
  }
  async function evaluateWithPolicy(data,ctx,helpers){
    const cfg=data.retry_config||{};
    const externalWrite=['agent','agent-v2','tool'].includes(data.type)||(data.type==='http-request'&&!['GET','HEAD'].includes(data.method));
    const retries=cfg.retry_enabled&&!externalWrite?Math.max(0,Math.min(5,Number(cfg.max_retries)||0)):0;
    for(let attempt=0;;attempt++){
      ctx.signal.throwIfAborted();
      try{return await evaluate(data,ctx,helpers);}
      catch(err){
        ctx.signal.throwIfAborted();
        if(err.foregroundRequired)throw err;
        if(attempt<retries){
          ctx.options.onEvent?.({nodeId:ctx.node.id,status:'retrying',attempt:attempt+1,error:err.message,path:ctx.options.path||[]});
          await delay(Math.min(30000,Math.max(0,Number(cfg.retry_interval)||0)),ctx.signal);
          continue;
        }
        const error={error_message:err.message||String(err),error_type:err.name||'Error'};
        if(data.error_strategy==='fail-branch')return {text:error.error_message,fields:error,handle:'fail-branch'};
        if(data.error_strategy==='default-value'){
          const fields=dict(error);
          for(const field of data.default_value||[]){
            if(!field.key||forbidden.has(field.key))throw Error('失败默认值的字段名无效。');
            fields[field.key]=field.value;
          }
          return {text:asText(fields.text??fields.result),fields};
        }
        throw err;
      }
    }
  }

  async function evaluate(data,ctx,helpers){
    const {incoming,node,options,raw,signal,resolve,render,context}=ctx;
    if(data.disabled)return {text:incoming};
    switch(data.type){
      case 'start':case 'iteration-start':case 'loop-start':case 'trigger-schedule':case 'trigger-plugin':case 'trigger-webhook':{
        return {text:raw,fields:startFields(data,ctx.inputs,raw)};
      }
      case 'llm':{
        let role='';
        if(data.expert_id!==undefined){
          const expert=window.QyExperts?.get(data.expert_id);
          if(!expert||!window.QyStudio?.enabled(data.expert_id))throw Error('所选专家未启用，请调整节点或在扩展中心启用专家。');
          role=await window.QyExperts.instruction(expert);
        }
        const prompts=data.prompt_template?.length?data.prompt_template:[{role:'user',text:'{{上一步}}'}];
        const messages=prompts.map(m=>({role:m.role,content:render(m.text||'')})).filter(m=>m.content.trim());
        if(!messages.some(m=>m.role==='user'))messages.push({role:'user',content:incoming});
        if(role)messages.unshift({role:'system',content:role});
        if(data.memory?.enabled!==false&&options.history?.length){
          const history=options.history.filter(m=>['user','assistant'].includes(m.role)&&typeof m.content==='string').slice(-Math.min(20,Math.max(1,Number(data.memory?.window?.size)||5))*2);
          const i=messages.findIndex(m=>m.role!=='system');messages.splice(i<0?messages.length:i,0,...history);
        }
        const answer=await ctx.model(messages);
        const fields={model:answer.model||'',...(answer.usage?{usage:answer.usage}:{})};
        if(data.structured_output_enabled){
          try{fields.structured_output=JSON.parse(answer.text);}catch{throw Error('当前模型没有按 Schema 返回 JSON。');}
          checkStructure(fields.structured_output,data.structured_output.schema,'输出');
        }
        return {text:answer.text,fields};
      }
      case 'tool':{
        const id=data.provider_id,enabled=context.enabledExtensions||context.state?.enabledExtensions;
        if(window.isRetiredExtension?.(id))throw Error('这一步使用的扩展已下架，请替换或移除该节点。');
        if(!helpers.supportsTool(id))throw Error('请在流程节点中选择一项可用能力。');
        if(Array.isArray(enabled)&&!enabled.includes(id))throw Error('「'+helpers.toolName(id)+'」未启用。');
        if(!window.runStudioCapability)throw Error('工作区没有提供此能力。');
        const outcome=await window.runStudioCapability(id,data.input_template?render(data.input_template):incoming,context);
        if(outcome?.ok!==true||typeof outcome.text!=='string')throw Error(outcome?.text||'能力执行失败。');
        return {text:outcome.text,fields:outcome.outputs};
      }
      case 'template-transform':return {text:await transform(data,ctx,helpers)};
      case 'knowledge-retrieval':{
        let selected='';
        if(data.value_selector?.length){try{selected=asText(resolve(data.value_selector));}catch{selected='';}}
        const query=(data.query||'').trim()||selected.trim()||incoming.trim();
        const lines=window.QyApp.searchWorkflowDocs(query).slice(0,Math.min(20,Math.max(1,Number(data.top_k)||5)));
        if(!lines.length)throw Error('资料库中没有匹配段落：'+query.slice(0,80));
        return {text:lines.join('\n\n'),fields:{documents:lines}};
      }
      case 'if-else':{
        const branch=(data.cases||[]).find(c=>matches(c.conditions,c.logical_operator,resolve));
        return {text:incoming,handle:branch?.case_id||'false'};
      }
      case 'human-input':case 'human-input-v2':{
        if(!ctx.resume)return {text:incoming,waiting:{fields:data.fields||[],actions:data.actions||[],prompt:data.prompt?render(data.prompt):incoming}};
        const action=options.action||data.actions?.[0]?.id||'source';
        if(data.actions?.length&&!data.actions.some(a=>a.id===action))throw Error('审核操作已失效。');
        const fields=inputFields(data.fields,options.formValues||{},'');
        return {text:incoming,handle:action,fields:{...fields,action}};
      }
      case 'answer':return {text:render(data.answer??data.template??'{{上一步}}')};
      case 'end':{
        const fields=dict();
        for(const field of data.outputs||[]){
          if(!field.variable||forbidden.has(field.variable)||own(fields,field.variable))throw Error('输出字段名称无效或重复。');
          const value=field.value_selector?.length?resolve(field.value_selector):incoming;
          if(value===undefined)throw Error('输出「'+field.variable+'」缺少上游值。');
          fields[field.variable]=value;
        }
        const keys=Object.keys(fields);
        let text=!keys.length?incoming:keys.length===1?asText(fields[keys[0]]):asText(fields);
        if(data.layout==='title')text=(data.heading?.trim()||'工作草稿')+'\n\n'+text;
        if(data.layout==='checklist')text=helpers.splitLines(text).map(line=>'☐ '+line).join('\n');
        if(['title','checklist'].includes(data.layout)&&keys.length===1)fields[keys[0]]=text;
        return {text,fields,result:keys.length?fields:{result:text}};
      }
      case 'loop-end':return {text:incoming,breakLoop:true};
      case 'iteration':case 'loop':return runContainer(data,ctx);
      default:
        if(window.QyFlowNodes?.supports?.(data.type))return window.QyFlowNodes.run(data,ctx);
        throw Error('不支持节点类型「'+data.type+'」，请替换后再运行。');
    }
  }
  function bodyCanPause(graph){
    return graph.nodes.some(n=>['human-input','human-input-v2'].includes(n.data.type)||(n.data.graph&&bodyCanPause(n.data.graph)));
  }
  function needsForeground(data,depth=0){
    if(!data||data.disabled)return false;
    if(data.type==='http-request')return !['GET','HEAD'].includes(String(data.method||'GET').toUpperCase());
    if(!['iteration','loop'].includes(data.type)||!Array.isArray(data.graph?.nodes))return false;
    return depth>=6||data.graph.nodes.some(node=>needsForeground(node.data,depth+1));
  }
  async function runContainer(data,ctx){
    const {node,resolve,signal}=ctx,graph=data.graph;
    if(!graph?.nodes?.length)throw Error('请先配置容器的子画板。');
    const nested=ctx.resume?.nested||{};
    const iteration=data.type==='iteration';
    const items=iteration?resolve(data.iterator_selector||[]):null;
    if(iteration&&!Array.isArray(items))throw Error('迭代输入必须是数组。');
    if(items?.length>1000)throw Error('单次迭代最多处理 1,000 项。');
    const rounds=iteration?items.length:Number(data.loop_count??10);
    if(!Number.isInteger(rounds)||(!iteration&&(rounds<1||rounds>100)))throw Error('循环次数必须是 1 至 100 的整数。');
    const output=nested.output?.slice()||[];
    const variables=dict(nested.loopVariables);
    if(!nested.loopVariables)for(const v of data.loop_variables||[]){
      if(!v.variable||forbidden.has(v.variable))throw Error('循环变量名称无效。');
      variables[v.variable]=v.value_selector?resolve(v.value_selector):v.value;
    }
    const mayPause=bodyCanPause(graph);
    let next=nested.index||0,finished=false,reason='达到次数上限',pause=null,failure=null;
    let previous=nested.previous??ctx.incoming;
    const concurrency=iteration&&!mayPause?Math.min(rounds,Math.max(1,Math.min(8,Number(data.parallel_nums)||1))):1;
    async function worker(){
      while(!finished&&!failure&&next<rounds){
        signal?.throwIfAborted();
        const index=next++,item=iteration?items[index]:previous;
        const frame={...variables,item,index,text:asText(item)};
        const scope={...ctx.values,[node.id]:frame};
        const child=await ctx.runGraph(graph,frame.text,scope,{
          inputs:{...frame},checkpoint:index===nested.index?nested.checkpoint:null,
          conversationVariables:iteration?dict(ctx.variables):variables,
          path:(ctx.options.path||[]).concat([{nodeId:node.id,index}])
        });
        if(child.needsConfirmation){
          finished=true;
          pause={text:child.text,waiting:{...child.waiting,nested:{index,checkpoint:child.checkpoint,output,loopVariables:variables,previous}}};
          return;
        }
        if(child.blocked){
          if(iteration&&['continue-on-error','remove-abnormal-output'].includes(data.error_handle_mode)){
            if(data.error_handle_mode==='continue-on-error')output[index]=null;
            continue;
          }
          failure=Error('第 '+(index+1)+' 项：'+child.text);return;
        }
        let value=data.output_selector?.length?getAt(child.values,data.output_selector):own(child.outputs,'result')?child.outputs.result:child.text;
        if(value===undefined){failure=Error('子画板未产生选定的输出。');return;}
        output[index]=value;
        if(!iteration){
          previous=value;
          const state={...variables,index,item,text:asText(value),output:value};
          const resolveAfter=selector=>selector[0]===node.id?getAt(state,selector.slice(1)):selector[0]==='conversation'?getAt(variables,selector.slice(1)):own(child.values,selector[0])?getAt(child.values,selector):resolve(selector);
          if(child.breakLoop||matches(data.break_conditions,data.logical_operator,resolveAfter)){
            finished=true;reason=child.breakLoop?'退出循环':'满足退出条件';
          }
        }
      }
    }
    const jobs=Array.from({length:concurrency},()=>worker().catch(e=>{failure=e;}));
    await Promise.all(jobs);
    if(failure)throw failure;
    if(pause)return pause;
    if(iteration){
      const result=data.error_handle_mode==='remove-abnormal-output'?output.filter((_,i)=>i in output):output;
      return {text:asText(result),fields:{output:result}};
    }
    return {text:asText(previous),fields:{...variables,output:previous,rounds:output.length,reason}};
  }

  function create(helpers){
    async function run(employee,inputText,options={}){
      const cp=options.checkpoint;
      const durable=options.onProgressCheckpoint;
      const snapshot=structuredClone(cp?.employee||employee);
      const graph=helpers.graph(snapshot);
      // Old checkpoints contain a single cursor; they still resume against their original snapshot.
      const start=options.nodeId||options.entryId||cp?.entryId||graph.nodes.find(n=>['start','iteration-start','loop-start'].includes(n.data.type))?.id||graph.nodes[0]?.id;
      const raw=cp?.raw??(typeof inputText==='string'?inputText.trim():asText(inputText));
      const inputs=cp?.inputs||options.inputs||(inputText&&typeof inputText==='object'?inputText:{});
      const single=!!options.nodeId;
      const testEntry=single?graph.nodes.find(n=>n.data.type==='start'):null;
      const controller=new AbortController(),signal=controller.signal;
      const cancel=()=>controller.abort();
      options.signal?.addEventListener('abort',cancel,{once:true});
      if(options.signal?.aborted)cancel();
      const values=dict({...options.scope,...(single?options.sampleOutputs:{}),...cp?.values});
      const states=dict(cp?.states),routes=dict(cp?.routes),terminals=dict(cp?.terminals);
      const trace=Array.from(cp?.trace||[]),records=dict(cp?.records);
      const paused=dict(cp?.paused),variables=dict(cp?.variables);
      const session=dict({...snapshot.conversationVariables,...(cp?.conversationVariables||options.conversationVariables)});
      const environment=dict({...snapshot.environmentVariables,...options.environment});
      const originallyPaused=new Set(Object.keys(paused));
      const event=e=>options.onEvent?.({...e,path:options.path||[]});
      const result=(text,more={})=>({
        text,trace,blocked:false,needsConfirmation:false,confirmIndex:-1,outputs:{},answers:[],
        values,nodeRuns:Object.values(records),...more
      });
      const budget=options.budget||{remaining:20000};
      let last='',failure=null,activeNode='',breakLoop=false,checkpointError=false;
      try{
        if(!raw&&!Object.keys(inputs).length&&!single&&!cp)return result('请输入要处理的内容。');
        if((options.path?.length||0)>6)throw Error('子画板嵌套最多 6 层。');
        const plan=compile(graph,start,single),{order,from,to,byId,reachable}=plan;
        if(cp&&!cp.states){
          const item=byId.get(cp.nodeId)||graph.nodes[cp.index];
          if(item?.data.type!=='human-input')throw Error('无法找到暂停的确认节点。');
          const seen=cp.visited||graph.nodes.slice(0,cp.index+1).map(n=>n.id);
          for(const id of seen){
            states[id]='success';values[id]={text:cp.produced?.[id]??cp.text};routes[id]='source';
          }
          states[item.id]='waiting';paused[item.id]={text:cp.text};originallyPaused.add(item.id);
        }
        const resumeId=cp?.nodeId||graph.nodes[cp?.index]?.id;
        const retrying=['model','durable'].includes(cp?.resumeKind);
        if(cp&&!retrying&&(!own(paused,resumeId)||options.approvedThrough!==undefined&&options.approvedThrough!==graph.nodes.findIndex(n=>n.id===resumeId)))throw Error('待确认节点与当前运行记录不一致。');
        if(cp&&!retrying)delete states[resumeId];
        if(retrying)last=trace.length?asText(values[order.findLast(id=>states[id]==='success')]?.text):'';
        const retryableNodes=new Set(['start','trigger-schedule','llm','question-classifier','parameter-extractor','template-transform','knowledge-retrieval','if-else','human-input','human-input-v2','answer','end','variable-aggregator','assigner','list-operator','document-extractor','code']);
        async function persist(pending=null){
          try{
            await durable({version:2,resumeKind:'durable',entryId:start,raw,inputs,states,routes,paused,values,records,terminals,variables,conversationVariables:session,trace},pending);
          }catch(error){checkpointError=true;throw error;}
        }
        const hasLiveEdge=e=>states[e.source]==='success'&&routes[e.source]===(e.sourceHandle||'source');
        const known=id=>['success','skipped'].includes(states[id]);
        const incomingEdges=id=>to.get(id).filter(e=>reachable.has(e.source));
        const active=new Map();
        const streamableIds=new Set();
        let prefix='',emitted='',replyId='';
        // A preview only forwards live model tokens when their ordering and destination are unambiguous.
        const responseNodes=order.map(id=>byId.get(id)).filter(n=>n.data.type==='answer'||n.data.type==='end');
        if(responseNodes.length===1){
          const target=responseNodes[0],ins=incomingEdges(target.id);
          const binding=target.data.type==='answer'?target.data.answer||target.data.template||'{{上一步}}':null;
          const selector=target.data.type==='end'&&target.data.outputs?.length===1?target.data.outputs[0].value_selector:null;
          if(ins.length===1){
            const source=ins[0].source;
            const tokens=['{{上一步}}','{{#__incoming__.text#}}','{{#'+source+'.text#}}'];
            const positions=binding?tokens.map(token=>binding.indexOf(token)).filter(pos=>pos>=0):[];
            const position=positions.length?Math.min(...positions):-1;
            const isBound=target.data.type==='answer'?position>=0:
              (!selector?.length||selector[0]===source&&selector[1]==='text')&&(!target.data.layout||target.data.layout==='body')&&(target.data.outputs?.length||0)<=1;
            if(isBound&&byId.get(source).data.type==='llm'&&from.get(source).length===1){
              streamableIds.add(source);replyId=target.id;
              if(position>0)prefix=binding.slice(0,position);
            }
          }
        }
        if(!responseNodes.length&&order.length===1&&byId.get(start).data.type==='llm')streamableIds.add(start);
        if(single)streamableIds.add(start);
        async function execute(id){
          const node=byId.get(id),data=node.data;
          const ins=(single?to.get(id).filter(e=>own(values,e.source)):incomingEdges(id).filter(hasLiveEdge));
          const incoming=cp&&!retrying&&id===resumeId?paused[id].text:ins.length?asText(values[ins[0].source]?.text):raw;
          const began=Date.now(),title=data.title||data.type;
          activeNode=id;
          states[id]='running';
          const record={nodeId:id,title,status:'running',input:incoming,startedAt:began};
          records[id]=record;
          event({...record});
          function resolve(selector){
            if(!Array.isArray(selector)||selector.length<2)return undefined;
            const [key,...path]=selector;
            if(key==='sys')return getAt({query:raw,files:inputs.files||[],...options.system},path);
            if(key==='conversation'||key==='loop')return getAt(session,path);
            if(key==='env')return getAt(environment,path);
            if(key==='__incoming__')return getAt({text:incoming},path);
            if(key===testEntry?.id&&!own(values,key))return getAt({...startFields(testEntry.data,inputs,raw),text:raw},path);
            return getAt(values,selector);
          }
          const render=pattern=>substitute(String(pattern),(path,key)=>path?resolve(path):key==='输入'?raw:key==='上一步'?incoming:own(variables,key)?variables[key]:own(session,key)?session[key]:undefined);
          const ctx={node,data,options,signal,incoming,inputs,raw,values,variables:session,context:options.context||{},resolve,render,
            resume:id===resumeId&&originallyPaused.has(id)?paused[id]:null,
            stream:chunk=>{
              if(signal.aborted)return;
              event({nodeId:id,status:'streaming',delta:chunk});
              if(streamableIds.has(id)&&!data.retry_config?.retry_enabled&&!data.error_strategy&&options.onDelta){
                if(!emitted&&prefix){
                  try{chunk=render(prefix)+chunk;}catch{streamableIds.delete(id);return;}
                }
                emitted+=chunk;options.onDelta(chunk,id);
              }
            },
            runGraph:(sub,argument,scope,extra={})=>run({graph:sub},argument,{
              ...options,scope,environment,inputs:{},sampleOutputs:{},entryId:null,nodeId:null,checkpoint:null,approvedThrough:extra.checkpoint?.index,
              onDelta:undefined,onProgressCheckpoint:undefined,signal,budget,...extra
            })
          };
          ctx.model=messages=>askModel(messages,ctx);
          try{
            signal.throwIfAborted();
            if(--budget.remaining<0)throw Error('本次运行已达到节点执行上限。');
            const reply=await evaluateWithPolicy(data,ctx,helpers);
            signal.throwIfAborted();
            const text=asText(reply.text??reply.fields?.text??incoming);
            if(reply.waiting){
              states[id]='waiting';paused[id]={...reply.waiting,text};record.status='waiting';
              record.text=text;trace.push(title+' · 等待你确认');
            }else{
              delete paused[id];
              if(reply.handle&&!single&&!from.get(id).some(e=>(e.sourceHandle||'source')===reply.handle)&&!(['human-input','human-input-v2'].includes(data.type)&&reply.handle==='source'&&!from.get(id).length))
                throw Error('分支「'+reply.handle+'」缺少有效的下游节点。');
              if(data.variable&&!forbidden.has(data.variable))variables[data.variable]=text;
              values[id]={...(reply.fields||{}),text};
              routes[id]=reply.handle||'source';states[id]='success';
              record.status='success';record.text=text;record.output=values[id];
              trace.push(title+(ctx.resume?' · 已确认':' · 完成'));
              if(reply.result)terminals[id]=reply.result;
              if(id===replyId&&options.onDelta&&text.startsWith(emitted)&&text.length>emitted.length){
                options.onDelta(text.slice(emitted.length),id);emitted=text;
              }
              if(reply.breakLoop)breakLoop=true;
              last=text;
            }
          }catch(error){
            record.status=signal.aborted?'cancelled':'failed';states[id]=record.status;
            record.error=error?.message||String(error);
            trace.push(title+' · '+(signal.aborted?'已取消':'已停止')+' · '+record.error);
          if(!failure)failure={nodeId:id,error:record.error,retryableModel:error?.retryableModel,incompleteModel:error?.incompleteModel,foregroundRequired:error?.foregroundRequired};
            controller.abort();
          }finally{
            record.elapsedMs=Date.now()-began;event({...record});
          }
        }
        while(true){
          if(!failure&&!signal.aborted&&!breakLoop){
            for(const id of order){
              if(active.size>=(durable?1:8))break;
              if(states[id])continue;
              const ins=incomingEdges(id);
              if(id!==start&&ins.some(e=>!known(e.source)))continue;
              if(id!==start&&!ins.some(hasLiveEdge)){
                states[id]='skipped';const rec={nodeId:id,status:'skipped',elapsedMs:0};records[id]=rec;event(rec);continue;
              }
              if(durable){
                const data=byId.get(id).data;
                if(options.isForeground&&needsForeground(data)&&!await options.isForeground())
                  throw Object.assign(Error('打开七曜后确认外部请求。'),{foregroundRequired:true});
                if(!data.disabled&&!retryableNodes.has(data.type))await persist({nodeId:id,title:data.title||data.type});
                await execute(id);
                if(states[id]==='success')await persist();
                break;
              }
              const work=execute(id).finally(()=>active.delete(id));active.set(id,work);
            }
          }
          if(durable&&!failure&&!signal.aborted&&!breakLoop&&order.some(id=>!states[id]&&(id===start||incomingEdges(id).every(e=>known(e.source)))))continue;
          if(!active.size)break;
          await Promise.race(active.values());
        }
        if(failure){
          const cancelled=!!options.signal?.aborted;
          const interrupted=order.filter(id=>['failed','cancelled'].includes(states[id]));
          // A cancelled parallel side-effect node may already have committed; do not replay it.
          const repeatable=['llm','question-classifier','parameter-extractor'];
          const checkpoint=options.recoverModel&&!cancelled&&failure.retryableModel&&interrupted.every(id=>repeatable.includes(byId.get(id).data.type))
            ?{version:2,resumeKind:'model',entryId:start,employee:snapshot,raw,inputs,
              states:Object.fromEntries(Object.entries(states).filter(([id])=>!interrupted.includes(id))),routes,paused,values,records,terminals,variables,conversationVariables:session,trace}
            :null;
          return result(failure.error,{blocked:true,failedNodeId:failure.nodeId,cancelled,incomplete:!!(failure.retryableModel||failure.incompleteModel),checkpoint,foregroundRequired:failure.foregroundRequired});
        }
        signal.throwIfAborted();
        const waitingId=order.find(id=>states[id]==='waiting');
        if(waitingId){
          const index=graph.nodes.findIndex(n=>n.id===waitingId);
          return result(paused[waitingId].text,{needsConfirmation:true,confirmIndex:index,waiting:paused[waitingId],
            checkpoint:{version:2,nodeId:waitingId,index,entryId:start,employee:snapshot,raw,inputs,states,routes,paused,values,records,terminals,variables,conversationVariables:session,trace}});
        }
        const answers=order.filter(id=>states[id]==='success'&&byId.get(id).data.type==='answer').map(id=>values[id].text);
        const outputs=dict();
        for(const id of order.filter(id=>terminals[id])){
          for(const [key,value] of Object.entries(terminals[id])){
            if(own(outputs,key))throw Error('多个输出同时写入「'+key+'」。');
            outputs[key]=value;
          }
        }
        if(options.conversationVariables)Object.assign(options.conversationVariables,session);
        const endText=order.filter(id=>terminals[id]).map(id=>values[id].text).join('\n\n');
        return result(answers.length?answers.join('\n\n'):endText||last,{outputs,answers,breakLoop});
      }catch(error){
        return result(signal.aborted?'已停止工作流。':error.message||String(error),{blocked:true,cancelled:signal.aborted,failedNodeId:activeNode,checkpointError,foregroundRequired:error?.foregroundRequired});
      }finally{options.signal?.removeEventListener('abort',cancel);}
    }
    return run;
  }
  window.QyFlowRuntime=Object.freeze({create,validateForm:(schema,values)=>inputFields(schema,values,'')});
})();
