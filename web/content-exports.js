(() => {
  'use strict';
  const types = {article:'html', slides:'html', pptx:'pptx', docx:'docx', cover:'png', remotion:'tsx', hyperframes:'html'};
  const escape = value => value.replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const htmlHead = title => '<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>'+escape(title)+'</title>';
  function sections(title,body,keepListMarkers=false) {
    const pages = [];
    let page = {title,lines:[]};
    for (const raw of body.split(/\r?\n/)) {
      const line = raw.trim();
      if (!line) continue;
      if (/^#{1,3}\s/.test(line)) {
        if (page.lines.length || page.explicit) pages.push(page);
        page = {title:line.replace(/^#+\s+/,''),lines:[],explicit:true};
      } else page.lines.push(keepListMarkers?line:line.replace(/^[-*]\s+/,''));
    }
    if (page.lines.length || page.explicit) pages.push(page);
    if (!pages.length || pages.length > 160) throw Error('请将作品整理为 1 至 160 个小节，再导出。');
    return pages;
  }
  let library;
  async function powerpoint(pages) {
    if (!window.PptxGenJS) {
      if (!library) library = new Promise((resolve,reject)=>{
        const script=document.createElement('script');
        script.src='extensions/pptxgenjs/pptxgen.bundle.js';
        script.onload=resolve;
        script.onerror=()=>{library=null;script.remove();reject(Error('无法读取本地 PPTX 引擎，请检查客户端文件。'))};
        document.head.append(script);
      });
      await library;
    }
    const deck = new window.PptxGenJS();
    deck.layout='LAYOUT_WIDE'; deck.author='七曜'; deck.title=pages[0].title;
    const font = {fontFace:'Microsoft YaHei',margin:0,breakLine:false,fit:'shrink'};
    pages.forEach((page,i)=>{
      const slide=deck.addSlide();slide.background={color:'F7F6F0'};
      slide.addShape(deck.ShapeType.rect,{x:.76,y:.77,w:.62,h:.075,rectRadius:0,line:{transparency:100},fill:{color:'257363'}});
      slide.addText(page.title,{...font,x:.76,y:1.08,w:11.75,h:1.28,fontSize:39,bold:true,color:'142F2B',valign:'mid'});
      if(page.lines.length)slide.addText(page.lines.map((line,n)=>({
        text:line.replace(/^[-*+]\s+/,''),
        options:{breakLine:n<page.lines.length-1,...(/^[-*+]\s+/.test(line)?{bullet:{indent:20}}:{})}
      })),{...font,x:.8,y:2.75,w:11.6,h:3.74,fontSize:24,paraSpaceAfter:9,color:'293D39',valign:'top'});
      slide.addText(String(i+1)+' / '+pages.length,{...font,x:10.4,y:6.84,w:2,h:.28,fontSize:12,color:'567169',align:'right'});
    });
    return {base64:await deck.write({outputType:'base64'})};
  }
  function cover(title,body) {
    const canvas=document.createElement('canvas');canvas.width=1080;canvas.height=1440;
    const c=canvas.getContext('2d');
    c.fillStyle='#182f2b';c.fillRect(0,0,1080,1440);
    c.strokeStyle='#456f60';c.lineWidth=2;
    for(let r=140;r<750;r+=52){c.beginPath();c.arc(989,87,r,0,2*Math.PI);c.stroke()}
    c.fillStyle='#d7e7a3';c.fillRect(86,486,80,12);
    function fit(text,y,size,maxHeight,color,weight) {
      for (let px=size;px>=22;px-=2) {
        c.font=weight+' '+px+'px "Microsoft YaHei",sans-serif';
        const lines=[''];
        for(const ch of text){
          const last=lines.length-1;
          if(ch==='\n'){lines.push('');continue;}
          if(lines[last] && c.measureText(lines[last]+ch).width>904)lines.push(ch);
          else lines[last]+=ch;
        }
        if(lines.length*px*1.32>maxHeight)continue;
        c.fillStyle=color;c.textBaseline='top';lines.forEach((line,i)=>c.fillText(line,86,y+i*px*1.32));return;
      }
      throw Error('封面文字过长，请在文档中缩短后导出。');
    }
    fit(title,558,108,475,'#fbf8ee','700');fit(body,1080,41,267,'#cfdbcb','400');
    return {base64:canvas.toDataURL('image/png').split(',')[1]};
  }
  const sceneStyle='box-sizing:border-box;width:100%;height:100%;padding:8%;display:flex;flex-direction:column;justify-content:center;background:#182f2b;color:#fbf8ee;font-family:system-ui,sans-serif;overflow:hidden';
  function scene(p) {
    return '<h2 style="font-size:2em;margin:0 0 .48em">'+escape(p.title)+'</h2>'+p.lines.map(l=>'<p style="margin:.15em 0">'+escape(l)+'</p>').join('');
  }
  async function file(format,title,body) {
    if(!types[format])throw Error('此文档没有专用导出格式。');
    let data;
    if(format==='docx')data=await QyWordDocument.file(title,body);
    else if(format==='cover')data=cover(title,body);
    else if(format==='article'){
      const paragraphs=body.split(/\r?\n/).filter(l=>l.trim()).map(l=>/^#+\s/.test(l)?
        '<h2 style="color:#276354;margin:1.5em 0 .6em">'+escape(l.replace(/^#+\s+/,''))+'</h2>':
        '<p style="line-height:1.85;margin:.8em 0">'+escape(l)+'</p>');
      data={text:htmlHead(title)+'<body><article style="max-width:680px;margin:3em auto;padding:0 20px;color:#23372e;font:17px system-ui,sans-serif"><h1>'+escape(title)+'</h1>'+paragraphs.join('\n')+'</article></body></html>'};
    }else{
      const pages=sections(title,body,format==='pptx');
      if(format==='pptx')data=await powerpoint(pages);
      if(format==='slides'){
        data={text:htmlHead(title)+'<style>*{box-sizing:border-box}body{margin:0;background:#f8f8f3;color:#1c3830;font:clamp(16px,2.25vw,40px) system-ui,sans-serif}section{min-height:100vh;padding:8vh 10vw 15vh;align-content:center}h2{border-top:4px solid #427765;padding-top:.55em}nav{position:fixed;bottom:3vh;right:5vw;display:flex;align-items:center;gap:1em;font-size:15px}button{border:0;border-radius:7px;background:#233e35;color:white;padding:.65em 1.1em}button:disabled{opacity:.35}@media print{section[hidden]{display:block}section{break-after:page;min-height:0}nav{display:none}}</style><body>'+pages.map((p,i)=>'<section'+(i?' hidden':'')+'>'+scene(p)+'</section>').join('')+'<nav><button id="prev">上一页</button><output></output><button id="next">下一页</button></nav><script>const pages=[...document.querySelectorAll("section")],prev=document.querySelector("#prev"),next=document.querySelector("#next");let i=0;function show(n){pages[i].hidden=true;i=Math.min(pages.length-1,Math.max(0,n));pages[i].hidden=false;prev.disabled=!i;next.disabled=i===pages.length-1;document.querySelector("output").textContent=(i+1)+" / "+pages.length}prev.onclick=()=>show(i-1);next.onclick=()=>show(i+1);onkeydown=e=>{if(e.key==="ArrowRight")show(i+1);if(e.key==="ArrowLeft")show(i-1)};show(0)</script></body></html>'};
      }
      if(format==='hyperframes'){
        data={text:htmlHead(title)+'<style>body{margin:0}#root{position:relative;width:1920px;height:1080px;overflow:hidden}.clip{position:absolute;inset:0;font-size:52px}</style><body><div id="root" data-composition-id="main" data-start="0" data-duration="'+pages.length*5+'" data-width="1920" data-height="1080" data-no-timeline>'+pages.map((p,i)=>'<section id="scene-'+(i+1)+'" class="clip" data-start="'+i*5+'" data-duration="5" data-track-index="1" style="'+sceneStyle+'">'+scene(p)+'</section>').join('')+'</div></body></html>'};
      }
      if(format==='remotion'){
        data={text:"import React from 'react';\nimport {AbsoluteFill, Composition, Sequence, registerRoot} from 'remotion';\nconst pages="+JSON.stringify(pages.map(p=>({title:p.title,lines:p.lines})))+";\nconst Film=()=> <AbsoluteFill style={{background:'#182f2b',color:'#fbf8ee',fontFamily:'sans-serif'}}>{pages.map((p,i)=><Sequence key={i} from={i*150} durationInFrames={150}><AbsoluteFill style={{padding:120,justifyContent:'center'}}><h1 style={{fontSize:82}}>{p.title}</h1>{p.lines.map((l,j)=><p key={j} style={{fontSize:48,margin:8}}>{l}</p>)}</AbsoluteFill></Sequence>)}</AbsoluteFill>;\nconst Root=()=> <Composition id=\"QiyaoFilm\" component={Film} durationInFrames={pages.length*150} fps={30} width={1920} height={1080}/>;\nregisterRoot(Root);\n"};
      }
    }
    const extension='.'+types[format];
    return {kind:types[format],name:title.toLowerCase().endsWith(extension)?title:title+extension,...data};
  }
  window.QyContentExports={types,file};
})();
