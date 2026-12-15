(() => {
  'use strict';
  // All document handles and staged edits belong to one user turn. Only the
  // existing document review UI can apply changes to the workspace.
  function create({searchHistory,documents,allowed,canPropose,existingProposal,saved}) {
    const known=new Set(saved?.known),seen=new Map(saved?.seen),changes=new Map(saved?.changes);
    let editedId=saved?.editedId||null;
    const tool=(name,desc,fields,fn)=>QyPi.tool(name,desc,fields,args=>{
      if(!allowed())throw Error('当前设置仅允许使用本条消息。');
      return fn(args);
    });
    const find=id=>documents().find(d=>d.id===id);
    const available=id=>{
      const doc=known.has(id)&&find(id);
      if(!doc)throw Error('请先检索并选择有效的资料库文档。');
      return doc;
    };
    const tools=[
      tool('search_workspace','从历史对话、用户记忆及七曜工作状态中检索相关记录。用具体项目名或关键词。',{query:'检索关键词'},({query})=>searchHistory(query.trim().slice(0,160))),
      tool('search_documents','按文件名或关键词查找资料库。优先用文件名。返回文档编号、文件名、所在文件夹和一段摘要。',{query:'文件名或关键词'},({query})=>{
        const result=QyLibrary.search(query, documents());
        result.forEach(d=>known.add(d.id));
        return result;
      }),
      tool('read_document','阅读已找到的文档及其段落编号。从 0 开始，返回 next 时可继续读取。',{id:'文档编号',offset:'起始段落序号，例如 0'},({id,offset})=>{
        const d=available(id),match=/^(\d+)(?::(\d+))?$/.exec(offset);
        if(!match)throw Error('请使用 0 或上次返回的 next 读取文档。');
        let index=Number(match[1]),position=Number(match[2]||0);
        if(!Number.isSafeInteger(index)||index>d.blocks.length||position>(d.blocks[index]?.text.length||0))throw Error('无效的文档位置。');
        const blocks=[];let room=8000;
        while(index<d.blocks.length&&blocks.length<10&&room>0){
          const b=d.blocks[index],text=b.text.slice(position,position+room),key=JSON.stringify([id,b.id]);
          const prior=seen.get(key),visible=prior?.original===b.text?prior.visible:[];
          visible.push(text);seen.set(key,{original:b.text,visible});
          position+=text.length;room-=text.length;
          blocks.push({id:b.id,text,truncated:position<b.text.length});
          if(position<b.text.length)break;
          index++;position=0;
        }
        return {title:d.title,blocks,next:index<d.blocks.length?(position?index+':'+position:String(index)):null};
      })
    ];
    if(canPropose)tools.push(tool('propose_edit','为已读的本地文档段落提出替换建议。按原文逐字匹配，用户核对后才能写入。一次任务维护一份文档。',{
      id:'文档编号',block:'段落编号',oldText:'原文中唯一的待替换片段',newText:'替换文字'
    },({id,block,oldText,newText})=>{
      const d=available(id),b=d.blocks.find(b=>b.id===block),prior=seen.get(JSON.stringify([id,block]));
      if(existingProposal()||d.kind!=='local'||(editedId&&editedId!==id))throw Error('已有待核对建议或当前文档仅供读取。');
      if(!b?.editable||!prior||prior.original!==b.text||!prior.visible.some(part=>part.includes(oldText)))throw Error('请先阅读目标段落并核对当前原文。');
      const current=changes.get(block)?.text??b.text,at=current.indexOf(oldText);
      if(at<0||at!==current.lastIndexOf(oldText)||oldText===newText||newText.length>16000)throw Error('原文必须唯一匹配且建议需有实际改动。');
      const text=current.slice(0,at)+newText+current.slice(at+oldText.length);
      if(text.length>100000)throw Error('段落过长。');
      changes.set(block,{id:block,oldText:b.text,text,checked:true});editedId=id;
      return {status:'待用户核对',title:d.title,block};
    }));
    function proposal(){
      if(!changes.size)return null;
      const d=available(editedId);
      if(!allowed()||existingProposal()||[...changes.values()].some(c=>d.blocks.find(b=>b.id===c.id)?.text!==c.oldText))
        throw Error('原文或待核对建议已变化，请重新运行。');
      return {doc:d,changes:[...changes.values()]};
    }
    function checkpoint(){return {known:[...known],seen:[...seen],changes:[...changes],editedId};}
    return {tools,proposal,checkpoint};
  }
  globalThis.QyPiWorkspace=Object.freeze({create});
})();
