(() => {
  'use strict';
  function mount(trigger, getGroups, icon, onError, {id='qy-composer-menu',label='对话工具',flat=false}={}) {
    const panel=document.createElement('div');
    panel.id=id;
    panel.className='qy-composer-menu';
    panel.setAttribute('role','menu');
    panel.hidden=true;
    trigger.after(panel);
    trigger.setAttribute('aria-haspopup','menu');
    trigger.setAttribute('aria-controls',panel.id);
    trigger.setAttribute('aria-expanded','false');
    let groups=[],current=null;

    function position() {
      if(panel.hidden)return;
      const anchor=trigger.getBoundingClientRect(), gap=7, edge=8;
      const above=anchor.top-gap-edge,below=innerHeight-anchor.bottom-gap-edge;
      const upward=above>=Math.min(280,panel.scrollHeight+2)||above>=below;
      panel.style.maxHeight=Math.max(0,upward?above:below)+'px';
      const left=flat?anchor.right-panel.offsetWidth:anchor.left;
      panel.style.left=Math.max(edge,Math.min(left,innerWidth-panel.offsetWidth-edge))+'px';
      panel.style.top=(upward?anchor.top-gap-panel.offsetHeight:anchor.bottom+gap)+'px';
    }
    function close(restore=false) {
      panel.hidden=true;
      trigger.setAttribute('aria-expanded','false');
      if(restore)trigger.focus();
    }
    function item(label, glyph, run, tail) {
      const b=document.createElement('button'), text=document.createElement('span');
      b.type='button';b.tabIndex=-1;b.setAttribute('role','menuitem');
      text.textContent=label;
      b.append(icon(glyph||'file'),text);
      if(tail)b.append(icon(tail));
      b.onclick=run;panel.append(b);
      return b;
    }
    const enabled=()=>Array.from(panel.children).filter(button=>!button.disabled);
    function draw(group,focusIndex=0) {
      current=group;panel.replaceChildren();panel.scrollTop=0;
      panel.setAttribute('aria-label',group?.label||label);
      if(group||flat){
        if(group){
          const back=item(group.label,'back',()=>draw(null,groups.indexOf(group)));
          back.className='cm-back';back.setAttribute('aria-label','返回对话工具');
        }
        for(const entry of group?.items||groups){
          const b=item(entry.label,entry.icon||group?.icon,async()=>{
            close(true);
            try{await entry.run();}catch(e){onError(e);}
          },entry.selected?'check':'');
          b.disabled=!!entry.disabled;
          if(entry.detail)b.title=entry.detail;
          if('selected' in entry){b.setAttribute('role','menuitemradio');b.setAttribute('aria-checked',String(entry.selected));}
        }
      }else{
        for(const group of groups){
          const b=item(group.label,group.icon,()=>{
            const fresh=getGroups().find(candidate=>candidate.label===group.label);
            if(!fresh)return close(true);
            groups[groups.indexOf(group)]=fresh;
            draw(fresh,1);
          },'next');
          b.setAttribute('aria-haspopup','menu');
        }
      }
      position();
      const first=Array.from(panel.children).slice(focusIndex).find(button=>!button.disabled);
      (first||enabled()[0]||panel).focus({preventScroll:true});
    }
    trigger.onclick=()=>{
      if(!panel.hidden){close(true);return;}
      groups=getGroups();panel.hidden=false;trigger.setAttribute('aria-expanded','true');draw(null);
    };
    trigger.addEventListener('keydown',e=>{
      if(e.key==='ArrowDown'&&panel.hidden){e.preventDefault();trigger.click();}
    });
    panel.addEventListener('keydown',e=>{
      const buttons=enabled(),index=buttons.indexOf(document.activeElement);
      switch(e.key){
        case 'ArrowDown':buttons[(index+1)%buttons.length]?.focus();break;
        case 'ArrowUp':buttons[(index-1+buttons.length)%buttons.length]?.focus();break;
        case 'Home':buttons[0]?.focus();break;
        case 'End':buttons.at(-1)?.focus();break;
        case 'ArrowRight':if(!current&&!flat)buttons[index]?.click();break;
        case 'ArrowLeft':if(current)draw(null,groups.indexOf(current));break;
        case 'Escape':close(true);break;
        case 'Tab':close(true);return;
        default:return;
      }
      e.preventDefault();e.stopPropagation();
    });
    function outside(e){if(!panel.hidden&&!panel.contains(e.target)&&!trigger.contains(e.target))close();}
    document.addEventListener('pointerdown',outside,true);
    document.addEventListener('focusin',outside,true);
    window.addEventListener('resize',position);
    new ResizeObserver(()=>{if(!trigger.getClientRects().length)close();else position();}).observe(trigger.closest('.qy-composer'));
    panel.tabIndex=-1;
    function refreshDisabled() {
      if(panel.hidden||!current)return;
      const next=getGroups().find(group=>group.label===current.label);
      if(!next)return close(true);
      const focused=document.activeElement;
      for(const [index,entry] of current.items.entries()){
        panel.children[index+1].disabled=!!next.items.find(item=>item.label===entry.label)?.disabled;
      }
      if(focused.disabled&&panel.contains(focused))panel.firstElementChild.focus();
    }
    return {close,refreshDisabled};
  }
  window.QyComposerMenu={mount};
})();
