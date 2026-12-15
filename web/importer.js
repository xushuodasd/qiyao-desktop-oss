(() => {
  'use strict';
  const LIMITS={threads:200,messages:2000,memories:5000,text:1000};
  const THREAD_WARNING='对话过多，仅导入前 200 个。';
  const MESSAGE_WARNING='有对话消息过多，每个对话仅导入前 2000 条。';
  const MEMORY_WARNING='记忆过多，仅导入前 5000 条。';
  const fail=message=>{throw new Error(message)};
  const textOf=value=>value==null?'':String(value);
  function isoTime(value){
    if(value==null||value==='')return '';
    if(typeof value==='string'){
      const parsed=Date.parse(value);
      return Number.isNaN(parsed)?'':new Date(parsed).toISOString();
    }
    const number=Number(value);
    if(!Number.isFinite(number)||number<=0)return '';
    const date=new Date(number<1e12?number*1000:number);
    return Number.isNaN(date.getTime())?'':date.toISOString();
  }
  function roleOf(value){
    if(value==='human')return 'user';
    return value==='user'||value==='assistant'?value:'';
  }
  function memoryText(value){
    if(value&&typeof value==='object')value=value.text;
    if(typeof value!=='string')return '';
    return value.replace(/^\s*(?:[-*•]|\d+[.)、])\s*/,'').trim().slice(0,LIMITS.text);
  }
  function lineMemories(text){
    return textOf(text).split(/\r\n|\n|\r/).map(memoryText).filter(Boolean);
  }
  function conversationKind(item){
    if(!item||typeof item!=='object'||Array.isArray(item))return '';
    if(item.mapping&&typeof item.mapping==='object')return 'chatgpt';
    if(Array.isArray(item.chat_messages))return 'claude';
    if(Array.isArray(item.messages))return 'generic';
    return '';
  }
  function chatGptContent(content){
    if(!content||typeof content!=='object')return '';
    const parts=Array.isArray(content.parts)?content.parts:[];
    const chunks=parts.filter(part=>typeof part==='string').map(part=>part.trim()).filter(Boolean);
    if(chunks.length)return chunks.join('\n');
    return typeof content.text==='string'?content.text.trim():'';
  }
  function chatGptNodes(conversation){
    const mapping=conversation.mapping,nodes=[],visited=new Set();
    let cursor=conversation.current_node;
    if(cursor&&mapping[cursor]){
      while(cursor&&mapping[cursor]&&!visited.has(cursor)){
        visited.add(cursor);nodes.push(mapping[cursor]);cursor=mapping[cursor].parent;
      }
      return nodes.reverse();
    }
    const ids=Object.keys(mapping);
    let current=ids.find(id=>{const parent=mapping[id]?.parent;return !parent||!mapping[parent]});
    if(current===undefined)current=ids[0];
    while(current!==undefined&&mapping[current]&&!visited.has(current)){
      visited.add(current);const node=mapping[current];nodes.push(node);
      const children=Array.isArray(node.children)?node.children.filter(id=>mapping[id]):[];
      current=children.length?children[children.length-1]:undefined;
    }
    return nodes;
  }
  function fromChatGpt(conversation){
    const messages=[];
    for(const node of chatGptNodes(conversation)){
      const message=node?.message,role=roleOf(message?.author?.role);
      if(!role)continue;
      const content=chatGptContent(message.content);
      if(!content)continue;
      messages.push({role,content,at:isoTime(message.create_time)});
    }
    return {title:textOf(conversation.title).trim()||'导入的对话',createdAt:isoTime(conversation.create_time),
      updatedAt:isoTime(conversation.update_time)||messages[messages.length-1]?.at||'',messages};
  }
  function fromClaude(conversation){
    const messages=[];
    for(const item of conversation.chat_messages){
      const role=roleOf(item?.sender);
      if(!role)continue;
      let content=typeof item.text==='string'?item.text:'';
      if(!content&&Array.isArray(item.content))content=item.content.filter(part=>part?.type==='text'&&typeof part.text==='string').map(part=>part.text).join('\n');
      content=content.trim();
      if(!content)continue;
      messages.push({role,content,at:isoTime(item.created_at)});
    }
    return {title:textOf(conversation.name||conversation.title).trim()||'导入的对话',createdAt:isoTime(conversation.created_at),
      updatedAt:isoTime(conversation.updated_at)||messages[messages.length-1]?.at||'',messages};
  }
  function fromGeneric(thread){
    const messages=[];
    for(const item of thread.messages){
      const role=roleOf(item?.role);
      if(!role)continue;
      let content=typeof item.content==='string'?item.content:'';
      if(!content&&Array.isArray(item.content))content=item.content.filter(part=>part?.type==='text'&&typeof part.text==='string').map(part=>part.text).join('\n');
      content=content.trim();
      if(!content)continue;
      messages.push({role,content,at:isoTime(item.at||item.created_at||item.create_time)});
    }
    return {title:textOf(thread.title||thread.name).trim()||'导入的对话',
      createdAt:isoTime(thread.createdAt||thread.created_at||thread.create_time),
      updatedAt:isoTime(thread.updatedAt||thread.updated_at||thread.update_time)||messages[messages.length-1]?.at||'',messages};
  }
  function fromConversation(item,kind){
    if(kind==='chatgpt')return fromChatGpt(item);
    if(kind==='claude')return fromClaude(item);
    return fromGeneric(item);
  }
  function finish(conversations,memories){
    const warnings=[];
    let threads=conversations.map(entry=>{
      try{return entry.kind?fromConversation(entry.item,entry.kind):entry.thread}
      catch{return null}
    }).filter(thread=>thread&&thread.messages.length);
    for(const thread of threads){
      if(thread.messages.length>LIMITS.messages){
        thread.messages=thread.messages.slice(0,LIMITS.messages);
        thread.updatedAt=thread.messages[thread.messages.length-1]?.at||thread.updatedAt;
        if(!warnings.includes(MESSAGE_WARNING))warnings.push(MESSAGE_WARNING);
      }
    }
    if(threads.length>LIMITS.threads){threads=threads.slice(0,LIMITS.threads);warnings.push(THREAD_WARNING)}
    let lines=memories.map(memoryText).filter(Boolean);
    if(lines.length>LIMITS.memories){lines=lines.slice(0,LIMITS.memories);warnings.push(MEMORY_WARNING)}
    if(!threads.length&&!lines.length)fail('文件中没有可导入的对话或记忆。');
    return {threads,memories:lines,warnings};
  }
  function collect(root){
    const conversations=[],memories=[];
    function addConversation(item){
      const kind=conversationKind(item);
      if(kind)conversations.push({item,kind});
      else if(item&&typeof item==='object'&&typeof item.text==='string')memories.push(item);
      else if(typeof item==='string')memories.push(item);
    }
    if(Array.isArray(root)){
      for(const item of root)addConversation(item);
      return {conversations,memories};
    }
    if(!root||typeof root!=='object')fail('无法识别的导入格式。');
    if(Array.isArray(root.memories))memories.push(...root.memories);
    if(Array.isArray(root.threads)){
      for(const item of root.threads)addConversation(item);
    }else if(Array.isArray(root.conversations)){
      for(const item of root.conversations)addConversation(item);
    }else{
      addConversation(root);
    }
    return {conversations,memories};
  }
  function parse(name,text){
    const source=textOf(text).replace(/^\uFEFF/,'');
    if(!source.trim())fail('文件内容为空。');
    const lower=textOf(name).toLowerCase(),plain=lower.endsWith('.txt')||lower.endsWith('.md');
    if(plain)return finish([],lineMemories(source));
    let root;
    try{root=JSON.parse(source);}
    catch(error){
      if(lower.endsWith('.jsonl')){
        const items=[];
        try{
          for(const line of source.split(/\r\n|\n|\r/)){
            if(!line.trim())continue;
            const item=JSON.parse(line);
            if(Array.isArray(item))items.push(...item);else items.push(item);
          }
        }catch{items.length=0}
        if(!items.length)fail('文件不是有效的 JSON：'+error.message);
        root=items;
      }else if(lower.endsWith('.json')){
        fail('文件不是有效的 JSON：'+error.message);
      }else{
        return finish([],lineMemories(source));
      }
    }
    const gathered=collect(root);
    return finish(gathered.conversations,gathered.memories);
  }
  window.QyImporter=Object.freeze({parse});
})();
