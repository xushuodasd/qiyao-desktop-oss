(() => {
  'use strict';
  let loading;
  function library(){
    if(!loading)loading=new Promise((resolve,reject)=>{
      const script=document.createElement('script');
      script.src='vendor/word-export/docx.iife.js';
      script.onload=()=>window.docx?resolve(window.docx):reject(Error('无法读取 Word 导出引擎。'));
      script.onerror=()=>reject(Error('无法读取 Word 导出引擎。'));
      document.head.append(script);
    }).catch(error=>{loading=null;throw error;});
    return loading;
  }

  async function file(title,body){
    const D=await library();
    const children=[new D.Paragraph({text:title,heading:D.HeadingLevel.TITLE})];
    const headings=[D.HeadingLevel.HEADING_1,D.HeadingLevel.HEADING_2,D.HeadingLevel.HEADING_3,
      D.HeadingLevel.HEADING_4,D.HeadingLevel.HEADING_5,D.HeadingLevel.HEADING_6];
    const listDefinitions=[];
    const font='Microsoft YaHei';
    const lines=body.split(/\r?\n/);
    const cells=line=>line.trim().replace(/^\||\|$/g,'').split('|').map(part=>part.trim());
    function tableHeader(first,second){
      if(!first.includes('|')||!second?.includes('|'))return null;
      const headers=cells(first),rule=cells(second);
      return headers.length<=32&&rule.length===headers.length&&rule.every(cell=>/^:?-{3,}:?$/.test(cell))?headers:null;
    }
    function runs(text){
      const result=[];
      let end=0;
      for(const match of text.matchAll(/\*\*([^*]+)\*\*|\*([^*]+)\*|`([^`]+)`/g)){
        if(match.index>end)result.push(new D.TextRun(text.slice(end,match.index)));
        result.push(new D.TextRun({text:match[1]||match[2]||match[3],bold:!!match[1],italics:!!match[2],
          ...(match[3]?{font:'Consolas',color:'365A4D'}:{})}));
        end=match.index+match[0].length;
      }
      if(end<text.length)result.push(new D.TextRun(text.slice(end)));
      return result;
    }
    function table(rows){
      const width=rows[0].length;
      return new D.Table({width:{type:D.WidthType.PERCENTAGE,size:100},rows:rows.map((row,i)=>new D.TableRow({
        tableHeader:i===0,children:Array.from({length:width},(_,column)=>new D.TableCell({
          margins:{top:90,bottom:90,left:110,right:110},
          ...(i===0?{shading:{fill:'E4EDE6'}}:{}),
          children:[new D.Paragraph({children:runs(row[column]||''),spacing:{after:30}})]
        }))
      }))});
    }
    let numbering='';
    for(let i=0;i<lines.length;i++){
      const line=lines[i];
      const ordered=line.match(/^\s*(\d{1,5})\.\s+(.*)$/);
      if(ordered){
        if(!numbering){
          numbering='list-'+listDefinitions.length;
          listDefinitions.push({reference:numbering,levels:[{level:0,format:D.LevelFormat.DECIMAL,text:'%1.',start:Number(ordered[1]),
            style:{paragraph:{indent:{left:430,hanging:240}}}}]});
        }
        children.push(new D.Paragraph({children:runs(ordered[2]),numbering:{reference:numbering,level:0}}));
        continue;
      }
      numbering='';
      if(!line.trim())continue;
      const heading=line.match(/^(#{1,6})\s+(.+)$/);
      const bullet=line.match(/^\s*[-*+]\s+(.*)$/);
      const headers=tableHeader(line,lines[i+1]);
      if(headers){
        const rows=[headers];
        i++;
        while(lines[i+1]?.includes('|')){
          const row=cells(lines[i+1]);
          if(row.length!==headers.length)break;
          rows.push(row);i++;
        }
        children.push(table(rows),new D.Paragraph({spacing:{after:40}}));
      }else if(heading)children.push(new D.Paragraph({heading:headings[heading[1].length-1],children:runs(heading[2])}));
      else if(bullet)children.push(new D.Paragraph({bullet:{level:0},children:runs(bullet[1])}));
      else if(/^\s*```/.test(line)){
        while(i+1<lines.length&&!/^\s*```/.test(lines[i+1]))
          children.push(new D.Paragraph({children:[new D.TextRun({text:lines[++i],font:'Consolas',size:20})],spacing:{after:0}}));
        if(i+1<lines.length)i++;
      }else children.push(new D.Paragraph({children:runs(line)}));
    }
    const document=new D.Document({title,creator:'七曜',styles:{default:{
      document:{run:{font:{ascii:font,hAnsi:font,eastAsia:font},size:22,color:'27332F'},paragraph:{spacing:{after:130,line:325}}},
      title:{run:{font,bold:true,size:48,color:'1B4136'},paragraph:{spacing:{after:280}}},
      heading1:{run:{font,bold:true,size:31,color:'1B4136'},paragraph:{spacing:{before:260,after:125},keepNext:true}},
      heading2:{run:{font,bold:true,size:26,color:'315B4D'},paragraph:{spacing:{before:205,after:100},keepNext:true}}
    }},numbering:{config:listDefinitions},sections:[{properties:{page:{size:{width:11906,height:16838},
      margin:{top:1100,right:1120,bottom:1100,left:1120}}},children}]});
    return {base64:await D.Packer.toBase64String(document)};
  }
  window.QyWordDocument={file};
})();
