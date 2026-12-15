(() => {
  'use strict';
  const call=window.qy.call;
  const dialog=document.createElement('dialog');dialog.id='qy-connector';dialog.className='qs-dialog qs-chat-tool';
  dialog.setAttribute('aria-labelledby','connector-title');
  dialog.innerHTML='<header class="qs-head"><h2 id="connector-title"></h2><button class="qs-x" type="button" aria-label="关闭连接面板">×</button></header><div class="qs-layout"><section class="qs-body"></section></div>';
  document.body.append(dialog);
  const body=dialog.querySelector('section'),heading=dialog.querySelector('h2');
  const {el,btn,input,field,status,say,actions,perform,busy}=QyPanel(dialog,body);
  dialog.addEventListener('close',()=>{if(!dialog.open){body.replaceChildren();}});
  function show(label,hint){
    heading.textContent=label;body.replaceChildren(el('p','qs-note',hint));body.scrollTop=0;
    if(!dialog.open)dialog.showModal();
  }
  function approvalControl(target,tool,grants,note){
    const current=()=>grants.find(item=>item.connectorId===target.connectorId&&item.name===tool.name);
    const control=btn('',()=>perform(note,'正在更新助理授权…',async()=>{
      const old=current();
      if(old){
        await call('mcp.agent.revoke',{connectorId:target.connectorId,id:old.id});
        grants.splice(grants.indexOf(old),1);say(note,'已移除助理授权。');
      }else{
        const grant=await call('mcp.agent.grant',{...target,name:tool.name});
        if(!grant?.id){say(note,'已取消授权。');return;}
        grants.push(grant);
        say(note,grant.direct?'助理可按请求读取。':'助理每次调用前会在对话中等待确认。');
      }
      paint();
    }));
    const paint=()=>{control.textContent=current()?'撤销助理授权':'允许助理调用';};
    paint();
    return control;
  }
  async function localMcp(id){
    const target={connectorId:id},note=status();
    body.append(note);
    await perform(note,'正在读取本机工具…',async()=>{
      const [directory,grants]=await Promise.all([call('mcp.agent.discover',target),call('mcp.agent.tools',{})]);
      for(const tool of directory.tools||[]){
        const detail=el('div','qs-tools');
        detail.append(el('p','qs-note',tool.description||tool.name),actions(approvalControl(target,tool,grants,note)));
        body.append(detail);
      }
      say(note,'本机只读');
    });
  }
  function mcp(endpointValue,selected,onResult) {
    const editor=el('div','qs-form'), note=status(), toolsPane=el('div'), authorizationPane=el('div','qs-form');
    const url=input(endpointValue,'https://服务地址/mcp','url');
    url.readOnly=true;
    const oauthArgs={connectorId:selected,url:new URL(endpointValue).href};
    let bound=false;
    const client=input('','服务登记的公共客户端 ID'),issuer=input('','https://授权服务域名','url');
    const advanced=el('details');advanced.append(el('summary','','授权设置'),field('授权发行方（跨域时填写）',issuer),field('公共 OAuth 客户端 ID（按服务要求填写）',client));
    const authNote=status(),stop=btn('取消授权',()=>call('mcp.oauth.cancel',oauthArgs).catch(err=>say(authNote,err.message,true)));
    stop.hidden=true;
    const authorize=btn('授权',async()=>{
      const task=perform(authNote,'请在系统浏览器中完成授权…',async()=>{
        const info=await call('mcp.oauth.authorize',{...oauthArgs,clientId:client.value.trim(),issuer:issuer.value.trim()});
        paintAuthorization(info);
        say(authNote,info.connected?'已授权，可以发现工具。':'该服务提供公开访问。');
      });
      stop.hidden=false;stop.disabled=false;
      try{await task;}finally{stop.hidden=true;}
    },true);
    const disconnect=btn('解除绑定',()=>perform(authNote,'正在解除绑定…',async()=>{
      const accepted=await call('native.confirm',{title:'解除 MCP 绑定？',action:'解除绑定',message:'移除七曜保存的此连接器授权。需要时可以重新授权。'});
      if(!accepted){say(authNote,'已取消。');return;}
      await call('mcp.oauth.disconnect',oauthArgs);toolsPane.replaceChildren();
      paintAuthorization({connected:false,requiresAuthorization:true});say(authNote,'已解除本机绑定。');
    }));
    function paintAuthorization(info){
      if('connected' in info)bound=!!(info.connected||info.refreshable);
      authorizationPane.hidden=!(bound||info.requiresAuthorization);
      disconnect.hidden=!bound;
      authorize.textContent=bound?'重新授权':'授权';
    }
    authorizationPane.hidden=true;
    authorizationPane.append(advanced,actions(authorize,disconnect,stop),authNote);
    if(url.value.startsWith('https:'))call('mcp.oauth.status',oauthArgs).then(info=>{if(info.connected||info.refreshable){paintAuthorization(info);say(authNote,info.connected?'已授权':'下次连接时更新授权。');}}).catch(()=>{});
    async function discover(){await perform(note,'正在连接服务…',async()=>{
      toolsPane.replaceChildren();
      const endpoint=new URL(url.value.trim());
      if(endpoint.search||endpoint.hash||endpoint.username||endpoint.password||!(endpoint.protocol==='https:'||(endpoint.protocol==='http:'&&['localhost','127.0.0.1','[::1]'].includes(endpoint.hostname))))throw Error('请填写 HTTPS 或本机 HTTP 地址，地址中不能含凭据或查询参数。');
      function checkEnabled(){if(!window.QyStudio.mcpAvailable(endpoint.href)||(selected&&!window.QyStudio.enabled(selected)))throw Error('此连接器已关闭，请在扩展中心开启后再试。');}
      checkEnabled();const data=await call('mcp.discover',oauthArgs);
      if(data.requiresAuthorization){
        if(endpoint.protocol!=='https:')throw Error('MCP OAuth 需要远程 HTTPS 地址。');
        paintAuthorization({requiresAuthorization:true});say(authNote,data.insufficientScope?'此服务需要更多权限，请重新授权。':'请授权后再使用工具。');say(note,'需要授权');return;
      }
      say(note,data.serverName+' · '+data.count+' 个工具');
      if(!data.tools?.length)return;
      const grants=await call('mcp.agent.tools',{}).then(value=>Array.isArray(value)?value:[]).catch(()=>[]);
      const chooser=el('select','qs-input');data.tools.forEach((t,i)=>{const o=el('option','',t.name);o.value=String(i);chooser.append(o);});
      const detail=el('div','qs-tools');
      function draw(){
        detail.replaceChildren();const t=data.tools[Number(chooser.value)];
        const spec=el('details'),pre=el('pre','qs-code',JSON.stringify(t.inputSchema||{},null,2));spec.append(el('summary','','查看参数定义'),pre);
        const json=el('textarea','qs-input');json.rows=3;json.value='{}';json.spellcheck=false;
        const out=status(),result=el('pre','qs-code');result.hidden=true;
        const run=btn('核对并调用',()=>perform(out,'正在准备调用…',async()=>{
          result.hidden=true;
          let args;try{args=JSON.parse(json.value);}catch{throw Error('参数需要是有效的 JSON 对象。');}
          if(!args||Array.isArray(args)||typeof args!=='object')throw Error('参数需要是 JSON 对象。');
          const request=JSON.stringify(args,null,2);
          const prompt='服务地址\n'+endpoint.href+'\n\n工具\n'+t.name+'\n\n参数\n'+request+'\n\n现在将这些参数发送给此工具？';
          if(prompt.length>4800)throw Error('参数超出本版本核对窗口的展示容量，请缩短输入。');
          const agreed=await call('native.confirm',{title:'调用 MCP 工具？',action:'调用工具',message:prompt});
          if(!agreed){say(out,'已取消调用。');return;}
          say(out,'正在等待服务返回…');
          checkEnabled();const r=await call('mcp.call',{...oauthArgs,name:t.name,arguments:args,confirmed:true});
          if(onResult){await onResult(t.name,r);dialog.close();return;}
          say(out,r.isError?'工具返回错误。':'调用已完成。',r.isError);result.textContent=r.text||'（空结果）';result.hidden=false;
        }),true);
        const approval=endpoint.protocol==='https:'?approvalControl(oauthArgs,t,grants,out):null;
        detail.append(el('p','qs-note',t.description||t.name),spec,field('调用参数 · JSON',json),
          actions(...(approval?[run,approval]:[run])),out,result);
      }
      chooser.onchange=draw;toolsPane.append(field('已发现的工具',chooser),detail);draw();
    });}
    editor.append(field('服务地址',url),actions(btn('发现工具',discover,true)),note,authorizationPane,toolsPane);body.append(editor);
  }
  async function open(id,onResult=null){
    if(busy())return;
    const studio=window.QyStudio,item=window.studioExtensionCatalog[id];
    if(!item||!studio.installed(id))return window.QyApp.notify('请先在扩展市场安装这项连接器。');
    if(item.type==='MCP'){
      if(!studio.enabled(id))return window.QyApp.notify('请先开启此连接器，再发现和调用工具。');
      if(item.transport==='stdio'){
        show(item.name,'批准后，助理可以在对话中校验 JSON 文本。');
        await localMcp(id);return;
      }
      show(item.name,onResult?'选择工具并核对参数，结果会保存在当前对话。':'发现本服务提供的工具，核对参数后可试运行。');
      mcp(item.endpoint,id,onResult);
      return;
    }
  }
  const legacyAgentTool='call_approved_mcp';
  function agentToolName(route){
    const slug=route.name.replace(/[^A-Za-z0-9_-]/g,'_').slice(0,27);
    return 'mcp_'+slug+'_'+route.id;
  }
  async function agentTools(chat,req,{legacy=false}={}){
    if(!window.QyStudio?.listMCP()?.length)return [];
    await window.QyStudio.flush();
    const approved=await call('mcp.agent.tools',{}).catch(()=>[]);
    if(!Array.isArray(approved)||!approved.length)return [];
    const grants=approved.filter(item=>item&&typeof item.id==='string'&&/^[a-f0-9]{32}$/.test(item.id)&&
      typeof item.connectorId==='string'&&typeof item.name==='string'&&item.inputSchema?.type==='object');
    const reject=message=>Object.assign(Error(message),{confirmedToolFailure:true});
    async function invoke(route,parameters){
      if(!parameters||typeof parameters!=='object'||Array.isArray(parameters))throw reject('工具参数必须为 JSON 对象。');
      if(JSON.stringify(parameters).length>4000)throw reject('工具参数过长。');
      req.controller.signal.throwIfAborted();
      const result=await call('mcp.agent.call',{id:route.id,arguments:parameters,chat,requestId:req.id});
      if(result?.denied)throw reject('用户取消了连接器调用。');
      if(result?.notExecuted)throw reject(result.error);
      return result;
    }
    if(!legacy)return grants.map(route=>{
      const label=route.connectorId+'/'+route.name;
      const description=[label,route.description?.trim(),'仅发送完成当前任务必需的数据。'].filter(Boolean).join('。');
      return {name:agentToolName(route),label,description,parameters:route.inputSchema,mutation:route.direct!==true,
        async execute(id,args,signal){
          signal.throwIfAborted();
          const result=await invoke(route,args);
          return {content:[{type:'text',text:JSON.stringify(result)}],details:{}};
        }
      };
    });
    const routes=new Map(grants.map(item=>[item.connectorId+'/'+item.name,item]));
    if(!routes.size)return [];
    const names=[...routes].map(([key,item])=>{
      const required=Array.isArray(item.inputSchema?.required)?item.inputSchema.required.filter(k=>typeof k==='string'&&/^[\w.-]{1,45}$/.test(k)).slice(0,8):[];
      return key+(required.length?'（必填 '+required.join('、')+'）':'');
    });
    const tool=QyPi.tool(legacyAgentTool,'调用用户批准的连接器工具。参数只包含完成当前任务必需的数据。可用工具：'+names.join('；'),
      {tool:'选择上面列出的完整连接器/工具名称',json_arguments:'按照工具要求提供 JSON 对象文本'},async args=>{
        const route=routes.get(args.tool);
        if(!route)throw reject('此 MCP 工具未获准。');
        let parameters;
        if(args.json_arguments.length>4000)throw reject('工具参数过长。');
        try{parameters=JSON.parse(args.json_arguments);}catch{throw reject('工具参数不是有效的 JSON 对象。');}
        return invoke(route,parameters);
      });
    tool.mutation=args=>routes.get(args.tool)?.direct!==true;
    return [tool];
  }
  window.QyConnectors=Object.freeze({open,busy,agentTools,legacyAgentTool});
})();
