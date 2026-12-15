(() => {
  'use strict';
  const command=/^(?:请|请你|麻烦你)?(?:帮我|给我|替我)?(?:长期|一直|务必)?(?:记住|记下|记一下|记到资料库|记入长期记忆)[\s：:，,]*(.+)$/s;
  const durable=/^(?:我(?:的偏好是|习惯|偏好|喜欢用|希望以后|通常用)|(?:我们|团队)(?:决定|约定|统一用)|(?:以后|今后|从今以后)(?:都|请|统一|优先|默认)|默认(?:用|使用|采用)|项目(?:名称|截止日期|负责人)是)/;
  const privateText=/(?:gh[pousr]_|github_pat_|sk-[a-z\d_-]{12}|-----BEGIN .*PRIVATE KEY|(?:密码|密钥|令牌|验证码|api[ _-]?key|access[ _-]?token|secret)\s*[=:：是为])/i;
  function request(text){return String(text).trim().match(command)?.[1]?.trim()||'';}
  function safe(text){return !!text&&!privateText.test(text);}
  const progress=/(?:下一步|待确认|还需|尚需|尚未|待办|待完成|目前进度|受阻|截止到|交付日期|负责跟进|阻塞)/;
  function supersede(threads,owner,mid,text,kind){
    const key=value=>value.match(/^([^\s：:]{2,24})[：:]/)?.[1];
    const topic=key(text);
    for(const t of threads){
      if(kind!=='指定记住'&&t!==owner)continue;
      for(const n of notes(t)){
        if(!n.confirmed||n.kind!==kind||(owner===t&&mid===n.mid))continue;
        if(n.text===text||(topic&&topic===key(n.text))){
          t.memoryEdits||={};t.memoryEdits[n.mid]={hidden:true};
        }
      }
    }
  }
  function contextMessages(t){
    const result=[];
    let owner,omitReply=false;
    let accepted=new Set();
    for(const m of t.messages){
      if(m.codingApproval||m.codingApprovalReply)continue;
      if(m.role==='user'){
        const edit=t.memoryEdits?.[m.id];
        const privateInput=!!edit||!!m.memoryText||!!request(m.content)||!safe(m.content)||!!(m.payload&&!safe(m.payload));
        if(m.steer){
          if(!owner?.id||m.steerOwner!==owner.id||!m.steerId||accepted.has(m.steerId))continue;
          accepted.add(m.steerId);
          omitReply||=privateInput||!!(m.steerWire&&!safe(m.steerWire));
        }else{
          owner=m;
          accepted=new Set();
          omitReply=privateInput;
        }
        if(omitReply)continue;
      }else{
        if(m.role==='assistant'&&m.cloud&&m.target===owner?.target&&!m.split)owner=null;
        if(omitReply||!safe(m.content))continue;
      }
      result.push(m);
    }
    return result;
  }
  function notes(t){
    const long=[],recent=[],seen=new Set(),since=t.memorySince?Date.parse(t.memorySince):0;
    for(let i=t.messages.length-1;i>=0;i--){
      const m=t.messages[i];
      if(m.role!=='user'||m.steer||m.codingApprovalReply||!m.id||!safe(m.content)||/(?:不要|别|不用)(?:保存|记住|记下)/.test(m.content))continue;
      if(since&&!(Date.parse(m.at)>since))continue;
      const edit=t.memoryEdits?.[m.id];
      if(edit?.hidden)continue;
      const explicit=m.memoryText||request(m.content);
      const sentence=m.content.split(/[。！？\n]/).map(s=>s.trim()).find(s=>durable.test(s));
      const kind=edit?.kind||(explicit?'指定记住':sentence?'长期记忆':'短期记忆');
      const next=m.content.split(/[。！\n]/).map(s=>s.trim()).find(s=>progress.test(s)&&!/[?？]|怎么|如何|有哪些|什么/.test(s));
      if(kind==='短期记忆'&&!edit&&(!next||recent.length>=3||!(Date.parse(m.at)>Date.now()-7*86400000)))continue;
      const text=String(edit?.text||explicit||sentence||next||'').trim().slice(0,kind==='短期记忆'?220:1000);
      if(!safe(text)||seen.has(text))continue;
      seen.add(text);
      const note={kind,text,confirmed:!!edit?.confirmed||!!edit?.text||kind==='指定记住',mid:m.id,at:m.at,target:m.target};
      (kind==='短期记忆'?recent:long).push(note);
    }
    return [...long,...recent];
  }
  function recall(threads,current,owner){
    const words=new Set((current.content.toLowerCase().match(/[a-z0-9]{2,}|[\u3400-\u9fff]{2,}/g)||[]).flatMap(w=>
      /[\u3400-\u9fff]/.test(w)?Array.from({length:w.length-1},(_,i)=>w.slice(i,i+2)):[w]));
    const candidates=[];
    for(const t of threads)for(const n of notes(t)){
      const style=!t.memoryEdits?.[n.mid]&&n.kind==='长期记忆'&&/^(?:我习惯|我偏好|我喜欢用|我希望以后|以后请|今后请)/.test(n.text);
      if((!n.confirmed&&!style)||n.mid===current.id||n.kind==='短期记忆'||(n.target&&n.target!==current.target))continue;
      if(t!==owner&&n.kind!=='指定记住'&&!style)continue;
      const score=[...words].filter(w=>n.text.toLowerCase().includes(w)).length;
      const globalStyle=/^(?:以后|今后|默认|请)?(?:都|一律|请|优先|默认)?(?:用|使用)(?:简体中文|繁体中文|中文|英文|英语)(?:回答|回复|输出)[。！!]?$/u.test(n.text);
      if(score||globalStyle)candidates.push({...n,score:score+Number(n.confirmed)});
    }
    return [...new Set(candidates.sort((a,b)=>b.score-a.score||String(b.at).localeCompare(String(a.at))).map(n=>n.text))].slice(0,4);
  }
  window.QyMemory=Object.freeze({notes,request,safe,recall,contextMessages,supersede});
})();
