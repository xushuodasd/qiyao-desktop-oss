(() => {
  'use strict';
  function mount(feed){
    const frame=document.createElement('div'),rail=document.createElement('div');
    frame.className='qy-feed-frame';
    rail.className='qy-chat-rail';rail.hidden=true;rail.tabIndex=0;
    rail.setAttribute('role','scrollbar');rail.setAttribute('aria-label','对话滚动位置');
    rail.setAttribute('aria-orientation','vertical');rail.setAttribute('aria-controls',feed.id);
    rail.setAttribute('aria-valuemin','0');rail.setAttribute('aria-valuemax','100');rail.setAttribute('aria-valuenow','0');
    feed.before(frame);frame.append(feed,rail);
    const tickStep=parseFloat(getComputedStyle(rail).getPropertyValue('--qy-tick-step'))||8;
    let paint=0,drag=null,content=null;
    const maximum=()=>Math.max(0,feed.scrollHeight-feed.clientHeight);
    function measure(){
      const height=rail.clientHeight,max=maximum();
      const size=Math.min(height,Math.max(24,height*feed.clientHeight/(feed.scrollHeight||1)));
      const travel=height-size;
      return {size,travel,max,offset:max?travel*feed.scrollTop/max:0};
    }
    function update(){
      paint=0;rail.hidden=maximum()<2||feed.clientHeight<44;
      if(rail.hidden)return;
      const {size,offset,max}=measure();
      rail.style.setProperty('--qy-highlight-start',Math.floor(offset/tickStep)*tickStep+'px');
      rail.style.setProperty('--qy-highlight-end',Math.ceil((offset+size)/tickStep)*tickStep+'px');
      rail.setAttribute('aria-valuenow',String(Math.max(0,Math.min(100,Math.round(feed.scrollTop*100/max)))));
    }
    function queue(){if(!paint)paint=requestAnimationFrame(update);}
    function move(y){
      const {travel,max}=measure();
      if(travel>0)feed.scrollTop=max*(y-rail.getBoundingClientRect().top-drag.grab)/travel;
    }
    rail.onpointerdown=event=>{
      if(event.button!==0||drag)return;
      const local=event.clientY-rail.getBoundingClientRect().top,{offset,size}=measure();
      drag={id:event.pointerId,grab:local>=offset&&local<=offset+size?local-offset:size/2};
      rail.setPointerCapture(event.pointerId);rail.dataset.dragging='';
      rail.focus({preventScroll:true});move(event.clientY);
    };
    rail.onpointermove=event=>{if(drag?.id===event.pointerId)move(event.clientY);};
    rail.onlostpointercapture=()=>{drag=null;delete rail.dataset.dragging;};
    rail.addEventListener('wheel',event=>{
      if(event.ctrlKey)return;
      const step=event.deltaMode===1?18:event.deltaMode===2?feed.clientHeight:1;
      feed.scrollTop+=step*event.deltaY;event.preventDefault();
    },{passive:false});
    rail.onkeydown=event=>{
      const step={ArrowUp:-44,ArrowDown:44,PageUp:-feed.clientHeight,PageDown:feed.clientHeight};
      if(event.key==='Home')feed.scrollTop=0;
      else if(event.key==='End')feed.scrollTop=maximum();
      else if(Object.hasOwn(step,event.key))feed.scrollTop+=step[event.key];
      else return;
      event.preventDefault();
    };
    feed.addEventListener('scroll',queue,{passive:true});
    const resize=new ResizeObserver(queue);resize.observe(feed);
    new MutationObserver(()=>{
      if(content)resize.unobserve(content);
      content=feed.firstElementChild;
      if(content)resize.observe(content);
      queue();
    }).observe(feed,{childList:true});
    queue();
  }
  window.QyChatScroll={mount};
})();
