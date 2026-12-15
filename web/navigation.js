(() => {
  'use strict';
  const paths={
    extensions:'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
    compose:'M8 18H6a3 3 0 0 1-3-3V7a4 4 0 0 1 4-4h10a4 4 0 0 1 4 4v7a4 4 0 0 1-4 4h-5l-4 3zM12 7v7m-3.5-3.5h7',
    assistant:'M5 7h14a2 2 0 0 1 2 2v7a2 2 0 0 1-2 2H9l-4 3v-3a2 2 0 0 1-2-2V9a2 2 0 0 1 2-2ZM9 12v1m6-1v1M12 7V3',
    skills:'m12 3 2.5 6.5L21 12l-6.5 2.5L12 21l-2.5-6.5L3 12l6.5-2.5Z',
    plugins:'M4 9h5V6a2.5 2.5 0 1 1 5 0v3h5v5h-2a2.5 2.5 0 1 0 0 5h2v2H4Z',
    connections:'m8 15-1 1a3.5 3.5 0 0 1-5-5l4-4a3.5 3.5 0 0 1 5 0m2 2 1-1a3.5 3.5 0 0 1 5 5l-4 4a3.5 3.5 0 0 1-5 0m-2-5 6-2',
    docs:'M3 5h6l3 3h9v11H3z',automations:'M12 21a8.5 8.5 0 1 0 0-17 8.5 8.5 0 0 0 0 17ZM12 8v5l3 2',
    edit:'m4 16-1 5 5-1L20 8l-4-4zM13 7l4 4',trash:'M3 6h18M9 6V3h6v3M6 6l1 15h10l1-15M10 10v7m4-7v7',
    collapse:'M3 5h18v14H3zM9 5v14m7-10-3 3 3 3',expand:'M3 5h18v14H3zM9 5v14m4-10 3 3-3 3',search:'M16 10a6 6 0 1 1-12 0 6 6 0 0 1 12 0zm-1 5 6 6',
    history:'M4 9a8 8 0 1 1 0 7M3 4v6h6m3-3v6l3 2',back:'m13 6-6 6 6 6',
    pin:'m8 3 9 9-3 1-3 3-3 1-2-2 1-3 3-3 1-3m-5 9-3 3',
    fork:'M6 8v10m0-3h8a4 4 0 0 0 4-4V8M8 6a2 2 0 1 1-4 0 2 2 0 0 1 4 0zm12 0a2 2 0 1 1-4 0 2 2 0 0 1 4 0z',
    copy:'M8 8h12v13H8zM4 16V3h12',open:'M13 4h7v7m0-7-8 8M10 5H5v14h14v-5',
    archive:'M4 4h16v5H4zM5 9v11h14V9m-9 4h4',down:'m7 10 5 5 5-5',
    general:'M4 8.5h16v11H4zM8 8.5V5h8v3.5M4 12a22 22 0 0 0 16 0M10 14h4',
    terminal:'M3 5h18v14H3zM7 9l3 3-3 3m6 0h4',
    caret:'m7 14 5-5 5 5',devices:'M3 5h13v11H3zM6 19h6m7-9h3v10h-6v-5',
    switch:'m16 4 4 4-4 4M4 8h16m-12 4-4 4 4 4m-4-4h16',
    signOut:'M10 4H4v16h6m3-12 4 4-4 4m-4-4h10',
    gear:'M10 3h4l.6 2.5 1.9 1.1 2.5-.7 2 3.5-1.9 1.8v2.2l1.9 1.8-2 3.5-2.5-.7-1.9 1.1L14 21h-4l-.6-2.5-1.9-1.1-2.5.7-2-3.5 1.9-1.8v-2.2L3 9.4l2-3.5 2.5.7 1.9-1.1L10 3zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z'
  };
  const modules=new Map(window.QyModules.map(m=>[m.id,m]));
  function el(tag,cls,text){const n=document.createElement(tag);if(cls)n.className=cls;if(text)n.textContent=text;return n;}
  function icon(key){const ns='http://www.w3.org/2000/svg',s=document.createElementNS(ns,'svg'),p=document.createElementNS(ns,'path');s.setAttribute('viewBox','0 0 24 24');s.setAttribute('aria-hidden','true');p.setAttribute('d',paths[key]);s.append(p);return s;}
  function button(name,key,fn,cls='nv-item'){const b=el('button',cls);b.type='button';if(cls.includes('nv-icon'))b.title=name;b.setAttribute('aria-label',name);b.append(icon(key),el('span','nv-label',name));b.onclick=fn;return b;}
  function mountAccount(footer,settings,notify){
    const trigger=el('button','nv-account-trigger'),panel=el('section','nv-account-panel');
    trigger.type='button';trigger.hidden=true;
    panel.id='nv-account-panel';panel.setAttribute('popover','auto');panel.setAttribute('role','dialog');
    panel.setAttribute('aria-label','账户菜单');
    trigger.popoverTargetElement=panel;
    trigger.setAttribute('aria-haspopup','dialog');trigger.setAttribute('aria-expanded','false');
    trigger.setAttribute('aria-controls',panel.id);

    function identity(){
      const root=el('span','nv-account-id'),avatar=el('span','nv-account-avatar');
      const text=el('span','nv-account-text'),name=el('strong','nv-account-name');
      avatar.setAttribute('aria-hidden','true');text.append(name);root.append(avatar,text);
      return {root,avatar,name,text};
    }
    const compact=identity(),full=identity(),organization=el('span','nv-account-org');
    full.text.append(organization);
    const status=el('p','nv-account-status');status.setAttribute('role','status');
    const heading=el('header','nv-account-heading');heading.append(full.root,status);
    trigger.append(compact.root,icon('caret'));

    function close(restore=false){
      if(!panel.matches(':popover-open'))return false;
      panel.hidePopover();
      if(restore)trigger.focus({preventScroll:true});
      return true;
    }
    async function run(method){
      close(true);
      try{await window.qy.call(method);}catch(error){notify(error.message);}
    }
    const actions=el('div','nv-account-actions');
    const devices=button('管理已登录设备','devices',()=>run('account.devices'),'nv-account-action');
    const offlineNote=el('span','nv-account-device-hint','联网后可管理设备');offlineNote.hidden=true;
    const deviceRow=el('div','nv-account-device');deviceRow.append(devices,offlineNote);
    const switchAccount=button('切换账号','switch',()=>run('account.switch'),'nv-account-action');
    actions.append(deviceRow,switchAccount);
    const signOutGroup=el('div','nv-account-exit');
    signOutGroup.append(button('退出登录','signOut',()=>run('account.signOut'),'nv-account-action'));
    panel.append(heading,actions,signOutGroup);
    settings.before(trigger,panel);

    function position(){
      const anchor=trigger.getBoundingClientRect(),bar=footer.getBoundingClientRect();
      const width=Math.min(bar.width,innerWidth-12);
      Object.assign(panel.style,{left:Math.max(6,Math.min(bar.left,innerWidth-width-6))+'px',
        width:width+'px',bottom:(innerHeight-anchor.top+6)+'px',maxHeight:Math.max(0,anchor.top-12)+'px'});
    }
    panel.addEventListener('beforetoggle',e=>{if(e.newState==='open')position();});
    panel.addEventListener('toggle',()=>{
      const open=panel.matches(':popover-open');
      trigger.setAttribute('aria-expanded',String(open));
      if(open)(devices.disabled?switchAccount:devices).focus({preventScroll:true});
    });
    document.addEventListener('focusin',e=>{
      if(e.target!==trigger&&!panel.contains(e.target))close();
    });
    window.addEventListener('resize',()=>{if(panel.matches(':popover-open'))position();});
    footer.closest('#qy-rail').addEventListener('scroll',()=>close());

    const graphemes=new Intl.Segmenter('zh-CN',{granularity:'grapheme'});
    let previous=null;
    function render(account){
      trigger.hidden=!account;
      if(!account){previous=null;close();return;}
      const name=account.displayName.trim()||'七曜账号',org=account.orgName.trim();
      if(previous?.name===name&&previous.org===org&&previous.offline===account.offline)return;
      previous={name,org,offline:account.offline};
      const latinNames=name.match(/^([a-z])[a-z'-]*\s+([a-z])[a-z'-]*(?:\s|$)/i);
      const initials=latinNames?(latinNames[1]+latinNames[2]).toUpperCase():graphemes.segment(name).containing(0).segment;
      for(const {avatar,name:label} of [compact,full]){
        avatar.textContent=initials;label.textContent=name;
      }
      organization.textContent=org;organization.hidden=!org;
      trigger.setAttribute('aria-label',`账号菜单，${name}${org?'，'+org:''}${account.offline?'，离线':''}`);
      status.dataset.offline=String(account.offline);
      const connection=account.offline?'离线':'已连接';
      if(status.textContent!==connection)status.textContent=connection;
      const deviceFocused=document.activeElement===devices;
      devices.disabled=account.offline;offlineNote.hidden=!account.offline;
      if(account.offline&&deviceFocused)switchAccount.focus({preventScroll:true});
    }
    let pushed=false;
    window.addEventListener('qy:account-status',({detail})=>{pushed=true;render(detail.account);});
    window.qy.call('account.status').then(account=>{if(!pushed)render(account);}).catch(()=>{});
    return {close};
  }
  function mount(actions){
    const rail=document.querySelector('#qy-rail'), main=document.querySelector('#qy-layout'),page=document.querySelector('#qy-page');
    const nav=rail.querySelector('nav'),list=rail.querySelector('.nv-recents');
    const profiles=el('div','nv-profiles');profiles.setAttribute('role','group');profiles.setAttribute('aria-label','工作模式');
    for(const [id,label,glyph] of [['general','通用','general'],['coding','编程','terminal']]){
      const choice=button(label,glyph,()=>actions.chooseProfile(id),'nv-profile');
      choice.dataset.profile=id;profiles.append(choice);
    }
    nav.before(profiles);
    let route='chat',listKey='',shownProfile,profileMotion;
    const trail=[];
    let cursor=-1, lastChrome='', queued=false;
    function syncHistory(){
      if(queued)return;
      queued=true;
      queueMicrotask(()=>{
        queued=false;
        if(!actions.ready())return;
        const thread=['chat','assistant'].includes(route)?actions.thread():null;
        const target={route,id:thread?.id,profile:thread?.profile||'general',blank:!!thread&&!thread.messages.length&&!thread.draft&&!thread.draftTitle};
        if(trail[cursor]?.route!==route||trail[cursor]?.id!==target.id){
          trail.splice(cursor+1);
          trail.push(target);
          if(trail.length>64)trail.shift();
          cursor=trail.length-1;
        }else trail[cursor]=target;
        const state={back:cursor>0,forward:cursor<trail.length-1,rail:!rail.hidden};
        const signature=JSON.stringify(state);
        if(signature!==lastChrome){
          lastChrome=signature;
          window.qy.call('native.navigation',state).then(ok=>{
            if(ok)document.body.classList.add('native-chrome');
          }).catch(()=>{});
        }
      });
    }
    function travel(delta){
      let index=cursor+delta;
      while(index>=0&&index<trail.length){
        const target=trail[index];
        if(!target.id){cursor=index;visit(target.route);return;}
        if(actions.restoreChat(target)){cursor=index;syncHistory();return;}
        trail.splice(index,1);
        if(index<cursor)cursor--;
        index=cursor+delta;
      }
      syncHistory();
    }
    const pinned=el('div','nv-pinned');nav.after(pinned);
    function drawNav(){
      pinned.replaceChildren();
      for(const item of window.QyStudio.listPinned()){
        const b=button(item.name,['MCP','连接器'].includes(item.type)?'connections':item.type==='Skill'?'skills':'plugins',()=>{dismiss();window.QyApp.useCapability(item.id,item.name);});pinned.append(b);
      }
    }
    const small=matchMedia('(max-width:950px)');
    let slim=localStorage.getItem('qy-compact-nav')==='1', expandedSmall=false;
    const collapse=button('收起侧栏','collapse',toggle,'nv-icon');
    const expand=button('展开侧栏','expand',toggle,'nv-icon');
    expand.id='nv-open';
    const footer=rail.querySelector('.nv-foot');
    const openSettings=()=>{dismiss();window.QySettings.open('general');};
    const settings=button('设置','gear',openSettings,'nv-item nv-footer-settings');
    settings.title='设置';
    footer.append(settings,collapse);
    const account=mountAccount(footer,settings,actions.notify);
    for(const control of [collapse,expand]){
      control.setAttribute('aria-controls','qy-rail');
      control.dataset.qyKeyshortcut='sidebar';
      control.dataset.qyKeyshortcutTitle=control.title;
    }
    window.QyKeys?.sync?.();
    function size(){
      const closed=small.matches?!expandedSmall:slim, overlay=small.matches&&expandedSmall;
      const wasInRail=rail.contains(document.activeElement),wasOnExpand=document.activeElement===expand;
      if(closed)account.close();
      document.body.classList.toggle('nv-closed',closed);
      document.body.classList.toggle('nv-flyout',overlay);
      rail.inert=closed;rail.hidden=closed;expand.hidden=!closed;
      syncHistory();
      main.inert=page.inert=overlay;
      for(const control of [collapse,expand])control.setAttribute('aria-expanded',String(!closed));
      if(closed&&wasInRail)expand.focus();
      if(!closed&&wasOnExpand)collapse.focus();
    }
    function toggle(){
      hideMenu();
      if(small.matches)expandedSmall=!expandedSmall;
      else {slim=!slim;localStorage.setItem('qy-compact-nav',slim?'1':'0');}
      size();
    }
    function dismiss(){expandedSmall=false;size();}
    rail.before(expand);small.addEventListener('change',dismiss);
    const scrim=document.querySelector('#nv-scrim');
    scrim.tabIndex=-1;scrim.onclick=()=>{dismiss();expand.focus();};
    document.addEventListener('keydown',e=>{
      if(e.defaultPrevented||e.isComposing||document.querySelector('dialog[open]'))return;
      if(window.QyKeys?.matches(e,'sidebar')){
        e.preventDefault();if(!e.repeat)toggle();
      }else if(e.key==='Escape'&&!e.repeat){
        if(account.close(true)){e.preventDefault();return;}
        if(expandedSmall){e.preventDefault();dismiss();expand.focus();}
      }
    });size();requestAnimationFrame(()=>requestAnimationFrame(()=>document.body.classList.add("motion-ready")));
    function location(key){
      route=key;dismiss();page.hidden=key==='chat'||key==='assistant';main.hidden=!page.hidden;if(key!=='chat')page.setAttribute('aria-label',modules.get(key).label);
      page.replaceChildren();nav.querySelectorAll('[data-route]').forEach(b=>{if(b.dataset.route===key)b.setAttribute('aria-current','page');else b.removeAttribute('aria-current')});
      refreshRecent();
    }
    function chat(agent=false){const key=agent===true?'assistant':'chat';if(route!==key)location(key);else dismiss();}
    async function visit(key,category){
      if(!actions.ready())return;
      if(key==='assistant'){actions.assistant();return;}
      const module=modules.get(key);if(!module)return;
      location(key);const pane=el('div','nv-pane');page.append(pane);page.scrollTop=0;
      const body=el('div','nv-content');pane.append(body);
      try{await module.mount(body,{studio:window.QyStudio.mountPage,docs:actions.docs,assistant:actions.assistant},category);}
      catch(e){if(body.isConnected)body.textContent=e.message;}
    }
    const menu=el('div','nv-task-menu');
    menu.id='nv-task-menu';menu.hidden=true;menu.setAttribute('role','menu');menu.setAttribute('aria-label','任务操作');
    document.body.append(menu);
    let menuTrigger=null,copyGroup=null,copyToggle=null;
    function hideMenu(restore=false){
      if(!menuTrigger)return;
      const trigger=menuTrigger;
      trigger.setAttribute('aria-expanded','false');
      menuTrigger=null;menu.hidden=true;
      if(restore)trigger.focus({preventScroll:true});
    }
    function positionMenu(){
      const anchor=menuTrigger.getBoundingClientRect();
      const left=menuTrigger.id==='qy-thread-more'||menuTrigger.classList.contains('nv-task-archive')?anchor.right-menu.offsetWidth:anchor.left;
      menu.style.left=Math.max(6,Math.min(left,innerWidth-menu.offsetWidth-6))+'px';
      const below=anchor.bottom+4;
      menu.style.top=(below+menu.offsetHeight<=innerHeight-6?below:Math.max(6,anchor.top-menu.offsetHeight-4))+'px';
    }
    function openTaskMenu(task,trigger){
      if(!task)return;
      if(menuTrigger===trigger){hideMenu(true);return;}
      hideMenu();
      menuTrigger=trigger;trigger.setAttribute('aria-expanded','true');menu.replaceChildren();
      function item(command,label,glyph,disabled=false){
        const choice=button(label,glyph,async()=>{
          if(command==='copy'){
            toggleCopy(copyGroup.hidden);
            return;
          }
          hideMenu(true);
          try{await actions.manageTask(task.id,command)}catch(e){actions.notify(e.message)}
        },'nv-task-action');
        choice.setAttribute('role','menuitem');choice.tabIndex=-1;choice.dataset.command=command;choice.disabled=disabled;
        return choice;
      }
      copyGroup=el('div','nv-task-submenu');copyGroup.id='nv-copy-options';copyGroup.hidden=true;
      copyToggle=null;
      if(task.historyOnly)menu.append(item('history','助理对话记录','history'));
      else{
        menu.append(item('rename','重命名','edit'));
        if(!task.archived)menu.append(item('pin',task.pinned?'取消置顶':'置顶会话','pin'));
        menu.append(item('fork','分叉会话','fork',!task.canFork));
        copyToggle=item('copy','复制','copy');copyToggle.append(icon('down'));
        copyToggle.setAttribute('aria-expanded','false');copyToggle.setAttribute('aria-controls','nv-copy-options');
        copyGroup.append(item('copy-title','复制标题','copy'),item('copy-chat','复制会话内容','copy'));
        menu.append(copyToggle,copyGroup,item('read','在阅读视图打开','open'));
        if(task.assistantHistory)menu.append(item('history','助理对话记录','history'));
        const divider=el('div','nv-task-divider');divider.setAttribute('role','separator');
        menu.append(divider);
        if(!task.assistant)menu.append(item('archive',task.archived?'取消归档':'归档','archive'));
        menu.append(item('delete','删除任务','trash'));
      }
      menu.hidden=false;
      positionMenu();
      menu.firstElementChild.focus({preventScroll:true});
    }
    function toggleCopy(open){
      copyGroup.hidden=!open;
      copyToggle.setAttribute('aria-expanded',String(open));
      positionMenu();
      (open?copyGroup.firstElementChild:copyToggle).focus({preventScroll:true});
    }
    menu.onkeydown=e=>{
      const items=[...menu.querySelectorAll('[role=menuitem]:enabled')].filter(item=>!item.closest('[hidden]')),i=items.indexOf(document.activeElement);
      if(e.key==='Escape'||e.key==='Tab'){
        if(e.key==='Escape'&&!copyGroup.hidden)toggleCopy(false);
        else hideMenu(true);
        if(e.key==='Tab')return;
      }else if(e.key==='ArrowRight'&&document.activeElement===copyToggle){
        toggleCopy(true);
      }else if(e.key==='ArrowLeft'&&!copyGroup.hidden){
        toggleCopy(false);
      }else if(['ArrowDown','ArrowUp','Home','End'].includes(e.key)){
        const next=e.key==='Home'?0:e.key==='End'?items.length-1:(i+(e.key==='ArrowDown'?1:-1)+items.length)%items.length;
        items[next].focus();
      }else return;
      e.preventDefault();e.stopPropagation();
    };
    document.addEventListener('pointerdown',e=>{if(!menu.contains(e.target)&&!menuTrigger?.contains(e.target))hideMenu()});
    document.addEventListener('focusin',e=>{if(!menu.contains(e.target)&&e.target!==menuTrigger)hideMenu()});
    list.addEventListener('scroll',()=>hideMenu());window.addEventListener('resize',()=>hideMenu());
    function refreshRecent(){
      const profile=actions.profile(),changed=shownProfile!==undefined&&shownProfile!==profile;
      shownProfile=profile;profiles.dataset.active=profile;
      for(const choice of profiles.children)choice.setAttribute('aria-pressed',String(choice.dataset.profile===profile));
      syncHistory();
      const {items,current}=actions.recent(),visible=items.filter(t=>!t.archived),
        key=JSON.stringify([profile,route,current,visible]);if(key===listKey)return;
      listKey=key;hideMenu();list.replaceChildren();
      for(const t of visible){
        const wrap=el('div','nv-task-row'),b=el('button','nv-thread',t.title);
        b.type='button';if(t.id===current&&['chat','assistant'].includes(route))b.setAttribute('aria-current','page');
        b.title=t.title;
        b.onclick=()=>actions.resume(t.id);
        const archiveBtn=el('button','nv-task-archive');archiveBtn.type='button';
        archiveBtn.append(icon('archive'));
        archiveBtn.setAttribute('aria-label','归档 '+t.title);archiveBtn.title='归档';
        archiveBtn.setAttribute('aria-expanded','false');
        archiveBtn.onclick=()=>actions.manageTask(t.id,'archive').catch(e=>actions.notify(e.message));
        wrap.oncontextmenu=e=>{e.preventDefault();openTaskMenu(actions.taskState(t.id),archiveBtn)};
        if(t.pinned){
          wrap.dataset.pinned='';const pin=el('span','nv-task-pin');pin.append(icon('pin'));wrap.append(pin);
        }
        wrap.append(b,archiveBtn);list.append(wrap);
      }
      if(!visible.length)list.append(el('p','nv-empty','还没有任务记录'));
      if(changed){
        list.scrollTop=0;profileMotion?.cancel();
        if(!matchMedia('(prefers-reduced-motion: reduce)').matches)
          profileMotion=list.animate([{opacity:.48,transform:'translateY(3px)'},{opacity:1,transform:'translateY(0)'}],
            {duration:200,easing:'cubic-bezier(.22,.8,.22,1)'});
      }
    }
    const newBtn=button('新建任务','compose',()=>{if(actions.ready())actions.create();},'nv-item nv-create');newBtn.id='qy-new';nav.append(newBtn);
    for(const {id,label,icon:glyph} of modules.values()){const b=button(label,glyph,()=>visit(id));b.dataset.route=id;if(id==='assistant')b.id='qy-studio';nav.append(b);}
    const refreshPlans=()=>{if(route==='automations'&&!page.querySelector('form'))visit(route);};
    window.addEventListener('qy:plan-started',refreshPlans);
    window.addEventListener('qy:plan-finished',refreshPlans);
    window.addEventListener('qy:extensions-changed',drawNav);
    window.addEventListener('qy:window-command',e=>{
      if(!actions.ready()||document.querySelector('dialog[open]'))return;
      switch(e.detail.command){
        case 'back':travel(-1);break;
        case 'forward':travel(1);break;
        case 'sidebar':toggle();break;
        case 'new':actions.create();break;
        case 'docs':visit('docs');break;
        case 'palette':actions.palette();break;
        case 'settings':window.QySettings.open('general');break;
        case 'shortcuts':window.QySettings.open('shortcuts');break;
      }
    });
    return {chat,visit,refreshRecent,openTaskMenu,load:drawNav,current:()=>route};
  }
  window.QyNavigation={mount};
})();
