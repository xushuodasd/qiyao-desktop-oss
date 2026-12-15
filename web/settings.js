(() => {
  'use strict';
  const sections=[
    ['偏好设置',[['general','对话与显示','字号 字体 大小 发送 回车 换行'],['personalization','个性化','称呼 名字 自定义指令 风格 记忆 清理 忘记'],['startup','启动与工作模式','开机 自启 启动页 工作模式 默认模型 关闭 托盘'],['notify','通知','桌面通知 提醒 托盘 任务完成 需要确认 定时任务 提示音 安静时段 免打扰'],['voice','语音','语音 朗读 自动朗读 音色 语速 语音输入 麦克风 转写'],['appearance','外观','主题 配色 浅色 深色 夜间 跟随系统 缩放 动效 密度'],['context','上下文','隐私 历史 记忆 模型请求'],['shortcuts','快捷键','键盘 命令 搜索 侧栏']]],
    ['服务连接',[['model','模型','官方模型 自定义模型 七曜点数 服务地址 API Key 密钥 模型名称'],['usage','用量与账单','用量 账单 点数 余额 消费 明细 预算 加额 低余额'],['credentials','凭据与密钥','凭据 密钥 API Key 令牌 飞书 OAuth 轮换 删除 来源'],['gateway','应用网关','OpenConnector 连接器 运行时令牌'],['feishu','飞书文档','Lark 会议材料 周报 应用凭据']]],
    ['存储',[['archive','已归档','归档 恢复 删除 对话 会话'],['import','导入','导入 其他 AI 客户端 ChatGPT Claude 对话 记忆 预览 去重'],['data','本机数据','目录 工作区 版本 备份 导入 导出 恢复'],['storage','设备存储与清理','存储 空间 占用 缓存 清理 归档 工作树 大小'],['privacy','数据控制','数据 隐私 统计 上报 导出 删除 清空 用途'],['advanced','高级与诊断','高级 诊断 版本 环境 日志 目录 导出 重置']]],
    ['编程',[['git','Git 与工作树','Git 分支 作者 提交 检查 命令 工作树 清理 孤立']]],
    ['关于',[['about','关于与更新','版本 更新 检查 通道 发布说明 许可 源码 开源 关于']]]
  ];
  const tabs=Object.fromEntries(sections.flatMap(([,rows])=>rows.map(([key,name])=>[key,name])));
  const symbols={general:'settings',personalization:'user',startup:'power',notify:'bell',voice:'mic',appearance:'image',context:'history',shortcuts:'terminal',model:'studio',usage:'wallet',credentials:'key',gateway:'link',feishu:'file',archive:'archive',import:'load',data:'folder',storage:'drive',privacy:'shield',advanced:'monitor',git:'git',about:'info'};
  const call = window.qy.call;
  const dialog = document.createElement('dialog');
  dialog.className='qs-dialog qs-page'; dialog.id='qy-settings'; dialog.setAttribute('aria-labelledby','qs-title');
  dialog.innerHTML='<div class="qs-layout"><aside class="qs-rail"><button type="button" class="qs-x qs-back" aria-label="关闭设置"><span aria-hidden="true">←</span> 返回应用</button><h2 id="qs-title">设置</h2><nav class="qs-nav" aria-label="设置类别"></nav></aside><main class="qs-surface"><section class="qs-body"></section></main></div>';
  document.body.append(dialog);
  const nav=dialog.querySelector('nav'), body=dialog.querySelector('section'), surface=dialog.querySelector('main');
  let turn=0;
  const {el,btn,input,field,status,say,title,actions,perform,credentials,busy}=QyPanel(dialog,body);
  dialog.addEventListener('close',()=>{turn++;body.replaceChildren();});
  const search=input('','搜索设置','search');search.setAttribute('aria-label','搜索设置');nav.append(search);
  const noMatches=el('p','qs-no-matches','没有匹配的设置');
  for(const [label,rows] of sections){
    const group=el('div','qs-nav-group');group.append(el('small','',label));
    for(const [key,name,terms] of rows){
      const b=btn(name,()=>{search.value='';filter();open(key);});b.dataset.key=key;b.dataset.terms=name+' '+terms;group.append(b);
    }
    nav.append(group);
  }
  nav.append(noMatches);
  function filter(){
    const q=search.value.trim().toLowerCase();
    for(const group of nav.querySelectorAll('.qs-nav-group')){
      for(const b of group.querySelectorAll('button'))b.hidden=!b.dataset.terms.toLowerCase().includes(q);
      group.hidden=!group.querySelector('button:not([hidden])');
    }
    noMatches.hidden=!!nav.querySelector('button:not([hidden])');
  }
  search.oninput=filter;filter();
  search.onkeydown=e=>{if(e.key==='Enter'&&!e.isComposing){nav.querySelector('button:not([hidden])')?.click();}};
  dialog.addEventListener('keydown',e=>{if(e.ctrlKey&&e.key.toLowerCase()==='f'&&!nav.hidden){e.preventDefault();search.focus();search.select();}});
  function quickSettings(){
    const list=el('div','qs-quick-settings');
    for(const [id,detail] of [['model','提供商、模型列表和默认模型'],['appearance','主题与界面配色'],
      ['context','对话历史与本机权限'],['data','数据目录、备份与恢复']]){
      const item=btn('',()=>open(id)),copy=el('span','qs-quick-copy');
      item.className='qs-quick-item';
      copy.append(el('strong','',tabs[id]),el('small','',detail));
      item.append(window.QyApp.icon(symbols[id]),copy,window.QyApp.icon('next'));
      list.append(item);
    }
    body.append(el('h4','qs-section-title','常用设置'),list);
  }
  function preferences(key){
    const prefs=window.QyApp.preferences(),group=el('div','qs-group');
    title(tabs[key],{
      general:'调整聊天文字和发送方式。',notify:'任务结束或需要你确认时，窗口不在前台会弹出通知提醒。可单独开关提示音，并设置不播放提示音的安静时段。',
      voice:'设置回复的朗读方式，以及用麦克风把语音转成文字。',
      context:'管理助理使用的对话历史和当前对话的本机权限。',
      shortcuts:'在七曜各页面使用的键盘快捷键。Ctrl+F 搜索设置和 Esc 关闭为固定快捷键；发送方式在「对话与显示」中设置。'
    }[key]);
    body.append(group);
    function setting(name,hint,control){const row=el('label','qs-pref'),copy=el('span');copy.append(el('strong','',name),el('small','',hint));row.append(copy,control);group.append(row);}
    function choice(id,name,hint,options,after){
      const select=el('select','qs-input');select.setAttribute('aria-label',name);
      for(const [value,label] of options){const o=el('option','',label);o.value=value;select.append(o);}
      select.value=prefs[id];select.onchange=async()=>{
        const value=select.value;select.disabled=true;
        try{await window.QyApp.savePreferences({[id]:value});if(after)await after(value);}
        catch(e){select.value=window.QyApp.preferences()[id];window.QyApp.notify(e.message);}
        finally{select.disabled=false;}
      };setting(name,hint,select);
    }
    function timeSetting(id,name,hint){
      const control=el('input','qs-input');control.type='time';control.setAttribute('aria-label',name);
      control.value=window.QyApp.preferences()[id];
      control.onchange=async()=>{
        const value=control.value;
        if(!/^([01]\d|2[0-3]):[0-5]\d$/.test(value)){control.value=window.QyApp.preferences()[id];window.QyApp.notify('请输入有效的时间。');return;}
        control.disabled=true;
        try{await window.QyApp.savePreferences({[id]:value});}
        catch(e){control.value=window.QyApp.preferences()[id];window.QyApp.notify(e.message);}
        finally{control.disabled=false;}
      };
      setting(name,hint,control);
    }
    function voicePicker(){
      const local=window.QyVoice,select=el('select','qs-input'),note=el('small','');
      select.setAttribute('aria-label','朗读音色');
      function draw(){
        if(!select.isConnected)return;
        const names=local&&typeof local.voices==='function'?local.voices().map(voice=>voice.name).filter(Boolean):[];
        const saved=window.QyApp.preferences().voiceName;
        select.replaceChildren();
        const system=el('option','','跟随系统');system.value='';select.append(system);
        for(const name of names){const option=el('option','',name);option.value=name;select.append(option);}
        select.value=names.includes(saved)?saved:'';
        note.textContent=names.length?'':'当前无法读取系统音色，将跟随系统默认音色。';
      }
      draw();
      select.onchange=async()=>{
        const value=select.value;select.disabled=true;
        try{await window.QyApp.savePreferences({voiceName:value});}
        catch(e){select.value=window.QyApp.preferences().voiceName;window.QyApp.notify(e.message);}
        finally{select.disabled=false;}
      };
      const row=el('label','qs-pref'),copy=el('span');
      copy.append(el('strong','','朗读音色'),el('small','','使用系统提供的语音；保存后自动朗读使用该音色。'),note);
      row.append(copy,select);group.append(row);
      if(local&&window.speechSynthesis&&typeof window.speechSynthesis.addEventListener==='function'){
        const seq=turn;
        const reload=()=>{if(!dialog.open||turn!==seq)return;draw();};
        window.speechSynthesis.addEventListener('voiceschanged',reload);
        dialog.addEventListener('close',()=>window.speechSynthesis.removeEventListener('voiceschanged',reload),{once:true});
      }
    }
    if(key==='general'){
      choice('font','聊天字号','用于消息正文和输入框。',[['14','标准'],['16','较大'],['18','大']]);
      choice('sendKey','发送快捷键','Shift + Enter 始终可以换行。',[['enter','Enter'],['ctrl','Ctrl + Enter']]);
      quickSettings();
    }else if(key==='notify'){
      choice('notify','桌面通知','总开关。关闭后只在应用内提示。',[['on','开启'],['off','关闭']]);
      choice('notifyChat','任务完成','对话、编程任务结束时提醒。',[['on','提醒'],['off','不提醒']]);
      choice('notifyApproval','需要确认','等待你审批或选择时提醒。',[['on','提醒'],['off','不提醒']]);
      choice('notifySchedule','定时任务','定时任务完成、受阻或需要确认时提醒。',[['on','提醒'],['off','不提醒']]);
      choice('closeToTray','关闭窗口','开启后点关闭按钮会留在托盘，可从托盘重新打开或退出。',[['off','退出七曜'],['on','留在托盘']]);
      choice('notifySound','提示音','通知是否播放提示音，安静时段内自动静音。',[['on','播放'],['off','静音']]);
      choice('quietHours','安静时段','开启后在设定时段内不播放提示音，仍显示通知。',[['off','关闭'],['on','开启']]);
      timeSetting('quietStart','开始时间','安静时段从这个时间开始，跨夜时结束时间早于开始时间。');
      timeSetting('quietEnd','结束时间','安静时段到这个时间结束，结束时刻不静音。');
    }else if(key==='voice'){
      choice('voiceAutoRead','自动朗读回复','回复完成后用系统语音朗读正常文本；发送新消息、切换对话或关闭开关时停止朗读。',[['off','关闭'],['on','开启']]);
      voicePicker();
      choice('voiceRate','语速','朗读回复时使用的语速。',[['0.8','0.8 较慢'],['1','1 标准'],['1.2','1.2 较快'],['1.5','1.5 最快']]);
      choice('voiceInput','语音输入','开启后输入框显示麦克风。录音后由官方「录音转写」模型转成文字；需要登录并选择支持转写的官方模型，录音最多 60 秒。',[['off','关闭'],['on','开启']],async value=>{
        if(value==='off'&&window.QyVoice?.recording())await window.QyVoice.cancelRecording();
      });
    }else if(key==='context'){
      choice('history','对话历史','助理按问题查找本机工作记录，相关摘录随提问发送给当前模型。通用对话使用本次对话的历史和相关记忆。',[['auto','按相关性选取'],['none','仅当前消息']]);
      if(window.QyApp.canOpenTaskAccess()){
        const row=el('div','qs-pref'),copy=el('span');
        const access=btn('查看权限',()=>{dialog.close();window.QyApp.openTaskAccess();});
        copy.append(el('strong','','本机操作'),el('small','','访问范围和审核方式可按对话设置。'));
        row.append(copy,access);group.append(row);
      }
    }else if(key==='shortcuts'){
      const names={palette:'搜索命令',newChat:'新建对话',copyReply:'复制最近回复',copyQuestion:'复制最近提问',sidebar:'收起或展开侧栏',sidePanel:'打开或关闭右侧面板'};
      const note=status();
      let recording=null;
      const currentValue=action=>window.QyKeys.bindings()[action];
      function stopRecording(restore=true){
        if(!recording)return;
        const active=recording;recording=null;
        document.removeEventListener('keydown',capture,true);
        active.button.textContent='修改';
        if(restore)active.kbd.textContent=window.QyKeys.label(currentValue(active.action));
      }
      async function saveValue(action,value,kbd,button,message){
        const before=currentValue(action);
        kbd.textContent=window.QyKeys.label(value);
        try{
          await window.QyApp.savePreferences({shortcuts:{...window.QyApp.preferences().shortcuts,[action]:value}});
          window.QyKeys.sync();say(note,message);
        }catch(e){
          kbd.textContent=window.QyKeys.label(before);say(note,e.message||'快捷键保存失败。',true);
        }finally{button.textContent='修改';}
      }
      function capture(e){
        if(!recording)return;
        if(!recording.kbd.isConnected){stopRecording(false);return;}
        e.preventDefault();e.stopPropagation();e.stopImmediatePropagation?.();
        if(e.key==='Escape'){stopRecording();return;}
        if(e.key==='Backspace'||e.key==='Delete'){
          const active=recording;stopRecording(false);
          void saveValue(active.action,window.QyKeys.DEFAULTS[active.action],active.kbd,active.button,'已恢复默认快捷键。');
          return;
        }
        const value=window.QyKeys.fromEvent(e);
        if(!value){say(note,'请同时按下 Ctrl 或 Alt 和一个字母或数字。',true);return;}
        const conflict=window.QyKeys.ACTIONS.find(action=>action!==recording.action&&currentValue(action)===value);
        if(conflict){say(note,'与「'+names[conflict]+'」冲突，请换一个组合。',true);return;}
        const active=recording;stopRecording(false);
        void saveValue(active.action,value,active.kbd,active.button,'快捷键已保存。');
      }
      function startRecording(action,kbd,button){
        if(recording&&recording.action===action){stopRecording();return;}
        stopRecording();
        recording={action,kbd,button};
        kbd.textContent='按下快捷键…';button.textContent='取消';say(note,'');
        document.addEventListener('keydown',capture,true);
      }
      for(const action of window.QyKeys.ACTIONS){
        const row=el('div','qs-shortcut'),kbd=el('kbd','',window.QyKeys.label(currentValue(action)));
        const change=btn('修改',()=>startRecording(action,kbd,change));
        row.append(el('span','',names[action]),kbd,change);group.append(row);
      }
      const restore=btn('恢复默认快捷键',async()=>{
        stopRecording();restore.disabled=true;
        try{
          await window.QyApp.savePreferences({shortcuts:{}});
          window.QyKeys.sync();body.replaceChildren();preferences('shortcuts');
        }catch(e){say(note,e.message||'恢复默认快捷键失败。',true);restore.disabled=false;}
      });
      const bar=el('div','qs-actions');bar.append(restore);
      body.append(bar,note);
      dialog.addEventListener('close',()=>stopRecording(false),{once:true});
    }
  }
  function personalization(){
    const prefs=window.QyApp.preferences();
    title('个性化','调整助理对你的称呼、回复风格和自定义指令，并管理本机记忆。');
    const form=el('form','qs-form qs-personal-form'),note=status();
    const name=input(prefs.name,'例如：小七');name.maxLength=40;
    const style=el('select','qs-input');style.setAttribute('aria-label','回复风格');
    for(const [value,label] of [['default','默认'],['concise','简洁'],['detailed','详细']]){
      const option=el('option','',label);option.value=value;style.append(option);
    }
    style.value=prefs.style;
    const instructions=el('textarea','qs-input qs-personal-instructions');
    instructions.value=prefs.instructions;instructions.maxLength=2000;
    instructions.placeholder='会随每次对话发送给当前模型。例如：回答先给结论；涉及数据时标出来源。';
    instructions.setAttribute('aria-label','自定义指令');
    async function save(){
      await perform(note,'正在保存…',async()=>{
        await window.QyApp.savePreferences({name:name.value.trim(),instructions:instructions.value.trim(),style:style.value});
        say(note,'个性化设置已保存。');
      });
    }
    const saveBtn=btn('保存',()=>save(),true);saveBtn.type='submit';saveBtn.onclick=null;
    form.onsubmit=e=>{e.preventDefault();save();};
    form.append(field('称呼',name),field('回复风格',style),field('自定义指令',instructions),actions(saveBtn),note);
    body.append(form);

    const memoryGroup=el('div','qs-group qs-personal-memory');
    const memoryRow=el('label','qs-pref'),memoryCopy=el('span');
    memoryCopy.append(el('strong','','记忆'),el('small','','关闭后新对话不再参考过往记忆，历史对话仍保留。保存后生效。'));
    const memory=el('select','qs-input');memory.setAttribute('aria-label','记忆');
    for(const [value,label] of [['on','开启'],['off','关闭']]){
      const option=el('option','',label);option.value=value;memory.append(option);
    }
    memory.value=prefs.memory;
    memory.onchange=async()=>{
      const value=memory.value;memory.disabled=true;
      try{await window.QyApp.savePreferences({memory:value});}
      catch(e){memory.value=window.QyApp.preferences().memory;window.QyApp.notify(e.message);}
      finally{memory.disabled=false;}
    };
    memoryRow.append(memoryCopy,memory);
    const count=el('span','qs-personal-count'),memoryNote=status();
    function drawMemory(){
      const total=window.QyApp.memoryCount();
      count.textContent=total?'已有 '+total+' 条记忆':'暂无记忆';
      clearBtn.disabled=!total;
    }
    const clearBtn=btn('清理记忆',async()=>{
      if(!window.QyApp.memoryCount())return;
      const confirmed=await call('native.confirm',{title:'清理本机记忆？',action:'清理记忆',danger:true,
        message:'清理后助理会忘记这些记忆，历史对话仍会保留，不会删除任何对话。'});
      if(!confirmed){say(memoryNote,'已取消清理。');return;}
      await perform(memoryNote,'正在清理记忆…',async()=>{
        const total=await window.QyApp.clearMemories();
        say(memoryNote,'已清理 '+total+' 条记忆。');
      });
      drawMemory();
    });
    const bar=el('div','qs-personal-bar');
    bar.append(count,actions(clearBtn));
    memoryGroup.append(memoryRow,bar,memoryNote);
    body.append(memoryGroup);
    drawMemory();
  }
  function archived(){
    title('已归档','归档的对话不在「最近任务」显示，可在这里恢复或删除。');
    const note=status(),list=el('div','qs-archive-list'),bar=el('div','qs-archive-bar'),filters=el('div','qs-archive-filters');
    filters.setAttribute('role','group');filters.setAttribute('aria-label','筛选已归档对话');
    const search=el('input','qs-input qs-archive-search');search.type='search';
    search.placeholder='搜索已归档的对话';search.setAttribute('aria-label','搜索已归档的对话');
    const empty=el('div','qs-archive-empty'),emptyIcon=el('span','qs-archive-empty-icon'),emptyText=el('strong',''),emptyHint=el('small','');
    emptyIcon.append(window.QyApp.icon('archive'));empty.append(emptyIcon,emptyText,emptyHint);empty.hidden=true;
    let mode='全部',query='';
    for(const name of ['全部','通用','编程']){
      const tab=el('button','',name);tab.type='button';tab.dataset.filter=name;
      tab.onclick=()=>{mode=name;draw();};filters.append(tab);
    }
    search.oninput=()=>{query=search.value.trim().toLowerCase();draw();};
    bar.append(filters,search);
    function draw(){
      const all=window.QyApp.archivedThreads(),items=all.filter(t=>(mode==='全部'||t.place===mode)&&(!query||t.title.toLowerCase().includes(query)));
      for(const tab of filters.children)tab.setAttribute('aria-pressed',String(tab.dataset.filter===mode));
      list.replaceChildren();list.hidden=!items.length;empty.hidden=!!items.length;
      if(!items.length){emptyText.textContent=all.length?'没有匹配的归档对话':'暂无归档对话';
        emptyHint.textContent=all.length?'试试其他关键词或筛选条件。':'归档后的对话会显示在这里。';}
      for(const item of items){
        const row=el('div','qs-archive-row'),copy=el('div','qs-archive-copy');
        const time=new Date(item.updatedAt);
        copy.append(el('strong','',item.title),el('small','',item.place+' · '+
          (isNaN(time)?'':time.toLocaleString('zh-CN',{month:'short',day:'numeric',hour:'2-digit',minute:'2-digit'})+' · ')+item.count+' 条消息'));
        const acts=el('div','qs-actions');
        acts.append(btn('恢复',()=>perform(note,'正在恢复…',async()=>{await window.QyApp.restoreArchived(item.id);draw();}),true),
          btn('删除',()=>perform(note,'正在删除…',async()=>{await window.QyApp.deleteArchived(item.id);draw();})));
        row.append(copy,acts);list.append(row);
      }
    }
    draw();body.append(bar,list,empty,note);
  }
  function importPage(){
    title('导入','从其他 AI 客户端导入对话和记忆。支持 ChatGPT、Claude 和七曜的对话导出文件，以及每行一条记忆的文本文件。导入只在本机进行，原件不会上传。');
    const picker=el('div','qs-import-picker'),preview=el('div','qs-import-preview'),warnings=el('div','qs-import-warnings'),
      summary=el('p','qs-import-summary'),note=status();
    const file=el('input','qs-import-file');file.type='file';file.accept='.json,.jsonl,.txt,.md,application/json,text/plain';
    file.setAttribute('aria-label','选择导入文件');file.hidden=true;
    picker.append(btn('选择文件',()=>file.click()),
      el('small','qs-import-hint','支持 ChatGPT、Claude 和七曜的对话导出文件，以及每行一条记忆的文本文件。'));
    let entries=[];
    const importBtn=btn('导入所选',()=>importSelected(),true),clearBtn=btn('清空',()=>clear());
    const bar=el('div','qs-actions');bar.append(importBtn,clearBtn);
    body.append(picker,file,preview,warnings,summary,bar,note);
    update();

    function update(){
      const memory=entries.find(entry=>entry.type==='memory');
      const checkedThreads=entries.filter(entry=>entry.type==='thread'&&entry.state==='new'&&entry.checked).length;
      const checkedMemories=memory&&memory.checked?memory.fresh.length:0;
      optionsSummary();
      importBtn.disabled=!checkedThreads&&!checkedMemories;
    }
    function optionsSummary(){
      if(!entries.length){summary.textContent='';return;}
      const threads=entries.filter(entry=>entry.type==='thread'&&entry.state==='new').length;
      const memory=entries.find(entry=>entry.type==='memory'),memories=memory?memory.fresh.length:0;
      const total=threads+memories;
      summary.textContent=total?'共可导入 '+threads+' 个对话、'+memories+' 条记忆。':'没有新的内容可导入。';
    }
    function badge(state){
      const labels={new:'可导入',exists:'已存在',duplicate:'文件内重复'};
      const node=el('span','qs-import-badge',labels[state]||labels.new);
      node.dataset.state=state;return node;
    }
    function render(){
      preview.replaceChildren();
      for(const entry of entries){
        if(entry.type==='thread'){
          const row=el('label','qs-import-item'+(entry.state!=='new'?' is-'+entry.state:''));
          const box=el('input');box.type='checkbox';box.checked=entry.checked;box.disabled=entry.state!=='new';
          box.onchange=()=>{entry.checked=box.checked;update();};
          const copy=el('span','qs-import-copy'),date=new Date(entry.thread.updatedAt);
          copy.append(el('strong','',entry.thread.title||'导入的对话'),
            el('small','',entry.thread.messages.length+' 条消息'+(isNaN(date)?'':' · '+date.toLocaleDateString('zh-CN',{year:'numeric',month:'short',day:'numeric'}))));
          row.append(box,copy,badge(entry.state));preview.append(row);
        }else{
          const row=el('label','qs-import-item qs-import-memory'+(entry.state!=='new'?' is-'+entry.state:''));
          const box=el('input');box.type='checkbox';box.checked=entry.checked;box.disabled=!entry.fresh.length;
          box.onchange=()=>{entry.checked=box.checked;update();};
          const copy=el('span','qs-import-copy');
          copy.append(el('strong','','记忆 '+entry.total+' 条'),
            el('small','','新增 '+entry.fresh.length+' 条，已存在 '+entry.existing+' 条'));
          row.append(box,copy,badge(entry.state==='new'?'new':'exists'));preview.append(row);
        }
      }
      update();
    }
    function draw(result){
      entries=[];
      const existing=new Set(window.QyApp.threadFingerprints()),seen=new Set();
      for(const thread of result.threads||[]){
        const fingerprint=window.QyApp.fingerprint(thread.title,thread.messages);
        let state='new';
        if(existing.has(fingerprint))state='exists';
        else if(seen.has(fingerprint))state='duplicate';
        else seen.add(fingerprint);
        entries.push({type:'thread',thread,state,checked:state==='new'});
      }
      const lines=result.memories||[];
      if(lines.length){
        const known=new Set(window.QyApp.memoryTexts()),seenMemory=new Set(),fresh=[];
        let existingCount=0;
        for(const line of lines){
          const text=String(line||'').trim().slice(0,1000);
          if(!text||known.has(text)||seenMemory.has(text)){existingCount++;continue;}
          seenMemory.add(text);fresh.push(text);
        }
        entries.push({type:'memory',total:lines.length,fresh,existing:existingCount,state:fresh.length?'new':'exists',checked:!!fresh.length});
      }
      warnings.replaceChildren();
      for(const warning of result.warnings||[])warnings.append(el('p','',warning));
      render();
    }
    function importSelected(){
      const selectedThreads=entries.filter(entry=>entry.type==='thread'&&entry.state==='new'&&entry.checked);
      const memoryEntry=entries.find(entry=>entry.type==='memory');
      const selectedMemories=memoryEntry&&memoryEntry.checked?memoryEntry.fresh.slice():[];
      if(!selectedThreads.length&&!selectedMemories.length)return;
      let importedThreads=0,importedMemories=0;
      try{
        if(selectedThreads.length)importedThreads=window.QyApp.importThreads(selectedThreads.map(entry=>entry.thread));
        if(selectedMemories.length)importedMemories=window.QyApp.importMemories(selectedMemories);
      }catch(e){say(note,e?.message||'导入失败，请重试。',true);return;}
      for(const entry of selectedThreads){entry.state='exists';entry.checked=false;}
      if(memoryEntry&&selectedMemories.length){
        memoryEntry.existing+=importedMemories;memoryEntry.fresh=[];memoryEntry.state='exists';memoryEntry.checked=false;
      }
      render();
      say(note,'已导入 '+importedThreads+' 个对话、'+importedMemories+' 条记忆。');
    }
    function clear(){
      entries=[];preview.replaceChildren();warnings.replaceChildren();summary.textContent='';file.value='';say(note,'');update();
    }
    function readFile(selected){
      return new Promise((resolve,reject)=>{
        if(typeof selected.text==='function'){selected.text().then(resolve,reject);return;}
        const reader=new FileReader();reader.onload=()=>resolve(String(reader.result||''));
        reader.onerror=()=>reject(Error('文件读取失败，请重试。'));reader.readAsText(selected,'utf-8');
      });
    }
    file.onchange=async()=>{
      const selected=file.files&&file.files[0];if(!selected)return;
      say(note,'正在读取 '+selected.name+'…');
      try{
        const result=window.QyImporter.parse(selected.name,await readFile(selected));
        draw(result);say(note,'已读取 '+selected.name+'。');
      }catch(e){
        entries=[];preview.replaceChildren();warnings.replaceChildren();update();
        say(note,e?.message||'文件读取失败，请重试。',true);
      }finally{file.value='';}
    };
  }
  async function data(token){
    const info=await call('workspace.info');if(token!==turn)return;
    title('本机数据','七曜 '+info.version+' · 工作区格式 '+info.schemaVersion);
    const note=status();
    const backup=btn('导出备份',()=>perform(note,'正在准备备份…',async()=>{
      await window.QyApp?.flush?.();await window.QyStudio?.flush();await window.qy.flush();
      const raw=await call('workspace.export');
      const local=new Date(),d=[local.getFullYear(),String(local.getMonth()+1).padStart(2,'0'),String(local.getDate()).padStart(2,'0')].join('-');
      const out=await call('file.save',{name:'七曜备份-'+d+'.json',text:raw,kind:'backup'});say(note,out?'已保存 '+out.name+'。':'已取消导出。');
    }),true);
    const restore=btn('恢复备份',()=>perform(note,'请选择七曜备份文件…',async()=>{
      const picked=await call('file.open',{kind:'backup'});if(!picked){say(note,'已取消选择。');return;}
      let p;try{p=JSON.parse(picked.text);}catch{throw Error('文件不是有效的 JSON 备份。');}
      if(!Array.isArray(p?.threads)||!Array.isArray(p?.documents)||p.schemaVersion!==info.schemaVersion)throw Error('请选择与当前版本兼容的七曜工作区备份。');
      const confirmed=await call('native.confirm',{title:'从备份恢复工作区？',action:'恢复工作区',danger:true,message:'「'+picked.name+'」含 '+p.threads.length+' 段对话、'+p.documents.length+' 份文档及工作室设置。恢复后将替换当前工作区，并保留恢复前的数据副本。'});
      if(!confirmed){say(note,'已取消恢复。');return;}
      window.QyStudio?.holdSchedules(true);
      try{
        if(window.QyApp?.busy?.()||window.QyStudio?.busy())throw Error('有任务正在执行，请等它结束后再恢复。');
        await window.QyApp?.flush?.();await window.QyStudio?.flush();await window.qy.flush();
        await call('workspace.restore',{payload:picked.text,confirmed:true});
      }catch(e){window.QyStudio?.holdSchedules(false);throw e;}
      location.reload();
    }));
    let libraryRoot='';
    try{libraryRoot=(await call('library.info'))?.root||''}catch(e){if(!window.QyLibrary?.unavailable(e))throw e}
    if(token!==turn)return;
    const directory=el('section','qs-storage-card'),backups=el('section','qs-storage-card');
    directory.append(el('h4','','数据目录'),el('div','qs-code',info.dataDir));
    if(libraryRoot)directory.append(el('h4','','资料库文件夹'),el('div','qs-code',libraryRoot));
    backups.append(el('h4','','工作区备份'),el('p','qs-note','备份含对话、资料库目录和工作室配置。文档正文在资料库文件夹里，换电脑时请一并复制。连接密钥由 Windows 账户单独加密保存。'),actions(backup,restore),note);
    body.append(directory,backups);
  }
  function appearance(){
    title('外观','选择七曜的界面主题，并调整界面缩放、动效和侧栏密度。这些设置保存在本机，重启后仍然生效。');
    const prefs=window.QyApp.preferences();
    const options=el('div','qs-themes');options.setAttribute('role','group');options.setAttribute('aria-label','主题');
    function render(){
      options.replaceChildren();
      for(const [key,name,detail] of [['mist','晨雾','暖黄、灰蓝与白色内容区'],['classic','七曜经典','浅灰紫与柔和白'],
        ['dark','夜间','深色纸面与柔和浅字'],['system','跟随系统','随 Windows 深浅色自动切换']]){
        const item=btn('',async()=>{
          try{await window.QyApp.savePreferences({theme:key});render();}
          catch(error){window.QyApp.notify(error.message);}
        });
        item.className='qs-theme-option';item.dataset.themePreview=key;
        item.setAttribute('aria-pressed',String(window.QyApp.preferences().theme===key));
        const preview=el('span','qs-theme-preview');preview.setAttribute('aria-hidden','true');
        preview.append(el('i'),el('i'));
        item.append(preview,el('strong','',name),el('small','',detail));options.append(item);
      }
    }
    render();
    const group=el('div','qs-group');
    function setting(name,hint,control){const row=el('label','qs-pref'),copy=el('span');copy.append(el('strong','',name),el('small','',hint));row.append(copy,control);group.append(row);}
    function choice(id,name,hint,choices){
      const select=el('select','qs-input');select.setAttribute('aria-label',name);
      for(const [value,label] of choices){const option=el('option','',label);option.value=value;select.append(option);}
      select.value=prefs[id];select.onchange=async()=>{
        const value=select.value;select.disabled=true;
        try{await window.QyApp.savePreferences({[id]:value});}
        catch(e){select.value=window.QyApp.preferences()[id];window.QyApp.notify(e.message);}
        finally{select.disabled=false;}
      };setting(name,hint,select);
    }
    body.append(options,el('h4','qs-section-title','显示'),group);
    choice('scale','界面缩放','调整整个界面的显示比例。',[['0.9','90%'],['1','100%'],['1.1','110%'],['1.25','125%']]);
    choice('motion','减少动效','跟随系统时使用 Windows 的动画偏好；减少动效会关闭界面动画与过渡。',[['system','跟随系统'],['reduce','减少动效'],['full','完整动效']]);
    choice('density','侧栏密度','紧凑时收紧侧栏项目、最近任务与设置行的垂直间距。',[['comfortable','舒适'],['compact','紧凑']]);
  }
  async function open(key='general',modelTab) {
    if(busy())return;
    if(!Object.hasOwn(tabs,key))key='model';
    const seq=++turn;nav.querySelectorAll('button[data-key]').forEach(b=>{
      if(!b.querySelector('svg'))b.prepend(window.QyApp.icon(symbols[b.dataset.key]));
      b.setAttribute('aria-current',b.dataset.key===key?'page':'false');
    });
    body.replaceChildren();surface.scrollTop=0;if(!dialog.open){search.value='';filter();dialog.showModal();}
    try{
      if(key==='appearance'){appearance();return;}
      if(key==='personalization'){personalization();return;}
      if(key==='usage'){window.QyUsage.mount(body,{el,btn,input,status,say,title,actions,perform});return;}
      if(key==='advanced'){window.QyDiagnostics.mount(body,{el,btn,status,say,title,actions,perform});return;}
      if(key==='about'){window.QyAbout.mount(body,{el,btn,status,say,title,actions,perform,input,field});return;}
      if(key==='credentials'){window.QyCredentials.mount(body,{el,btn,input,field,status,say,title,actions,perform},open);return;}
      if(['general','notify','voice','context','shortcuts'].includes(key)){preferences(key);return;}
      if(key==='archive'){archived();return;}
      if(key==='import'){importPage();return;}
      if(key==='storage'){window.QyStorage.mount(body,{el,btn,status,say,title,actions,perform});return;}
      if(key==='privacy'){window.QyDataControl.mount(body,{el,btn,input,status,say,title,actions,perform,field});return;}
      if(key==='git'){window.QyGitSettings.mount(body,{el,btn,input,status,say,title,actions,perform,field});return;}
      if(key==='startup'){window.QyStartup.mount(body,{el,btn,input,status,say,title,actions,perform,field});return;}
      if(key==='data'){await data(seq);return;}

      body.append(el('p','','正在读取连接设置…'));const cfg=await call('config.get');
      if(seq!==turn)return;body.replaceChildren();
      if(key==='gateway'){
        title('应用网关','填写你部署的 OpenConnector 地址。在网关里授权应用并设置默认账号，七曜通过这个地址查询。');
        credentials({group:'gateway',prop:'baseUrl',identityLabel:'网关地址',placeholder:'http://localhost:3000',secretLabel:'运行时令牌（网关启用认证时填写）'},{...cfg,gateway:cfg.gateway||{}});
        return;
      }
      if(key==='feishu'){
        title('飞书文档','配置飞书或 Lark 自建应用后，在扩展中心安装并开启「飞书文档」。应用需要对会议文档的查看权限和目标周报的编辑权限。读取的材料会用于当前模型回答。');
        credentials({group:'feishu',prop:'appId',identityLabel:'应用 App ID',placeholder:'cli_…',secretLabel:'应用 App Secret'},{...cfg,feishu:cfg.feishu||{}});
        return;
      }
      QyModelSettings.mount(body,cfg,{el,btn,input,field,status,say,actions,perform},modelTab);
    }catch(e){if(seq===turn){body.replaceChildren(el('p','qs-note',e.message||'设置读取失败。'));}}
  }
  window.QySettings=Object.freeze({open,busy});
})();
