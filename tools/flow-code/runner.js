(() => {
  'use strict';
  const url=URL.createObjectURL(new Blob([WORKER_SOURCE],{type:'text/javascript'}));
  let pythonRuntime,templateRuntime;
  function getTemplateRuntime(){
    if(!templateRuntime)templateRuntime=new Promise((resolve,reject)=>{
      const script=document.createElement('script');script.src='vendor/flow-code/template-data.js';
      script.onload=()=>resolve(window.QyFlowTemplateSource);
      script.onerror=()=>{templateRuntime=null;reject(Error('模板运行时未能加载。'));};
      document.head.append(script);
    });
    return templateRuntime;
  }
  function getPython(){
    if(!pythonRuntime)pythonRuntime=new Promise((resolve,reject)=>{
      const script=document.createElement('script');script.src='vendor/flow-code/python-data.js';
      script.onload=()=>resolve(window.QyFlowPythonSource);
      script.onerror=()=>{pythonRuntime=null;reject(Error('Python 运行时未能加载。'));};
      document.head.append(script);
    });
    return pythonRuntime;
  }
  window.QyIsolatedCode=async(code,inputs,timeout,signal,language)=>{
    const python=language==='python'?await getPython():null;
    const templating=language==='template'?await getTemplateRuntime():null;
    return new Promise((resolve,reject)=>{
    signal?.throwIfAborted();
    const worker=new Worker(url);
    const abort=()=>finish(null,Error('代码运行已停止。'));
    const timer=setTimeout(()=>finish(null,Error('代码节点运行超时。')),timeout+3000);
    function finish(result,error){
      clearTimeout(timer);signal?.removeEventListener('abort',abort);worker.terminate();
      if(error)reject(error);else resolve(result);
    }
    signal?.addEventListener('abort',abort,{once:true});
    worker.onerror=()=>finish(null,Error('隔离代码运行时启动失败。'));
    worker.onmessage=({data})=>finish(data.result,data.ok?null:Error(data.error));
    worker.postMessage({code,inputs,timeout,python,templating});
    });
  };
})();
