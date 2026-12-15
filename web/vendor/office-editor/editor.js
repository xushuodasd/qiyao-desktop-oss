(async () => {
  'use strict';
  const webview=window.chrome.webview;
  const status=document.querySelector('#office-status'), overwrite=document.querySelector('#save'), copy=document.querySelector('#save-copy');
  const meta=document.querySelector('#office-name');
  let clean=0,revision=0,ready=false,saving=false,editor,pending;
  let canSave=meta.dataset.canSave==='1';
  function say(text,error=false){
    status.textContent=text;status.title=text;status.dataset.error=String(error);
  }
  function paint(){
    overwrite.disabled=!ready||saving||(canSave&&revision===clean);
    copy.disabled=!ready||saving;
  }
  function post(type,fields={}){webview.postMessage({type,...fields});}
  function dirty(replaced=false){
    if(!ready)return;
    if(replaced)canSave=false;
    revision++;say('有未保存的修改');paint();post('dirty',{dirty:true});
  }
  function report(error){say(error?.message||'无法打开文档。',true);}
  async function save(snapshot,asCopy=false){
    if(!ready||saving)return false;
    saving=true;paint();say('正在保存…');
    const savingRevision=revision;
    try{
      const bytes=await snapshot();
      if(bytes.length>40*1024*1024)throw Error('文件超过 40 MB，无法保存。');
      const chunks=[];
      for(let i=0;i<bytes.length;i+=16384)chunks.push(String.fromCharCode(...bytes.subarray(i,i+16384)));
      const result=await new Promise(resolve=>{
        pending=resolve;
        post('save',{copy:asCopy||!canSave,base64:btoa(chunks.join(''))});
      });
      if(!result.ok){
        say(result.error||'已取消保存。',!!result.error);
        return false;
      }
      canSave=true;clean=savingRevision;
      const remaining=revision!==clean;
      say(remaining?'还有未保存的修改':'已保存 '+result.name);
      post('dirty',{dirty:remaining});
      return true;
    }catch(error){report(error);return false;}
    finally{saving=false;pending=null;paint();}
  }
  webview.addEventListener('message',event=>{if(event.data?.type==='save-result')pending?.(event.data);});
  overwrite.onclick=()=>void save(editor.snapshot);
  copy.onclick=()=>void save(editor.snapshot,true);
  document.addEventListener('keydown',event=>{
    if(!event.ctrlKey&&!event.metaKey)return;
    const key=event.key.toLowerCase();
    if(key!=='s'&&key!=='o')return;
    event.preventDefault();event.stopPropagation();
    if(key==='o')say('请从七曜右侧的文件入口打开其他文档。');
    else if(editor)void save(editor.snapshot,event.shiftKey);
  },true);
  try{
    const raw=document.querySelector('#office-bytes');
    const binary=atob(raw.textContent);raw.remove();
    const bytes=Uint8Array.from(binary,char=>char.charCodeAt(0));
    const engine=await import(meta.dataset.engine);
    editor=engine.mount(document.querySelector('#office-content'),{
      bytes,name:meta.dataset.name,dirty,save,
      ready:()=>{ready=true;clean=revision;say('可编辑');paint();post('ready');},
      error:report
    });
  }catch(error){report(error);}
})();
