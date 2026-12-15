'use strict';

const assert = require('node:assert/strict');
global.window = globalThis;
require('../web/dlcs/workflow/flow-versions.js');

const versions = QyFlowVersions;
const field = {variable:'topic', label:'主题', type:'object'};
const start = {id:'s', data:{type:'start', variables:[field]}};
const nestedNode = {id:'body', data:{
  type:'template-transform',
  template:'{{#s.topic#}} {{#s.topic.title#}} {{#s.topics#}} {{#other.topic#}}',
  title:'主题 {{#s.topic#}}',
  variables:[{variable:'title', value_selector:['s','topic','title']}]
}};
const inner = {nodes:[nestedNode], edges:[], viewport:{x:11,y:32,zoom:.9}};
const loop = {id:'loop', data:{type:'loop', graph:inner}};
const iteration = {id:'iteration', data:{
  type:'iteration',
  graph:{nodes:[loop],edges:[]},
  iterator_selector:['s','topic','items']
}};
const aggregate = {id:'aggregate', data:{type:'variable-aggregator',
  groups:[{name:'title',selectors:[['s','topic','title'],['other','topic']]}]
}};
const unrelated = {id:'unrelated', data:{type:'code',code:'const marker = "{{#s.topic#}}";'}};
const draft = {nodes:[start,iteration,aggregate,unrelated], edges:[{source:'s',target:'iteration'}]};
const previous = structuredClone(draft);

versions.renameReference(draft,'s','topic','subject');
field.variable = 'subject';

assert.strictEqual(draft.nodes[0].data.variables[0],field);
assert.equal(draft.nodes[0].data.variables[0].variable,'subject');
assert.strictEqual(iteration.data.graph.nodes[0].data.graph,inner);
assert.deepEqual(inner.viewport,previous.nodes[1].data.graph.nodes[0].data.graph.viewport);
assert.deepEqual(draft.edges,previous.edges);
assert.equal(nestedNode.data.template,'{{#s.subject#}} {{#s.subject.title#}} {{#s.topics#}} {{#other.topic#}}');
assert.equal(nestedNode.data.title,'主题 {{#s.topic#}}');
assert.equal(unrelated.data.code,'const marker = "{{#s.topic#}}";');
assert.deepEqual(nestedNode.data.variables[0].value_selector,['s','subject','title']);
assert.deepEqual(iteration.data.iterator_selector,['s','subject','items']);
assert.deepEqual(aggregate.data.groups[0].selectors,[['s','subject','title'],['other','topic']]);

const shadowed = {nodes:[{id:'s',data:{type:'start'}},{id:'shadow',data:{type:'answer',answer:'{{#s.subject#}}'}}],edges:[]};
iteration.data.graph.nodes.push({id:'extra',data:{type:'loop',graph:shadowed}});
versions.renameReference(draft,'s','subject','summary');
assert.equal(shadowed.nodes[1].data.answer,'{{#s.subject#}}');

const innerEnd = {id:'inner-end',data:{type:'end',outputs:[{variable:'result',value_selector:['body','text']}]}};
inner.nodes.push(innerEnd);
loop.data.output_selector = ['inner-end','result'];
loop.data.break_conditions = [{variable_selector:['inner-end','result']}];
versions.renameReferences(inner,'inner-end',new Map([['result','body']]),loop.data);
assert.deepEqual(loop.data.output_selector,['inner-end','body']);
assert.deepEqual(loop.data.break_conditions[0].variable_selector,['inner-end','body']);

nestedNode.data.template = '{{#env.left.detail#}}/{{#env.right#}}/{{#env.leftover#}}';
versions.renameReferences(draft,'env',new Map([['left','right'],['right','left']]));
assert.equal(nestedNode.data.template,'{{#env.right.detail#}}/{{#env.left#}}/{{#env.leftover#}}');

console.log('PASS: workflow field rename preserves nested graphs, selectors, and unrelated scopes');
