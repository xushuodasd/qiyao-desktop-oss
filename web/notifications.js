(() => {
  'use strict';
  function prefs(){return window.QyApp?.preferences?.()||{};}
  function focused(){return document.visibilityState==='visible'&&document.hasFocus();}
  function clip(value,max){return Array.from(String(value??'')).slice(0,max).join('');}
  function minutes(value){
    const match=/^([01]\d|2[0-3]):([0-5]\d)$/.exec(String(value??''));
    return match?Number(match[1])*60+Number(match[2]):null;
  }
  function quiet(p,date){
    if(p.quietHours!=='on')return false;
    const start=minutes(p.quietStart),end=minutes(p.quietEnd);
    if(start===null||end===null||start===end)return false;
    const now=date.getHours()*60+date.getMinutes();
    return start<end?now>=start&&now<end:now>=start||now<end;
  }
  function sound(p,date){return p.notifySound!=='off'&&!quiet(p,date);}
  function event(category,title,body){
    const p=prefs();
    if(p.notify!=='on')return;
    if(category==='chat'&&p.notifyChat==='off')return;
    if(category==='approval'&&p.notifyApproval==='off')return;
    if(category==='schedule'&&p.notifySchedule==='off')return;
    if(focused())return;
    const audio=sound(p,new Date());
    const text=clip(title,120)||'七曜';
    const detail=clip(String(body??'').replace(/\s+/g,' ').trim(),180);
    try{window.qy.call('native.notify',{title:text,body:detail,category,sound:audio}).catch(()=>{});}catch(e){}
  }
  window.QyNotify=Object.freeze({event,focused,quiet:(date)=>quiet(prefs(),date||new Date()),sound:(date)=>sound(prefs(),date||new Date())});
})();
