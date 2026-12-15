(() => {
  'use strict';
  const ACTIONS = Object.freeze(['palette','newChat','copyReply','copyQuestion','sidebar','sidePanel']);
  const DEFAULTS = Object.freeze({palette:'Ctrl+K',newChat:'Ctrl+N',copyReply:'Ctrl+Alt+C',copyQuestion:'Ctrl+Alt+Shift+C',sidebar:'Ctrl+B',sidePanel:'Ctrl+Shift+B'});
  const invalid = new Set(['meta','win','cmd','command','super','windows']);
  function parse(value){
    if(typeof value!=='string')return null;
    const parts=value.split('+').map(part=>part.trim()).filter(Boolean);
    if(parts.length<2)return null;
    const mods={ctrl:false,alt:false,shift:false};
    let key='';
    for(let i=0;i<parts.length;i++){
      const token=parts[i].toLowerCase();
      if(token==='ctrl'||token==='control'){if(mods.ctrl)return null;mods.ctrl=true;continue;}
      if(token==='alt'){if(mods.alt)return null;mods.alt=true;continue;}
      if(token==='shift'){if(mods.shift)return null;mods.shift=true;continue;}
      if(invalid.has(token)||i!==parts.length-1||!/^[a-z0-9]$/i.test(parts[i]))return null;
      key=parts[i].toUpperCase();
    }
    if(!key||!(mods.ctrl||mods.alt))return null;
    return {ctrl:mods.ctrl,alt:mods.alt,shift:mods.shift,key};
  }
  function format(binding){
    return [binding.ctrl?'Ctrl':'',binding.alt?'Alt':'',binding.shift?'Shift':'',binding.key].filter(Boolean).join('+');
  }
  function normalize(value){
    const binding=parse(value);
    return binding?format(binding):'';
  }
  function fromEvent(event){
    if(!event||event.metaKey||(typeof event.getModifierState==='function'&&event.getModifierState('AltGraph')))return '';
    if(!event.ctrlKey&&!event.altKey)return '';
    const key=typeof event.key==='string'?event.key:'';
    if(key.length!==1||!/^[a-z0-9]$/i.test(key))return '';
    return format({ctrl:!!event.ctrlKey,alt:!!event.altKey,shift:!!event.shiftKey,key:key.toUpperCase()});
  }
  function clean(raw){
    const source=raw&&typeof raw==='object'&&!Array.isArray(raw)?raw:{};
    const result={};
    for(const action of ACTIONS)result[action]=normalize(source[action])||DEFAULTS[action];
    return result;
  }
  function bindings(){
    let stored={};
    try{stored=window.QyApp?.preferences?.().shortcuts||{};}catch(e){stored={};}
    const cleaned=clean(stored),used=new Set(),result={};
    for(const action of ACTIONS){
      let value=cleaned[action];
      if(used.has(value)){
        const fallback=DEFAULTS[action];
        value=used.has(fallback)?'':fallback;
      }
      result[action]=value;
      if(value)used.add(value);
    }
    return result;
  }
  function matches(event,action){
    if(!event||event.metaKey||(typeof event.getModifierState==='function'&&event.getModifierState('AltGraph')))return false;
    const binding=parse(bindings()[action]);
    if(!binding)return false;
    if(!!event.ctrlKey!==binding.ctrl||!!event.altKey!==binding.alt||!!event.shiftKey!==binding.shift)return false;
    return typeof event.key==='string'&&event.key.length===1&&event.key.toUpperCase()===binding.key;
  }
  function label(value){
    const binding=parse(value);
    return binding?format(binding).split('+').join(' + '):'';
  }
  function aria(action){
    const binding=parse(bindings()[action]);
    if(!binding)return '';
    const mods=[];
    if(binding.ctrl)mods.push('Control');
    if(binding.alt)mods.push('Alt');
    if(binding.shift)mods.push('Shift');
    return [...mods,binding.key.toLowerCase()].join('+');
  }
  function sync(){
    const current=bindings();
    for(const node of document.querySelectorAll('[data-qy-keyshortcut]')){
      const action=node.dataset.qyKeyshortcut;
      if(!ACTIONS.includes(action))continue;
      const keys=parse(current[action]);
      if(keys)node.setAttribute('aria-keyshortcuts',aria(action));else node.removeAttribute('aria-keyshortcuts');
      if(node.dataset.qyKeyshortcutTitle!==undefined){
        const text=label(current[action]);
        node.title=text?node.dataset.qyKeyshortcutTitle+'（'+text+'）':node.dataset.qyKeyshortcutTitle;
      }
    }
  }
  window.QyKeys=Object.freeze({ACTIONS,DEFAULTS,normalize,fromEvent,clean,bindings,matches,label,aria,sync});
})();
