(() => {
  'use strict';

  function lines(text){
    if(!text)return [];
    const result=text.replace(/\r\n/g,'\n').split('\n');
    if(result.at(-1)==='')result.pop();
    return result;
  }
  function middle(oldLines,newLines){
    const oldSize=oldLines.length,newSize=newLines.length;
    const limit=Math.min(oldSize+newSize,500),offset=limit+1;
    const diagonal=new Int32Array(2*limit+3),trace=[];
    for(let depth=0;depth<=limit;depth++){
      trace.push(diagonal.slice());
      for(let step=-depth;step<=depth;step+=2){
        const k=offset+step;
        let x=step===-depth||(step!==depth&&diagonal[k-1]<diagonal[k+1])?diagonal[k+1]:diagonal[k-1]+1;
        let y=x-step;
        while(x<oldSize&&y<newSize&&oldLines[x]===newLines[y]){x++;y++;}
        if(x>=oldSize&&y>=newSize){
          const items=[];
          for(let d=depth;d>=0;d--){
            const p=trace[d],current=x-y;
            const last=current===-d||(current!==d&&p[offset+current-1]<p[offset+current+1])?current+1:current-1;
            const px=p[offset+last],py=px-last;
            while(x>px&&y>py){items.push([' ',oldLines[--x]]);y--;}
            if(d>0)items.push(x===px?['+',newLines[--y]]:['-',oldLines[--x]]);
          }
          return {items:items.reverse(),approximate:false};
        }
        diagonal[k]=x;
      }
    }
    return {items:[...oldLines.map(line=>['-',line]),...newLines.map(line=>['+',line])],approximate:true};
  }
  function diff(before,after){
    const left=lines(before),right=lines(after);
    let start=0,end=0;
    while(start<left.length&&start<right.length&&left[start]===right[start])start++;
    while(end<left.length-start&&end<right.length-start&&left[left.length-1-end]===right[right.length-1-end])end++;
    const segment=middle(left.slice(start,left.length-end),right.slice(start,right.length-end));
    const edits=[
      ...left.slice(0,start).map(line=>[' ',line]),
      ...segment.items,
      ...left.slice(left.length-end).map(line=>[' ',line])
    ];
    let oldLine=0,newLine=0;
    const rows=edits.map(([kind,text])=>({
      kind,text,oldLine:kind==='+'?null:++oldLine,newLine:kind==='-'?null:++newLine
    }));
    if(segment.approximate)Object.defineProperty(rows,'approximate',{value:true});
    return rows;
  }
  globalThis.QyProjectDiff=Object.freeze({diff});
})();
