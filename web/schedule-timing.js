(() => {
  'use strict';
  const triggers=['daily','weekdays','weekly'];
  const lateWindowMs=120000;

  function occurrence(plan, now, dayOffset) {
    const {trigger,time,weekday=1}=plan;
    if(!triggers.includes(trigger)||!/^(?:[01]\d|2[0-3]):[0-5]\d$/.test(time||''))return null;
    const [h,m]=time.split(':').map(Number);
    const slot=new Date(now.getFullYear(),now.getMonth(),now.getDate()+dayOffset,h,m,0,0);
    const day=slot.getDay();
    if(slot.getHours()!==h||slot.getMinutes()!==m||trigger==='weekly'&&day!==weekday||trigger==='weekdays'&&(day===0||day===6))return null;
    return slot;
  }

  function next(plan, now=new Date()) {
    for(let offset=0;offset<=7;offset++){
      const slot=occurrence(plan,now,offset);
      if(slot&&slot>now)return slot;
    }
    return null;
  }

  function due(plan, now, openedAt) {
    if(!plan.enabled)return null;
    const latest=plan.missedPolicy==='latest';
    const floor=Math.max(plan.armedAt||0,latest?0:Math.max(openedAt,now.getTime()-lateWindowMs));
    for(let offset=0;offset>=-(latest?7:0);offset--){
      const slot=occurrence(plan,now,offset);
      if(!slot||slot>now)continue;
      const at=slot.getTime();
      const key=[slot.getFullYear(),slot.getMonth()+1,slot.getDate(),plan.time].join('-');
      if(at<floor||at<=(plan.lastSlotAt||0)||key===plan.lastSlot)return null;
      return {at,key};
    }
    return null;
  }

  globalThis.QyScheduleTiming=Object.freeze({next,due});
})();
