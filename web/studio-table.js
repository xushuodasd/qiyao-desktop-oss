(() => {
  'use strict';
  function parse(file){
    const delimiter=/\.tsv$/i.test(file.name)?'\t':',';
    if(!/\.(csv|tsv)$/i.test(file.name)) throw Error('请选择含表头的 CSV 或 TSV 文件。');
    if(new TextEncoder().encode(file.text).length>512*1024)throw Error('单份业务表最多 512 KiB，请按业务拆分后导入。');
    const source=file.text.replace(/^\uFEFF/,'');
    const all=[];let row=[],value='',quoted=false,afterQuote=false;
    function column(){row.push(value);value='';afterQuote=false;}
    function line(){column();if(row.some(x=>x.trim()))all.push(row);row=[];}
    for(let i=0;i<source.length;i++){
      const char=source[i];
      if(quoted){
        if(char==='"'){if(source[i+1]==='"'){value+='"';i++;}else{quoted=false;afterQuote=true;}}
        else value+=char;
      }else if(char===delimiter){column();}
      else if(char==='\n'||char==='\r'){if(char==='\r'&&source[i+1]==='\n')i++;line();}
      else if(char==='"'&&value===''&&!afterQuote){quoted=true;}
      else if(afterQuote||char==='"'){throw Error('表格引号格式有误，请重新导出 CSV 或 TSV。');}
      else value+=char;
    }
    if(quoted)throw Error('表格中有未闭合的引号。');
    line();
    const headers=(all.shift()||[]).map(h=>h.trim());
    if(!headers.length||headers.length>40||headers.some(h=>!h||h.length>100)||new Set(headers).size!==headers.length)throw Error('请提供 1–40 个非空且互不重复的列名，每个列名最多 100 字。');
    if(all.length<1||all.length>3000)throw Error('表格需要包含 1–3000 行记录。');
    const unequal=all.findIndex(r=>r.length!==headers.length);
    if(unequal>=0)throw Error('第 '+(unequal+1)+' 条记录的列数与表头不同。');
    return {name:file.name,headers,rows:all};
  }
  function query(table,input){
    if(!Array.isArray(table?.headers)||!Array.isArray(table?.rows))throw Error('这个插件需要重新导入业务表。');
    const words=input.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
    if(!words.length)return '请输入物料编码、客户名称或其他关键词。';
    const matches=table.rows.filter(row=>{const text=row.join('\t').toLocaleLowerCase();return words.every(w=>text.includes(w));});
    if(!matches.length)return '「'+table.name+'」中没有匹配记录。';
    const header='「'+table.name+'」匹配 '+matches.length+' 条'+(matches.length>10?'，显示前 10 条。':'。');
    return [header,...matches.slice(0,10).map(row=>table.headers.map((h,i)=>h+'　'+row[i]).join('\n'))].join('\n\n');
  }
  window.QyTable=Object.freeze({parse,query});
})();
