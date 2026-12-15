(() => {
  'use strict';
  const call=window.qy.call;
  const presets=[
    ['custom','自定义兼容服务',''],
    ['deepseek','DeepSeek','https://api.deepseek.com'],
    ['openai','OpenAI','https://api.openai.com/v1'],
    ['bailian','阿里云百炼 · 中国','https://dashscope.aliyuncs.com/compatible-mode/v1'],
    ['bailian-token','阿里云百炼 · Token Plan','https://token-plan.cn-beijing.maas.aliyuncs.com/compatible-mode/v1'],
    ['ollama','Ollama · 本机','http://localhost:11434/v1']
  ];
  const maximum=64;

  function mountCustom(body,initial,ui,onDefault){
    const {el,btn,input,field,status,say,actions,perform}=ui;
    let config=initial;
    const feedback=status();
    const configured=()=>config.modelProviders||[];
    async function update(patch){
      config=await call('config.set',{provider:patch});
      await window.QyApp.refreshSettings();
    }
    function modelTable(container,editing){
      const table=el('table','qs-model-table'),head=table.createTHead().insertRow();
      for(const label of ['显示名称','实际请求模型','图片输入','上下文窗口',editing?'':'操作']){
        const cell=el('th','',label);cell.scope='col';head.append(cell);
      }
      container.append(table);return table.createTBody();
    }
    function modelRow(table,...cells){
      const row=table.insertRow();
      for(const item of cells)row.insertCell().append(item);
      return row;
    }
    function render(message=''){
      body.replaceChildren();
      const header=el('header','qs-model-head'),heading=el('div');
      heading.append(el('h3','','模型'),el('p','','管理模型及提供商连接。每家提供商可保存多个模型。'));
      header.append(heading,btn('＋ 添加模型',()=>edit(null),true));body.append(header);
      const list=el('div','qs-provider-list');list.setAttribute('aria-label','模型提供商');
      if(!configured().length)list.append(el('p','qs-model-empty','添加第一个模型，开始使用七曜。'));
      for(const provider of configured()){
        const card=el('section','qs-provider'),top=el('div','qs-provider-head'),copy=el('div','qs-provider-copy');
        const avatar=el('span','qs-provider-mark',Array.from(provider.name||'M')[0].toUpperCase());avatar.setAttribute('aria-hidden','true');
        copy.append(el('strong','',provider.name),el('small','',provider.models.length+' 个模型'));
        const modify=btn('编辑',()=>edit(provider));modify.setAttribute('aria-label','编辑 '+provider.name);
        const remove=btn('删除',()=>perform(feedback,'',async()=>{
          const ok=await call('native.confirm',{title:'删除「'+provider.name+'」？',message:'会移除这家提供商的连接、密钥和已保存的模型。',action:'删除',danger:true});
          if(!ok)return;
          await update({action:'remove',id:provider.id});render('已删除提供商。');
        }));
        remove.className='qs-provider-delete';remove.setAttribute('aria-label','删除 '+provider.name);
        top.append(avatar,copy,actions(modify,remove));card.append(top);
        const wrap=el('div','qs-model-table-wrap');card.append(wrap);
        const table=modelTable(wrap,false);
        for(const model of provider.models){
          const label=el('span','qs-model-id qs-model-label',model.label||model.id);
          const id=el('span','qs-model-id',model.id);
          const current=window.QyApp.defaultModelChoice();
          const selected=current?.source==='custom'&&provider.id===current.providerId&&model.id===current.id;
          const test=btn('测试',()=>perform(feedback,'正在测试 '+model.id+'…',async()=>{
            const result=await call('ai.test',{providerId:provider.id,modelId:model.id,vision:model.vision});
            say(feedback,'已验证 '+model.id+(result.vision?' 可识别图片。':' 可回复。'));
          }));
          test.setAttribute('aria-label','测试 '+model.id);
          const defaultControl=selected?el('span','qs-provider-chip qs-model-default','默认'):btn('设为默认',()=>perform(feedback,'正在切换…',async()=>{
            await onDefault({source:'custom',providerId:provider.id,id:model.id});
            config=window.QyApp.modelConfig();render('已切换默认模型。');
          }));
          const image=el('span','qs-model-image',model.vision?'支持':'—');
          const context=el('span','qs-model-context',model.contextWindow?model.contextWindow.toLocaleString('zh-CN'):'—');
          modelRow(table,label,id,image,context,actions(test,defaultControl));
        }
        list.append(card);
      }
      body.append(list,feedback);say(feedback,message);
    }

    function edit(existing){
      const modal=el('dialog','qs-model-modal'),form=el('form','qs-model-form');
      const heading=el('h3','',existing?'编辑提供商':'添加模型');heading.id='qs-model-editor-title';
      modal.setAttribute('aria-labelledby',heading.id);
      const close=btn('×',()=>modal.close());close.className='qs-x';close.setAttribute('aria-label','关闭模型编辑');
      const header=el('header','qs-model-modal-head');header.append(heading,close);
      const providerSelect=el('select','qs-input');
      if(!existing){
        for(const provider of configured())providerSelect.add(new Option(provider.name,'saved:'+provider.id));
        for(const [id,name] of presets)providerSelect.add(new Option(name,id));
        providerSelect.value='custom';
      }
      let saved=existing, catalog=[], models=[], replacing=null;
      const name=input('','输入提供商的显示名称'),url=input('','https://服务地址/v1','url');
      const key=input('','输入密钥','password'),clear=input('','','checkbox');
      name.required=url.required=true;name.maxLength=80;url.maxLength=2048;key.maxLength=8192;
      const checkbox=(label,control)=>{
        const wrapper=el('label','qs-model-check');wrapper.append(control,el('span','',label));return wrapper;
      };
      const clearLabel=checkbox('清除保存的密钥',clear);
      clear.onchange=()=>{key.disabled=clear.checked;if(clear.checked)key.value=''; catalog=[];drawCatalog();};
      const identity=el('details','qs-connection-details'), connection=el('div','qs-model-connection');
      identity.append(el('summary','','连接设置'),connection);
      connection.append(field('提供商名称',name),field('服务根地址',url),field('API Key',key),clearLabel);
      const manual=input('','输入模型 ID'),search=input('','筛选获取到的模型','search');
      manual.maxLength=256;search.setAttribute('aria-label','筛选模型');
      const picked=el('div','qs-model-table-wrap'),list=el('div','qs-model-options');
      list.setAttribute('aria-label','可选模型');
      const options=el('details','qs-model-catalog'),summary=el('summary','','可选模型');
      options.append(summary,search,list);
      const note=status();
      const has=id=>models.some(model=>model.id.trim()===id);
      function add(model,originalId=''){
        if(has(model.id))return;
        if(models.length>=maximum)throw Error('一个提供商最多可保存 64 个模型。');
        models.push({id:model.id,originalId,label:model.label||'',vision:!!model.vision,
          contextWindow:model.contextWindow||0,maxOutputTokens:model.maxOutputTokens||0});
      }
      function drawPicked(){
        picked.replaceChildren();
        if(!models.length){picked.append(el('small','qs-model-empty','从模型列表选择，或输入模型 ID。'));return;}
        const table=modelTable(picked,true);
        models.forEach((model,index)=>{
          const label=input(model.label,model.id||'可选'),id=input(model.id,'服务端模型 ID');
          const context=input(model.contextWindow||'','未知','number');
          context.min='1024';context.max='4194304';context.step='1';
          context.title='该模型的上下文窗口，单位为 token。';
          context.setAttribute('aria-label','上下文窗口 · '+(index+1));
          context.oninput=()=>{model.contextWindow=context.valueAsNumber||0;};
          label.maxLength=80;id.maxLength=256;id.required=true;
          label.setAttribute('aria-label','显示名称 · '+(index+1));id.setAttribute('aria-label','实际请求模型 · '+(index+1));
          label.oninput=()=>{model.label=label.value;};
          id.oninput=()=>{
            if(model.id.trim()!==id.value.trim()){
              model.contextWindow=0;model.maxOutputTokens=0;context.value='';
            }
            model.id=id.value;label.placeholder=id.value||'可选';drawCatalog();
          };
          const request=el('div','qs-model-request-field');
          const choose=btn('⌄',()=>pickModel(model));choose.setAttribute('aria-label','从列表选择模型 · '+(index+1));
          request.append(id,choose);
          const vision=input('','','checkbox');vision.checked=model.vision;
          vision.setAttribute('aria-label',models.length===1?'支持图片输入':'支持图片输入 · '+(index+1));
          vision.onchange=()=>model.vision=vision.checked;
          const remove=btn('×',()=>{models=models.filter(item=>item!==model);if(model===replacing)replacing=null;drawPicked();drawCatalog();manual.focus();});
          remove.setAttribute('aria-label','移除模型 · '+(index+1));remove.className='qs-picked-remove';
          modelRow(table,label,request,checkbox('',vision),context,remove);
        });
      }
      function drawCatalog(){
        options.hidden=!catalog.length;
        summary.textContent=replacing?'更换请求模型':'可选模型';
        list.replaceChildren();
        if(!catalog.length)return;
        const searchTerm=search.value.trim().toLowerCase(),filtered=catalog.filter(m=>(m.id+' '+(m.name||'')).toLowerCase().includes(searchTerm));
        if(!replacing&&filtered.length&&filtered.length<=maximum){
          const all=input('','','checkbox');
          all.checked=filtered.every(item=>has(item.id));
          all.indeterminate=!all.checked&&filtered.some(item=>has(item.id));
          all.onchange=()=>{
            if(all.checked&&models.length+filtered.filter(item=>!has(item.id)).length>maximum){
              say(note,'请缩小筛选范围，单家提供商最多保存 64 个模型。',true);drawCatalog();list.querySelector('input')?.focus();return;
            }
            if(all.checked)for(const item of filtered)add(item);
            else {const ids=new Set(filtered.map(item=>item.id));models=models.filter(item=>!ids.has(item.id.trim()));}
            drawPicked();drawCatalog();list.querySelector('input')?.focus();
          };
          list.append(checkbox('全选筛选结果',all));
        }
        const master=list.querySelector('input');
        for(const item of filtered.slice(0,120)){
          const caption=item.name&&item.name!==item.id?item.name+' · '+item.id:item.id;
          if(replacing){
            const option=btn(caption,()=>{
              const target=replacing,index=models.indexOf(target);
              if(target.id.trim()!==item.id){
                target.id=item.id;target.vision=!!item.vision;
                target.contextWindow=item.contextWindow||0;target.maxOutputTokens=item.maxOutputTokens||0;
              }
              replacing=null;options.open=false;drawPicked();drawCatalog();
              picked.querySelectorAll('.qs-model-request-field button')[index]?.focus();
            });
            option.disabled=has(item.id)&&replacing.id.trim()!==item.id;
            list.append(option);continue;
          }
          const toggle=input('','','checkbox');toggle.checked=has(item.id);
          toggle.onchange=()=>{
            try{
              if(toggle.checked)add(item);else models=models.filter(model=>model.id.trim()!==item.id);
              drawPicked();
              if(master){
                master.checked=filtered.every(entry=>has(entry.id));
                master.indeterminate=!master.checked&&filtered.some(entry=>has(entry.id));
              }
            }catch(e){toggle.checked=has(item.id);say(note,e.message,true);}
          };
          list.append(checkbox(caption,toggle));
        }
        if(!filtered.length)list.append(el('small','qs-model-empty','没有匹配的模型。'));
        if(filtered.length>120)list.append(el('small','qs-model-empty','显示前 120 项，输入关键词缩小范围。'));
      }
      search.oninput=drawCatalog;
      search.onkeydown=event=>{
        if(event.key==='Enter'&&!event.isComposing){event.preventDefault();list.querySelector('button:enabled,input:enabled')?.focus();}
      };
      function load(provider,preset){
        saved=provider;catalog=[];replacing=null;search.value='';manual.value='';models=[];
        name.value=provider?.name||preset?.[1]||'';
        if(!provider&&preset?.[0]==='custom')name.value='';
        url.value=provider?.baseUrl||preset?.[2]||'';
        key.value='';key.disabled=false;key.placeholder=provider?.hasKey?'已保存，留空保留':'本机服务可免密';
        clear.checked=false;clearLabel.hidden=!provider?.hasKey;
        identity.open=!provider||!!existing;
        for(const model of provider?.models||[])add(model,model.id);
        drawPicked();drawCatalog();say(note,'');
      }
      providerSelect.onchange=()=>{
        const id=providerSelect.value;
        load(configured().find(p=>'saved:'+p.id===id),presets.find(p=>p[0]===id));
      };
      url.oninput=key.oninput=()=>{if(catalog.length){catalog=[];drawCatalog();}};
      function addManual(){
        const id=manual.value.trim();if(!id)return;
        add({id,vision:false});manual.value='';drawPicked();drawCatalog();
      }
      manual.onkeydown=event=>{
        if(event.key==='Enter'&&!event.isComposing){event.preventDefault();try{addManual();}catch(e){say(note,e.message,true);}}
      };
      function fetchCatalog(target=null){
        if(!url.reportValidity())return;
        void perform(note,'正在获取模型…',async()=>{
          catalog=await call('ai.models',{providerId:saved?.id||'',baseUrl:url.value.trim(),key:key.value,clearKey:clear.checked});
          const listed=new Map(catalog.map(item=>[item.id,item]));
          for(const model of models){
            const item=listed.get(model.id.trim());
            if(!item)continue;
            if(!model.contextWindow)model.contextWindow=item.contextWindow||0;
            model.maxOutputTokens=item.maxOutputTokens||0;
          }
          drawPicked();
          showCatalog(target);
          say(note,catalog.length?'找到 '+catalog.length+' 个模型。':'此连接没有可列出的模型。');
        });
      }
      function pickModel(target){
        if(!catalog.length&&target){fetchCatalog(target);return;}
        showCatalog(target);
      }
      function showCatalog(target){
        replacing=target;search.value='';options.open=!!catalog.length;drawCatalog();
        if(catalog.length)requestAnimationFrame(()=>search.focus());
      }
      const discover=btn('获取模型列表',()=>fetchCatalog());
      summary.onclick=event=>{
        if(replacing){event.preventDefault();replacing=null;options.open=false;drawCatalog();}
      };
      const modelTitle=el('div','qs-model-section-head');
      modelTitle.append(el('strong','','模型映射'),discover);
      const manualRow=el('div','qs-model-manual');manualRow.append(field('手动添加模型 ID',manual),btn('加入',()=>{try{addManual();}catch(e){say(note,e.message,true);}}));
      async function save(test){
        if(!form.reportValidity())return;
        try{addManual();}catch(e){say(note,e.message,true);return;}
        if(!models.length){say(note,'请至少加入一个模型。',true);manual.focus();return;}
        const selection=models.map(model=>({id:model.id.trim(),label:model.label.trim(),vision:model.vision,
          contextWindow:model.contextWindow,maxOutputTokens:model.maxOutputTokens}));
        if(selection.some(model=>!model.id)){say(note,'请填写实际请求模型。',true);return;}
        if(new Set(selection.map(model=>model.id)).size!==selection.length){say(note,'实际请求模型有重复，请保留一条。',true);return;}
        const preferred=saved?.id===config.activeProviderId?config.ai.model:saved?.model;
        const edited=models.find(model=>model.originalId&&model.originalId===preferred&&model.id.trim()!==preferred);
        await perform(note,test?'正在保存并测试…':'正在保存…',async()=>{
          const preset=existing?.preset||saved?.preset||providerSelect.value;
          await update({action:'save',id:saved?.id||'',name:name.value.trim(),baseUrl:url.value.trim(),
            preset:preset.startsWith('saved:')?'custom':preset,key:key.value,clearKey:clear.checked,models:selection,
            modelEdit:edited?{from:edited.originalId,to:edited.id.trim()}:undefined});
          saved=configured().find(p=>p.id===saved?.id)||configured().at(-1);
          const edits=models.filter(model=>model.originalId&&model.originalId!==model.id.trim())
            .map(model=>({from:model.originalId,to:model.id.trim()}));
          await window.QyApp.relinkCustomModels(saved.id,edits);
          let result='模型已保存。';
          if(test){
            const selected=selection[0];
            try{
              const verified=await call('ai.test',{providerId:saved.id,modelId:selected.id,vision:selected.vision});
              result='已保存 '+selection.length+' 个模型。已验证 '+selected.id+(verified.vision?' 可识别图片。':' 可回复。');
            }catch(e){result='模型已保存。'+selected.id+' 连接测试失败。'+e.message;}
          }
          modal.close();render(result);
        });
      }
      const submit=btn('保存',null,true);submit.type='submit';
      form.onsubmit=event=>{event.preventDefault();void save(false);};
      form.append(header);
      const content=el('div','qs-model-modal-content');
      if(!existing)content.append(field('供应商',providerSelect));
      content.append(identity,modelTitle,note,options,picked,manualRow);
      const footer=actions(btn('取消',()=>modal.close()),btn('保存并测试连接',()=>save(true)),submit);
      footer.classList.add('qs-model-modal-foot');form.append(content,footer);
      modal.append(form);modal.addEventListener('close',()=>modal.remove());
      body.append(modal);load(existing,presets[0]);modal.showModal();
      (existing?name:providerSelect).focus();
    }
    render();
  }

  function mount(body,config,ui,preferredTab){
    const {el,btn,status,say,perform,actions}=ui;
    const official=window.QyOfficialModels;
    const page=el('div','qs-model-page'),head=el('header','qs-model-head'),heading=el('div');
    const space=el('p','qs-model-space'),money=el('p','qs-qiyao-points');
    money.setAttribute('aria-live','polite');
    heading.append(el('h3','','模型设置'),space,money);
    const feedback=status();
    const bill=btn('查看用量账单',()=>perform(feedback,'',official.billing));
    const balanceRetry=btn('重试点数',()=>official.refresh({catalog:false}));
    head.append(heading,actions(bill,balanceRetry));
    const tabs=el('div','qs-model-tabs');tabs.setAttribute('role','tablist');tabs.setAttribute('aria-label','模型来源');
    const panels={},buttons={};
    let activeTab=preferredTab||((official.state().session&&!config.modelProviders?.length)?'official':'custom');
    let initialTabPending=!preferredTab&&official.state().checking&&!config.modelProviders?.length;
    for(const [tab,label] of [['official','官方模型'],['custom','自定义模型']]){
      const button=btn(label,()=>selectTab(tab));
      button.id='qs-model-tab-'+tab;button.setAttribute('role','tab');button.setAttribute('aria-controls','qs-model-'+tab);
      buttons[tab]=button;tabs.append(button);
      const pane=el('section','qs-model-pane');
      pane.id='qs-model-'+tab;pane.setAttribute('role','tabpanel');pane.setAttribute('aria-labelledby',button.id);
      panels[tab]=pane;
    }
    tabs.onkeydown=event=>{
      if(!Object.values(buttons).includes(event.target)||!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
      event.preventDefault();
      const next=event.key==='Home'?'official':event.key==='End'?'custom':activeTab==='official'?'custom':'official';
      selectTab(next);buttons[next].focus();
    };
    function selectTab(tab){
      initialTabPending=false;
      activeTab=tab;
      for(const name of Object.keys(buttons)){
        const selected=name===tab;
        buttons[name].tabIndex=selected?0:-1;buttons[name].setAttribute('aria-selected',String(selected));
        panels[name].hidden=!selected;
      }
    }
    function draw(){
      if(!page.isConnected)return;
      const state=official.state(),session=state.session,points=official.points(),eligibility=official.pilotEligibility();
      if(initialTabPending&&!state.checking){
        selectTab(session?'official':'custom');
      }
      space.textContent=session?.user?.orgName|| (session?'当前空间':'七曜账号');
      money.dataset.state=points===0?'low':state.balanceState;
      money.textContent=state.checking?'正在读取账号…':!session?'登录后可查看七曜点数。':session.offline?'离线会话 · 点数未知':
        state.balanceState==='loading'?'正在读取七曜点数…':state.balanceState==='error'?'点数读取失败 · 当前点数未知':
        points===null?'当前空间点数未知':points===0?'七曜点数不足 · 0 点':'可用 '+official.formatPoints(points)+' 七曜点数';
      bill.disabled=!session||session.offline;
      balanceRetry.hidden=!session||session.offline||state.balanceState!=='error'&&!(state.balanceState==='ready'&&points===null);
      const panel=panels.official,previous=document.activeElement;
      const restore=panel.contains(previous)?previous.dataset.focusKey:null;
      panel.replaceChildren();
      if(eligibility){
        const banner=el('div','qs-model-access');
        const redeem=btn('兑换邀请码',()=>perform(feedback,'',official.redeem));
        redeem.dataset.focusKey='redeem';
        banner.append(el('p','',eligibility==='expired'?'当前通行证已到期。':'兑换邀请码后可使用官方模型。'),redeem);
        panel.append(banner);
      }
      if(!session||session.offline||state.catalogState!=='ready'||!state.models.length){
        const empty=el('div','qs-model-access');
        const text=state.checking?'正在读取账号…':!session?'登录后可使用七曜官方模型。':session.offline?'联网后可读取官方模型目录。':
          state.catalogState==='error'?'官方模型目录读取失败。':state.catalogState==='ready'?'当前空间暂无官方模型。':'正在读取官方模型…';
        empty.append(el('p','',text));
        if(session&&!session.offline&&state.catalogState==='error'){
          const retry=btn('重试目录',()=>official.refresh({balance:false}));
          retry.dataset.focusKey='retry';empty.append(retry);
        }
        panel.append(empty);
      }else{
        const list=el('div','qs-official-list'),chosen=window.QyApp.defaultModelChoice();
        for(const model of state.models){
          const item=el('article','qs-official-model'),copy=el('div','qs-official-copy'),title=el('h4','',model.displayName);
          const bar=el('div','qs-official-meta');
          copy.append(title);
          for(const capability of model.capabilities)bar.append(el('span','qs-provider-chip',official.capabilities[capability]));
          if(Number.isInteger(model.contextTokens)&&model.contextTokens>0){
            bar.append(el('span','qs-provider-chip',`上下文窗口 ${model.contextTokens.toLocaleString('zh-CN')} Token`));
          }
          if(bar.childElementCount)copy.append(bar);
          if(model.prices.length){
            const prices=el('ul','qs-official-prices');
            for(const price of model.prices)prices.append(el('li','',official.priceLabel(price)));
            copy.append(prices);
          }
          const current=chosen?.source==='official'&&chosen.id===model.id;
          const toggle=current?el('span','qs-provider-chip','全局默认'):btn('设为默认',()=>perform(feedback,'正在切换…',async()=>{
            await window.QyApp.saveDefaultModel({source:'official',id:model.id});
            draw();say(feedback,'已切换默认模型。');
          }));
          if(toggle instanceof HTMLButtonElement){
            toggle.dataset.focusKey='default:'+model.id;
            toggle.disabled=!model.enabled;
            toggle.setAttribute('aria-label','设为默认 '+model.displayName);
          }
          const availability=el('span','qs-official-state',model.enabled?'可用':'不可用');
          availability.dataset.enabled=String(model.enabled);
          item.append(copy,actions(availability,toggle));list.append(item);
        }
        panel.append(list);
      }
      if(restore)[...panel.querySelectorAll('[data-focus-key]')].find(button=>button.dataset.focusKey===restore)?.focus();
    }
    page.append(head,tabs,panels.official,panels.custom,feedback);
    body.append(page);
    const pickInitial=initialTabPending;
    selectTab(activeTab);
    initialTabPending=pickInitial;
    mountCustom(panels.custom,config,ui,choice=>window.QyApp.saveDefaultModel(choice));
    draw();
    const events=new AbortController();
    const observer=new MutationObserver(()=>{
      if(!page.isConnected){events.abort();observer.disconnect();}
    });
    observer.observe(body,{childList:true});
    window.addEventListener('qy:official-models',draw,{signal:events.signal});
    void official.refresh();
  }
  window.QyModelSettings=Object.freeze({mount});
})();
