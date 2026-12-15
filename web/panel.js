// Form controls and the credential editor are shared by two independent dialogs.
window.QyPanel=function(dialog,body){
  'use strict';
  const call=window.qy.call;
  let busy=false;
  function el(tag, cls='', text) {const n=document.createElement(tag);if(cls)n.className=cls;if(text!==undefined)n.textContent=text;return n;}
  function btn(text,fn,primary=false) {const b=el('button',primary?'qs-primary':'',text);b.type='button';b.onclick=fn;return b;}
  function input(value='',placeholder='',type='text') {const n=el('input','qs-input');n.type=type;n.value=value;n.placeholder=placeholder;n.spellcheck=false;n.autocomplete='off';return n;}
  function field(label,control) {const l=el('label','qs-label');l.append(el('span','',label),control);return l;}
  function status() {const n=el('div','qs-feedback');n.setAttribute('role','status');return n;}
  function say(n,msg,error=false){n.textContent=msg;n.dataset.error=String(error);}
  function title(label,description){body.append(el('h3','',label),el('p','',description));}
  function actions(...items){const n=el('div','qs-actions');n.append(...items);return n;}
  async function perform(note,text,fn) {
    if(busy)return;
    busy=true;say(note,text);dialog.setAttribute('aria-busy','true');
    const controls=[...dialog.querySelectorAll('button,input,select,textarea')].filter(e=>!e.disabled);
    controls.forEach(e=>e.disabled=true);
    try {await fn();}
    catch(e){say(note,e.message||'操作失败，请重试。',true);}
    finally {controls.forEach(e=>e.disabled=false);busy=false;dialog.removeAttribute('aria-busy');}
  }
  function credentials(spec,cfg,onSaved) {
    const {group,prop,identityLabel,placeholder,secretLabel}=spec;
    const ai=group==='ai',saved=cfg[group],secretKey=ai?'key':'secret',flag=ai?'hasKey':'hasSecret';
    const form=el('form','qs-form'), identity=input(saved[prop],placeholder);
    const model=ai?input(saved.model,'服务提供的模型名称'):null;
    const key=input('',saved[flag]?'已保存。留空可保留当前密钥。':'输入密钥','password');key.maxLength=8192;
    const clear=input('','','checkbox'),clearLabel=el('label','qs-check');clearLabel.append(clear,document.createTextNode('清除保存的密钥'));
    clearLabel.hidden=!saved[flag];clear.onchange=()=>{key.disabled=clear.checked;if(clear.checked)key.value='';};
    const region=group==='feishu'?el('select','qs-input'):null;
    if(region){
      for(const [value,label] of [['feishu','飞书（中国）'],['lark','Lark（国际）']]){
        const option=el('option','',label);option.value=value;region.append(option);
      }
      region.value=saved.region||'feishu';form.append(field('服务区域',region));
    }
    form.append(field(identityLabel,identity));
    if(ai)form.append(field('模型名称',model));
    form.append(field(secretLabel,key),clearLabel);
    const note=status();
    async function save(test) {
      await perform(note,test?'正在保存并测试连接…':'正在保存…',async()=>{
        const patch={[prop]:identity.value.trim(),[secretKey]:key.value,[ai?'clearKey':'clearSecret']:clear.checked};
        if(ai)patch.model=model.value.trim();
        if(region)patch.region=region.value;
        const result=await call('config.set',{[group]:patch});
        identity.value=result[group][prop];key.value='';clear.checked=false;key.disabled=false;
        clearLabel.hidden=!result[group][flag];key.placeholder=result[group][flag]?'已保存。留空可保留当前密钥。':'输入密钥';
        await window.QyApp?.refreshSettings();
        onSaved?.();
        if(!test){say(note,'设置已保存到此 Windows 账户。');return;}
        say(note,'设置已保存，正在测试连接…');
        try{const r=await call(ai?'ai.test':group+'.test');say(note,ai?'已收到 '+r.model+' 的回复。':group==='gateway'?'已连通网关动作目录。':'已验证应用凭据。');}
        catch(e){say(note,'设置已保存。连接测试失败。'+e.message,true);}
      });
    }
    const saveBtn=btn('保存',()=>save(false),true);saveBtn.type='submit';saveBtn.onclick=null;
    form.onsubmit=e=>{e.preventDefault();save(false);};
    form.append(actions(saveBtn,btn('保存并测试连接',()=>save(true))),note);body.append(form);
  }
  function close(){if(!busy&&dialog.open)dialog.close();}
  dialog.querySelector('.qs-x').onclick=close;
  dialog.addEventListener('cancel',e=>{if(busy)e.preventDefault();});
  return {el,btn,input,field,status,say,title,actions,perform,credentials,busy:()=>busy};
};
