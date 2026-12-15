(() => {
  'use strict';
  const types = ['image/png','image/jpeg','image/webp','image/bmp'];
  const maximum = 4;
  const thumbnailPattern = /^data:image\/jpeg;base64,[A-Za-z0-9+/]+=*$/;

  function pick(){
    const input=document.createElement('input');
    input.type='file';input.accept=types.join(',');input.multiple=true;
    return new Promise(resolve=>{
      input.onchange=()=>resolve([...input.files]);
      input.oncancel=()=>resolve([]);
      input.click();
    });
  }

  function encoded(bitmap,side,quality){
    const canvas=document.createElement('canvas'),ratio=Math.min(1,side/Math.max(bitmap.width,bitmap.height));
    canvas.width=Math.max(1,Math.round(bitmap.width*ratio));
    canvas.height=Math.max(1,Math.round(bitmap.height*ratio));
    const ctx=canvas.getContext('2d',{alpha:false});
    ctx.fillStyle='#ffffff';ctx.fillRect(0,0,canvas.width,canvas.height);
    ctx.drawImage(bitmap,0,0,canvas.width,canvas.height);
    return canvas.toDataURL('image/jpeg',quality);
  }

  async function store(file){
    if(!types.includes(file.type))throw Error('请选择 PNG、JPEG、WebP 或 BMP 图片。');
    if(file.size>20*1024*1024)throw Error('单张图片原文件最多 20 MB。');
    let bitmap;
    try{bitmap=await createImageBitmap(file);}
    catch{throw Error('无法读取图片。');}
    try{
      if(bitmap.width*bitmap.height>48000000)throw Error('图片分辨率过高。');
      let dataUrl=encoded(bitmap,1720,.85);
      if(dataUrl.length>870000)dataUrl=encoded(bitmap,1280,.78);
      const {id}=await window.qy.call('image.store',{dataUrl});
      return {kind:'image',id,name:String(file.name||'图片').slice(0,180),thumbnail:encoded(bitmap,196,.72)};
    }finally{bitmap.close();}
  }

  function thumbnail(ref,action){
    if(ref.kind!=='image'||typeof ref.thumbnail!=='string'||ref.thumbnail.length>70000||!thumbnailPattern.test(ref.thumbnail))return null;
    const button=document.createElement('button'),image=document.createElement('img');
    button.type='button';button.className='qy-image-preview';button.setAttribute('aria-label','查看图片 '+ref.name);button.title=ref.name;
    image.src=ref.thumbnail;image.alt=ref.name;button.append(image);button.onclick=()=>action(ref);
    return button;
  }

  window.QyChatImages=Object.freeze({pick,store,thumbnail,maximum});
})();
