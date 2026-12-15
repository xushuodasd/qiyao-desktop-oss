(() => {
  'use strict';
  const assets=new URL('vendor/pdfjs/',document.currentScript.src);
  const asset=name=>new URL(name,assets).href;
  const pageLimit=12,textLimit=4000;
  let imported;

  function parsePageRange(input,total){
    const range=input.normalize('NFKC').trim();
    if(!range||range.length>100)throw Error('请输入页码范围，例如 3-5, 8。');
    const pages=new Set();
    for(const segment of range.split(/[,、]/u)){
      const part=segment.trim().match(/^(\d+)(?:\s*[-–—至~]\s*(\d+))?$/u);
      if(!part)throw Error('请输入页码范围，例如 3-5, 8。');
      const first=Number(part[1]),last=Number(part[2]||part[1]);
      if(first<1||first>last||last>total)throw Error(`这份 PDF 共 ${total} 页，请输入有效页码。`);
      if(last-first+1>pageLimit)throw Error(`一次最多选择 ${pageLimit} 页，请缩小范围。`);
      for(let page=first;page<=last;page++)pages.add(page);
      if(pages.size>pageLimit)throw Error(`一次最多选择 ${pageLimit} 页，请缩小范围。`);
    }
    return [...pages].sort((a,b)=>a-b);
  }

  async function open(data){
    imported??=import(asset('pdf.js')).catch(error=>{imported=null;throw error;});
    const pdfjs=await imported;
    pdfjs.GlobalWorkerOptions.workerSrc=asset('pdf.worker.js');
    const task=pdfjs.getDocument({data,cMapUrl:asset('cmaps/'),cMapPacked:true,
      standardFontDataUrl:asset('standard_fonts/'),iccUrl:asset('iccs/'),wasmUrl:asset('wasm/'),
      maxImageSize:36000000});
    try{return {pdf:await task.promise,task};}
    catch(error){
      await task.destroy().catch(()=>{});
      if(error?.name==='PasswordException')throw Error('此 PDF 需要密码，请先另存一份可打开的副本。');
      throw Error('无法解析这份 PDF，请检查文件能否正常打开。');
    }
  }

  async function imageOf(page,name,number){
    const size=page.getViewport({scale:1});
    const viewport=page.getViewport({scale:1720/Math.max(size.width,size.height)});
    const canvas=document.createElement('canvas');
    canvas.width=Math.max(1,Math.round(viewport.width));
    canvas.height=Math.max(1,Math.round(viewport.height));
    await page.render({canvas,viewport,annotationMode:0}).promise;
    const jpeg=await new Promise(resolve=>canvas.toBlob(resolve,'image/jpeg',.88));
    if(!jpeg)throw Error('无法生成页面图像。');
    return QyChatImages.store(new File([jpeg],`${name} · 第 ${number} 页`,{type:'image/jpeg'}));
  }

  async function read(file,range,{vision=false,imageSlots=0,signal}={}){
    const data=Uint8Array.fromBase64(file.base64);
    signal?.throwIfAborted();
    const {pdf,task}=await open(data);
    try{
      const pages=parsePageRange(range,pdf.numPages),images=[],warnings=[],sections=[];
      for(const number of pages){
        signal?.throwIfAborted();
        const page=await pdf.getPage(number);
        try{
          let text='';
          try{
            const {items}=await page.getTextContent();
            text=items.map(item=>typeof item.str==='string'?item.str+(item.hasEOL?'\n':' '):'').join('').trim();
          }catch{/* If the text layer cannot be read, the authorized image path can still help. */}
          signal?.throwIfAborted();
          let content=text.slice(0,textLimit);
          if(text.length>textLimit){content+='\n[本页文字已截断]';warnings.push(`第 ${number} 页文字过长，已截断`);}
          if(!text){
            if(vision&&images.length<imageSlots){
              try{
                images.push(await imageOf(page,file.name,number));
                content='[本页未提取到文字层，页面图像按所列页码顺序附在本条消息。]';
              }catch{content='[本页未提取到文字层，页面图像渲染失败。]';warnings.push(`第 ${number} 页图像渲染失败`);}
            }else{
              const reason=vision?'本条消息的图片数量已达上限':'请启用已配置的视觉模型并勾选识别选项';
              content=`[本页未提取到文字层。${reason}。]`;warnings.push(`第 ${number} 页未读取：${reason}`);
            }
          }
          sections.push(`第 ${number} 页（PDF 物理页码，共 ${pdf.numPages} 页）\n${content}`);
        }finally{page.cleanup();}
      }
      signal?.throwIfAborted();
      return {pages,sections,images,warnings};
    }finally{await task.destroy();}
  }

  window.QyChatPdf=Object.freeze({read});
})();
