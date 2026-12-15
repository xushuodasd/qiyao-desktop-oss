(() => {
  'use strict';
  function text(tag,content,cls){
    const element=document.createElement(tag);
    element.textContent=content;
    if(cls)element.className=cls;
    return element;
  }
  function fields(schema,initialValues={},options={}) {
    const panel=document.createElement('div'),controls=new Map(),draft={...initialValues};
    panel.className='qy-review-fields';
    const optional=document.createElement('details');optional.append(text('summary','更多参数'));
    for(const def of schema){
      const key=def.variable||def.name;
      const label=text('label',def.label||key,'qy-field');
      const kind=def.type||'text',list=['file-list','file_list','files'].includes(kind);
      let input;
      const initial=draft[key]??def.default_value??def.default??'';
      if(kind==='select'||['checkbox','boolean'].includes(kind)){
        input=document.createElement('select');
        input.add(new Option('请选择',''));
        const choices=kind==='select'?(def.options||[]).map(v=>[v,v]):[['是','true'],['否','false']];
        choices.forEach(([s,v])=>input.add(new Option(s,v)));
      }else if(['paragraph','object','json','array'].includes(kind))input=document.createElement('textarea');
      else{
        input=document.createElement('input');
        if(kind==='number'){input.type='number';input.step='any';}
        if(kind==='file'||list){input.type='file';input.multiple=list;if(window.QyFlowNodes?.fileAccept)input.accept=window.QyFlowNodes.fileAccept;}
      }
      if(input.type!=='file')input.value=typeof initial==='object'?JSON.stringify(initial):String(initial);
      if(def.max_length>0&&'maxLength' in input)input.maxLength=def.max_length;
      input.required=!!def.required;
      input.disabled=!!options.disabled;
      input.oninput=()=>{
        input.setCustomValidity('');
        if(input.type!=='file'){draft[key]=input.value;options.onChange?.({...draft});}
      };
      label.append(input);controls.set(key,input);
      const hasValue=initial!==''&&initial!==null&&initial!==undefined;
      const group=options.collapseOptional&&(!def.required||hasValue)?optional:panel;
      group.append(label);
      if(input.type==='file'&&initial&&(!Array.isArray(initial)||initial.length)){
        input.required=false;draft[key]=initial;
        const saved=text('small',(Array.isArray(initial)?initial:[initial]).map(f=>f.name).join('、'),'qy-note');
        const clear=text('button','移除已保存的文件','qy-link');clear.type='button';clear.disabled=!!options.disabled;
        clear.onclick=()=>{delete draft[key];input.required=!!def.required;saved.remove();clear.remove()};group.append(saved,clear);
      }
    }
    if(optional.childElementCount>1)panel.append(optional);
    async function read(){
      const values=Object.create(null);
      for(const [key,input] of controls){
        if(input.type==='file'){
          const files=await Promise.all([...input.files].map(file=>window.QyFlowNodes.readInputFile(file)));
          values[key]=files.length?(input.multiple?files:files[0]):draft[key]??null;
        }else values[key]=input.value;
      }
      return window.QyFlowRuntime.validateForm(schema,values);
    }
    return {element:panel,read};
  }
  function form(waiting, {onSubmit,onCancel,onChange,showPrompt=true,disabled=false,label='人工审核',collapseOptional=false}={}) {
    const panel=document.createElement('form');panel.className='qy-flow-review';panel.setAttribute('aria-label',label);
    if(showPrompt&&waiting.prompt)panel.append(text('p',waiting.prompt,'qy-review-prompt'));
    const inputs=fields(waiting.fields||[],waiting.draft,{onChange,disabled,collapseOptional});panel.append(inputs.element);
    const buttons=text('div','','qy-actions');
    const actions=waiting.actions?.length?waiting.actions:[{id:'source',title:'确认并继续'}];
    actions.forEach((a,i)=>{
      const btn=text('button',a.title||a.label||a.id,i?'qy-btn':'qy-primary');
      btn.type='submit';btn.value=a.id;btn.disabled=disabled;buttons.append(btn);
    });
    const error=text('p','','qy-note');
    error.setAttribute('role','alert');error.hidden=true;
    if(onCancel){
      const stop=text('button','停止流程','qy-link');
      stop.type='button';stop.onclick=onCancel;stop.disabled=disabled;buttons.append(stop);
    }
    panel.append(buttons,error);
    let submitting=false;
    panel.onsubmit=async event=>{
      event.preventDefault();
      if(disabled||submitting||!panel.reportValidity())return;
      submitting=true;
      const choice=event.submitter?.value||actions[0].id;
      for(const b of buttons.children)b.disabled=true;
      try{
        await onSubmit(choice,await inputs.read());
      }catch(e){error.textContent=e.message||String(e);error.hidden=false;}
      finally{submitting=false;for(const b of buttons.children)b.disabled=disabled;}
    };
    return panel;
  }
  window.QyFlowReview=Object.freeze({form,fields});
})();
