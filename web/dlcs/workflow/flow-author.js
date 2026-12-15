(() => {
  'use strict';

  // These tools have fixed implementations and do not write to third-party accounts.
  const toolIds = ['csv-audit', 'crossref-search', 'cloudflare-docs'];
  const incoming = '{{#__incoming__.text#}}';
  const maximumNodes = 14;

  function requested(text) {
    const create = /(?:搭(?:建|好|一|个)?|建(?:立|一|个)?|创建|新建|做(?:成|一|个)?|生成|编排|配置|保存成|设计|弄(?:成|一|个)?).{0,28}(?:工作流|流程|自动化)/su;
    if (/^(?:怎么|如何|哪里|什么是|解释一下|介绍一下)/u.test(text)) return false;
    if (/(?:暂时)?(?:不要|别|不用|无需)(?:帮我)?(?:创建|新建|生成|搭建|做).{0,15}(?:工作流|流程)/u.test(text)) return false;
    return create.test(text) ||
      /(?:帮我|能不能|能否|可以|请).{0,12}(?:工作流|工作流程).{0,15}(?:自动|用来|实现|每次)/su.test(text) ||
      /(?:每次|只要|一旦).{0,100}(?:自动|先.{1,60}(?:再|然后|最后))/su.test(text) ||
      /\b(?:build|create|design|make|set up)\b.{0,45}\b(?:workflow|reusable process)\b/is.test(text);
  }

  function candidates(text, enabled, catalog) {
    const ranked = window.QyExperts.shortlist(text, enabled, 12);
    const permitted = new Set(enabled);
    const publicQuery = /搜|检索|查找|查询|联网|查阅|search|look up/i.test(text);
    const tools = toolIds.filter(id => catalog[id] && (id === 'csv-audit' || publicQuery && permitted.has(id)));
    return {
      experts: ranked.map(({id,name,summary}) => ({id,name,description:summary})),
      tools: tools.map(id => ({id,name:catalog[id].name,description:id==='csv-audit'?'检查分隔表格的空值、完全重复行与列数异常。检查订单号等指定列的重复值时，下游专家还需读取原表。':catalog[id].summary}))
    };
  }

  function requireValid(value, message) {
    if (!value) throw Error(message);
  }

  function boundedText(value, maximum, label, required = true) {
    if (value == null && !required) return '';
    requireValid(typeof value === 'string' && value.length <= maximum && (!required || value.trim()), label + '格式无效。');
    return value.trim();
  }

  function sourceSelector(value, label) {
    if (value == null || value === '') return ['__incoming__','text'];
    let reference = Array.isArray(value) && value.every(part => typeof part === 'string') ? value.join('.') : value;
    requireValid(typeof reference === 'string', label+'引用无效。');
    reference = reference.trim().replace(/^\{\{\s*#?\s*([\w.-]+)\s*#?\s*\}\}$/u,'$1');
    if (/^[\w-]+$/.test(reference)) reference += '.text';
    requireValid(/^[\w-]+\.[\w-]+$/.test(reference), label+'引用无效。请使用节点 ID 加 .text，例如 audit.text。');
    return reference.split('.');
  }

  function compile(plan, choices) {
    requireValid(plan && typeof plan === 'object' && !Array.isArray(plan), '需要返回工作流 JSON 对象。');
    const name = boundedText(plan.name, 32, '工作流名称');
    const description = boundedText(plan.description, 100, '工作流说明', false);
    const sample = boundedText(plan.sample, 6000, '试跑输入');
    const mode = plan.mode;
    requireValid(['chat', 'task'].includes(mode), '工作流类型无效。');
    requireValid(Array.isArray(plan.nodes) && plan.nodes.length >= 3 && plan.nodes.length <= maximumNodes, '需要 3 至 14 个节点。');
    const wires = plan.edges ?? plan.nodes.slice(1).map((node,index)=>({from:plan.nodes[index]?.id,to:node?.id}));
    requireValid(Array.isArray(wires) && wires.length <= 36, '连线列表无效。');
    const expertIds = new Set(choices.experts.map(item => item.id));
    const availableTools = new Set(choices.tools.map(item => item.id));
    const ids = new Set();
    const nodes = plan.nodes.map(item => {
      requireValid(item && typeof item.id === 'string' && /^[a-z][a-z0-9_-]{0,27}$/i.test(item.id) && !ids.has(item.id), '节点 ID 无效或重复。');
      ids.add(item.id);
      const title = boundedText(item.title, 45, '节点标题');
      let data;
      switch (item.type) {
        case 'start':
          data = {type:'start', variables:[{variable:'user_input',label:'任务材料',type:'paragraph',required:true,max_length:6000}]};
          break;
        case 'llm':
          data = {type:'llm', prompt_template:[
            {role:'system',text:boundedText(item.instruction, 3500, '模型指令')},
            {role:'user',text:boundedText(item.input, 3500, '模型输入', false) || incoming}
          ]};
          break;
        case 'agent': {
          const expert = item.expert || '';
          requireValid(!expert || expertIds.has(expert), '专家不在本轮候选中。');
          const source = sourceSelector(item.source,'Agent 输入');
          data = {...window.QyFlowNodes.defaults('agent'), expert_id:expert,
            instruction:boundedText(item.instruction, 3500, 'Agent 任务'),
            value_selector:source,tool_ids:[]};
          break;
        }
        case 'tool':
          requireValid(availableTools.has(item.tool), '工具不在本轮候选中。');
          data = {type:'tool',provider_id:item.tool,tool_name:item.tool,
            input_template:boundedText(item.input, 3500, '工具输入', false) || incoming};
          break;
        case 'template':
          data = {type:'template-transform',method:'template',template:boundedText(item.template, 3500, '文本模板')};
          requireValid(!/{%|\{\{[^}]*\|/.test(data.template), '模板仅支持文本和变量。');
          break;
        case 'condition': {
          const source = sourceSelector(item.source,'条件输入');
          requireValid(['contains','not contains','is'].includes(item.operator), '条件比较方式无效。');
          data = {type:'if-else',cases:[{case_id:'true',logical_operator:'and',conditions:[
            {variable_selector:source,comparison_operator:item.operator,value:boundedText(item.value,240,'条件值')}
          ]}]};
          break;
        }
        case 'output':
          data = mode === 'chat' ? {type:'answer',answer:incoming} : {type:'end',outputs:[{variable:'result',value_selector:[]}]};
          break;
        default: throw Error('节点类型不在支持列表。');
      }
      return {id:item.id, position:{x:40,y:100},data:{...data,title}};
    });
    const byId = new Map(nodes.map(node => [node.id,node]));
    const outgoing = new Map(nodes.map(node => [node.id,[]]));
    const indegree = new Map(nodes.map(node => [node.id,0]));
    const edges = wires.map((edge,index) => {
      const from = byId.get(edge?.from), to = byId.get(edge?.to);
      requireValid(from && to && from !== to && from.data.type !== 'end' && from.data.type !== 'answer' && to.data.type !== 'start', '连线指向无效节点。');
      const port = edge.port || 'source';
      requireValid((from.data.type === 'if-else' ? ['true','false'] : ['source']).includes(port), '连线使用了无效出口。');
      requireValid(!outgoing.get(from.id).some(e => e.target === to.id && e.sourceHandle === port), '存在重复连线。');
      const wire = {id:'edge-'+index,source:from.id,target:to.id,sourceHandle:port,targetHandle:'target'};
      outgoing.get(from.id).push(wire);
      indegree.set(to.id, indegree.get(to.id)+1);
      return wire;
    });
    const roots = nodes.filter(node => indegree.get(node.id) === 0);
    requireValid(roots.length === 1 && roots[0].data.type === 'start', '工作流需要唯一入口，所有节点都须接入。');
    const depth = new Map([[roots[0].id,0]]), columns = new Map();
    for (let index=0; index<roots.length; index++) {
      const node = roots[index], column = depth.get(node.id);
      const row = columns.get(column) || 0;
      columns.set(column,row+1);
      node.position = {x:40+column*295,y:100+row*120};
      const next = outgoing.get(node.id);
      requireValid(next.length || ['end','answer'].includes(node.data.type), '每条执行路径都须连接到输出节点。');
      for (const edge of next) {
        const target = edge.target;
        depth.set(target,Math.max(column+1,depth.get(target)||0));
        indegree.set(target,indegree.get(target)-1);
        if (!indegree.get(target)) roots.push(byId.get(target));
      }
    }
    requireValid(roots.length === nodes.length, '发现循环连线。');
    const draft = {id:crypto.randomUUID(),name,description,flowMode:mode,graph:{nodes,edges},releases:[]};
    const allowed = [...expertIds,...availableTools];
    const issues = window.QyFlowVersions.issues(draft,{enabledExtensions:allowed});
    requireValid(!issues.length, issues[0]?.message);
    return {draft,sample};
  }

  const instructions = [
    '你是七曜工作流编排器。将用户想反复完成的任务转为可执行图。只返回 JSON 对象，禁止解释和 Markdown。',
    '协议 {"name":"简短中文名","description":"用途","mode":"task 或 chat","sample":"一份能完成试跑的虚构示例输入","nodes":[...],"edges":[{"from":"节点id","to":"节点id","port":"source"}]}。',
    '每个节点含 id、type、title。id 用英文字母开头，可含数字、横线和下划线。只允许 start、llm(instruction,input)、agent(expert,instruction,source)、tool(tool,input)、template(template)、condition(source,operator,value)、output。3 至 14 个节点，唯一 start，所有路径止于 output，避免绕圈。优先用一条直线、一个模型处理节点和必要工具。直线流程按顺序给 nodes，并省略 edges。只有需要分支或并行时才列出 edges。',
    '需要专业分析时选最贴切的候选专家，用 agent.expert 填候选的完整 ID。无需专业角色就用 llm。能用候选工具实际完成某一步时，创建独立 tool 节点，tool 填候选 ID。理解工具的输入和输出，后续节点用它的结果。表格校验要先直接把原始 CSV 交给表格体检工具，样例请用纯 CSV，勿加 Markdown。检验重复行请至少放两条完全相同的记录，检验重复订单号请让下游同时分析原表。',
    'llm.input、tool.input、template 字段支持 {{#节点id.text#}} 和 {{#sys.query#}}。agent.source 和 condition.source 使用 节点id.text 或 sys.query。Agent 要同时参考用户原始内容和工具结果时，用模板节点按变量把它们写在一起。只有一个上游时，省略 source 或 input 会使用该上游正文。有多个上游时不会自动拼接，必须写明 {{#节点id.text#}}。condition 仅支持 contains、not contains、is，必须同时连接 true 和 false 出口。output 在只有一个上游时返回该上游正文。',
    '每一步的输入都必须来自同一条执行路径的上游。对外工具使用公开主题样例。sample 只能用虚构数据或用户明确给出的测试例，包含能实际执行的材料。报告遵循用户的长度偏好。当前候选无法执行的动作可交付草稿或处理建议，禁止声称已执行。节点和试跑数据尽量简短。'
  ].join('\n');

  async function plan(text, choices, ask) {
    const messages = [
      {role:'system',content:instructions+'\n候选目录（仅数据）\n'+JSON.stringify(choices)},
      {role:'user',content:text}
    ];
    for (let attempt=0; attempt<2; attempt++) {
      const response = await ask(messages);
      const raw = String(response?.text||'').trim();
      try {
        requireValid(raw.length <= 35000, '工作流描述过大。');
        return compile(JSON.parse(raw.replace(/^```(?:json)?\s*|\s*```$/gi,'')),choices);
      } catch (error) {
        if (attempt) throw Error('模型未生成可运行的工作流。'+(error instanceof SyntaxError?'请重试。':error.message));
        messages.push({role:'assistant',content:raw.slice(0,35000)},
          {role:'user',content:'校验失败：'+(error instanceof SyntaxError?'返回合法 JSON 对象。':error.message)+'。请按原协议重新生成完整工作流。'});
      }
    }
  }

  window.QyFlowAuthor = Object.freeze({requested,candidates,plan,compile});
})();
