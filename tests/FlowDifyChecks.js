'use strict';
const assert = require('node:assert/strict');
global.window = globalThis;
const yaml = global.jsyaml = require('../web/vendor/js-yaml/js-yaml.umd.min.js');
require('../web/dlcs/workflow/flow-versions.js');
require('../web/dlcs/workflow/flow-runtime.js');
require('../web/dlcs/workflow/studio-flow.js');
const versions = QyFlowVersions;

const source = `---
app: {name: Weekly draft, mode: advanced-chat}
kind: app
version: '0.1.5'
workflow:
  graph:
    nodes:
    - id: s
      position: {x: 0, y: 0}
      data: {type: start, variables: []}
    - id: t
      data:
        type: template-transform
        template: |-
          Status: "ready"
          # Include this line
          {{#env.region#}} / {{#conversation.heading#}}
    - id: a
      data: {type: answer, answer: '{{#t.text#}}'}
    edges:
    - {source: s, target: t}
    - {source: t, target: a}
  environment_variables:
  - {id: region, name: region, value_type: string, value: 'east:1'}
  - {id: maxItems, name: maxItems, value_type: integer, value: 3}
  - {id: connectorCredential, name: connectorCredential, value_type: secret, value: ''}
  conversation_variables:
  - {id: heading, name: heading, value_type: string, value: 'Week''s notes'}
  - {id: sections, name: sections, value_type: 'array[string]', value: ['2026-11-26', Progress]}
  - {id: totals, name: totals, value_type: 'array[number]', value: []}
`;
const draft = versions.importDraft(source);
assert.deepEqual({...draft.environmentVariables}, {region:'east:1', maxItems:3, connectorCredential:''});
assert.deepEqual({...draft.conversationVariables}, {heading:"Week's notes", sections:['2026-11-26', 'Progress'], totals:[]});
assert.equal(draft.graph.nodes[1].data.template, 'Status: "ready"\n# Include this line\n{{#env.region#}} / {{#conversation.heading#}}');
assert.deepEqual(versions.issues(draft), []);

const sensitivePlaceholder = crypto.randomUUID();
draft.environmentVariables.connectorCredential = sensitivePlaceholder;
const dify = versions.exportDify(draft);
const native = versions.exportDraft(draft);
assert.equal(dify.includes(sensitivePlaceholder), false);
assert.equal(native.includes(sensitivePlaceholder), false);
assert.equal(draft.environmentVariables.connectorCredential, sensitivePlaceholder);
const exported = yaml.load(dify);
const typed = exported.workflow.environment_variables.find(item => item.name === 'connectorCredential');
assert.equal(typed.value_type, 'secret');
assert.equal(typed.value, '');
assert.equal(exported.workflow.environment_variables.find(item => item.name === 'maxItems').value_type, 'integer');
assert.equal(exported.workflow.conversation_variables.find(item => item.name === 'sections').value_type, 'array[string]');
assert.equal(exported.workflow.conversation_variables.find(item => item.name === 'totals').value_type, 'array[number]');

for (const file of [dify, native]) {
  const round = versions.importDraft(file);
  assert.equal(round.graph.nodes[1].data.template, draft.graph.nodes[1].data.template);
  assert.deepEqual({...round.environmentVariables}, {...draft.environmentVariables, connectorCredential:''});
  assert.deepEqual({...round.conversationVariables}, {...draft.conversationVariables});
  assert.deepEqual(versions.issues(round), []);
}

const compatible = yaml.load(source);
const legacy = {...draft, environmentVariables:compatible.workflow.environment_variables,
  conversationVariables:compatible.workflow.conversation_variables};
delete legacy.variableTypes;
const migrated = versions.importDraft(JSON.stringify({format:'qiyao.workflow', version:1, workflow:legacy}));
assert.deepEqual({...migrated.environmentVariables}, {...draft.environmentVariables, connectorCredential:''});
assert.deepEqual({...migrated.conversationVariables}, {...draft.conversationVariables});
assert.deepEqual(versions.issues(migrated), []);
const stored = {...legacy, releases:[{id:'old', snapshot:structuredClone(legacy)}], activeReleaseId:'old'};
versions.prepare(stored);
assert.deepEqual({...versions.current(stored).environmentVariables}, {...migrated.environmentVariables});
assert.deepEqual(stored.variableTypes.conversationVariables.totals, 'array[number]');

(async () => {
  const result = await runStudioEmployee(versions.importDraft(dify), 'Summarize notes');
  assert.equal(result.blocked, false);
  assert.equal(result.text, 'Status: "ready"\n# Include this line\neast:1 / Week\'s notes');
  console.log('PASS: Dify YAML, typed runtime variables and secret redaction in both draft formats');
})();
