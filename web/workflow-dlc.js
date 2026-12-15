(function(){
  'use strict';
  const files=['vendor/js-yaml/js-yaml.umd.min.js',...[
    'flow-routing.js','flow-versions.js','flow-nodes.js','flow-author.js','flow-runtime.js',
    'flow-review.js','flow-template-field.js','studio-flow.js'
  ].map(file=>'dlcs/workflow/'+file)];
  const loadedFiles=new Set();
  let loading,loaded=false,uses=0;
  function load(){
    if(loaded)return Promise.resolve();
    if(loading)return loading;
    loading=(async()=>{
      for(const path of files){
        if(loadedFiles.has(path))continue;
        await new Promise((resolve,reject)=>{
          const script=document.createElement('script');script.src=path;
          script.onload=resolve;
          script.onerror=()=>{script.remove();reject(Error('工作流 DLC 的组件无法加载。'));};
          document.head.append(script);
        });
        loadedFiles.add(path);
      }
      const exports=['QyFlowRouting','QyFlowVersions','QyFlowNodes','QyFlowAuthor','QyFlowRuntime','QyFlowReview','QyFlowTemplateField','renderFlowStudio'];
      if(exports.some(name=>!window[name]))throw Error('工作流 DLC 启动失败。');
      await new Promise((resolve,reject)=>{
        const style=document.createElement('link');style.rel='stylesheet';style.href='dlcs/workflow/studio-flow.css';
        style.onload=resolve;
        style.onerror=()=>{style.remove();reject(Error('工作流 DLC 的界面样式无法加载。'));};
        const next=document.querySelector('link[href="studio-auto.css"]');
        if(next)next.before(style);else document.head.append(style);
      });
      loaded=true;
    })().finally(()=>{loading=null;});
    return loading;
  }
  function hold(){
    uses++;
    return ()=>{uses--;};
  }
  async function use(operation){
    const release=hold();
    try{return await operation();}
    finally{release();}
  }
  window.QyWorkflowDlc=Object.freeze({load,loaded:()=>loaded,busy:()=>uses>0,hold,use});
})();
