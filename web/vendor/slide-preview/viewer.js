(() => {
  'use strict';
  const data=document.querySelector('#office-bytes'), image=document.querySelector('#slide');
  const status=document.querySelector('#status'), navigation=document.querySelector('nav');
  const previous=document.querySelector('#previous'), next=document.querySelector('#next'), page=document.querySelector('#page');
  let deck,slides,index=0,asset='',revision=0;

  async function show(at) {
    if(at<0||at>=slides.length)return;
    index=at;
    const request=++revision;
    previous.disabled=at===0;
    next.disabled=at===slides.length-1;
    page.value=String(at);
    let url='';
    try{
      const svg=QySlideEngine.renderSlideToSvg(deck,slides[at]);
      url=URL.createObjectURL(new Blob([svg],{type:'image/svg+xml'}));
      const picture=new Image();
      picture.src=url;
      await picture.decode();
      if(request!==revision)return;
      URL.revokeObjectURL(asset);
      asset=url;url='';
      image.src=asset;
      image.alt='幻灯片 '+(at+1);
      image.hidden=false;
      status.hidden=true;
      document.title='PowerPoint 文档已加载';
    }catch{
      if(request!==revision)return;
      image.hidden=true;
      status.textContent='第 '+(at+1)+' 页无法显示。';
      status.hidden=false;
      document.title='PowerPoint 文档无法显示';
    }finally{
      if(url)URL.revokeObjectURL(url);
    }
  }

  async function open() {
    try{
      const bytes=Uint8Array.from(atob(data.textContent),c=>c.charCodeAt(0));
      data.remove();
      deck=await QySlideEngine.loadPresentation(bytes);
      slides=QySlideEngine.getSlides(deck);
      if(!slides.length||slides.length>500)throw Error('超出预览页数范围');
      for(const [i] of slides.entries())page.add(new Option((i+1)+' / '+slides.length,String(i)));
      previous.onclick=()=>void show(index-1);
      next.onclick=()=>void show(index+1);
      page.onchange=()=>void show(Number(page.value));
      document.addEventListener('keydown',event=>{
        if(event.defaultPrevented||event.target===page||event.altKey||event.ctrlKey||event.metaKey)return;
        if(event.key==='ArrowLeft'||event.key==='ArrowRight'){
          event.preventDefault();
          void show(index+(event.key==='ArrowRight'?1:-1));
        }
      });
      navigation.hidden=false;
      await show(0);
    }catch{
      status.textContent='无法读取此演示文稿。请使用有效的 .pptx 文件，预览最多支持 500 页。';
      document.title='PowerPoint 文档无法显示';
    }
  }
  void open();
})();
