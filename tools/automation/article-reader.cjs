'use strict';

const readers=new WeakMap();

function readableMarkup(){
  const root=document.documentElement;
  if(!root||!document.body)return '';
  const original=root.querySelectorAll('*');
  if(original.length>8000)return '';
  const clone=root.cloneNode(true),copied=clone.querySelectorAll('*');
  const unwanted='script,style,link,base,noscript,template,iframe,object,embed,form,input,button,textarea,select,svg,canvas,[hidden],[aria-hidden="true"],details:not([open]) > :not(summary)';
  const keep=new Set(['id','class','lang','dir','itemprop','itemscope','itemtype','name','property','content','href','rel','alt','role','colspan','rowspan']);
  function clean(element){
    for(const attribute of Array.from(element.attributes))
      if(!keep.has(attribute.name)||attribute.value.length>2000)element.removeAttribute(attribute.name);
  }
  clean(clone);
  for(let index=0;index<original.length;index++){
    const element=original[index],target=copied[index];
    if(!clone.contains(target))continue;
    if(element.matches(unwanted)){target.remove();continue;}
    if(document.body.contains(element)){
      const style=getComputedStyle(element);
      if(style.display==='none'||style.visibility==='hidden'||style.visibility==='collapse'||style.contentVisibility==='hidden'){
        target.remove();continue;
      }
    }
    clean(target);
  }
  if((clone.querySelector('body')?.textContent.length||0)>450000)return '';
  const markup=clone.outerHTML;
  return markup.length<=600000?markup:'';
}

function readerPage(browser){
  if(!readers.has(browser)){
    const ready=(async()=>{
      const context=await browser.newContext({offline:true,acceptDownloads:false,serviceWorkers:'block'});
      try{
        await context.route('**/*',route=>route.abort());
        const page=await context.newPage();
        await page.addScriptTag({path:require.resolve('@mozilla/readability/Readability.js')});
        return page;
      }catch(error){await context.close();throw error;}
    })().catch(error=>{readers.delete(browser);throw error;});
    readers.set(browser,ready);
  }
  return readers.get(browser);
}

async function readArticle(browser,page){
  try{
    const markup=await page.evaluate(readableMarkup);
    if(!markup)return null;
    const reader=await readerPage(browser);
    return await reader.evaluate(html=>{
      const clone=new DOMParser().parseFromString(html,'text/html');
      const result=new Readability(clone,{maxElemsToParse:8000,serializer:article=>{
        for(const node of article.querySelectorAll('br'))node.replaceWith('\n');
        for(const node of article.querySelectorAll('h1,h2,h3,h4,h5,h6,p,li,tr,blockquote,pre'))node.append('\n\n');
        return article.textContent;
      }}).parse();
      const clean=(value,limit)=>String(value||'').replace(/\s+/g,' ').trim().slice(0,limit);
      const body=result?.content?.replace(/[^\S\n]+/g,' ').replace(/\n[ \n]+/g,'\n\n').trim()||'';
      if(body.length<140)return null;
      return {title:clean(result.title,250),byline:clean(result.byline,180),excerpt:clean(result.excerpt,350),
        publishedTime:clean(result.publishedTime,100),text:body.slice(0,9500),truncated:body.length>9500};
    },markup);
  }catch{return null;}
}

module.exports={readArticle};
