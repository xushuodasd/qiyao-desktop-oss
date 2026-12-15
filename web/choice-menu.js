(() => {
  'use strict';
  function node(tag,cls,text){
    const element=document.createElement(tag);
    element.className=cls;
    if(text!==undefined)element.textContent=text;
    return element;
  }
  function attach(anchor,{items,onSelect,selected=()=>'',footer,above=false,compact=false}){
    const panel=node('div','qy-choice-menu'),list=node('div','qy-choice-list');
    if(compact)panel.classList.add('qy-choice-compact');
    list.setAttribute('role','listbox');
    list.setAttribute('aria-label',anchor.getAttribute('aria-label')||anchor.textContent);
    panel.setAttribute('popover','auto');panel.append(list);anchor.after(panel);
    anchor.popoverTargetElement=panel;
    anchor.setAttribute('aria-haspopup','listbox');anchor.setAttribute('aria-expanded','false');
    function close(){if(panel.matches(':popover-open'))panel.hidePopover();}
    function open(){
      if(anchor.disabled||panel.matches(':popover-open'))return;
      const chosen=selected();list.replaceChildren();
      let groupLabel=null,group=list;
      for(const entry of items()){
        if(entry.group&&entry.group!==groupLabel){
          groupLabel=entry.group;group=node('div','qy-choice-group');
          group.setAttribute('role','group');group.setAttribute('aria-label',groupLabel);
          group.append(node('div','qy-choice-heading',groupLabel));list.append(group);
        }
        const option=node('button','qy-choice-option');option.type='button';option.setAttribute('role','option');
        option.setAttribute('aria-selected',String(entry.key===chosen));
        const copy=node('span','qy-choice-copy',entry.label);
        option.title=entry.hint||entry.label;
        const mark=node('span','qy-choice-mark','✓');mark.setAttribute('aria-hidden','true');
        option.append(copy,mark);
        option.onclick=()=>{close();anchor.focus({preventScroll:true});onSelect(entry.key);};
        group.append(option);
      }
      if(!list.childElementCount&&!footer)return;
      const anchorRect=anchor.getBoundingClientRect();
      const below=innerHeight-anchorRect.bottom-12,up=anchorRect.top-12;
      const upward=above?up>=Math.min(below,230):below<240&&up>below;
      const width=Math.max(180,Math.min(Math.max(anchorRect.width,245),innerWidth-20));
      const position=Math.max(10,Math.min(anchorRect.right-width,innerWidth-width-10));
      Object.assign(panel.style,{width:width+'px',left:position+'px',maxHeight:Math.max(90,Math.min(354,upward?up:below))+'px',
        top:upward?'auto':anchorRect.bottom+6+'px',bottom:upward?innerHeight-anchorRect.top+6+'px':'auto'});
      panel.showPopover();anchor.setAttribute('aria-expanded','true');
      (list.querySelector('[aria-selected=true]')||panel.querySelector('button'))?.focus();
    }
    if(footer){
      const {label,action}=footer,b=node('button','qy-choice-footer',label);b.type='button';
      b.onclick=()=>{close();action();};panel.append(b);
    }
    anchor.addEventListener('click',e=>{e.preventDefault();panel.matches(':popover-open')?close():open();});
    anchor.addEventListener('keydown',e=>{if(['ArrowUp','ArrowDown'].includes(e.key)){e.preventDefault();open();}});
    panel.addEventListener('toggle',()=>anchor.setAttribute('aria-expanded',String(panel.matches(':popover-open'))));
    panel.addEventListener('keydown',event=>{
      if(event.key==='Escape'){event.preventDefault();event.stopPropagation();close();anchor.focus({preventScroll:true});return;}
      if(!['ArrowDown','ArrowUp','Home','End'].includes(event.key))return;
      const buttons=[...panel.querySelectorAll('button')];if(!buttons.length)return;
      event.preventDefault();const index=buttons.indexOf(document.activeElement);
      const next=event.key==='Home'?0:event.key==='End'?buttons.length-1:(index+(event.key==='ArrowDown'?1:-1)+buttons.length)%buttons.length;
      buttons[next]?.focus();
    });
    return {close,open};
  }
  function models(config){
    return (config.modelProviders||[]).flatMap(provider=>provider.models.map(model=>({
      key:JSON.stringify([provider.id,model.id]),group:provider.name,label:model.label||model.id,
      hint:model.label&&model.label!==model.id?model.label+' · '+model.id:model.id,modelId:model.id,providerId:provider.id
    })));
  }
  window.QyChoiceMenu=Object.freeze({attach,models});
})();
