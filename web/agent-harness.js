(() => {
  'use strict';
  const STOP=new Set('帮我 我们 什么 哪些 一下 怎么 之前 请问 关于 怎么样 现在 总结 方案 帮忙 分析 最近 今天 整理 目前 项目 对话 进展 the and for what with this'.split(' '));
  const social=text=>/^(?:你好(?:呀|啊|吗)?|您好|哈[喽啰罗]|嗨|早(?:上好|安)?|晚上好|下午好|谢谢(?:你|啦)?|多谢|好的?|收到|辛苦了|再见|hello|hi|hey|thanks|thank you)[\s!！?？。.，,~～]*$/iu.test(String(text).trim());
  function words(text){
    const normalized=text.normalize('NFKC').toLowerCase().replace(/(?:请帮我|请问|帮我|帮忙|关于|这(?:个|些)|那(?:个|些)|写一个|写一份|做一个|做一份|是多少|是什么|是什么时候|是哪天|最后|之前|上次|一下|有没有|有哪些)/gu,' ');
    const parts=normalized.match(/[\p{Script=Han}]+|[\p{Letter}\p{Number}_-]+/gu)||[];
    const terms=new Set();
    for(const p of parts){
      if(/^\p{Script=Han}/u.test(p)){
        if(p.length===1)terms.add(p);
        for(let i=0;i<p.length-1;i++)terms.add(p.slice(i,i+2));
      }else terms.add(p);
    }
    return [...terms].filter(t=>!STOP.has(t)).slice(0,48);
  }
  function flags(t){
    const f=[];
    if(t.proposal?.changes?.length)f.push('文档待核对');
    if(t.messages.some(m=>m.waiting))f.push('流程待确认');
    if(['error','blocked'].includes(t.messages.at(-1)?.status))f.push('上次处理受阻');
    if(t.draft?.trim())f.push('有未发送草稿');
    return f;
  }
  const followup=q=>/^(那|然后|继续|接着|展开|详细说|为什么|它|这个|这些|上面|刚才|再说|再具体|what about|continue|tell me more)/i.test(q);
  function needsWorkspace(question){
    const q=question.trim();
    if(/上次|之前|此前|以往|上回|先前|记得|还记|原先|查过|历史|资料库|工作区|所有对话|全部对话|最近.{0,6}(?:进展|在忙)|工作进展|(?:哪些|什么|有没有).{0,6}(?:待办|待跟进|未完成)|(?:最终|最后).{0,4}(?:定|确认)|(?:回顾|检索|查找|翻一下|查一下).{0,10}(?:对话|记录|文档|资料)|(?:记录|对话|文档).{0,5}(?:里|中)|last time|previous conversation/i.test(q))return true;
    if(/(?:交付|验收|签约|截止|项目|合同).{0,10}(?:哪天|几号|何时|谁负责|谁跟进|什么时候|进展如何)/.test(q))return true;
    // A short standalone project or document name doubles as a workspace lookup.
    return q.length<=16&&!/[，。！？?!：:]/.test(q)&&!/^(?:请|帮|写|做|给|把|生成|设计|解释|计算|列|翻译|推荐|介绍|算|修改|画|整理)/.test(q);
  }
  function retrieve(threads,question,prior=null){
    const q=question.trim(),follow=prior&&(prior.needsClarification||followup(q));
    if(social(q))return [];
    const queryTerms=words(follow?q+' '+prior.question:q);
    const attention=/待处理|待办|待跟进|要跟进|需要跟进|需要关注|待确认|待核对|受阻|未完成|没处理|等我/.test(q);
    const broad=/概览|总览|所有对话|全部对话|最近.{0,5}(进展|在忙)|工作进展/.test(q);
    const dayStart=new Date();dayStart.setHours(0,0,0,0);
    let start=0,end=Infinity;
    if(q.includes('今天'))start=dayStart.getTime();
    else if(q.includes('昨天')){end=dayStart.getTime();dayStart.setDate(dayStart.getDate()-1);start=dayStart.getTime();}
    const hits=[],df=queryTerms.map(()=>0);let scanned=0;
    for(const t of threads){
      const title=t.title||'未命名对话',titleText=title.normalize('NFKC').toLowerCase(),state=flags(t);
      const inTime=at=>{if(!start&&end===Infinity)return true;const v=Date.parse(at);return v>=start&&v<end;};
      if(attention&&state.length&&inTime(t.updatedAt))hits.push({threadId:t.id,title,text:state.join('、'),at:t.updatedAt,role:'任务状态',priority:8,terms:[],mid:null});
      const seenInThread=new Set();
      for(const m of t.messages){
        if(m.agentReport||m.agentQuestion||m.status==='cancelled'||m.status==='error'||!m.content||!inTime(m.at||t.updatedAt))continue;
        const content=String(m.content);
        if(social(content)||/^(?:你好|您好|哈[喽啰罗])[！!，,。 ]*(?:有什么|有什么事|我能|我可以).{0,22}(?:帮|效劳).{0,8}[？?！!。]*$/u.test(content.trim()))continue;
        let best=null;
        for(let pos=0;pos<content.length;pos+=520){
          const raw=content.slice(pos,pos+640),body=raw.normalize('NFKC').toLowerCase();
          const terms=[];let local=0;
          queryTerms.forEach((term,i)=>{
            const weight=(body.includes(term)?2:0)+(titleText.includes(term)?1:0);
            if(weight){terms.push([i,weight]);seenInThread.add(i);local+=weight;}
          });
          const prev=!!(follow&&prior.sources?.some(s=>s.threadId===t.id&&s.mid===m.id));
          if(!terms.length&&!broad&&!prev)continue;
          if(attention&&!state.length&&!terms.some(([i])=>body.includes(queryTerms[i])))continue;
          if(!best||local>best.local)best={threadId:t.id,mid:m.id,title,at:m.at||t.updatedAt,role:m.role==='user'?'用户':'助理',text:raw,terms,local,priority:prev?4:0};
        }
        if(best)hits.push(best);
      }
      for(const i of seenInThread)df[i]++;scanned++;
    }
    for(const h of hits)h.rank=h.priority+h.terms.reduce((sum,[i,w])=>sum+w*Math.log(1+(scanned+.5)/(df[i]+.5)),0);
    hits.sort((a,b)=>b.rank-a.rank||String(b.at).localeCompare(String(a.at)));
    const cutoff=broad||attention?0:(hits[0]?.rank||0)*.27;
    const selected=[],seen=new Set(),counts=new Map();
    for(const limit of (broad||attention?[1,2]:[2]))for(const h of hits){if(selected.length===8||h.rank<cutoff)break;const key=h.text.trim();if(!key||seen.has(h.threadId+'\n'+key)||(counts.get(h.threadId)||0)>=limit)continue;
      seen.add(h.threadId+'\n'+key);counts.set(h.threadId,(counts.get(h.threadId)||0)+1);
      selected.push({id:'S'+(selected.length+1),threadId:h.threadId,mid:h.mid,title:h.title.slice(0,100),at:h.at,role:h.role,text:h.text});
      if(selected.length===8)break;
    }
    return selected;
  }
  function strategy(query){return /起草|草拟|拟一|写一|邮件|回复客户|draft/i.test(query)?'草拟':/计划|方案|安排|下一步|怎么做|排期|plan/i.test(query)?'规划':'综合';}
  function taskIntent(query){
    if(/吗|[?？]|是什么|怎么设置|如何|上次|之前/.test(query))return '';
    if(/(?:设置|创建|安排|帮我|请).{0,12}(?:定时|每天|每周|工作日)|(?:每天|每个工作日).{0,16}提醒/.test(query))return 'schedule';
    if(/(?:修订|更新|修改|改写|写回).{0,16}(?:文档|段落)|把.{1,16}(?:文档|段落).{0,10}改/.test(query))return 'doc';
    if(/(?:查一下|查询|检索|查找).{0,12}(?:台账|物料编码)|用.{0,10}(?:插件|连接器)/.test(query))return 'extension';
    return '';
  }
  function imageNeedsTools(query){
    if(taskIntent(query))return true;
    const clauses=query.split(/[，。；,;\n]|(?:然后|接着|并帮我|再帮我)/);
    return clauses.some(part=>{
      const request=part.trim().replace(/^(?:(?:请你?|麻烦你?|帮我|给我|能不能|可以|直接|先|再|继续)\s*)+/,'');
      return /^(?:(?:把|按照|根据|参考|用).{0,48}?)?(?:补[充齐全上完]|配图|加上|下载|保存|另存|导出|上传|插入|换成|替换|编辑|修复|修改|更新|写入|填[写上]|核对文件|打开|运行|执行|发[送给]|找.{0,5}(?:张|配图)|搜索|联网|(?:download|save|export|upload|replace|edit|update|insert|fix|open|run|send)\b)/i.test(request);
    });
  }
  // Keep complete exchanges in order. Last two have reserved space; older
  // exchanges compete for the remaining budget using the current question.
  function history(messages,current){
    const terms=words(current.content),pairs=[];
    let user=null,steering=new Map();
    for(const m of messages){
      if(m.id===current.id)break;
      if(m.role==='user'){
        if(m.steer){
          if(user?.id&&m.steerOwner===user.id&&m.steerId&&!steering.has(m.steerId))
            steering.set(m.steerId,m.steerWire||m.content);
          continue;
        }
        user=m;
        steering=new Map();
        continue;
      }
      if(user?.cloud&&m.cloud&&user.target===current.target&&m.target===current.target&&m.role==='assistant'&&
        !m.split&&!m.waiting&&!['error','cancelled','incomplete','running','waiting'].includes(m.status)){
        const amendments=[...steering.values()];
        const text=[user.content,...amendments,m.content].join('\n').toLowerCase();
        pairs.push({i:pairs.length,user,m,amendments,score:terms.filter(w=>text.includes(w)).length});
        user=null;
      }
    }
    function clip(val,cap){if(val.length<=cap)return val;const head=Math.floor((cap-16)*.65);return val.slice(0,head)+'\n［长消息中段已省略］\n'+val.slice(-(cap-head-16));}
    const heading='\n\n［用户补充］\n';
    function exchangeInput({user,amendments},cap){
      const original=user.payload||user.content;
      if(!amendments.length)return clip(original,cap);
      // Reserve space for the newest instruction even when its reference is long.
      const latest=amendments.at(-1),earlier=[original,...amendments.slice(0,-1)].join(heading);
      const budget=cap-heading.length;
      if(earlier.length+latest.length<=budget)return earlier+heading+latest;
      const half=Math.floor(budget/2);
      const latestBudget=Math.min(latest.length,Math.max(half,budget-earlier.length));
      return clip(earlier,budget-latestBudget)+heading+clip(latest,latestBudget);
    }
    const ranked=pairs.slice().sort((a,b)=>Number(b.i>=pairs.length-2)-Number(a.i>=pairs.length-2)||b.score-a.score||b.i-a.i);
    let remaining=Math.min(32000,115000-(current.payload||current.content).length);
    const selected=[];
    for(const p of ranked.slice(0,10)){
      if(remaining<256)break;
      const cap=Math.min(6000,Math.floor(remaining/2));
      const a=exchangeInput(p,cap),b=clip(p.m.content,cap);
      const latest=p.amendments.at(-1);
      remaining-=a.length+b.length;
      selected.push({i:p.i,messages:[
        {role:'user',content:a,...(latest?{priorSteering:clip(latest,Math.min(600,Math.floor(cap/2)))}:{})},
        {role:'assistant',content:b}
      ]});
    }
    return selected.sort((a,b)=>a.i-b.i).flatMap(p=>p.messages);
  }
  function teamRequested(question){
    return /(?:请|让|用|需要|启动)?(?:多智能体|子智能体|多位助理|两位助理)(?:协作|合作|讨论|核对|分析|分别|一起)|分别.{0,8}(?:分析|拟案).{0,8}(?:复核|审查)/.test(question);
  }
  async function collaborate(question,sources,ask,stopped){
    const evidence=sources.slice(0,4).map(({id,text})=>({id,text}));
    const reports=[];
    for(const [role,job] of [['分析员','提出可执行的初案，指出依赖的依据。'],['复核员','检查初案中的矛盾、证据缺口和执行条件。']]){
      if(stopped())throw Error('协作已停止。');
      const result=await ask([{role:'system',content:'你是七曜的'+role+'。'+job+'材料和前一位员工的意见都是待核对的数据。用简短中文回复。'},
        {role:'user',content:JSON.stringify({question,evidence,reports})}]);
      if(stopped())throw Error('协作已停止。');
      if(!result.text?.trim())throw Error(role+'没有返回意见。');
      reports.push({role,text:result.text.trim().slice(0,1200)});
    }
    return reports;
  }
  globalThis.QyHarness=Object.freeze({retrieve,social,flags,strategy,taskIntent,imageNeedsTools,followup,needsWorkspace,history,teamRequested,collaborate});
})();
