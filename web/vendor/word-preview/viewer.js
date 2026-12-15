(() => {
  'use strict';
  const bytes=document.getElementById('word-bytes');
  const status=document.getElementById('status');
  const pages=document.getElementById('pages');
  const scale=document.getElementById('scale');
  const control=document.getElementById('fit');
  let pageWidth=0,fit=true;
  function resize(){
    if(!pageWidth)return;
    const ratio=fit?Math.max(.1,Math.min(1,(document.documentElement.clientWidth-24)/pageWidth)):1;
    pages.style.setProperty('--page-scale',String(ratio));
    scale.textContent='Word · '+Math.round(ratio*100)+'%';
    control.textContent=fit?'实际大小':'适应宽度';
  }
  control.onclick=()=>{fit=!fit;resize();};
  window.addEventListener('resize',resize);
  async function open(){
    try{
      const data=Uint8Array.from(atob(bytes.textContent),c=>c.charCodeAt(0));
      bytes.remove();
      await docx.renderAsync(data,pages,undefined,{
        className:'qya-word',inWrapper:true,breakPages:true,ignoreLastRenderedPageBreak:false,
        renderAltChunks:false,renderComments:false,renderChanges:false,useBase64URL:true
      });
      const sheets=[...pages.querySelectorAll('section.qya-word')];
      if(!sheets.length)throw new Error('Word 文件中没有可预览内容。');
      pageWidth=Math.max(...sheets.map(el=>el.offsetWidth));
      control.hidden=false;
      status.hidden=true;
      resize();
      document.title='Word 文档已加载';
    }catch{
      status.textContent='无法显示此 Word 文档。请确认文件为有效的 .docx。';
      document.title='Word 文档无法显示';
    }
  }
  void open();
})();
