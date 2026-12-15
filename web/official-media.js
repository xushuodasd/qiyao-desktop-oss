(() => {
  'use strict';

  const limit=12*1024*1024;
  const nameLimit=100;
  const utf8=new TextEncoder();
  const inputs=Object.freeze({
    file_parse:{
      '.pdf':'application/pdf',
      '.docx':'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
      '.pptx':'application/vnd.openxmlformats-officedocument.presentationml.presentation',
      '.jpg':'image/jpeg','.jpeg':'image/jpeg','.png':'image/png','.webp':'image/webp'
    },
    transcription:{'.wav':'audio/wav'},
    video_understanding:{'.mp4':'video/mp4'}
  });
  const labels=Object.freeze({
    file_parse:'解析文件',transcription:'转写录音',video_understanding:'理解视频',image_generation:'生成图片',speech:'合成语音'
  });
  const extensions=Object.freeze({'image/png':'png','image/jpeg':'jpg','image/webp':'webp','audio/wav':'wav'});
  const cache=new Map();

  function pick(capability){
    const types=inputs[capability];
    if(!types)return Promise.resolve(null);
    const picker=document.createElement('input');
    picker.type='file';picker.accept=Object.keys(types).join(',');
    return new Promise(resolve=>{
      picker.onchange=()=>resolve(picker.files[0]||null);
      picker.oncancel=()=>resolve(null);
      picker.click();
    });
  }
  async function attachment(file,capability){
    const basename=file.name.split(/[\\/]/u).at(-1);
    const ext=basename.match(/\.[^.]+$/u)?.[0],mediaType=inputs[capability]?.[ext?.toLowerCase()];
    if(!mediaType||file.size<1||file.size>limit)throw Error('请选择受支持的文件，单份最多 12 MiB。');
    let stem='',bytes=utf8.encode(ext).length;
    for(const character of basename.slice(0,-ext.length).replace(/[\p{Cc}:"]/gu,'_')){
      bytes+=utf8.encode(character).length;
      if(bytes>nameLimit)break;
      stem+=character;
    }
    const encoded=await new Promise((resolve,reject)=>{
      const reader=new FileReader();
      reader.onload=()=>resolve(String(reader.result).split(',')[1]);
      reader.onerror=()=>reject(Error('无法读取所选文件。'));
      reader.readAsDataURL(file);
    });
    return {name:stem+ext,mediaType,data:encoded};
  }
  function checkedResult(value){
    if(!value||typeof value!=='object')return {};
    const {pages,mediaType,data}=value;
    const ext=extensions[mediaType];
    const inline=ext&&typeof data==='string'&&data.length<=limit*4/3&&/^[A-Za-z0-9+/]+={0,2}$/.test(data);
    const text=typeof value.text==='string'?value.text.slice(0,100000):'';
    const excerpt=Array.isArray(pages)?pages.slice(0,40).filter(page=>Number.isInteger(page?.index)&&
      typeof page?.text==='string').map(page=>'第 '+(page.index+1)+' 页\n\n'+page.text.slice(0,1800)).join('\n\n'):'';
    const url=typeof value.url==='string'&&value.url.startsWith('https://')?QyOfficialModels.safeLink(value.url):'';
    return {text:text||excerpt,...(inline?{data,mediaType,ext}:{}),...(url?{url}:{})};
  }
  function remember(key,value){
    cache.delete(key);cache.set(key,value);
    if(cache.size>4)cache.delete(cache.keys().next().value);
  }
  function draw(node,result,label,save){
    if(result.data){
      const media=document.createElement(result.ext==='wav'?'audio':'img');
      media.src='data:'+result.mediaType+';base64,'+result.data;
      if(media.localName==='audio'){
        media.controls=true;media.preload='none';media.setAttribute('aria-label',label);
      }else{
        media.alt=label;media.loading='lazy';
      }
      node.append(media,save(result));
    }
  }
  window.QyOfficialMedia=Object.freeze({inputs,labels,pick,attachment,checkedResult,draw,remember,
    result:key=>cache.get(key)});
})();
