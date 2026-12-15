(() => {
  'use strict';
  const definitions = {
    'find-skills': {type:'插件', engine:'model', name:'发现技能', group:'工作工具',
      summary:'告诉助理要找哪种技能，自动匹配并安装精选库中的一个。支持需求排序、验收测试、营销策划等任务。',
      permission:'仅安装随七曜发布、通过版本与内容校验的文字技能。匹配时只发送本次需求。',
      placeholder:'例如：帮我找一个给待开发需求排优先级的技能…'}
  };
  for(const [service,name,summary,placeholder] of [
    ['github','GitHub 仓库搜索','按主题或编程语言找仓库，获取项目简介和仓库链接。','例如：topic:local-first language:TypeScript'],
    ['feishu','飞书文档搜索','输入关键词，在已授权的飞书空间查找文档、表格和知识库页面。','输入文档标题或关键词，最多 30 个字符…'],
    ['notion','Notion 页面搜索','按标题查找已分享给连接的页面和数据源，返回可打开的链接。','输入页面标题，例如：季度路线图'],
    ['gmail','Gmail 邮件搜索','用关键词、发件人或时间范围查找邮件会话，查看摘要。','例如：subject:发票 newer_than:30d'],
    ['hackernews','Hacker News 帖子','输入帖子编号，查看标题、作者和讨论链接。','输入帖子编号，例如：8863']
  ]) definitions['oc-'+service]={type:'连接器',gateway:service,name,summary,placeholder,
    group:({github:'开发工具',feishu:'协作文档',notion:'协作文档',gmail:'邮件',hackernews:'信息检索'})[service],
    permission:'OpenConnector · 只读 · '+(service==='hackernews'?'需要应用网关，无需绑定新闻账号':'需要应用网关及已授权的默认账号')};

  function plain(value) {
    if(typeof value==='string')return value.replace(/<[^>]*>/g,'').trim().slice(0,500);
    if(Array.isArray(value))return value.map(v=>plain(v?.plain_text||v?.text?.content)).join('').slice(0,500);
    return '';
  }
  function link(value){
    try{const u=new URL(value);return ['https:','http:'].includes(u.protocol)&&!u.username&&!u.password?u.href:'';}catch{return '';}
  }
  function format(service,data){
    if(service==='hackernews'){
      if(!data||data.deleted||data.dead)return '这条帖子不存在或已删除。';
      if(!Number.isSafeInteger(data.id))throw Error('网关返回的帖子格式无法读取。');
      return [plain(data.title)||plain(data.text)||'讨论',plain(data.by),link(data.url),'https://news.ycombinator.com/item?id='+data.id].filter(Boolean).join('\n');
    }
    const rows=service==='github'?data?.repositories:service==='gmail'?data?.threads:data?.results;
    if(!Array.isArray(rows))throw Error('网关返回的结果与当前连接器不兼容。');
    if(!rows.length)return '没有找到匹配项。可以换个关键词，或检查网关账号的可见范围。';
    return rows.slice(0,5).map((r,i)=>{
      const prop=Object.values(r.properties||{}).find(p=>p?.type==='title');
      const title=plain(r.title_highlighted)||plain(r.full_name)||plain(r.title)||plain(prop?.title)||plain(r.meta?.title)||plain(r.snippet)||plain(r.threadId)||plain(r.id)||'未命名';
      const url=link(r.html_url||r.url||r.result_meta?.url||r.meta?.url);
      return [String(i+1)+'. '+title,plain(r.description||r.summary_highlighted),url].filter(Boolean).join('\n');
    }).join('\n\n');
  }

  async function verifiedGuide(id){
    if(!Object.hasOwn(QyGuideLock,id))throw Error('技能尚未登记校验信息。');
    const text=await qy.call('skill.contentGuide',{id});
    const bytes=new TextEncoder().encode(text.replace(/\r\n/g,'\n'));
    const digest=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),n=>n.toString(16).padStart(2,'0')).join('');
    if(digest!==QyGuideLock[id])throw Error('技能内容与发布版本不一致，已停止。请重新解压正式版本。');
    return text;
  }
  function discoveryRequest(input){
    return /(?:找|安装|发现|推荐|匹配).{0,50}(?:技能|skill)|(?:技能|skill).{0,18}(?:找|安装|推荐)/i.test(input)
      && !/(?:不要|不想|别|禁止|无需).{0,8}(?:装|找|推荐|发现)/.test(input);
  }
  async function find(context,state,changeExtensions){
    const query=context.userQuery?.trim();
    if(!query)throw Error('请在对话里描述要找的技能。');
    const active=()=>!context.stopped?.()&&state.enabledExtensions.includes('find-skills');
    const choices=QyContentCatalog.items.filter(i=>!i.format&&Object.hasOwn(QyGuideLock,i.id));
    const result=await qy.call('ai.chat',{requestId:context.requestId||crypto.randomUUID(),messages:[
      {role:'system',content:'根据用户的工作需求只选择一项直接匹配的技能。用户拒绝安装、问题无关或证据不足时选 null。仅输出 JSON {"id":"选项编号"} 或 {"id":null}。候选技能如下：\n'+choices.map(i=>i.id+' | '+i.name+' | '+i.summary).join('\n')},
      {role:'user',content:query.slice(0,3000)}]});
    if(!active())throw Error('技能发现已停止。');
    let match;
    try{const answer=JSON.parse(result.text.trim().replace(/^```(?:json)?\s*|\s*```$/gi,''));match=choices.find(i=>i.id===answer.id);}catch{throw Error('模型返回的匹配结果无法读取，请重试。');}
    if(!match)return {text:'精选库里暂时没有合适的技能。',trace:[],blocked:false};
    const id='content-'+match.id;
    await verifiedGuide(match.id);
    if(!active())throw Error('技能发现已停止。');
    if(/(?:不要|别|无需|禁止|暂不).{0,5}(?:安装|启用)|只(?:想|要)?(?:看|推荐)/.test(query))
      return {text:'推荐「'+match.name+'」。'+match.summary,trace:[],blocked:false};
    const installed=state.installedExtensions.includes(id);
    if(installed&&!state.enabledExtensions.includes(id))return {text:'「'+match.name+'」已安装且已关闭。可以在已安装列表里重新开启。',trace:[],blocked:false};
    if(!installed)await changeExtensions({installedExtensions:[...state.installedExtensions,id],enabledExtensions:[...state.enabledExtensions,id]});
    return {text:(installed?'可使用':'已安装')+'「'+match.name+'」。'+match.summary+'\n从对话框的「+ → 技能」即可使用。',trace:['精选技能库 · 版本校验通过'],blocked:false};
  }
  window.QyAdapters=Object.freeze({definitions,format,verifiedGuide,discoveryRequest,find});
})();
