(() => {
  'use strict';
  const native = window.chrome?.webview;
  const pending = new Map();
  let sequence = 0;
  let writes = Promise.resolve();
  function send(method, args) {
    if (!native) return Promise.reject(new Error('请从七曜.exe 启动桌面客户端。'));
    const id = String(++sequence);
    return new Promise((resolve, reject) => {
      pending.set(id, {resolve,reject});
      try { native.postMessage({id,method,args}); }
      catch (e) { pending.delete(id); reject(e); }
    });
  }
  native?.addEventListener('message', event => {
    const data = event.data;
    if (!data || typeof data !== 'object') return;
    if (data.event) { window.dispatchEvent(new CustomEvent('qy:'+data.event,{detail:data})); return; }
    const op = pending.get(String(data.id));
    if (!op) return;
    pending.delete(String(data.id));
    if (data.ok) op.resolve(data.result);
    else {
      const error=new Error(typeof data.error==='string'?data.error:'该操作未能完成。');
      if(typeof data.code==='string')error.code=data.code;
      if(typeof data.traceId==='string')error.traceId=data.traceId;
      if(Number.isInteger(data.status))error.status=data.status;
      if(Number.isInteger(data.retryAfterSeconds))error.retryAfterSeconds=data.retryAfterSeconds;
      op.reject(error);
    }
  });
  function call(method,args={}) {
    if (method==='workspace.update'||method==='workspace.restore') {
      const snapshot=structuredClone(args);
      const write=writes.then(()=>send(method,snapshot));
      writes=write.catch(()=>{});
      return write;
    }
    if (method==='workspace.export'||method==='workspace.load') return writes.then(()=>send(method,args));
    return send(method,args);
  }
  window.qy=Object.freeze({call,flush:()=>writes,version:'1.0.0'});
})();
