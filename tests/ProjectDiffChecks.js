'use strict';
const assert=require('node:assert/strict');
require('../web/project-diff.js');
const {diff}=global.QyProjectDiff;
const change=diff('same\r\nold\r\nend\r\n','same\r\nnew\r\nend\r\nadded\r\n');
assert.deepEqual(change.map(({kind,text,oldLine,newLine})=>[kind,text,oldLine,newLine]),[
  [' ','same',1,1],['-','old',2,null],['+','new',null,2],[' ','end',3,3],['+','added',null,4]
]);
assert.deepEqual(diff(null,'行\n'),[{kind:'+',text:'行',oldLine:null,newLine:1}]);
assert.deepEqual(diff('行',''),[{kind:'-',text:'行',oldLine:1,newLine:null}]);

function allRows(n){
  if(!n)return [[]];
  return allRows(n-1).flatMap(row=>[row,[...row,'alpha'],[...row,'beta']]);
}
for(const left of allRows(4))for(const right of allRows(4)){
  const edits=diff(left.join('\n'),right.join('\n'));
  assert.deepEqual(edits.filter(row=>row.kind!=='+').map(row=>row.text),left);
  assert.deepEqual(edits.filter(row=>row.kind!=='-').map(row=>row.text),right);
}
console.log('PASS line-level differences, old/new line numbers and exact reconstruction');
