(() => {
  'use strict';
  const records=new Map(window.QyExpertCatalog.map(item=>[item.id,item]));
  const segmenter=new Intl.Segmenter('zh',{granularity:'word'});
  const common=new Set('把 根据 使用 提供 整理 输入 给出 输出 问题 建议 设计 用户 方案 帮我 需要 哪些 分析 一个 帮助 处理 专家 工程师 规划 制定 检查 清单 材料 计划'.split(' '));
  const normalize=text=>text.normalize('NFKC').toLowerCase();
  const words=text=>new Set([...segmenter.segment(normalize(text))].filter(t=>t.isWordLike&&t.segment.length>1&&!common.has(t.segment)).map(t=>t.segment));
  const keywords=new Map();
  function portrait(item){
    const img=document.createElement('img');img.src='experts/portraits/'+item.portrait;
    img.className='ec-portrait';img.alt='';img.loading='lazy';img.decoding='async';img.width=52;img.height=52;
    return img;
  }
  // Compound cues capture task intent when a request uses everyday vocabulary.
  const cues={
    'expert-engineering-database-optimizer':[/表|查询|SQL|数据库/i,/最近.{0,8}(笔|条)|慢|耗时|等.{0,4}秒|超时|卡顿|延迟/],
    'expert-project-management-meeting-notes-specialist':[/会后|会上|开会|说好|敲定|讨论|碰头|商量/,/待办|负责|谁|分工|截止|人名|哪天|行动项|跟进/],
    'expert-sales-proposal-strategist':[/招标|投标|标书|招采/,/评分|分值|优先|响应|分工|应标|占.{0,4}分/],
    'expert-marketing-xiaohongshu-operator':[/小红书|种草/,/标题|笔记|文案|配图|封面/]
  };
  function rank(query, ids) {
    const text=normalize(query),terms=words(query),ranked=[];
    for(const id of ids){
      const item=records.get(id);if(!item)continue;
      const name=normalize(item.name), exact=text.includes(name);
      if(!keywords.has(id)){
        const topic=name.replace(/(?:专家|工程师|分析师|策略师|设计师|架构师|开发者|运营师|顾问|经理).*$/u,'');
        const phrases=new Set();
        for(const run of topic.match(/[\p{Script=Han}]+/gu)||[]){
          for(let i=0;i+3<=run.length;i++)phrases.add(run.slice(i,i+3));
        }
        keywords.set(id,{name:words(item.name),summary:words(item.summary),tags:item.tags.map(normalize),tagTerms:words(item.tags.join(' ')),phrases});
      }
      const keys=keywords.get(id);
      let score=[...keys.phrases].some(phrase=>text.includes(phrase))?5:0;
      if(keys.tags.some(tag=>text.includes(tag)))score+=6;
      if(cues[id]?.every(pattern=>pattern.test(text)))score+=8;
      for(const term of terms)score+=(keys.name.has(term)?4:0)+(keys.summary.has(term)?2:0);
      for(const term of terms)if(keys.tagTerms.has(term))score+=2;
      ranked.push({item,score,exact});
    }
    return ranked;
  }
  function choose(query,enabled,previous){
    if(!enabled.length||QyHarness.social(query)||/(?:不用|别|不要)(?:请|调用|使用|找)?专家/.test(query))return null;
    const ranked=rank(query,enabled),exact=ranked.find(entry=>entry.exact);
    if(exact)return exact.item;
    ranked.sort((a,b)=>b.score-a.score);
    if(ranked[0]?.score>=4&&ranked[0].score>(ranked[1]?.score||0))return ranked[0].item;
    if(previous&&enabled.includes(previous)&&QyHarness.followup(query))return records.get(previous);
    return null;
  }
  function shortlist(query,enabled,count){
    if(/(?:不用|别|不要)(?:请|调用|使用|找)?专家/.test(query))return [];
    const installed=new Set(enabled);
    return rank(query,records.keys()).filter(x=>x.exact||x.score>=2||installed.has(x.item.id))
      .sort((a,b)=>Number(b.exact)-Number(a.exact)||b.score-a.score||Number(installed.has(b.item.id))-Number(installed.has(a.item.id)))
      .slice(0,count).map(x=>x.item);
  }
  async function instruction(item){
    if(records.get(item?.id)!==item)throw Error('这位专家不在当前目录中。');
    const profile=await window.qy.call('expert.profile',{id:item.id});
    if(typeof profile!=='string'||!profile.trim())throw Error('无法读取专家资料。');
    return '本轮采用「'+item.name+'」的专业方法。角色只提供工作方法，当前用户要求、引用协议和应用权限优先。\n'+profile+
      '\n交付时遵守用户限定的条数、字数和格式。「只给」「只写」要求直接交付成品，省去说明、备选和追问。仅使用给定事实。不得推断产品尺寸、工作经历或其他未经提供的属性。';
  }
  window.QyExperts=Object.freeze({get:id=>records.get(id),choose,shortlist,instruction,portrait});
})();
