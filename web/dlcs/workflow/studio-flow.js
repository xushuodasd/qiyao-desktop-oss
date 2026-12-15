(function flowStudio(){
  'use strict';
  // 图的字段与 Dify workflow graph 对齐，说明见 docs/工作流.md。运行时是七曜自己的实现。
  const titles={input:'接收输入',extract:'按句整理',model:'模型处理',expert:'专家处理',tool:'调用能力',condition:'条件判断',confirm:'人工确认',template:'文本模板',replace:'查找替换',each:'逐项排版',knowledge:'资料库检索',draft:'生成草稿'};
  const supportsTool=id=>id==='cloudflare-docs'||(id!=='find-skills'&&['Skill','插件','连接器'].includes(window.studioExtensionCatalog?.[id]?.type));
  const toolName=id=>window.studioExtensionCatalog?.[id]?.name||(window.isRetiredExtension?.(id)?'已下架扩展':id);
  const toolOptions=state=>(state.enabledExtensions||[]).filter(id=>supportsTool(id)&&window.studioExtensionCatalog?.[id]).map(id=>[id,toolName(id)]);
  const icons={input:'M4 4h12l4 4v12H4zM15 4v5h5',extract:'M5 6h14M5 12h10M5 18h7',condition:'M12 3 20 11l-8 8-8-8zM12 19v2',confirm:'M3 12l5 5L20 5',draft:'M5 4h10l4 4v12H5zM14 4v5h5M8 13h8m-8 3h5',add:'M12 5v14M5 12h14',edit:'m4 16 1 4 4-1L20 8l-5-5zM13 5l5 5',play:'m7 4 12 8-12 8z',arrow:'M4 12h15m-6-6 6 6-6 6',back:'M19 12H5m6-6-6 6 6 6',person:'M16.5 8.4a4.5 4.5 0 1 1-9 0 4.5 4.5 0 0 1 9 0ZM4 21v-2.2a6 6 0 0 1 6-6h4a6 6 0 0 1 6 6V21',chev:'m8 10 4 4 4-4',x:'m6 6 12 12M18 6 6 18',tool:'M4 5h6v6H4zm10 0h6v6h-6zM4 15h6v6H4zm10 0h6v6h-6z',template:'M3 5h18v14H3zM7 9h10M7 13h6',replace:'M4 7h15l-3-3m4 13H5l3 3',knowledge:'M3 5c4-1 7 0 9 2 3-2 6-3 9-2v13c-4-1-7 0-9 2-2-2-5-3-9-2zM12 7v13',workflow:'M4 4h6v6H4zM14 14h6v6h-6zM7 10v7h7',model:'',expert:''};
  icons.model=icons.person;icons.expert=icons.person;
  function node(tag,cls,txt){const e=document.createElement(tag);if(cls)e.className='fx-'+cls;if(txt!==undefined)e.textContent=txt;return e}
  function icon(kind){const ns='http://www.w3.org/2000/svg',s=document.createElementNS(ns,'svg'),p=document.createElementNS(ns,'path');s.setAttribute('viewBox','0 0 24 24');s.setAttribute('class','fx-icon');s.setAttribute('aria-hidden','true');p.setAttribute('d',icons[kind]||icons.extract);s.append(p);return s}
  function button(txt,cls,fn,sym){const b=node('button',cls);b.type='button';if(sym)b.append(icon(sym));if(txt)b.append(document.createTextNode(txt));if(fn)b.addEventListener('click',fn);return b}
  function label(text,control){const l=node('label','label');control.setAttribute('aria-label',text);l.append(node('span','field-name',text),control);return l}
  function input(value,max=100,textarea=false){const e=node(textarea?'textarea':'input',textarea?'area':'field');if(!textarea)e.type='text';e.value=value||'';e.maxLength=max;if(textarea)e.rows=3;return e}
  function select(options,value){const s=node('select','select');options.forEach(([v,n])=>{const o=node('option','',n);o.value=v;s.append(o)});s.value=value;return s}
  const nodeHelp={
    model:'根据提示词生成、总结或改写正文',expert:'让已启用的专家处理上一步结果',tool:'调用已安装的技能或插件',
    knowledge:'在资料库文档中查找匹配段落',extract:'把材料拆成清单或提取首条',template:'用原始输入和上一步结果拼出正文',
    replace:'用指定文字批量替换匹配内容',each:'为每行套用同一格式，可插入序号',condition:'根据文字匹配结果选择执行路线',confirm:'暂停流程，核对后继续'
  };
  const groups=[['智能处理',['model','expert','tool','knowledge']],['文本处理',['extract','template','replace','each']],['流程控制',['condition','confirm']]];
  const uid=()=>crypto.randomUUID();
  function kindOf(data){
    if(data.type==='start')return 'input';
    if(data.type==='end')return 'draft';
    if(data.type==='llm')return data.expert_id!==undefined?'expert':'model';
    if(data.type==='if-else')return 'condition';
    if(data.type==='human-input')return 'confirm';
    if(data.type==='knowledge-retrieval')return 'knowledge';
    if(data.type==='tool')return 'tool';
    if(data.type==='template-transform')return data.method==='extract'||data.method==='replace'||data.method==='each'?data.method:'template';
    return 'template';
  }
  function makeNode(kind){
    const data={title:titles[kind]};
    if(kind==='input')data.type='start',data.variables=[{variable:'user_input',label:'用户输入',type:'paragraph',required:true,max_length:10000}];
    else if(kind==='draft'){data.type='end';data.layout='body';data.heading='工作草稿';data.outputs=[{variable:'result',value_selector:[]}];}
    else if(kind==='model')data.type='llm',data.prompt_template=[{role:'system',text:'将材料整理成简洁的中文要点。'},{role:'user',text:'{{#__incoming__.text#}}'}];
    else if(kind==='expert')data.type='llm',data.expert_id='',data.prompt_template=[{role:'system',text:''},{role:'user',text:'{{#__incoming__.text#}}'}];
    else if(kind==='tool')data.type='tool',data.provider_id='',data.tool_name='';
    else if(kind==='knowledge')data.type='knowledge-retrieval',data.query='';
    else if(kind==='condition')data.type='if-else',data.cases=[{case_id:'true',logical_operator:'and',conditions:[{variable_selector:['sys','query'],comparison_operator:'contains',value:'确认'}]}];
    else if(kind==='confirm')data.type='human-input';
    else if(kind==='extract')data.type='template-transform',data.method='extract',data.format='list';
    else if(kind==='replace')data.type='template-transform',data.method='replace',data.find='',data.replacement='';
    else if(kind==='each')data.type='template-transform',data.method='each',data.template='{{序号}}. {{条目}}';
    else data.type='template-transform',data.method='template',data.template='{{上一步}}';
    return {id:uid(),position:{x:30,y:66},data};
  }
  function legacyShape(kind){const step={key:uid(),type:kind,label:titles[kind]};if(kind==='extract')step.format='list';if(kind==='condition')step.keyword='确认';if(kind==='draft')step.layout='body';if(kind==='tool')step.toolId='';return step}
  function targetOf(steps,i,port='next'){
    const key=steps[i][port];
    if(key)return steps.findIndex(s=>s.key===key);
    if(port==='otherwise')return steps.findIndex((s,j)=>j>i&&s.type==='draft');
    return i+1;
  }
  function place(index,occupied){
    const col=Math.floor(index/3)%2===0?index%3:2-index%3;
    const p={x:30+col*232,y:66+Math.floor(index/3)*160};
    while(occupied.some(other=>Math.abs(other.x-p.x)<176&&Math.abs(other.y-p.y)<76))p.y+=100;
    occupied.push(p);return p;
  }
  function stepsToGraph(steps){
    const occupied=[];
    const nodes=steps.map((step,index)=>{
      const data={title:step.label||titles[step.type]||step.type};
      const kind=step.type;
      if(kind==='input'){data.type='start';data.variables=[{variable:'user_input',label:'用户输入',type:'paragraph',required:true,max_length:10000}];}
      else if(kind==='draft'){data.type='end';data.layout=step.layout||'body';data.heading=step.heading||'工作草稿';data.outputs=[{variable:'result',value_selector:[]}] ;}
      else if(kind==='model'||kind==='expert'){
        data.type='llm';
        data.prompt_template=[{role:'system',text:step.instruction||(kind==='model'?'将材料整理成简洁的中文要点。':'')},{role:'user',text:'{{#__incoming__.text#}}'}];
        if(kind==='expert')data.expert_id=step.expertId||'';
      }else if(kind==='tool'){data.type='tool';data.provider_id=step.toolId||'';data.tool_name=step.toolId||'';}
      else if(kind==='knowledge'){data.type='knowledge-retrieval';data.query=step.query||'';}
      else if(kind==='condition'){
        data.type='if-else';
        const op=step.operator==='equals'?'is':step.operator==='excludes'?'not contains':'contains';
        data.cases=[{case_id:'true',logical_operator:'and',conditions:[{variable_selector:step.source==='previous'?['__incoming__','text']:['sys','query'],comparison_operator:op,value:step.keyword||'确认'}]}];
      }else if(kind==='confirm')data.type='human-input';
      else if(kind==='extract'){data.type='template-transform';data.method='extract';data.format=step.format||'list';}
      else if(kind==='replace'){data.type='template-transform';data.method='replace';data.find=step.find||'';data.replacement=step.replacement||'';}
      else if(kind==='each'){data.type='template-transform';data.method='each';data.template=step.pattern||'{{序号}}. {{条目}}';}
      else {data.type='template-transform';data.method='template';data.template=step.pattern??'{{上一步}}';}
      if(step.variable)data.variable=step.variable;
      const position=Number.isFinite(step.x)&&Number.isFinite(step.y)?{x:step.x,y:step.y}:place(index,occupied);
      if(Number.isFinite(step.x)&&Number.isFinite(step.y))occupied.push(position);
      return {id:step.key||'legacy-'+index,position,data};
    });
    const edges=[];
    steps.forEach((step,index)=>{
      const source=nodes[index].id;
      const next=targetOf(steps,index);
      if(step.type==='condition'){
        if(next>=0&&next<steps.length)edges.push({id:uid(),source,target:nodes[next].id,sourceHandle:'true',targetHandle:'target'});
        const other=targetOf(steps,index,'otherwise');
        if(other>=0&&other<steps.length)edges.push({id:uid(),source,target:nodes[other].id,sourceHandle:'false',targetHandle:'target'});
      }else if(next>=0&&next<steps.length&&next!==index)edges.push({id:uid(),source,target:nodes[next].id,sourceHandle:'source',targetHandle:'target'});
      else if(next===index)edges.push({id:uid(),source,target:source,sourceHandle:'source',targetHandle:'target'});
    });
    return {nodes,edges};
  }
  function ensureGraph(person){
    if(person.graph?.nodes?.length)return person.graph;
    const steps=Array.isArray(person.steps)&&person.steps.length?person.steps:['input','extract','draft'].map(legacyShape);
    person.graph=stepsToGraph(steps);
    return person.graph;
  }
  const fromPort=(edge,source,handle)=>edge.source===source&&(edge.sourceHandle||'source')===handle;
  function edgeFrom(graph,source,handle){return graph.edges.find(e=>fromPort(e,source,handle))}
  function reaches(graph,from,goal){
    const stack=[from],seen=new Set();
    while(stack.length){
      const id=stack.pop();
      if(id===goal)return true;
      if(seen.has(id))continue;
      seen.add(id);
      for(const e of graph.edges)if(e.source===id)stack.push(e.target);
    }
    return false;
  }
  const hasInput=data=>!['start','trigger-schedule','iteration-start','loop-start'].includes(data.type);
  function canConnect(graph,source,target){
    return !!target&&target!==source&&graph.nodes.some(n=>n.id===target&&hasInput(n.data))&&!reaches(graph,target,source);
  }
  function hasConnection(graph,source,handle,target){
    return graph.edges.some(edge=>fromPort(edge,source,handle)&&edge.target===target);
  }
  function insertOnEdge(graph,sourceId,handle,created){
    const edge=edgeFrom(graph,sourceId,handle);
    const end=graph.nodes.find(n=>n.data.type==='end');
    const source=graph.nodes.find(n=>n.id===sourceId);
    const target=edge&&graph.nodes.find(n=>n.id===edge.target);
    if(source&&target){
      created.position={x:Math.round((source.position.x+target.position.x)/8)*4,y:Math.round((source.position.y+target.position.y)/2)};
    }
    if(edge){
      const targetId=edge.target;
      edge.target=created.id;
      const out=created.data.type==='if-else'?'true':'source';
      graph.edges.push({id:uid(),source:created.id,target:targetId,sourceHandle:out,targetHandle:'target'});
      if(created.data.type==='if-else'&&end)graph.edges.push({id:uid(),source:created.id,target:end.id,sourceHandle:'false',targetHandle:'target'});
      const at=graph.nodes.findIndex(n=>n.id===targetId);
      graph.nodes.splice(Math.max(at,0),0,created);
    }else{
      const at=end?graph.nodes.indexOf(end):graph.nodes.length;
      graph.nodes.splice(at,0,created);
      graph.edges.push({id:uid(),source:sourceId,target:created.id,sourceHandle:handle,targetHandle:'target'});
      if(end&&end.id!==created.id)graph.edges.push({id:uid(),source:created.id,target:end.id,sourceHandle:created.data.type==='if-else'?'true':'source',targetHandle:'target'});
      if(created.data.type==='if-else'&&end)graph.edges.push({id:uid(),source:created.id,target:end.id,sourceHandle:'false',targetHandle:'target'});
    }
    return graph.nodes.indexOf(created);
  }
  function isOriginalExample(person){
    const templates={
      organizer:['资料整理员','将材料分条整理，等你核对后交付。',['input:收下材料','extract:按句整理','confirm:请你核对','draft:交付草稿'],'body'],
      checklist:['清单助手','从文字生成待办清单。',['input:收下安排','extract:拆分事项','draft:生成清单'],'checklist']
    };
    const original=templates[person.id];
    return Array.isArray(original)&&person.name===original[0]&&person.description===original[1]&&
      person.steps?.length===original[2].length&&person.steps.every((s,i)=>s.type+':'+s.label===original[2][i]&&
        s.x==null&&s.y==null&&!s.next&&!s.otherwise&&!s.variable&&(!s.format||s.format==='list')&&(!s.layout||s.layout===original[3])&&!s.heading);
  }
  function splitLines(text){return String(text).split(/[\r\n；;。！？]+/u).map(i=>i.trim().replace(/^[•\-]\s*/,'')).filter(Boolean)}
  function systemText(data){const item=(data.prompt_template||[]).find(p=>p.role==='system');return item?.text||''}
  function userTemplate(data){return (data.prompt_template||[]).find(p=>p.role==='user')?.text||''}
  function createWorkflow(name,description,recipe='chat'){
    if(!name.trim()||name.trim().length>32||!['chat','task','blank','model','extract'].includes(recipe))throw Error('请检查工作流名称和类型。');
    const flowMode=recipe==='chat'?'chat':'task',modern=['chat','task'].includes(recipe);
    const first=makeNode('input'),nodes=[first];
    if(modern){
      first.data.title='用户输入';
      first.data.variables=[{variable:flowMode==='chat'?'query':'task',label:flowMode==='chat'?'本轮问题':'任务内容',type:'paragraph',required:true}];
    }
    if(recipe!=='blank'){
      const middle=makeNode(recipe==='extract'?'extract':'model');
      if(middle.data.type==='llm'){
        const field=modern?first.data.variables[0].variable:'text';
        middle.data.prompt_template=[{role:'system',text:description||'根据用户输入给出清晰、简洁的答复。'},{role:'user',text:'{{#'+first.id+'.'+field+'#}}'}];
        if(modern)middle.data.title='LLM';
      }
      nodes.push(middle);
    }
    const end=makeNode('draft');
    if(flowMode==='chat')end.data={type:'answer',title:'直接回复',answer:'{{#'+nodes.at(-1).id+'.text#}}'};
    else if(modern){end.data.title='输出';end.data.outputs=[{variable:'result',value_selector:[nodes.at(-1).id,'text']}];}
    nodes.push(end);
    nodes.forEach((n,i)=>n.position={x:46+i*296,y:130});
    const edges=nodes.slice(1).map((n,i)=>({id:uid(),source:nodes[i].id,target:n.id,sourceHandle:'source',targetHandle:'target'}));
    return {id:'employee-'+uid(),name:name.trim(),description,flowMode,graph:{nodes,edges}};
  }
  const runWorkflow=window.QyFlowRuntime.create({
    graph:person=>ensureGraph(person||{}),splitLines,supportsTool,toolName
  });
  window.runStudioEmployee=async (...args)=>{
    const blocked=window.QyStudio?.workflowBlockReason?.(args[0]?.id);
    if(blocked)return {text:blocked,trace:[],blocked:true};
    return window.QyWorkflowDlc?window.QyWorkflowDlc.use(()=>runWorkflow(...args)):runWorkflow(...args);
  };

  function definition(data){return window.QyFlowNodes?.catalog.find(x=>x.type===data.type)}
  function displayKind(data){return definition(data)?.type||({answer:'answer',iteration:'iteration',loop:'loop','loop-end':'loop-end','trigger-schedule':'schedule'}[data.type])||kindOf(data)}
  const modernTitles={model:'LLM',input:'用户输入',draft:'输出',answer:'直接回复',tool:'工具',condition:'条件分支',confirm:'人工介入',template:'模板转换',iteration:'迭代',loop:'循环','loop-end':'退出循环'};
  function displayName(data){return data.title||definition(data)?.title||modernTitles[displayKind(data)]||titles[kindOf(data)]||data.type}
  function outputsOf(data){
    if(data.type==='start')return [...(data.variables||[]).map(v=>({name:v.variable,type:v.type})),{name:'text',type:'string'}];
    if(definition(data))return window.QyFlowNodes.outputs(data);
    const available=[{name:'text',type:'string'}];
    if(data.type==='llm'&&data.structured_output_enabled)available.push({name:'structured_output',type:'object'});
    if(data.type==='iteration'||data.type==='loop')available.push({name:'output',type:data.type==='iteration'?'array':'any'});
    if(data.type==='loop'){
      available.push({name:'rounds',type:'number'},{name:'reason',type:'string'});
      for(const variable of data.loop_variables||[])if(variable.variable)available.push({name:variable.variable,type:'any'});
    }
    if(data.type==='human-input')for(const f of data.fields||[])available.push({name:f.variable,type:f.type});
    return available;
  }
  function upstream(graph,id){
    const seen=new Set([id]),ids=[id];
    while(ids.length){const cur=ids.pop();for(const e of graph.edges)if(e.target===cur&&!seen.has(e.source)){seen.add(e.source);ids.push(e.source)}}
    return graph.nodes.filter(n=>n.id!==id&&seen.has(n.id));
  }
  function variablesFor(graph,id){
    return [['sys.query','本轮问题 · string'],['__incoming__.text','上一步 · 第一条已执行连线'],...upstream(graph,id).flatMap(n=>outputsOf(n.data).map(o=>[n.id+'.'+o.name,displayName(n.data)+' / '+o.name+' · '+o.type]))];
  }
  function portsOf(data){
    const ports=normalPorts(data);
    if(data.error_strategy==='fail-branch')ports.push({id:'fail-branch',label:'失败'});
    return ports;
  }
  function normalPorts(data){
    if(data.type==='if-else')return [...(data.cases?.length?data.cases:[{case_id:'true'}]).map((c,i)=>({id:c.case_id||'true',label:'CASE '+(i+1)})),{id:'false',label:'ELSE'}];
    if(data.type==='human-input'&&data.actions?.length)return data.actions.map(a=>({id:a.id,label:a.title||a.id}));
    if(['end','loop-end'].includes(data.type))return [];
    return window.QyFlowNodes?.handles(data)||[{id:'source',label:'下游'}];
  }
  function layoutGraph(graph){
    const depth=new Map(graph.nodes.map(n=>[n.id,0])),ins=new Map(graph.nodes.map(n=>[n.id,0]));
    for(const e of graph.edges)if(ins.has(e.target))ins.set(e.target,ins.get(e.target)+1);
    const queue=graph.nodes.filter(n=>!ins.get(n.id)).map(n=>n.id);
    for(let i=0;i<queue.length;i++){
      const id=queue[i];
      for(const e of graph.edges.filter(e=>e.source===id)){
        if(!ins.has(e.target))continue;
        depth.set(e.target,Math.max(depth.get(e.target),depth.get(id)+1));
        ins.set(e.target,ins.get(e.target)-1);if(!ins.get(e.target))queue.push(e.target);
      }
    }
    const rows=new Map();for(const n of graph.nodes){const col=depth.get(n.id),r=rows.get(col)||0;n.position={x:46+col*296,y:118+r*132};rows.set(col,r+1);}
  }
  function wireBend(x,y,direction,center){
    const rise=center[1]-y,reach=Math.min(54,30+Math.abs(rise)*.18);
    const outer=x+direction*reach,turn=y+rise*.66,tangent=rise*.22;
    const near=(outer+center[0])/2;
    return [
      [[x,y],[outer,y],[outer,turn-tangent],[outer,turn]],
      [[outer,turn],[outer,turn+tangent],[near,center[1]],center]
    ];
  }
  function wireSamples(segments){
    return segments.flatMap(([a,b,c,d])=>{
      const distance=Math.hypot(d[0]-a[0],d[1]-a[1]);
      const steps=Math.min(40,Math.max(8,Math.ceil(distance/14)));
      return Array.from({length:steps},(_,index)=>{
        const t=(index+1)/steps,s=1-t;
        return a.map((v,axis)=>s**3*v+3*s*s*t*b[axis]+3*s*t*t*c[axis]+t**3*d[axis]);
      });
    });
  }
  function wireRoute(x1,y1,x2,y2,source,target,height,width,nodes,laneOffset){
    const gap=x2-x1, midX=(x1+x2)/2, midY=(y1+y2)/2;
    if(gap>=0){
      if(laneOffset){
        const lane=midY+laneOffset, quarter=gap/4;
        const path=`M ${x1} ${y1} C ${x1+quarter} ${y1}, ${midX-quarter} ${lane}, ${midX} ${lane}
          S ${x2-quarter} ${y2}, ${x2} ${y2}`;
        return {path,x:midX,y:lane};
      }
      return {path:`M ${x1} ${y1} C ${midX} ${y1}, ${midX} ${y2}, ${x2} ${y2}`,x:midX,y:midY};
    }
    const upper=Math.min(source.y,target.y),lower=Math.max(source.y,target.y);
    const spacing=24+Math.abs(laneOffset||0);
    const lanes=laneOffset>0?[lower+height+spacing,upper-spacing]:[upper-spacing,lower+height+spacing];
    if(lower-upper>=height+32){
      const lane=(upper+height+lower)/2+(laneOffset||0);
      if(lane>=upper+height+12&&lane<=lower-12)lanes.unshift(lane);
    }
    const nearby=nodes.map(n=>n.position).filter(p=>p.x<x1+62&&p.x+width>x2-62);
    const top=Math.min(upper,...nearby.map(p=>p.y)),bottom=Math.max(lower+height,...nearby.map(p=>p.y+height));
    if(top<upper)lanes.push(top-spacing);
    if(bottom>lower+height)lanes.push(bottom+spacing);
    const travel=lane=>Math.abs(y1-lane)+Math.abs(y2-lane);
    lanes.sort((a,b)=>travel(a)-travel(b));
    let best;
    for(const lane of lanes){
      const center=[midX,lane];
      const leaving=wireBend(x1,y1,1,center),arriving=wireBend(x2,y2,-1,center);
      // Mirroring the second half keeps both sockets horizontal and shares a tangent at the midpoint.
      const segments=[...leaving,...arriving.reverse().map(curve=>curve.reverse())];
      const low=Math.min(y1,y2,lane),high=Math.max(y1,y2,lane);
      const obstacles=nearby.filter(p=>p.y-6<high&&p.y+height+6>low);
      const samples=obstacles.length?wireSamples(segments):[];
      let crossings=0;
      for(const p of obstacles){
        const inset=p===source||p===target?0:6;
        if(samples.some(([x,y])=>x>p.x-inset&&x<p.x+width+inset&&y>p.y-inset&&y<p.y+height+inset))crossings++;
      }
      if(!best||crossings<best.crossings)best={segments,lane,crossings};
      if(!crossings)break;
    }
    const path='M '+x1+' '+y1+best.segments.map(curve=>' C '+curve.slice(1).flat().join(' ')).join('');
    return {path,x:midX,y:best.lane};
  }
  function modelChoices(){return QyChoiceMenu.models(window.QyApp.modelConfig());}
  function chosenModel(data,choices){
    if(data.model?.provider_id)return choices.find(m=>m.providerId===data.model.provider_id&&m.modelId===data.model.name);
    const config=window.QyApp.modelConfig(),id=data.model?.name||config.ai?.model;
    if(id===config.ai?.model)return choices.find(m=>m.modelId===id&&m.providerId===config.activeProviderId);
  }
  function modelCaption(data,choices){return chosenModel(data,choices)?.label||(choices.length&&data.model?.name?'模型不可用':'未配置模型');}
  function flowCanvas(person,selected,onSelect,onInsert,onMove,onEdge,onQuick,selection,onSelectMany,selectedEdge,onConnect){
    const graph=person.graph,viewport=node('div','viewport'),scene=node('div','scene');
    viewport.setAttribute('aria-label','节点画板');viewport.tabIndex=0;
    viewport.append(scene);
    const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
    svg.setAttribute('aria-hidden','true');svg.setAttribute('class','fx-wires');scene.append(svg);
    const svgEl=tag=>document.createElementNS(svg.namespaceURI,tag);
    const defs=svgEl('defs'), markerPrefix='flow-tip-'+uid();
    for(const tone of ['default','alternate','active']){
      const marker=svgEl('marker'),tip=svgEl('path');
      marker.id=markerPrefix+'-'+tone;marker.dataset.tone=tone;
      marker.setAttribute('viewBox','0 0 10 10');marker.setAttribute('refX','8');marker.setAttribute('refY','5');
      marker.setAttribute('markerWidth','10');marker.setAttribute('markerHeight','10');marker.setAttribute('markerUnits','userSpaceOnUse');
      marker.setAttribute('orient','auto');
      tip.setAttribute('d','M 3 2 L 7 5 L 3 8');
      marker.append(tip);defs.append(marker);
    }
    svg.append(defs);
    const width=216,height=72,nodes=graph.nodes;
    let camera={x:0,y:0,zoom:1};
    function project(event){
      const rect=scene.getBoundingClientRect();return {x:(event.clientX-rect.left)/camera.zoom,y:(event.clientY-rect.top)/camera.zoom};
    }
    function moveCamera(next){
      camera=next;viewport.dataset.zoom=String(camera.zoom);
      scene.style.transform=`translate(${camera.x}px, ${camera.y}px) scale(${camera.zoom})`;
      viewport.style.backgroundPosition=`${camera.x}px ${camera.y}px`;
      const dots=18*camera.zoom*2**Math.max(0,Math.ceil(Math.log2(8/(18*camera.zoom))));
      viewport.style.backgroundSize=`${dots}px ${dots}px`;
      viewport.dispatchEvent(new Event('camerachange'));
    }
    const bounds=()=>({left:Math.min(...nodes.map(n=>n.position.x))-38,top:Math.min(...nodes.map(n=>n.position.y))-38,
      right:Math.max(...nodes.map(n=>n.position.x+width))+38,bottom:Math.max(...nodes.map(n=>n.position.y+height))+38});
    const portOffset=(data,handle)=>{const ports=portsOf(data);return (ports.findIndex(p=>p.id===handle)-(ports.length-1)/2)*18};
    const links=[],ports=[],inlets=new Map();
    for(const item of nodes.filter(n=>hasInput(n.data))){
      const inlet=node('span','inlet');
      inlet.dataset.node=item.id;inlet.setAttribute('aria-hidden','true');
      scene.append(inlet);inlets.set(item.id,inlet);
    }
    function targetAt(event){
      return document.elementsFromPoint(event.clientX,event.clientY).find(el=>scene.contains(el)&&el.matches('.fx-inlet,.fx-node'));
    }
    function handles(data){return portsOf(data).map(p=>p.id)}
    function portName(handle){return handle==='false'?'否分支':handle==='true'?'是':'下游'}
    function connectionPort(item,handle){
      const start=node('button','socket');start.type='button';
      const title=item.data.title||titles[kindOf(item.data)];
      start.setAttribute('aria-label','连接'+title+'的'+portName(handle));
      start.dataset.node=item.id;start.dataset.port=handle==='false'?'otherwise':'next';ports.push({start,item,handle});scene.append(start);
      let preview=null,origin=null,hoverId='',inlet=null;
      function highlight(target){
        if(target===hoverId)return;
        if(inlet)delete inlet.dataset.receiving;
        hoverId=target;inlet=inlets.get(target);
        if(inlet&&canConnect(graph,item.id,target)&&!hasConnection(graph,item.id,handle,target))inlet.dataset.receiving='true';
      }
      const clear=()=>{
        preview?.remove();preview=null;highlight('');
        delete viewport.dataset.linking;
      };
      start.onpointerdown=event=>{
        if(event.button!==0)return;event.preventDefault();origin=[event.clientX,event.clientY];start.setPointerCapture(event.pointerId);
        viewport.dataset.linking='true';
        preview=document.createElementNS(svg.namespaceURI,'path');preview.setAttribute('class','fx-provisional');svg.append(preview);
      };
      start.onpointermove=event=>{
        if(!preview)return;
        const hit=targetAt(event);
        highlight(hit?.dataset.node||hit?.dataset.id||'');
        const end=project(event);
        const x1=parseFloat(start.style.left),y1=parseFloat(start.style.top);
        const {x:x2,y:y2}=end;
        const reach=Math.max(20,Math.abs(x2-x1)/2);
        preview.setAttribute('d',`M ${x1} ${y1} C ${x1+reach} ${y1}, ${x2-reach} ${y2}, ${x2} ${y2}`);
      };
      start.onpointerup=event=>{
        if(!preview)return;
        const target=targetAt(event);clear();
        if(Math.hypot(event.clientX-origin[0],event.clientY-origin[1])<6){onInsert(item.id,handle,start,null,true);return;}
        if(target)onConnect(item.id,handle,target.dataset.node||target.dataset.id);
      };
      start.onlostpointercapture=clear;
      start.onclick=event=>{if(event.detail===0)onInsert(item.id,handle,start,null,true);};
    }
    nodes.forEach(item=>handles(item.data).forEach(handle=>connectionPort(item,handle)));
    for(const edge of graph.edges){
      const from=nodes.findIndex(n=>n.id===edge.source),to=nodes.findIndex(n=>n.id===edge.target);
      if(from<0||to<0)continue;
      const handle=edge.sourceHandle||'source',branch=handle==='false',conditional=nodes[from].data.type==='if-else';
      const group=svgEl('g'),wire=svgEl('path'),hit=svgEl('path');
      group.setAttribute('class','fx-link');
      group.dataset.edge=edge.id;
      group.dataset.alternate=String(branch);
      group.dataset.selected=String(edge.id===selectedEdge);
      wire.setAttribute('class','fx-wire');hit.setAttribute('class','fx-wire-hit');
      const marker=tone=>'url(#'+markerPrefix+'-'+tone+')';
      const normal=marker(branch?'alternate':'default');
      wire.setAttribute('marker-end',edge.id===selectedEdge?marker('active'):normal);
      group.append(wire,hit);svg.append(group);
      const title=nodes[from].data.title||titles[kindOf(nodes[from].data)];
      const port=portsOf(nodes[from].data).find(p=>p.id===handle);
      const insert=button(conditional?(port?.label||''):'','insert',()=>onInsert(edge.source,handle,insert,edge.id),'add');
      function highlight(active){
        group.dataset.hover=String(active);
        wire.setAttribute('marker-end',active||edge.id===selectedEdge?marker('active'):normal);
      }
      hit.onclick=event=>{event.stopPropagation();onEdge(edge)};
      hit.onpointerenter=insert.onpointerenter=()=>highlight(true);
      hit.onpointerleave=insert.onpointerleave=()=>highlight(false);
      insert.onfocus=()=>highlight(true);insert.onblur=()=>highlight(false);
      insert.dataset.alternate=String(branch);
      insert.setAttribute('aria-label','在'+title+(branch?'的否分支':handle==='true'?'的是分支':'之后')+'插入节点');
      if(conditional)insert.classList.add('fx-port');
      scene.append(insert);
      links.push({from,to,wire,hit,insert,handle});
    }
    const sharedRoutes=new Map();
    for(const link of links){
      const key=link.from+':'+link.to;
      if(!sharedRoutes.has(key))sharedRoutes.set(key,[]);
      sharedRoutes.get(key).push(link);
    }
    for(const siblings of sharedRoutes.values()){
      siblings.forEach((link,index)=>link.laneOffset=(index-(siblings.length-1)/2)*24);
    }
    function paint(){
      for(const {id,position} of nodes){
        const inlet=inlets.get(id);
        if(inlet){inlet.style.left=position.x+'px';inlet.style.top=(position.y+height/2)+'px';}
      }
      for(const {start,item,handle} of ports){
        start.style.left=(item.position.x+width)+'px';
        start.style.top=(item.position.y+height/2+portOffset(item.data,handle))+'px';
        const port=portsOf(item.data).find(p=>p.id===handle);start.title='拖到目标节点新增连线，点击添加下游 · '+(port?.label||handle);
      }
      for(const {from,to,wire,hit,insert,handle,laneOffset} of links){
        const a=nodes[from].position,b=nodes[to].position;
        const x1=a.x+width,y1=a.y+height/2+portOffset(nodes[from].data,handle);
        const route=wireRoute(x1,y1,b.x,b.y+height/2,a,b,height,width,nodes,laneOffset);
        wire.setAttribute('d',route.path);hit.setAttribute('d',route.path);
        insert.style.left=route.x+'px';insert.style.top=route.y+'px';
      }
    }
    const choices=modelChoices();
    nodes.forEach((item,i)=>{
      const p=item.position,b=button('','node',null),kind=displayKind(item.data);
      const position=()=>{b.style.left=p.x+'px';b.style.top=p.y+'px'};
      const op={'contains':'包含','not contains':'不包含','is':'等于'}[item.data.cases?.[0]?.conditions?.[0]?.comparison_operator||'contains'];
      const descriptions={
        input:'用户输入',extract:{first:'保留首条',compact:'合成一段',list:'分条列出'}[item.data.format||'list'],
        model:'按规则处理',expert:window.QyExperts?.get(item.data.expert_id)?.name||'选择专家',tool:toolName(item.data.provider_id)||'选择能力',
        condition:(op||'匹配')+'「'+(item.data.cases?.[0]?.conditions?.[0]?.value||'确认')+'」',confirm:'等待人工确认',
        draft:{title:'标题和正文',checklist:'勾选清单',body:'输出正文'}[item.data.layout||'body'],
        template:'套用模板',replace:'查找并替换',each:'逐项套用格式',knowledge:'检索资料库'
      };
      const summary=kind==='answer'?(item.data.answer||'选择回复内容').replace(/\{\{#([\w-]+)\.(\w+)#\}\}/g,(_,id,field)=>(nodes.find(n=>n.id===id)?.data.title||'上游')+' / '+field):kind==='model'?modelCaption(item.data,choices):definition(item.data)?.title||descriptions[kind]||modernTitles[kind];
      const text=node('span','node-text');text.append(node('b','',displayName(item.data)),node('small','',summary||''));
      const mark=node('span','glyph fx-'+kind);mark.append(icon(kind));
      b.append(mark,text);b.setAttribute('aria-expanded',String(i===selected));b.setAttribute('aria-label','编辑节点 '+(item.data.title||titles[kind]));
      let drag=null,ignoreClick=false;
      if(selection.has(item.id))b.dataset.multi='true';
      b.onpointerdown=e=>{if(e.button!==0||viewport.dataset.hand==='true')return;ignoreClick=false;drag={id:e.pointerId,x:e.clientX,y:e.clientY,startX:p.x,startY:p.y,others:selection.has(item.id)?nodes.filter(n=>n!==item&&selection.has(n.id)).map(n=>({n,x:n.position.x,y:n.position.y})):[]};b.setPointerCapture(e.pointerId);};
      b.oncontextmenu=e=>{e.preventDefault();onQuick(i,b)};
      b.onpointermove=e=>{
        if(!drag||drag.id!==e.pointerId)return;
        const dx=(e.clientX-drag.x)/camera.zoom,dy=(e.clientY-drag.y)/camera.zoom;
        if(!ignoreClick&&Math.hypot(dx,dy)<4)return;
        ignoreClick=true;p.x=Math.round((drag.startX+dx)/4)*4;p.y=Math.round((drag.startY+dy)/4)*4;
        for(const o of drag.others){o.n.position.x=o.x+p.x-drag.startX;o.n.position.y=o.y+p.y-drag.startY;const face=scene.querySelector('.fx-node[data-id="'+CSS.escape(o.n.id)+'"]');face.style.left=o.n.position.x+'px';face.style.top=o.n.position.y+'px'}
        position();paint();
      };
      b.onpointerup=()=>{if(drag&&ignoreClick)onMove();drag=null};
      b.onpointercancel=()=>{if(drag){p.x=drag.startX;p.y=drag.startY;for(const o of drag.others){o.n.position.x=o.x;o.n.position.y=o.y;const face=scene.querySelector('.fx-node[data-id="'+CSS.escape(o.n.id)+'"]');face.style.left=o.x+'px';face.style.top=o.y+'px'}position();paint()}drag=null};
      b.onclick=e=>{if(!ignoreClick||e.detail===0){if(e.shiftKey||e.ctrlKey||e.metaKey){const picked=new Set(selection);if(picked.has(item.id))picked.delete(item.id);else picked.add(item.id);onSelectMany(picked)}else onSelect(i)}ignoreClick=false};
      b.dataset.id=item.id;b.dataset.index=String(i);
      position();scene.append(b);
    });
    viewport.camera=()=>({...camera});viewport.restore=moveCamera;viewport.bounds=bounds;
    viewport.setZoom=(value,x=viewport.clientWidth/2,y=viewport.clientHeight/2)=>{
      const zoom=Math.max(.03,Math.min(1.75,value)),ratio=zoom/camera.zoom;
      moveCamera({x:x+(camera.x-x)*ratio,y:y+(camera.y-y)*ratio,zoom});
    };
    viewport.center=(x,y,zoom=camera.zoom)=>moveCamera({x:viewport.clientWidth/2-x*zoom,y:viewport.clientHeight/2-y*zoom,zoom});
    viewport.fit=()=>{
      const {left,top,right,bottom}=bounds();
      const zoom=Math.max(.03,Math.min(1,(viewport.clientWidth-28)/(right-left),(viewport.clientHeight-62)/(bottom-top)));
      viewport.center((left+right)/2,(top+bottom)/2,zoom);
    };
    let pan=null,marquee=null,selectionOrigin=null;
    viewport.addEventListener('pointerdown',e=>{
      if(!e.shiftKey||e.button!==0||viewport.dataset.hand==='true'||e.target.closest('button,path'))return;e.stopImmediatePropagation();e.preventDefault();
      selectionOrigin=project(e);marquee=node('div','marquee');scene.append(marquee);viewport.setPointerCapture(e.pointerId);
    },true);
    viewport.addEventListener('pointermove',e=>{if(!selectionOrigin)return;const {x,y}=project(e);Object.assign(marquee.style,{left:Math.min(x,selectionOrigin.x)+'px',top:Math.min(y,selectionOrigin.y)+'px',width:Math.abs(x-selectionOrigin.x)+'px',height:Math.abs(y-selectionOrigin.y)+'px'})});
    viewport.addEventListener('pointerup',()=>{if(!selectionOrigin)return;const r=marquee.getBoundingClientRect(),picked=new Set();for(const b of scene.querySelectorAll('.fx-node')){const n=b.getBoundingClientRect();if(n.right>=r.left&&n.left<=r.right&&n.bottom>=r.top&&n.top<=r.bottom)picked.add(b.dataset.id)}marquee.remove();selectionOrigin=null;onSelectMany(picked)});
    viewport.addEventListener('pointercancel',()=>{marquee?.remove();selectionOrigin=null});
    viewport.addEventListener('pointerdown',e=>{
      if(!e.isPrimary||(e.button!==1&&(e.button!==0||e.target.closest('button,path')&&viewport.dataset.hand!=='true')))return;
      pan={id:e.pointerId,x:e.clientX,y:e.clientY,camera};viewport.setPointerCapture(e.pointerId);viewport.focus({preventScroll:true});viewport.dataset.panning='true';e.preventDefault();
    });
    viewport.onpointermove=e=>{if(pan?.id===e.pointerId)moveCamera({x:pan.camera.x+e.clientX-pan.x,y:pan.camera.y+e.clientY-pan.y,zoom:camera.zoom});};
    viewport.onpointerup=viewport.onpointercancel=viewport.onlostpointercapture=e=>{if(pan?.id===e.pointerId){pan=null;delete viewport.dataset.panning;}};
    viewport.addEventListener('wheel',e=>{
      e.preventDefault();
      if(e.ctrlKey||e.metaKey){const r=viewport.getBoundingClientRect();viewport.setZoom(camera.zoom*(e.deltaY<0?1.12:1/1.12),e.clientX-r.left,e.clientY-r.top);return;}
      const unit=e.deltaMode===1?16:e.deltaMode===2?viewport.clientHeight:1;
      moveCamera({x:camera.x-(e.shiftKey&&!e.deltaX?e.deltaY:e.deltaX)*unit,y:camera.y-(e.shiftKey?0:e.deltaY)*unit,zoom:camera.zoom});
    },{passive:false});
    viewport.onkeydown=e=>{
      const directions={ArrowLeft:[48,0],ArrowRight:[-48,0],ArrowUp:[0,48],ArrowDown:[0,-48]},direction=directions[e.key];
      if(e.target!==viewport||!direction)return;e.preventDefault();moveCamera({x:camera.x+direction[0],y:camera.y+direction[1],zoom:camera.zoom});
    };
    paint();return viewport;
  }

  window.renderFlowStudio=function renderFlowStudio(container,api,initialFlowId){
    const state=api.state;
    let focusId='',insertFrom='',insertPort='source',insertEdge='',anchorRect=null,history=[],future=[],savedDraft;
    let panel='',editIndex=-1,trialInput='',batchText='',trial=null,approved=-1,runController=null,runEvents=[],trialFields={},previewSession={},singleId='',hand=false,inspectorTab='设置',paletteTab='节点',edgeId='',saveState='草稿已保存',saveSeq=0,nav=[];
    let selection=new Set(),copied=null,showMap=false,contextIndex=-1,previewHistory=[];
    const current=()=>state.employees.find(i=>i.id===focusId)||state.employees[0];
    const draftState=({graph,environmentVariables,conversationVariables,variableTypes})=>structuredClone({graph,environmentVariables,conversationVariables,variableTypes});
    function availableVariables(graph,id){
      const options=variablesFor(graph,id),root=current();
      for(const [scope,title,values] of [['env','流程常量',root.environmentVariables],['conversation','会话变量',root.conversationVariables]]){
        for(const [key,value] of Object.entries(values||{}))options.push([scope+'.'+key,title+' / '+key+' · '+(Array.isArray(value)?'array':typeof value)]);
      }
      let outer=root.graph;
      for(const containerId of nav){
        const parent=outer.nodes.find(n=>n.id===containerId);if(!parent?.data.graph)break;
        for(const key of ['item','index'])options.push([containerId+'.'+key,displayName(parent.data)+' / '+key]);
        for(const option of variablesFor(outer,containerId))if(!options.some(([path])=>path===option[0]))options.push(option);
        outer=parent.data.graph;
      }
      return options;
    }
    const editing=()=>{const top=current();let graph=top.graph;for(const id of nav){const inner=graph.nodes.find(n=>n.id===id)?.data.graph;if(!inner)break;graph=inner}return nav.length?{...top,graph}:top};
    const save=async()=>{
      const seq=++saveSeq;saveState='正在保存…';paintStatus();
      try{await api.save();if(seq===saveSeq)saveState='草稿已保存';}
      catch{if(seq===saveSeq)saveState='保存失败 · 重试';}
      paintStatus();
    };
    function paintStatus(){const el=container.querySelector('.fx-save-state');if(el)el.textContent=saveState}
    function paintHistory(){
      for(const [action,stack] of [['undo',history],['redo',future]]){
        const control=container.querySelector('[data-flow-history="'+action+'"]');if(control)control.disabled=!stack.length;
      }
    }
    const persist=(message,remember=true)=>{
      const root=current();
      if(remember&&savedDraft){history.push(savedDraft);if(history.length>40)history.shift();future=[]}
      savedDraft=draftState(root);trial=null;approved=-1;runEvents=[];
      if(root.assistantPreview)delete root.assistantPreview.trial;
      paintHistory();void save();if(message)api.toast?.(message);
    };
    function undo(redo=false){
      const from=redo?future:history,to=redo?history:future;if(!from.length)return;
      const person=current();
      to.push(draftState(person));Object.assign(person,from.pop());nav=[];editIndex=-1;panel='';previewSession={};persist('',false);render();
    }
    const closeEditor=()=>{panel='';editIndex=-1;singleId='';render()};
    function openPanel(which){panel=panel===which?'':which;editIndex=-1;singleId='';anchorRect=null;inspectorTab='设置';render();}
    function switchPerson(id,configure=false){
      const blocked=id&&api.workflowBlockReason(id);
      if(blocked){api.toast(blocked);id='';configure=false}
      runController?.abort();runController=null;focusId=id;history=[];future=[];nav=[];selection.clear();saveState='草稿已保存';
      if(id){const p=current();window.QyFlowVersions?.prepare(p);ensureGraph(p);savedDraft=draftState(p);}
      const preview=id?current()?.assistantPreview:null;
      panel=configure?'node':preview?'test':'';editIndex=configure?1:-1;
      trial=preview?.trial||null;runEvents=trial?.nodeRuns||[];trialFields=preview?{user_input:preview.sample}:{};
      previewSession={};previewHistory=[];approved=-1;trialInput=preview?.sample||'';batchText='';singleId='';inspectorTab='设置';render();
    }
    function row(...children){const e=node('div','row');e.append(...children);return e}
    function saveBtn(text,fn){return button(text,'primary',fn)}
    function editorShell(heading){
      const el=node('div','editor');const h=node('div','editor-head');
      const close=button('','icon-btn',closeEditor,'x');close.setAttribute('aria-label','收起面板');
      h.append(node('h4','editor-title',heading),close);el.append(h);return el;
    }
    function profileEditor(person){
      const isNew=panel==='new',e=editorShell(isNew?'创建工作流':'工作流设置');
      const title=input(isNew?'':person.name,32),desc=input(isNew?'':person.description,100,true);
      title.placeholder='例如，周报助理';desc.placeholder='例如，根据本周进展，写一份先列风险的周报。';title.required=true;
      const f=node('form','form');f.append(label('名称',title),label('职责',desc));
      const recipe=select([['chat','对话流 · 用户输入 → LLM → 直接回复'],['task','任务流 · 用户输入 → LLM → 输出'],['blank','空白任务流'],['extract','清单任务流']],'chat');
      if(isNew)f.insertBefore(label('起始流程',recipe),f.firstChild);
      const assistant=document.createElement('input');assistant.type='checkbox';assistant.checked=!!person?.features?.assistantRouting;
      if(!isNew&&person.flowMode==='chat'){
        const preference=node('label','assistant-routing'),copy=node('span','');
        copy.append(node('strong','','允许助理按需求选用'),node('small','','发布后，助理可在对话中选用此文本流程。'));
        assistant.setAttribute('aria-label','允许助理按需求选用');preference.append(assistant,copy);f.append(preference);
      }
      const go=saveBtn(isNew?'创建并编辑节点':'保存',null);go.type='submit';f.append(row(go));
      f.addEventListener('submit',async ev=>{
        ev.preventDefault();if(!title.value.trim()){title.focus();return}
        const data={name:title.value.trim(),description:desc.value.trim()};
        go.disabled=true;
        if(isNew){
          const created=createWorkflow(data.name,data.description,recipe.value),id=created.id;
          state.employees.push(created);
          try{await api.save()}catch{state.employees=state.employees.filter(item=>item!==created);go.disabled=false;return}
          if(e.isConnected)switchPerson(id,recipe.value!=='blank');
        }else{
          const before={name:person.name,description:person.description,features:person.features};Object.assign(person,data);
          if(assistant.isConnected)person.features={...person.features,assistantRouting:assistant.checked};
          try{await api.save()}catch{Object.assign(person,before);go.disabled=false;return}
          if(e.isConnected)closeEditor();
        }
      });
      e.append(f);return e;
    }
    function editNode(person){
      const graph=person.graph,item=graph.nodes[editIndex];if(!item)return null;
      const data=item.data,kind=displayKind(data),meta=definition(data);
      const e=editorShell(displayName(data)),tabs=node('div','inspector-tabs');
      for(const tab of ['设置','上次运行']){
        const b=button(tab,'tab',()=>{inspectorTab=tab;render()});b.setAttribute('aria-pressed',String(inspectorTab===tab));tabs.append(b)
      }
      e.append(tabs);
      if(inspectorTab==='上次运行'){
        const rec=[...runEvents].reverse().find(r=>r.nodeId===item.id);
        if(!rec)e.append(node('p','note','此节点还没有运行记录。'));
        else {e.append(node('p','note',rec.status+(rec.elapsedMs!=null?' · '+rec.elapsedMs+' ms':'')));
          for(const [title,value] of [['输入',rec.input],['输出',rec.output??rec.text],['错误',rec.error]])if(value!=null)e.append(node('strong','field-name',title),node('pre','output',typeof value==='string'?value:JSON.stringify(value,null,2)));
        }
        return e;
      }
      const f=node('form','form'),title=input(displayName(data),60);title.required=true;f.append(label('节点名称',title));e.append(f);
      const edits=[()=>{data.title=title.value.trim()}],variableFields=[];
      function field(name,el,commit){f.append(label(name,el));edits.push(()=>commit(el.value));return el}
      function textField(name,value,commit,multi=false){return field(name,input(value,12000,multi),commit)}
      function binding(name,value,commit,optional=false){
        const options=availableVariables(graph,item.id);
        if(optional)options.unshift(['','到达本节点的结果']);
        if(value&&!options.some(([id])=>id===value))options.unshift([value,'待修复 · '+value]);
        return field(name,select(options,value||options[0]?.[0]),v=>commit(v?v.split('.'):[]));
      }
      function templateField(name,value,apply){
        const control=QyFlowTemplateField.create(name,value,availableVariables(graph,item.id));
        f.append(control.element);edits.push(()=>{const text=control.value();if(text.length>12000)throw Error(name+'不能超过 12,000 字符。');apply(text)});
      }
      function modelField(){
        const choices=modelChoices();let chosen=chosenModel(data,choices),changed=false;
        const section=node('div','label'),pick=button(modelCaption(data,choices),'model-control',null,'chev');
        pick.setAttribute('aria-label','选择节点模型');pick.disabled=!choices.length;
        const caption=node('span','field-name','模型');section.append(caption,pick);f.append(section);
        if(!choices.length){
          const connect=button('连接模型','outline',()=>{
            const dialog=document.getElementById('qy-settings');
            window.QySettings?.open('model');
            if(!dialog)return;
            const back=()=>{dialog.removeEventListener('close',back);if(container.isConnected&&panel==='node')render();};
            dialog.addEventListener('close',back);
          });
          f.append(connect);
        }
        const setLabel=()=>{pick.replaceChildren(node('span','',chosen.label),icon('chev'))};
        if(chosen)setLabel();
        QyChoiceMenu.attach(pick,{compact:true,items:()=>choices,selected:()=>chosen?.key,onSelect:key=>{
          chosen=choices.find(model=>model.key===key);changed=true;setLabel();commit(false);
        }});
        edits.push(()=>{if(changed)data.model={...data.model,provider_id:chosen.providerId,name:chosen.modelId};});
      }
      function editorList(name,items,draw,add){
        const area=node('section','field-list');area.append(node('h5','field-name',name));
        items.forEach((entry,i)=>{const box=node('div','field-box');draw(box,entry,i);
          const remove=button('移除','quiet',()=>{items.splice(i,1);persist();render()});box.append(remove);area.append(box)});
        area.append(button('＋ 添加'+name,'quiet',()=>{items.push(add());persist();render()}));f.append(area);
      }
      function localField(box,name,el,callback){box.append(label(name,el));edits.push(()=>callback(el.value))}
      function variableName(box,name,entry,max){
        const control=input(entry.variable,max);
        box.append(label(name,control));variableFields.push({control,entry});
      }
      function expertField(name,id,set){
        const all=window.QyExpertCatalog||[],enabled=state.enabledExtensions||[];
        const s=select([['','通用助理'],...all.filter(x=>enabled.includes(x.id)||x.id===id).map(x=>[x.id,x.name])],id||'');
        field(name,s,set);
        const search=input('',70);search.type='search';search.placeholder='查找市场专家';search.setAttribute('aria-label','查找专家');
        const list=node('div','expert-results'),details=node('details','wiring');details.append(node('summary','','从市场选择专家'),search,list);
        function listExperts(){list.replaceChildren();const q=search.value.trim().toLowerCase();
          for(const x of all.filter(x=>(x.name+' '+(x.summary||x.description||'')+' '+(x.tags||[]).join(' ')).toLowerCase().includes(q)).slice(0,20)){
            const b=button(x.name,'choice',async()=>{try{if(!enabled.includes(x.id))await api.toggleExpert(x.id,true);set(x.id);persist();render()}catch(err){api.toast(err.message)}});
            b.title=x.description||x.summary||'';b.append(node('small','',enabled.includes(x.id)?'选用':'加入并选用'));list.append(b)
          }
          if(!list.childElementCount)list.append(node('small','note','没有匹配的专家'));
        }
        details.ontoggle=()=>{if(details.open){listExperts();search.focus()}};search.oninput=listExperts;f.append(details)
      }
      if(meta){
        for(const spec of meta.fields||[]){
          const v=data[spec.key],set=value=>{data[spec.key]=value};
          if(spec.kind==='selector')binding(spec.label,Array.isArray(v)?v.join('.'):v,set);
          else if(spec.kind==='select')field(spec.label,select(spec.options||[],String(v??'')),set);
          else if(spec.kind==='number'){const x=input(String(v??''));x.type='number';field(spec.label,x,s=>set(Number(s)))}
          else if(spec.kind==='json'&&window.QyFlowNodes.fieldEditor){const structured=window.QyFlowNodes.fieldEditor(spec,v,availableVariables(graph,item.id));f.append(structured.element);edits.push(()=>set(structured.read()))}
          else if(spec.kind==='json'){textField(spec.label,JSON.stringify(v??{},null,2),s=>set(JSON.parse(s)),true)}
          else if(spec.kind==='expert')expertField(spec.label,v,set);
          else if(spec.kind==='extensions'){
            const section=node('section','field-list');section.append(node('h5','field-name',spec.label));
            for(const [id,name] of toolOptions(state)){const box=document.createElement('input');box.type='checkbox';box.checked=Array.isArray(v)&&v.includes(id);box.value=id;section.append(label(name,box))}
            if(!section.querySelector('input'))section.append(node('p','note','尚未启用可调用的扩展。'));
            f.append(section);edits.push(()=>set([...section.querySelectorAll('input:checked')].map(b=>b.value)));
          }else if(spec.kind==='textarea')templateField(spec.label,v??'',set);
          else textField(spec.label,v??'',set);
        }
      }else if(kind==='input'||kind==='schedule'){
        if(person.flowMode==='task'&&!nav.length){const mode=select([['start','用户输入'],['trigger-schedule','定时触发']],data.type);f.append(label('开始方式',mode));mode.onchange=()=>{data.type=mode.value;data.title=mode.value==='start'?'用户输入':'定时触发';if(mode.value==='trigger-schedule'){data.frequency||='daily';data.time||='09:00';data.weekday??=1;data.input||='执行本次定时任务。'}persist();render()}}
        if(kind==='schedule'){
          field('频率',select([['daily','每天'],['weekdays','工作日'],['weekly','每周']],data.frequency||'daily'),v=>data.frequency=v);
          const time=input(data.time||'09:00');time.type='time';field('执行时间',time,v=>data.time=v);
          field('每周执行日',select(['周日','周一','周二','周三','周四','周五','周六'].map((v,i)=>[String(i),v]),String(data.weekday??1)),v=>data.weekday=Number(v));
          textField('任务内容',data.input||'',v=>data.input=v,true);f.append(node('p','note','按本机时区，在客户端开启时触发。'));
        }else{
        data.variables||=[];editorList('输入字段',data.variables,(box,v)=>{
          variableName(box,'变量名',v,48);
          localField(box,'显示名称',input(v.label,48),s=>{v.label=s});
          localField(box,'字段类型',select([['text','短文本'],['paragraph','长文本'],['number','数字'],['boolean','布尔'],['select','选项'],['object','对象'],['file','单文件'],['file-list','文件列表']],v.type||'paragraph'),s=>v.type=s);
          if(v.type==='select')localField(box,'选项（每行一个）',input((v.options||[]).join('\n'),1000,true),s=>v.options=s.split('\n').map(i=>i.trim()).filter(Boolean));
          const required=document.createElement('input');required.type='checkbox';required.checked=v.required!==false;box.append(label('必填',required));edits.push(()=>v.required=required.checked);
        },()=>({variable:'field_'+uid().slice(0,5),label:'新字段',type:'text',required:true}));
        }
      }else if(kind==='model'||kind==='expert'){
        if(kind==='expert')expertField('使用专家',data.expert_id,s=>data.expert_id=s);
        modelField();
        data.prompt_template||=[];function put(role,text){const p=data.prompt_template.find(p=>p.role===role);if(p)p.text=text;else data.prompt_template.push({role,text})}
        templateField(kind==='expert'?'处理规则':'系统提示词',systemText(data),s=>put('system',s));
        templateField('用户消息',userTemplate(data)||'{{#__incoming__.text#}}',s=>put('user',s));
        const advanced=node('details','wiring');advanced.append(node('summary','','模型参数与输出格式'));
        const params={...data.model?.completion_params};
        for(const [key,name,min,max,step] of [['temperature','温度',0,2,.1],['top_p','Top P',0,1,.05],['max_tokens','最大输出 token',1,128000,1]]){
          const x=input(String(params[key]??''));x.type='number';x.min=min;x.max=max;x.step=step;x.placeholder='使用模型默认值';advanced.append(label(name,x));
          edits.push(()=>{if(x.value==='')delete params[key];else{const n=Number(x.value);if(!x.checkValidity()||!Number.isFinite(n))throw Error('请检查'+name);params[key]=n}
            data.model={...data.model,completion_params:{...params}}});
        }
        const structured=document.createElement('input');structured.type='checkbox';structured.checked=!!data.structured_output_enabled;
        advanced.append(label('结构化输出',structured));const schema=input(JSON.stringify(data.structured_output?.schema||{type:'object',properties:{}},null,2),12000,true);
        const schemaLabel=label('输出 JSON Schema',schema);schemaLabel.hidden=!structured.checked;advanced.append(schemaLabel);
        structured.onchange=()=>{schemaLabel.hidden=!structured.checked};edits.push(()=>{data.structured_output_enabled=structured.checked;if(structured.checked)data.structured_output={schema:JSON.parse(schema.value)}});
        f.append(advanced);
      }else if(kind==='template'||kind==='answer'||kind==='each'){
        const key=kind==='answer'?'answer':'template',name=kind==='answer'?'回复内容':kind==='each'?'每项格式':'文本模板';
        templateField(name,data[key]||'{{上一步}}',s=>data[key]=s);
      }else if(kind==='extract')field('整理方式',select([['list','分条列出'],['first','保留第一条'],['compact','合成一段']],data.format||'list'),v=>data.format=v);
      else if(kind==='replace'){textField('查找文字',data.find,s=>data.find=s);textField('替换为',data.replacement,s=>data.replacement=s)}
      else if(kind==='knowledge'){textField('检索词',data.query||'',s=>data.query=s);f.append(node('p','note','按关键词查找本机资料库。留空时使用所选变量或上一步正文。'))}
      else if(kind==='condition'){
        data.cases||=[];for(const [i,c] of data.cases.entries()){
          f.append(node('h5','field-name',i?'ELIF '+i:'IF'));
          field('条件组合',select([['and','全部满足'],['or','任一满足']],c.logical_operator||'and'),v=>c.logical_operator=v);
          for(const test of c.conditions||[]){
            binding('判断内容',test.variable_selector?.join('.')||'sys.query',v=>test.variable_selector=v);
            field('匹配方式',select([['contains','包含'],['not contains','不包含'],['is','等于'],['not is','不等于'],['>','大于'],['<','小于'],['empty','为空']],test.comparison_operator||'contains'),v=>test.comparison_operator=v);
            textField('匹配文字',String(test.value??''),v=>test.value=v);
          }
          f.append(button('添加条件','quiet',()=>{c.conditions.push({variable_selector:['sys','query'],comparison_operator:'contains',value:''});persist();render()}));
        }
        f.append(button('添加 ELIF','quiet',()=>{data.cases.push({case_id:uid(),logical_operator:'and',conditions:[{variable_selector:['sys','query'],comparison_operator:'contains',value:''}]});persist();render()}));
      }else if(kind==='tool'){
        const opts=toolOptions(state);if(data.provider_id&&!opts.some(x=>x[0]===data.provider_id))opts.push([data.provider_id,'未启用 · '+toolName(data.provider_id)]);
        field('使用能力',select([['','选择已启用的能力'],...opts],data.provider_id||''),v=>{data.provider_id=v;data.tool_name=v});
        templateField('工具输入',data.input_template||'{{上一步}}',value=>data.input_template=value);
        const available=marketTools().filter(([id])=>!state.enabledExtensions.includes(id));
        if(available.length){
          const choices=select(available.map(([id,x])=>[id,x.name]),available[0][0]),tools=node('details','wiring');
          tools.append(node('summary','','从市场选用工具'),label('市场工具',choices),button('安装并选用','outline',async evt=>{
            const b=evt.currentTarget;b.disabled=true;const id=choices.value;
            try{await enableTool(id);if(!b.isConnected)return;data.provider_id=id;data.tool_name=id;persist();render()}
            catch(err){api.toast(err.message)}finally{b.disabled=false}
          }));f.append(tools);
        }
      }else if(kind==='draft'){
        data.outputs||=[];editorList('输出字段',data.outputs,(box,v)=>{
          variableName(box,'结果名称',v,50);
          const opts=[['','到达本节点的结果'],...availableVariables(graph,item.id)];
          localField(box,'输出来源',select(opts,(v.value_selector||[]).join('.')),s=>v.value_selector=s?s.split('.'):[]);
        },()=>({variable:'result_'+(data.outputs.length+1),value_selector:[]}));
        if(!person.flowMode||data.layout!=='body')field('输出格式',select([['body','正文'],['title','标题和正文'],['checklist','勾选清单']],data.layout||'body'),v=>data.layout=v);
      }else if(kind==='loop'||kind==='iteration'){
        if(kind==='iteration'){binding('迭代数组',data.iterator_selector?.join('.'),v=>data.iterator_selector=v);textField('并发数',String(data.parallel_nums||1),v=>data.parallel_nums=Math.max(1,Math.min(8,Number(v)||1)))}
        else{textField('轮次上限',String(data.loop_count||5),v=>data.loop_count=Math.max(1,Math.min(100,Number(v)||1)));
          textField('退出条件',JSON.stringify(data.break_conditions||[],null,2),s=>data.break_conditions=JSON.parse(s),true)}
        f.append(button('编辑子画板','outline',()=>{nav.push(item.id);resetCanvasPreview()}));
      }else if(kind==='confirm'){
        data.fields||=[];editorList('表单字段',data.fields,(box,v)=>{
          variableName(box,'字段名',v,50);
          localField(box,'显示名称',input(v.label,50),s=>v.label=s);localField(box,'字段类型',select([['text','文本'],['number','数字'],['boolean','布尔']],v.type||'text'),s=>v.type=s);
          const required=document.createElement('input');required.type='checkbox';required.checked=v.required!==false;box.append(label('必填',required));edits.push(()=>v.required=required.checked);
        },()=>({variable:'field_'+uid().slice(0,5),label:'填写意见',type:'text',required:true}));
        data.actions||=[{id:'source',title:'确认并继续'}];
        editorList('处理按钮',data.actions,(box,a)=>{localField(box,'按钮文字',input(a.title,40),s=>a.title=s)},()=>({id:uid(),title:'退回'}));
      }
      if(['llm','agent','agent-v2','tool','code','http-request','template-transform','document-extractor','question-classifier','parameter-extractor','list-operator'].includes(data.type)){
        const policy=document.createElement('details');policy.append(node('summary','field-name','失败处理'));f.append(policy);
        const strategy=select([['','停止运行'],['fail-branch','沿失败分支继续'],['default-value','使用默认值']],data.error_strategy||'');
        localField(policy,'发生错误时',strategy,value=>{if(value)data.error_strategy=value;else delete data.error_strategy});
        const fallback=input(JSON.stringify(Object.fromEntries((data.default_value||[]).map(v=>[v.key,v.value]))),4000,true);
        const defaults=label('默认输出（JSON 对象）',fallback);policy.append(defaults);
        defaults.hidden=strategy.value!=='default-value';
        edits.push(()=>{
          if(strategy.value!=='default-value')return;
          const values=JSON.parse(fallback.value);
          if(!values||typeof values!=='object'||Array.isArray(values)||!Object.keys(values).length)throw Error('请填写至少一个默认输出字段。');
          data.default_value=Object.entries(values).map(([key,value])=>({key,value}));
        });
        strategy.addEventListener('change',()=>{defaults.hidden=strategy.value!=='default-value';if(defaults.hidden&&commit(false))render()});
        const repeatable=!['agent','agent-v2','tool'].includes(data.type)&&(data.type!=='http-request'||['GET','HEAD'].includes(data.method));
        if(repeatable){
          const retries=input(String(data.retry_config?.max_retries||0));retries.type='number';retries.min='0';retries.max='5';
          localField(policy,'失败后重试次数',retries,value=>{
            const count=Number(value);if(!Number.isInteger(count)||count<0||count>5)throw Error('重试次数须为 0 到 5。');
            if(count)data.retry_config={...data.retry_config,retry_enabled:true,max_retries:count};else delete data.retry_config;
          });
        }
      }
      const error=node('p','error');error.hidden=true;f.append(error);
      function commit(close){
        const names=new Set(),renames=new Map(),assignments=[];
        if(!title.value.trim()){error.textContent='请填写节点名称。';error.hidden=false;return false}
        for(const {control,entry} of variableFields){
          const name=kind==='input'?control.value:control.value.trim();
          const changed=entry.variable!==name;
          const malformed=kind==='input'?!/^[\p{L}_][\p{L}\p{N}_-]*$/u.test(name):/[.#{}\s]/u.test(name);
          if(!name||names.has(name)||['constructor','prototype','__proto__'].includes(name)||changed&&malformed){
            error.textContent='请填写有效且唯一的变量名。';error.hidden=false;return false;
          }
          names.add(name);
          if(changed){
            assignments.push([entry,name]);
            if(entry.variable)renames.set(entry.variable,name);
          }
        }
        const old=structuredClone(data);
        try{for(const apply of edits)apply();error.hidden=true}
        catch(err){for(const key of Object.keys(data))delete data[key];Object.assign(data,old);error.textContent=err.message;error.hidden=false;return false}
        if(renames.size){
          let cursor=current().graph,parentData;
          for(const id of nav){parentData=cursor.nodes.find(n=>n.id===id)?.data;cursor=parentData?.graph;if(!cursor)break}
          window.QyFlowVersions?.renameReferences(graph,item.id,renames,parentData);
        }
        for(const [entry,name] of assignments)entry.variable=name;
        if(JSON.stringify(old)!==JSON.stringify(data))persist();
        const face=container.querySelector('.fx-node[data-id="'+CSS.escape(item.id)+'"]');
        if(face){face.querySelector('b').textContent=displayName(data);if(kind==='model')face.querySelector('small').textContent=modelCaption(data,modelChoices());}
        if(close)render();return true;
      }
      f.onchange=()=>{commit(false)};
      const go=saveBtn('保存设置',null);go.type='submit';f.append(go);f.onsubmit=ev=>{ev.preventDefault();commit(true)};
      const step=button('运行此节点','outline',()=>{if(!commit(false))return;singleId=item.id;panel='test';render()},'play');
      e.querySelector('.fx-editor-head').insertBefore(step,e.querySelector('.fx-editor-head .fx-icon-btn'));
      const next=node('div','next');
      const parents=[...new Set(graph.edges.filter(edge=>edge.target===item.id).map(edge=>edge.source))];
      if(parents.length>1){
        const upstream=node('div','next');
        upstream.append(node('h5','field-name','上游节点'),node('p','note','汇合后可分别引用每个上游的输出。'));
        for(const id of parents){
          const index=graph.nodes.findIndex(n=>n.id===id);
          if(index>=0)upstream.append(button(displayName(graph.nodes[index].data),'quiet',()=>selectNode(index)));
        }
        e.append(upstream);
      }
      next.append(node('h5','field-name','下一步'));
      for(const out of portsOf(data)){
        const box=node('div','case-next');
        if(portsOf(data).length>1)box.append(node('small','field-name',out.label));
        const edges=graph.edges.filter(x=>fromPort(x,item.id,out.id));
        for(const edge of edges){const target=graph.nodes.find(n=>n.id===edge.target);if(target)box.append(button(displayName(target.data),'quiet',()=>selectNode(graph.nodes.indexOf(target))))}
        box.append(button(edges.length?'添加并行节点':'添加下游节点','quiet',evt=>openPalette(item.id,out.id,evt.currentTarget,null,true),'add'));
        next.append(box);
      }
      if(portsOf(data).length)e.append(next);
      if(!['input','draft','schedule'].includes(kind)){
        const actions=node('div','node-actions'),movable=graph.nodes.filter(n=>!['start','end'].includes(n.data.type)),index=movable.indexOf(item);
        if(!person.flowMode){
          for(const [txt,delta] of [['前移',-1],['后移',1]]){const other=movable[index+delta];const b=button(txt,'quiet',()=>{const k=graph.nodes.indexOf(other);[graph.nodes[k],graph.nodes[editIndex]]=[item,other];editIndex=k;persist();render()});b.disabled=!other;actions.append(b)}
        }
        actions.append(button('删除节点','danger',()=>deleteOne(graph,item)));e.append(actions);
      }
      return e;
    }
    let parallel=false;
    function selectNode(i){selection.clear();panel='node';editIndex=i;singleId='';inspectorTab='设置';render()}
    function connectNodes(graph,source,handle,target){
      if(runController)return false;
      if(!canConnect(graph,source,target)){
        api.toast('不能连向开始节点、节点自身，或形成回路。');return false;
      }
      if(hasConnection(graph,source,handle,target))return false;
      graph.edges.push({id:uid(),source,target,sourceHandle:handle,targetHandle:'target'});
      return true;
    }
    function openPalette(id,port,anchor,edge,branch=false){
      insertFrom=id;insertPort=port;insertEdge=edge||'';parallel=branch;anchorRect=anchor?.getBoundingClientRect();paletteTab='节点';panel='add';render();container.querySelector('.fx-picker input')?.focus({preventScroll:true});
    }
    function rebind(data,previous,next,field='text'){
      function walk(value){
        if(typeof value==='string')return value.split('{{#'+previous+'.text#}}').join('{{#'+next+'.'+field+'#}}');
        if(Array.isArray(value)){if(value.length===2&&value[0]===previous&&value[1]==='text')return [next,field];return value.map(walk)}
        if(value&&typeof value==='object')return Object.fromEntries(Object.entries(value).map(([k,v])=>[k,walk(v)]));
        return value;
      }
      Object.assign(data,walk(data));
    }
    function deleteOne(graph,item){
      if(['start','end','trigger-schedule'].includes(item.data.type))return;
      const incoming=graph.edges.filter(e=>e.target===item.id),outgoing=graph.edges.filter(e=>e.source===item.id);
      if(incoming.length===1&&outgoing.length===1&&portsOf(item.data).length===1){
        const edge=incoming[0],child=outgoing[0].target,target=graph.nodes.find(n=>n.id===child);
        if(target){
          rebind(target.data,item.id,edge.source);
          if(!hasConnection(graph,edge.source,edge.sourceHandle||'source',child))edge.target=child;
        }
      }
      graph.edges=graph.edges.filter(e=>e.source!==item.id&&e.target!==item.id);
      graph.nodes=graph.nodes.filter(n=>n!==item);
      persist('节点已移除');closeEditor()
    }
    function copySelected(graph){
      const ids=selection.size?selection:new Set([graph.nodes[editIndex]?.id]);
      const nodes=graph.nodes.filter(n=>ids.has(n.id)&&!['start','trigger-schedule'].includes(n.data.type)),valid=new Set(nodes.map(n=>n.id));
      if(!nodes.length){api.toast('选择要复用的处理节点。');return null}
      return structuredClone({nodes,edges:graph.edges.filter(e=>valid.has(e.source)&&valid.has(e.target))});
    }
    function pasteGraph(graph,snippet){
      const originals=snippet.nodes,index=new Map();
      function mapGraph(g){for(const n of g.nodes){index.set(n.id,uid());if(n.data.graph)mapGraph(n.data.graph)}for(const e of g.edges)index.set(e.id,uid())}
      mapGraph(snippet);
      function clone(value){
        if(typeof value==='string')return index.get(value)||value.replace(/\{\{#([\w-]+)\./g,(m,id)=>index.has(id)?'{{#'+index.get(id)+'.':m);
        if(Array.isArray(value))return value.map(clone);
        if(value&&typeof value==='object')return Object.fromEntries(Object.entries(value).map(([k,v])=>[k,clone(v)]));
        return value;
      }
      const group=clone(snippet),minX=Math.min(...originals.map(n=>n.position.x)),minY=Math.min(...originals.map(n=>n.position.y)),start=graph.nodes.find(n=>n.id===insertFrom);
      const edges=group.edges,entry=group.nodes.filter(n=>!edges.some(e=>e.target===n.id)),ends=group.nodes.filter(n=>!edges.some(e=>e.source===n.id)&&portsOf(n.data).length);
      const attach=panel==='add'&&start&&entry.length===1;
      const x=attach?start.position.x+296:minX+40,y=attach?start.position.y+110:minY+92;
      group.nodes.forEach(n=>n.position={x:n.position.x-minX+x,y:n.position.y-minY+y});
      graph.nodes.push(...group.nodes);graph.edges.push(...group.edges);
      if(attach){
        const original=insertEdge?graph.edges.find(e=>e.id===insertEdge):edgeFrom(graph,start.id,insertPort);
        if(original&&!parallel&&ends.length===1){const target=original.target;original.target=entry[0].id;graph.edges.push({id:uid(),source:ends[0].id,target,sourceHandle:portsOf(ends[0].data)[0].id,targetHandle:'target'});}
        else graph.edges.push({id:uid(),source:start.id,target:entry[0].id,sourceHandle:insertPort,targetHandle:'target'});
      }
      selection=new Set(group.nodes.map(n=>n.id));contextIndex=graph.nodes.indexOf(group.nodes[0]);panel='context';persist();render();
    }
    function contextPanel(person){
      const graph=person.graph,e=editorShell(selection.size>1?'已选 '+selection.size+' 个节点':'节点操作'),n=graph.nodes[contextIndex];
      if(!n)return e;
      if(selection.size<=1)e.append(button('编辑节点','choice',()=>selectNode(contextIndex)));
      e.append(button('复制节点','choice',()=>{const group=copySelected(graph);if(group){copied=group;api.toast('已复制节点')}}));
      if(copied)e.append(button('粘贴副本','choice',()=>pasteGraph(graph,copied)));
      const name=input('',40);name.placeholder='片段名称';name.setAttribute('aria-label','片段名称');
      e.append(name,button('保存为片段','outline',async()=>{
        const group=copySelected(graph);if(!group)return;if(!name.value.trim()){name.focus();return}
        state.workflowSnippets||=[];const sn={id:uid(),name:name.value.trim(),graph:group};state.workflowSnippets.push(sn);
        try{await api.save();api.toast('已保存到节点选择器的片段页');closeEditor()}catch(err){state.workflowSnippets=state.workflowSnippets.filter(x=>x!==sn);api.toast(err.message)}
      }));
      return e;
    }
    function marketTools(){
      return Object.entries(window.studioExtensionCatalog||{}).filter(([id,item])=>
        supportsTool(id)&&!item.gateway&&!window.isRetiredExtension?.(id));
    }
    async function enableTool(id){
      if(state.enabledExtensions.includes(id))return;
      await api.changeExtensions({installedExtensions:[...new Set([...state.installedExtensions,id])],
        enabledExtensions:[...new Set([...state.enabledExtensions,id])]});
    }
    function addNode(person){
      const graph=person.graph,source=graph.nodes.find(n=>n.id===insertFrom),e=editorShell('添加节点');e.classList.add('fx-picker');
      const search=input('',60);search.type='search';search.placeholder='搜索名称或用途';search.setAttribute('aria-label','查找节点');
      const navTabs=node('div','inspector-tabs'),list=node('div','palette');
      const tabs=['节点',...(parallel?['连接已有节点']:[]),'工具','开始','片段'];e.append(navTabs,search,list);
      function insert(created){
        if(!source)return;
        const chosen=insertEdge?graph.edges.find(x=>x.id===insertEdge):edgeFrom(graph,insertFrom,insertPort);
        let dest=chosen&&graph.nodes.find(n=>n.id===chosen.target);
        if(parallel||!chosen){
          const position={x:source.position.x+296,y:source.position.y};
          while(graph.nodes.some(({position:p})=>Math.abs(p.x-position.x)<240&&Math.abs(p.y-position.y)<96))position.y+=132;
          created.position=position;
          graph.nodes.push(created);graph.edges.push({id:uid(),source:source.id,target:created.id,sourceHandle:insertPort,targetHandle:'target'});
        }else{
          const oldTarget=chosen.target;chosen.target=created.id;
          const branchIndex=portsOf(source.data).findIndex(p=>p.id===insertPort);
          created.position={x:source.position.x+296,y:source.position.y+Math.max(0,branchIndex)*136};
          if(dest&&dest.position.x-created.position.x<260){
            const shift=Math.max(0,created.position.x+296-dest.position.x);
            const moving=new Set([dest.id]);for(const n of graph.nodes)if(reaches(graph,dest.id,n.id))moving.add(n.id);
            for(const n of graph.nodes)if(moving.has(n.id))n.position.x+=shift;
          }
          graph.nodes.splice(Math.max(0,graph.nodes.findIndex(n=>n.id===oldTarget)),0,created);
          const ports=portsOf(created.data);
          for(const p of ports)graph.edges.push({id:uid(),source:created.id,target:oldTarget,sourceHandle:p.id,targetHandle:'target'});
          if(dest&&ports.length&&outputsOf(created.data).some(o=>o.name==='text')&&!graph.edges.some(e=>e.source===source.id&&e.target===oldTarget))rebind(dest.data,source.id,created.id);
        }
        editIndex=graph.nodes.indexOf(created);panel='node';inspectorTab='设置';persist();render();
        const canvas=container.querySelector('.fx-viewport');
        const face=canvas.querySelector('.fx-node[data-id="'+CSS.escape(created.id)+'"]');
        const area=canvas.getBoundingClientRect(),rect=face.getBoundingClientRect();
        if(rect.left<area.left+12||rect.right>area.right-12||rect.top<area.top+48||rect.bottom>area.bottom-48){
          canvas.center(created.position.x+108,created.position.y+36);
        }
        container.querySelector('.fx-editor input')?.focus({preventScroll:true});
      }
      function custom(data){return {id:uid(),position:{x:0,y:0},data}}
      function containerNode(kind){const inner=createWorkflow('子流程','','blank').graph;return custom({type:kind,title:modernTitles[kind],graph:inner,...(kind==='loop'?{loop_count:5}:{iterator_selector:[],parallel_nums:1})})}
      function options(){
        if(paletteTab==='连接已有节点')return graph.nodes.filter(n=>canConnect(graph,source.id,n.id)&&!hasConnection(graph,source.id,insertPort,n.id)).map(n=>({
          name:displayName(n.data),kind:displayKind(n.data),group:'可连接的下游',desc:'',pick:()=>{
            if(connectNodes(graph,source.id,insertPort,n.id)){persist('已添加连线');closeEditor();}
          }
        }));
        if(paletteTab==='开始')return [{name:'用户输入',group:'开始',kind:'input',desc:'定位本流程的输入字段',pick:()=>selectNode(graph.nodes.findIndex(n=>n.data.type==='start'||n.data.type==='trigger-schedule'))}];
        if(paletteTab==='工具')return marketTools().map(([id,item])=>{
          const active=state.enabledExtensions.includes(id);
          return {name:item.name,group:active?'已启用':'安装并选用',kind:'tool',desc:item.summary||item.description,
            pick:async event=>{const control=event.currentTarget;control.disabled=true;
              try{await enableTool(id);if(!control.isConnected)return;const n=makeNode('tool');Object.assign(n.data,{provider_id:id,tool_name:id,title:item.name});insert(n)}
              catch(err){api.toast(err.message)}finally{control.disabled=false}
            }};
        });
        if(paletteTab==='片段')return [...(state.workflowSnippets||[]).map(s=>({kind:'workflow',name:s.name,group:'我的片段',desc:s.graph.nodes.map(n=>displayName(n.data)).join(' → '),pick:()=>pasteGraph(graph,s.graph)})),...['extract','replace','each'].map(kind=>({kind,name:titles[kind],group:'文本处理',desc:nodeHelp[kind],pick:()=>insert(makeNode(kind))}))];
        const native=['model','condition','confirm','template','tool',...(person.flowMode==='chat'?['answer']:[]),'iteration','loop',...(nav.length&&current().graph.nodes.find(n=>n.id===nav[0])?.data.type==='loop'?['loop-end']:[])].map(kind=>({kind,name:modernTitles[kind],group:['model','answer','tool'].includes(kind)?'生成与调用':['template'].includes(kind)?'数据处理':'流程控制',desc:nodeHelp[kind]||({answer:'组合文字与变量，向当前会话回复',iteration:'对数组逐项执行子流程',loop:'有界重复执行子流程','loop-end':'结束当前循环'}[kind]),pick:()=>{
          const n=kind==='loop'||kind==='iteration'?containerNode(kind):kind==='answer'?custom({type:'answer',answer:'{{#__incoming__.text#}}'}):kind==='loop-end'?custom({type:kind}):makeNode(kind);n.data.title=modernTitles[kind];insert(n)
        }}));
        return [...native,...(window.QyFlowNodes?.catalog||[]).map(d=>({kind:d.type,name:d.title,group:d.group,desc:d.description,pick:()=>insert(custom(window.QyFlowNodes.defaults(d.type)))}))];
      }
      function draw(){
        navTabs.replaceChildren();for(const t of tabs){const b=button(t,'tab',()=>{paletteTab=t;search.value='';draw();search.focus()});b.setAttribute('aria-pressed',String(t===paletteTab));navTabs.append(b)}
        list.replaceChildren();const q=search.value.toLowerCase().trim(),groups=new Map();
        for(const opt of options()){
          if(!(opt.name+' '+opt.kind+' '+opt.group+' '+(opt.desc||'')+' '+(titles[opt.kind]||'')).toLowerCase().includes(q))continue;
          if(!groups.has(opt.group)){const section=node('section','palette-group');section.append(node('h5','group-title',opt.group));groups.set(opt.group,section);list.append(section)}
          const b=button('','choice',opt.pick),copy=node('span','choice-copy');b.setAttribute('aria-label',(paletteTab==='连接已有节点'?'连接':'添加')+opt.name);copy.append(node('strong','',opt.name));if(opt.desc)copy.append(node('small','',opt.desc));b.append(glyph(opt.kind),copy);groups.get(opt.group).append(b);
        }
        if(!list.childElementCount)list.append(node('p','note',paletteTab==='工具'?'暂无匹配的已启用工具':paletteTab==='连接已有节点'?'没有可连接的匹配节点':'没有匹配的节点'));
      }
      search.oninput=draw;draw();return e;
    }
    function trialPanel(person){
      const selected=person.graph.nodes.find(n=>n.id===singleId),e=editorShell(selected?'单步运行 · '+displayName(selected.data):'预览');
      const fields=person.graph.nodes.find(n=>n.data.type==='start')?.data.variables||[];
      const typed=person.flowMode==='task'&&fields.length>0&&!singleId;
      const form=node('form','form');e.append(form);
      if(person.flowMode==='chat'&&!singleId&&previewHistory.length){const previous=node('details','trace');previous.append(node('summary','','预览对话 · '+previewHistory.length/2+' 轮'));
        for(const m of previewHistory)previous.append(node('p','output',(m.role==='user'?'你':'工作流')+' · '+m.content));
        previous.append(button('清空预览对话','quiet',()=>{previewHistory=[];previewSession={};trial=null;runEvents=[];render()}));e.insertBefore(previous,form)}
      const txt=input(trialInput,80000,true);txt.placeholder='输入要处理的内容';txt.setAttribute('aria-label','试运行输入');txt.required=true;
      txt.oninput=()=>trialInput=txt.value;
      const batchKey=typed?fields.find(f=>['text','text-input','string','paragraph'].includes(f.type))?.variable:undefined;
      let batch,box;
      const linesToRun=()=>box?.open?batch.value.split(/\r?\n/).map(line=>line.trim()).filter(Boolean):[];
      function syncRequired(){
        const useBatch=linesToRun().length>0;
        txt.required=!useBatch;
        for(const control of form.querySelectorAll('[data-field]')){
          const field=fields.find(item=>item.variable===control.dataset.field);
          control.required=field.required!==false&&!(useBatch&&field.variable===batchKey);
        }
      }
      if(person.flowMode==='task'&&!singleId){
        batch=input(batchText,80000,true);batch.placeholder='每行跑一次';batch.setAttribute('aria-label','批量试跑');
        box=node('details','wiring');box.open=!!batchText;box.append(node('summary','','批量试跑'),batch);
        if(batchKey)box.append(node('p','note','每行填入「'+(fields.find(f=>f.variable===batchKey).label||batchKey)+'」，其余字段沿用上方输入。'));
        batch.oninput=()=>{batchText=batch.value;syncRequired();};box.ontoggle=syncRequired;
      }
      if(typed){for(const field of fields){
        const key=field.variable,t=field.type,val=trialFields[key]??field.default??'';
        let ctrl=t==='select'?select((field.options||[]).map(x=>[x,x]),val):t==='boolean'?select([['false','否'],['true','是']],String(val||false)):input(String(val),field.max_length||80000,['paragraph','object'].includes(t));
        if(t==='number')ctrl.type='number';else if(t==='file'||t==='file-list'){ctrl=document.createElement('input');ctrl.type='file';ctrl.multiple=t==='file-list';if(window.QyFlowNodes?.fileAccept)ctrl.accept=window.QyFlowNodes.fileAccept}
        ctrl.required=field.required!==false;ctrl.dataset.field=key;ctrl.dataset.type=t;form.append(label(field.label||key,ctrl));
      }}else form.append(txt);
      if(box)form.append(box);
      syncRequired();
      if(selected)e.append(node('p','note','使用上次运行的上游变量，也可通过测试输入提供本次正文。'));
      const res=node('section','result');res.setAttribute('aria-live','polite');e.append(res);
      const runStatus={success:'成功',failed:'失败',skipped:'已跳过',cancelled:'已停止',waiting:'等待确认',retrying:'正在重试'};
      function resultBox(out){
        res.replaceChildren();if(!out)return;
        if(out.batch){
          const rows=node('div','batch-results');
          res.append(node('strong','result-title','批量结果'),rows);
          for(const row of out.batch){
            const entry=node('section','batch-result');rows.append(entry);
            const status=runStatus[row.status];
            const labelText=status+' · '+row.input;
            const index=person.graph.nodes.findIndex(n=>n.id===row.result?.failedNodeId);
            if(index>=0&&row.status==='failed'){
              const line=button(labelText,'quiet',()=>{runEvents=row.events;editIndex=index;panel='node';inspectorTab='上次运行';render();});
              line.setAttribute('aria-label','批量失败 '+row.input);entry.append(line);
            }else entry.append(node('strong','result-title',labelText));
            if(row.result?.text)entry.append(node('p','output',row.result.text));
            if(row.status==='waiting')entry.append(window.QyFlowReview.form(row.result.waiting,{
              label:'审核批量输入 '+row.input,showPrompt:row.result.waiting?.prompt!==row.result.text,
              onSubmit:(actionId,values)=>run(true,actionId,values,row),
              onCancel:()=>{row.status='cancelled';row.result=null;resultBox(out);}
            }));
          }
          return;
        }
        res.append(node('strong','result-title',out.blocked?'流程已停止':out.needsConfirmation?'等待确认':'运行结果'),node('p','output',out.text||''));
        if(out===person.assistantPreview?.trial)res.insertBefore(node('p','note','助理已用上方示例试跑。'),res.lastElementChild);
        if(out.outputs&&Object.keys(out.outputs).length){const d=node('details','trace');d.append(node('summary','','输出字段'),node('pre','output',JSON.stringify(out.outputs,null,2)));res.append(d)}
        const details=node('details','trace');details.append(node('summary','','执行路径'));const list=node('ol','trace-list');
        for(const rec of runEvents){if(!rec.nodeId||['running','queued'].includes(rec.status))continue;const idx=person.graph.nodes.findIndex(n=>n.id===rec.nodeId);if(idx<0)continue;const li=node('li');li.append(button(displayName(person.graph.nodes[idx].data)+' · '+(runStatus[rec.status]||rec.status)+(rec.elapsedMs!=null?' · '+rec.elapsedMs+' ms':''),'quiet',()=>{editIndex=idx;panel='node';inspectorTab='上次运行';render()}));list.append(li)}
        if(!list.childElementCount)for(const line of out.trace||[])list.append(node('li','',line));
        details.append(list);res.append(details);
        if(out.needsConfirmation)res.append(window.QyFlowReview.form(out.waiting,{showPrompt:out.waiting?.prompt!==out.text,onSubmit:(actionId,values)=>run(true,actionId,values)}));
      }
      async function run(confirmed=false,action,formValues,batchRow=null){
        if(runController)return;
        const lines=confirmed?[]:linesToRun();
        const previousRun=batchRow?.result||trial;
        const cp=confirmed?previousRun?.checkpoint:null;const sample=singleId?trial?.values:undefined;if(!cp)runEvents=[];
        if(confirmed&&!cp)return;
        const previewFlow=cp?.employee||structuredClone(person),context=api.capabilityContext(previewFlow,true);
        const controller=new AbortController();runController=controller;
        e.querySelectorAll('input,select,textarea,button').forEach(ctrl=>ctrl.disabled=true);
        res.hidden=false;res.replaceChildren(node('strong','result-title','正在运行…'));const live=node('p','output');res.append(live,button('停止运行','outline',()=>controller.abort()));
        function highlight(event){const face=container.querySelector('.fx-node[data-id="'+CSS.escape(event.nodeId)+'"]');if(face)face.dataset.run=event.status}
        if(!cp)container.querySelectorAll('[data-run]').forEach(n=>delete n.dataset.run);
        async function runRow(row,checkpoint){
          try{
            row.result=await window.runStudioEmployee(previewFlow,row.input,{
              inputs:row.inputs,signal:controller.signal,checkpoint,approvedThrough:checkpoint?row.result.confirmIndex:-1,action,formValues,
              context,onEvent:event=>{if(runController===controller){row.events.push(event);highlight(event);}}
            });
            row.status=row.result.cancelled?'cancelled':row.result.blocked?'failed':row.result.needsConfirmation?'waiting':'success';
          }catch(err){row.result={text:err.message};row.status=controller.signal.aborted?'cancelled':'failed';}
        }
        try{
          const inputs={};
          if(!confirmed&&typed){
            for(const c of form.querySelectorAll('[data-field]')){
              const t=c.dataset.type,k=c.dataset.field;let val=c.value;
              if(lines.length&&k===batchKey)continue;
              if(t==='object')val=val?JSON.parse(val):{};
              if(t==='number')val=val===''?null:Number(val);if(t==='boolean')val=val==='true';
              if(c.type==='file'){
                const files=await Promise.all([...c.files].map(f=>window.QyFlowNodes.readInputFile(f)));
                if(controller.signal.aborted||runController!==controller)return;
                val=t==='file-list'?files:files[0]||null;
              }
              inputs[k]=val;trialFields[k]=c.type==='file'?'':c.value;
            }
          }else if(!confirmed)trialInput=txt.value.trim();
          if(batchRow){
            await runRow(batchRow,cp);
          }else if(lines.length){
            const rows=lines.map(line=>({input:line,inputs:batchKey?{...inputs,[batchKey]:line}:inputs,status:'skipped',events:[]}));
            for(const [index,row] of rows.entries()){
              if(controller.signal.aborted||runController!==controller)break;
              live.textContent='正在处理第 '+(index+1)+' / '+rows.length+' 行';
              await runRow(row,null);
            }
            if(runController===controller)trial={batch:rows};
          }else{
            const raw=cp?.raw??(typed?String(Object.values(inputs)[0]??''):trialInput);
            const result=await window.runStudioEmployee(previewFlow,raw,{nodeId:singleId||undefined,inputs,signal:controller.signal,sampleOutputs:sample,conversationVariables:previewSession,history:previewHistory.slice(-20),checkpoint:cp,approvedThrough:confirmed?previousRun.confirmIndex:-1,action,formValues,
              context,onEvent:event=>{if(runController===controller){runEvents.push(event);highlight(event)}},onDelta:chunk=>{if(live.isConnected)live.textContent+=chunk}});
            if(runController===controller){trial=result;if(person.flowMode==='chat'&&!singleId&&!result.blocked&&!result.needsConfirmation){previewHistory.push({role:'user',content:raw},{role:'assistant',content:result.text});previewHistory=previewHistory.slice(-40)}}
          }
        }catch(err){if(runController===controller)trial={blocked:true,text:err.message,trace:[]}}
        finally{if(runController===controller){runController=null;if(e.isConnected)render()}}
      }
      const go=button(selected?'运行节点':'开始试跑','primary');go.type='submit';form.onsubmit=ev=>{ev.preventDefault();run()};form.append(go);
      if(trial)resultBox(trial);else res.hidden=true;
      return e;
    }
    function glyph(type){const mark=node('span','glyph fx-'+type);mark.append(icon(type));return mark}
    function gallery(shell){
      const header=node('header','toolbar');
      const actions=row(button('导入','outline',importFlow),button('创建工作流','primary',()=>openPanel('new'),'add'));header.append(node('h2','heading','我的工作流'),actions);
      shell.append(header);
      if(panel==='new'){shell.append(profileEditor(null));return}
      const cards=node('div','cards');
      function tile(person,sample=false){
        const card=button('','card',async()=>{
          if(!state.employees.includes(person)){
            card.disabled=true;state.employees.push(person);
            try{await api.save()}catch{state.employees=state.employees.filter(p=>p!==person);card.disabled=false;return}
          }
          switchPerson(person.id);
        });
        card.setAttribute('aria-label','编辑'+person.name);
        const mark=glyph(sample?'extract':(person.flowMode||'task')==='chat'?'answer':'workflow'),copy=node('span','card-copy');
        copy.append(node('strong','card-name',person.name));
        if(person.description)copy.append(node('span','card-desc',person.description));
        card.append(mark,copy);cards.append(card);
      }
      const legacy=state.employees.filter(isOriginalExample);
      const example=legacy.find(p=>p.id==='organizer')||legacy[0];
      for(const p of state.employees){
        if(api.workflowBlockReason(p.id))continue;
        if(legacy.includes(p)&&p!==example&&!state.automations?.some(a=>a.employeeId===p.id))continue;
        tile(p,p===example||p.id==='example-action-list');
      }
      if(!example&&!state.employees.some(p=>p.id==='example-action-list')){
        tile({id:'example-action-list',name:'行动清单',description:'把会议要点整理为可勾选的待办。',steps:[legacyShape('input'),legacyShape('extract'),{...legacyShape('draft'),layout:'checklist'}]},true);
      }
      shell.append(cards);
    }
    async function importFlow(){
      try{const file=await window.qy.call('file.open',{kind:'workflow'});if(file)switchPerson(await api.importWorkflow(file.text))
      }catch(err){api.toast(err.message)}
    }
    function versionPanel(person){
      const v=window.QyFlowVersions,e=editorShell(panel==='versions'?'版本历史':panel==='check'?'检查工作流':'发布工作流');
      if(!v)return e;
      async function saveVersion(change){
        const before=structuredClone(person);
        try{change();ensureGraph(person);await api.save();savedDraft=draftState(person);nav=[];editIndex=-1;history=[];future=[];render()}
        catch(err){for(const k of Object.keys(person))delete person[k];Object.assign(person,before);api.toast(err.message);render()}
      }
      if(panel==='versions'){
        const entries=v.entries(person);
        if(!entries.length)e.append(node('p','note','还没有已发布的版本。'));
        for(const entry of entries){
          const active=entry.id===person.activeReleaseId,box=node('div','field-box');
          box.append(node('strong','',entry.name||'版本 '+entry.number),node('small','note',[active?'当前版本':'',entry.at?new Date(entry.at).toLocaleString():'旧版工作流'].filter(Boolean).join(' · ')),
            button('恢复为草稿','quiet',()=>saveVersion(()=>v.restore(person,entry.id))));
          if(!active)box.append(button('切换到此版本','outline',()=>saveVersion(()=>v.activate(person,entry.id))));
          e.append(box);
        }
        return e;
      }
      const issues=v.issues(person,state);
      if(issues.length){for(const issue of issues)e.append(button(issue.message,'issue',()=>{const index=person.graph.nodes.findIndex(n=>n.id===issue.nodeId);if(index>=0){nav=[];selectNode(index);container.querySelector('.fx-editor input, .fx-editor textarea, .fx-editor select')?.focus()}}))}
      else{e.append(node('p','note','检查通过。'));if(panel==='publish'){
        const b=saveBtn('发布当前草稿',async()=>{b.disabled=true;const old=structuredClone(person);
          try{v.publish(person,state);await api.save();api.toast('已发布');panel='versions';render()}
          catch(err){for(const key of Object.keys(person))delete person[key];Object.assign(person,old);api.toast(err.message);b.disabled=false}
        });e.append(b)
      }}
      return e;
    }
    function variablePanel(person){
      const panel=editorShell('工作流变量'),form=node('form','form'),rows=[];
      for(const [key,title] of [['environmentVariables','流程常量'],['conversationVariables','会话初始值']]){
        const section=node('section','field-list');section.append(node('h5','field-name',title));
        const list=node('div','');section.append(list);
        function add(name,value){
          const entry=node('div','field-box'),keyInput=input(name,72),type=Array.isArray(value)||value===null?'object':typeof value;
          const declared=person.variableTypes?.[key]?.[name],secret=declared==='secret';
          const choices=secret?[['string','密钥']]:[['string','文本'],['number','数字'],['boolean','布尔'],['object','JSON']];
          const kind=select(choices,secret?'string':type);
          const initial=input(secret?'':type==='string'?value:JSON.stringify(value),4000);
          if(secret){kind.disabled=true;initial.type='password';initial.disabled=true;initial.placeholder='导入时已清空';}
          keyInput.dataset.original=name;
          entry.append(label('变量名',keyInput),label('值类型',kind),label('初始值',initial),button('移除','quiet',()=>entry.remove()));
          rows.push({key,entry,keyInput,kind,initial,declared});list.append(entry);
        }
        Object.entries(person[key]||{}).forEach(([name,value])=>add(name,value));
        section.append(button('添加'+title,'quiet',()=>add('','')));form.append(section);
      }
      const error=node('p','error');error.hidden=true;const save=saveBtn('保存变量',null);save.type='submit';
      form.append(error,save);panel.append(form);
      form.onsubmit=event=>{
        event.preventDefault();
        const next={environmentVariables:Object.create(null),conversationVariables:Object.create(null)};
        const renames={environmentVariables:new Map(),conversationVariables:new Map()};
        const variableTypes={};
        try{
          for(const {key,entry,keyInput,kind,initial,declared} of rows){
            if(!entry.isConnected)continue;const name=keyInput.value.trim();
            if(!name||/[.#{}\s]/u.test(name)||['constructor','prototype','__proto__'].includes(name)||Object.hasOwn(next[key],name))throw Error('变量名须唯一，不能包含空格、点号或引用符号。');
            const previous=keyInput.dataset.original;
            if(previous&&previous!==name)renames[key].set(previous,name);
            const value=kind.value==='string'?initial.value:JSON.parse(initial.value);
            if(typeof value!==kind.value)throw Error('「'+name+'」的值与所选类型不符。');
            next[key][name]=value;
            if(declared==='secret'||declared&&Array.isArray(value))(variableTypes[key]||=Object.create(null))[name]=declared;
          }
          window.QyFlowVersions?.renameReferences(person.graph,'env',renames.environmentVariables);
          window.QyFlowVersions?.renameReferences(person.graph,'conversation',renames.conversationVariables);
          Object.assign(person,next);person.variableTypes=Object.keys(variableTypes).length?variableTypes:undefined;
          previewSession={};persist();closeEditor();
        }catch(err){error.textContent=err.message;error.hidden=false}
      };return panel;
    }
    function resetCanvasPreview(){
      runController?.abort();runController=null;trial=null;singleId='';trialFields={};trialInput='';runEvents=[];previewSession={};previewHistory=[];
      selection.clear();editIndex=-1;panel='';render();
    }
    function render(){
      const shell=node('section','studio');
      if(!focusId){shell.setAttribute('aria-label','我的工作流');gallery(shell);container.replaceChildren(shell);return}
      const person=editing(),root=current(),graph=person.graph;ensureGraph(person);
      shell.classList.add('fx-studio-editing');shell.setAttribute('aria-label','工作流编辑器');shell.tabIndex=-1;
      const back=button('','icon-btn',()=>switchPerson(''),'back');back.setAttribute('aria-label','返回我的工作流');back.title='返回我的工作流';
      const toolbar=node('header','toolbar'),identity=node('div','switcher');identity.append(back,node('h2','heading',root.name));
      const edit=button('','icon-btn',()=>openPanel('profile'),'edit');edit.setAttribute('aria-label','编辑工作流设置');identity.append(edit);
      const status=button(saveState,'save-state',()=>{if(saveState.startsWith('保存失败'))void save()});identity.append(status);
      if(nav.length)identity.append(button('返回上层画板','outline',()=>{nav.pop();resetCanvasPreview()},'back'));
      function show(name){if(runController){api.toast('请先停止当前预览。');return}openPanel(name)}
      const actions=node('div','flow-buttons'),preview=button('预览','outline',()=>show('test'),'play');
      preview.title='试运行';
      const more=node('details','more'),menu=node('div','menu');more.append(node('summary','','更多'),menu);
      const versioned=window.QyFlowVersions;
      if(!root.flowMode||!versioned||versioned.isLive(root))menu.append(button('在对话中使用','choice',()=>api.useEmployee(root.id),'arrow'));
      if(versioned){menu.append(button('工作流变量','choice',()=>show('variables')),button('版本历史','choice',()=>show('versions')),button('导出工作流','choice',async()=>{try{await window.qy.call('file.save',{kind:'workflow',name:root.name+'.json',text:versioned.exportDraft(root)})}catch(err){api.toast(err.message)}}),button('导出 Dify','choice',async()=>{try{await window.qy.call('file.save',{kind:'workflow',name:root.name+'.yml',text:versioned.exportDify(root)})}catch(err){api.toast(err.message)}}))}
      actions.append(preview);
      if(versioned)actions.append(button('检查','outline',()=>show('check')),button('发布','primary',()=>show('publish')));
      shell.addEventListener('pointerdown',event=>{if(more.open&&!more.contains(event.target))more.open=false;});
      menu.addEventListener('click',event=>{if(event.target.closest('button'))more.open=false;});
      actions.append(more);toolbar.append(identity,actions);shell.append(toolbar);
      const workspace=node('div','workspace'),board=node('div','board');board.setAttribute('aria-label','流程画布');
      const old=container.querySelector('.fx-viewport');
      const canvas=flowCanvas(person,panel==='node'?editIndex:-1,i=>{if(!runController)selectNode(i)},(a,b,c,d,branch)=>{if(!runController)openPalette(a,b,c,d,branch)},()=>{persist();render()},edge=>{edgeId=edge.id;panel='edge';render()},i=>{contextIndex=i;panel='context';if(!selection.has(graph.nodes[i].id))selection=new Set([graph.nodes[i].id]);render()},selection,picked=>{selection=picked;panel=picked.size?'context':'';contextIndex=graph.nodes.findIndex(n=>picked.has(n.id));render()},panel==='edge'?edgeId:null,(source,handle,target)=>{
        if(connectNodes(graph,source,handle,target)){persist('已添加连线');render()}
      });
      canvas.dataset.flow=[root.id,...nav].join('/');
      canvas.dataset.hand=String(hand);
      const tools=node('div','canvas-bar'),add=button('添加节点','outline',event=>{
        const selected=graph.nodes[editIndex],end=graph.nodes.find(n=>['end','answer'].includes(n.data.type)),incoming=graph.edges.find(e=>e.target===end?.id);
        const source=selected&&portsOf(selected.data).length?selected:graph.nodes.find(n=>n.id===incoming?.source)||graph.nodes[0];
        if(source)openPalette(source.id,incoming?.source===source.id?incoming.sourceHandle:portsOf(source.data)[0]?.id||'source',event.currentTarget);
      },'add');
      const pan=button('抓手','outline',()=>{hand=!hand;canvas.dataset.hand=String(hand);pan.setAttribute('aria-pressed',String(hand));});
      pan.title='切换移动画板';pan.setAttribute('aria-pressed',String(hand));
      const auto=button('自动布局','outline',()=>{layoutGraph(graph);persist();render();container.querySelector('.fx-viewport')?.fit();});
      const mapToggle=button('小地图','outline',()=>{showMap=!showMap;render()});mapToggle.setAttribute('aria-pressed',String(showMap));
      tools.append(add,pan,auto,mapToggle);
      const controls=node('div','canvas-foot');
      const backward=button('撤销','quiet',()=>undo()),forward=button('重做','quiet',()=>undo(true));backward.disabled=!history.length;forward.disabled=!future.length;
      backward.dataset.flowHistory='undo';forward.dataset.flowHistory='redo';
      const zoomBy=ratio=>canvas.setZoom(canvas.camera().zoom*ratio);
      const smaller=button('−','zoom',()=>zoomBy(1/1.18)),larger=button('+','zoom',()=>zoomBy(1.18)),percent=node('span','zoom-percent');
      smaller.setAttribute('aria-label','缩小画布');larger.setAttribute('aria-label','放大画布');
      controls.append(backward,forward,smaller,percent,larger,button('适应画布','quiet',()=>canvas.fit()));
      canvas.addEventListener('camerachange',()=>percent.textContent=Math.round(canvas.camera().zoom*100)+'%');
      board.append(tools,canvas,controls);workspace.append(board);
      let inspector=panel==='profile'?profileEditor(root):panel==='test'?trialPanel(person):panel==='node'?editNode(person):['versions','check','publish'].includes(panel)?versionPanel(root):null;
      if(panel==='variables')inspector=variablePanel(root);
      if(panel==='context')inspector=contextPanel(person);
      if(panel==='edge'){
        const edge=graph.edges.find(x=>x.id===edgeId);if(edge){inspector=editorShell('编辑连线');
          const targets=graph.nodes.filter(n=>n.id===edge.target||canConnect(graph,edge.source,n.id)&&!hasConnection(graph,edge.source,edge.sourceHandle||'source',n.id)).map(n=>[n.id,displayName(n.data)]);
          const choice=select(targets,edge.target);choice.onchange=()=>{edge.target=choice.value;persist();render()};inspector.append(label('目标节点',choice),button('删除连线','danger',()=>{graph.edges=graph.edges.filter(x=>x!==edge);panel='';persist();render()}))
        }
      }
      if(inspector)workspace.append(inspector);shell.append(workspace);container.replaceChildren(shell);
      if(old?.dataset.flow===canvas.dataset.flow)canvas.restore(old.camera());
      else canvas.fit();
      if(panel==='add'){
        const picker=addNode(person);shell.append(picker);
        const rect=anchorRect||add.getBoundingClientRect(),bounds=shell.getBoundingClientRect();
        picker.style.left=Math.max(6,Math.min(rect.right-bounds.left+8,bounds.width-picker.offsetWidth-8))+'px';
        picker.style.top=Math.max(6,Math.min(rect.top-bounds.top,bounds.height-picker.offsetHeight-8))+'px';
        shell.addEventListener('pointerdown',ev=>{if(!picker.contains(ev.target)&&!ev.target.closest('.fx-insert,.fx-socket,.fx-canvas-bar')){closeEditor()}});
      }
      shell.onkeydown=ev=>{
        if(ev.key==='Escape'&&more.open){ev.preventDefault();more.open=false;more.querySelector('summary').focus();return;}
        if(ev.key==='Escape'){if(runController){runController.abort();return}closeEditor();container.querySelector('.fx-studio')?.focus();return}
        if(ev.target.closest('input,textarea,select,[contenteditable=true]'))return;
        if((ev.ctrlKey||ev.metaKey)&&ev.key.toLowerCase()==='z'){ev.preventDefault();undo(ev.shiftKey)}
        if((ev.ctrlKey||ev.metaKey)&&ev.key.toLowerCase()==='c'&&(selection.size||editIndex>=0)){ev.preventDefault();copied=copySelected(graph)}
        if((ev.ctrlKey||ev.metaKey)&&ev.key.toLowerCase()==='v'&&copied){ev.preventDefault();pasteGraph(graph,copied)}
        if((ev.key==='Delete'||ev.key==='Backspace')&&panel==='node'){ev.preventDefault();deleteOne(graph,graph.nodes[editIndex])}
      };
      if(showMap){
        const map=node('div','minimap');map.setAttribute('aria-label','小地图');
        const {left,top,right,bottom}=canvas.bounds(),w=right-left,h=bottom-top;
        const scale=Math.min(148/w,84/h);map.style.width=w*scale+'px';map.style.height=h*scale+'px';
        const range=node('div','map-range');range.setAttribute('aria-hidden','true');map.append(range);
        function drawRange(){
          const {x,y,zoom}=canvas.camera();
          Object.assign(range.style,{left:(-x/zoom-left)*scale+'px',top:(-y/zoom-top)*scale+'px',width:canvas.clientWidth/zoom*scale+'px',height:canvas.clientHeight/zoom*scale+'px'});
        }
        map.addEventListener('click',event=>{if(event.target===map){const rect=map.getBoundingClientRect();canvas.center(left+(event.clientX-rect.left)/scale,top+(event.clientY-rect.top)/scale);}});
        for(const n of graph.nodes){
          const b=button('','map-node',()=>{selectNode(graph.nodes.indexOf(n));container.querySelector('.fx-viewport')?.center(n.position.x+108,n.position.y+36);});
          b.setAttribute('aria-label','定位'+displayName(n.data));Object.assign(b.style,{left:(n.position.x-left)*scale+'px',top:(n.position.y-top)*scale+'px',width:216*scale+'px',height:72*scale+'px'});map.append(b);
        }
        canvas.addEventListener('camerachange',drawRange);drawRange();
        board.append(map)
      }
      for(const rec of runEvents)if(rec.nodeId){const el=canvas.querySelector('.fx-node[data-id="'+CSS.escape(rec.nodeId)+'"]');if(el)el.dataset.run=rec.status}
    }
    if(initialFlowId&&state.employees.some(item=>item.id===initialFlowId))switchPerson(initialFlowId);
    else render();
  };
})();
