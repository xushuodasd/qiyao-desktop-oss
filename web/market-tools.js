(() => {
  'use strict';
  let parserReady;
  function loadParser(){
    if(!parserReady)parserReady=new Promise((resolve,reject)=>{
      const script=document.createElement('script');
      script.src='extensions/papaparse/papaparse.min.js';
      script.onload=()=>resolve(window.Papa);
      script.onerror=()=>{script.remove();parserReady=null;reject(Error('表格解析器加载失败，请重试。'));};
      document.head.append(script);
    });
    return parserReady;
  }
  async function audit(text){
    if(text.length>1000000)throw Error('单次最多处理 100 万个字符，请分批检查。');
    const parser=await loadParser();
    const {data,errors}=parser.parse(text.replace(/^\uFEFF/,''),{skipEmptyLines:true,delimitersToGuess:[',','\t',';','|']});
    const malformed=errors.find(e=>e.type==='Quotes');
    if(malformed)throw Error('表格引号没有正确配对，请检查带引号的单元格。');
    const [header,...rows]=data;
    if(!header||header.length<2||!rows.length)throw Error('请提供至少两列、一行数据，并在首行写上表头。');
    const missing=header.map(()=>0),seen=new Set(),duplicates=[],uneven=[];
    for(const [index,row] of rows.entries()){
      if(row.length!==header.length)uneven.push(index+2);
      for(let j=0;j<header.length;j++)if(!row[j]?.trim())missing[j]++;
      const key=JSON.stringify(row);
      if(seen.has(key))duplicates.push(index+2);
      seen.add(key);
    }
    const blanks=missing.flatMap((n,i)=>n?[(header[i].trim()||'第 '+(i+1)+' 列')+' '+n+' 处']:[]);
    function positions(label,records){
      return label+'：'+records.length+(records.length?'（记录 '+records.slice(0,8).join('、')+(records.length>8?' 等':'')+'，含表头编号）':'');
    }
    return [rows.length+' 行数据 · '+header.length+' 列','空值：'+(blanks.slice(0,20).join('，')||'0')+(blanks.length>20?' 等 '+blanks.length+' 列':''),positions('重复行',duplicates),positions('列数异常',uneven)].join('\n');
  }
  async function papers(query){
    if(query.length>300)throw Error('请将论文标题或查询词缩短到 300 字以内。');
    const records=await window.qy.call('crossref.search',{query});
    if(!records.length)return '没有找到匹配的论文，请换一个标题或关键词。';
    return records.map((r,i)=>{
      const title=r.title?.[0]||'未提供标题';
      const names=(r.author||[]).slice(0,3).map(a=>a.name||[a.given,a.family].filter(Boolean).join(' ')).filter(Boolean);
      const year=r.published?.['date-parts']?.[0]?.[0];
      return [(i+1)+'. '+title,[names.join('、')+((r.author||[]).length>3?' 等':''),year].filter(Boolean).join(' · '),r.DOI?'https://doi.org/'+r.DOI:''].filter(Boolean).join('\n');
    }).join('\n\n');
  }
  async function docs(query,endpoint,enabled){
    if(query.length>1500)throw Error('请将文档查询缩短到 1,500 字以内。');
    if(!await window.qy.call('native.confirm',{title:'查询 Cloudflare 官方文档？',action:'发送查询',message:'发送到 '+endpoint+'\n\n'+query}))return '已取消查询。';
    if(!enabled())throw Error('此连接器已关闭。');
    const result=await window.qy.call('mcp.call',{url:endpoint,name:'search_cloudflare_documentation',arguments:{query},confirmed:true});
    if(result.isError)throw Error(result.text||'文档服务未能完成查询。');
    const parsed=new DOMParser().parseFromString('<results>'+result.text+'</results>','application/xml');
    const sources=Array.from(parsed.querySelectorAll('result'));
    if(!sources.length)return result.text||'没有找到相关文档。';
    return sources.slice(0,5).map(s=>[s.querySelector('title')?.textContent,s.querySelector('text')?.textContent.trim().slice(0,900),s.querySelector('url')?.textContent].filter(Boolean).join('\n')).join('\n\n');
  }
  window.QyMarketTools=Object.freeze({audit,papers,docs});
})();
