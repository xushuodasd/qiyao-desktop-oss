'use strict';

// Scenario history keeps failed or invalidated UI-audit cases until the same
// case is actually rerun and passes. It is keyed by checkout and page path, so
// a fresh port, an empty rerun, a weaker step or another page cannot hide a
// failure.
const assert = require('node:assert/strict');
const history = require('../web/ui-audit-history.js');

const ROOT = 'C:/work/ledger';
const PAGE = 'http://127.0.0.1:41000/sketch.html';
const STEP = {action:'assertText', selector:'#total', value:'37.40'};
const FILL = {action:'fill', selector:'#amount', value:'37.40'};
const CLICK = {action:'click', selector:'#form button'};

function runs(steps, {fail, findings = () => [], omit = () => false}) {
  const out = [];
  for (const viewport of ['desktop', 'mobile']) {
    for (const reducedMotion of [false, true]) {
      const executed = steps.filter(step => (!step.viewport || step.viewport === viewport) && !omit(step, viewport, reducedMotion));
      const receipts = executed.map((step, index) => ({index:index + 1, action:step.action,
        selector:step.selector ?? '', value:step.value ?? '', passed:true}));
      const issues = (findings(viewport, reducedMotion) || []).slice();
      if (fail && fail.viewport === viewport && fail.reducedMotion === reducedMotion) {
        const index = receipts.findIndex(receipt => receipt.action === fail.action && receipt.selector === fail.selector);
        if (index >= 0) {
          receipts[index].passed = false;
          issues.push({kind:'interaction', action:fail.action, selector:fail.selector, message:'验收失败', stage:'step ' + (index + 1)});
        }
      }
      out.push({viewport, reducedMotion, findings:issues, steps:receipts,
        passed:issues.length === 0 && receipts.every(receipt => receipt.passed !== false)});
    }
  }
  return out;
}
function report({url = PAGE, root = ROOT, sourceVersion = 'v1', steps = [], fail, findings, omit, passed} = {}) {
  const viewRuns = runs(steps, {fail, findings, omit});
  return {ok:true, passed:passed ?? viewRuns.every(run => run.passed), url, root, sourceVersion,
    auditId:sourceVersion + '-' + Math.random().toString(16).slice(2), runs:viewRuns};
}
function ingest(pending, value, options = {}) {
  return history.apply(pending, value, {root:ROOT, url:value.url, seq:options.seq, steps:options.steps});
}

// A page path identifies the project page; the port and origin do not.
assert.equal(history.page('http://127.0.0.1:41000/sketch.html'), '/sketch.html');
assert.equal(history.page('http://localhost:52000/sketch.html'), '/sketch.html');
assert.equal(history.page('http://127.0.0.1:41000/sketch.html?tab=2'), '/sketch.html?tab=2');
assert.notEqual(history.page('http://127.0.0.1:41000/sketch.html'), history.page('http://127.0.0.1:41000/other.html'));

// 1. A failed interaction stays pending after a weaker rerun with no steps.
const steps = [FILL, CLICK, STEP];
const failed = report({steps, fail:{viewport:'mobile', reducedMotion:false, ...STEP}, sourceVersion:'v1'});
let state = ingest([], failed, {seq:1, steps});
assert.equal(state.passed, false);
assert.equal(state.pending.length, 1);
assert.equal(state.pending[0].kind, 'step');
assert.equal(state.pending[0].viewport, 'mobile');
assert.equal(state.pending[0].reduced, false);
assert.equal(state.pending[0].value, '37.40');

const emptyPass = report({steps:[], sourceVersion:'v2', url:'http://127.0.0.1:51000/sketch.html'});
state = ingest(state.pending, emptyPass, {seq:2, steps:[]});
assert.equal(state.passed, false, 'empty steps must not clear a failed interaction');
assert.equal(state.pending.length, 1);
assert.match(history.summary(state.pending), /手机.*assertText #total = 37\.40/);

// 2. A passing audit for another page must not clear it either.
const otherPage = report({steps, sourceVersion:'v2', url:'http://127.0.0.1:51000/other.html'});
state = ingest(state.pending, otherPage, {seq:3, steps});
assert.equal(state.passed, false, 'another page must not clear the failed case');
assert.equal(state.pending.length, 1);

// 3. The same case on the same page, even from a new port, clears it.
const fixed = report({steps, sourceVersion:'v3', url:'http://127.0.0.1:61000/sketch.html'});
state = ingest(state.pending, fixed, {seq:4, steps});
assert.equal(state.passed, true, JSON.stringify(state.pending));
assert.equal(state.pending.length, 0);

// 4. A desktop pass cannot clear a mobile-only step failure.
const mobileOnly = [FILL, {...STEP, viewport:'mobile'}];
const mobileFail = report({steps:mobileOnly, fail:{viewport:'mobile', reducedMotion:false, ...STEP}, sourceVersion:'m1'});
state = ingest([], mobileFail, {seq:10, steps:mobileOnly});
assert.equal(state.pending.length, 1);
const desktopOnlyPass = report({steps:[{...STEP, viewport:'desktop'}], sourceVersion:'m2'});
state = ingest(state.pending, desktopOnlyPass, {seq:11, steps:[{...STEP, viewport:'desktop'}]});
assert.equal(state.passed, false, 'the mobile viewport still needs its own pass');
assert.equal(state.pending.length, 1);

// 5. Normal-motion passes cannot clear a reduced-motion failure, and vice versa.
const reducedFail = report({steps, fail:{viewport:'desktop', reducedMotion:true, ...STEP}, sourceVersion:'r1'});
state = ingest([], reducedFail, {seq:20, steps});
assert.equal(state.pending.length, 1);
assert.equal(state.pending[0].reduced, true);
const normalOnlyPass = report({steps, sourceVersion:'r2', omit:(step, viewport, reducedMotion) => reducedMotion});
state = ingest(state.pending, normalOnlyPass, {seq:21, steps});
assert.equal(state.passed, false, 'reduced motion must be rechecked separately');
const reducedPass = report({steps, sourceVersion:'r3'});
state = ingest(state.pending, reducedPass, {seq:22, steps});
assert.equal(state.passed, true);

// 6. Layout findings are scoped to the page and viewport too.
const overflow = report({steps, sourceVersion:'o1', findings:(viewport) =>
  viewport === 'mobile' ? [{kind:'overflow', viewportWidth:390, scrollWidth:599}] : []});
state = ingest([], overflow, {seq:30, steps});
assert.equal(state.passed, false);
assert.equal(state.pending.filter(item => item.kind === 'page').length, 2, 'mobile normal and reduced');
const cleanOtherPage = report({steps, sourceVersion:'o2', url:'http://127.0.0.1:7000/other.html'});
state = ingest(state.pending, cleanOtherPage, {seq:31, steps});
assert.equal(state.passed, false, 'another page does not prove the overflowing page');
const cleanSamePage = report({steps, sourceVersion:'o3'});
state = ingest(state.pending, cleanSamePage, {seq:32, steps});
assert.equal(state.passed, true);

// 7. Older receipts without selector/value on step receipts still block and
// require an explicitly approved replacement when their values cannot be recovered.
const legacyFailed = report({steps, fail:{viewport:'mobile', reducedMotion:false, ...STEP}, sourceVersion:'l1'});
for (const run of legacyFailed.runs) {
  for (const receipt of run.steps) { delete receipt.selector; delete receipt.value; }
}
state = ingest([], legacyFailed, {seq:40});
assert.equal(state.pending.length, 1);
assert.equal(state.pending[0].legacy, true);
assert.equal(state.pending[0].selector, '#total', 'selector is recovered from the interaction finding');
assert.equal(state.pending[0].value, '', 'an old receipt cannot prove the test value');
state = ingest(state.pending, emptyPass, {seq:41, steps:[]});
assert.equal(state.passed, false);
state = ingest(state.pending, report({steps, sourceVersion:'l2'}), {seq:42, steps});
assert.equal(state.passed, false, 'matching a selector does not reconstruct a missing expected value');
const replacement=history.replacements(state.pending,ROOT,PAGE,steps);
assert.equal(replacement.length,1);
state=history.apply(state.pending,report({steps}),{root:ROOT,url:PAGE,steps,confirmedReplacements:replacement.map(history.key)});
assert.equal(state.passed,true,'the confirmed replacement still requires successful execution');

// 8. A passing receipt becomes pending again when the source changes; an
// empty or weaker rerun cannot turn that into a pass.
const allSteps = [FILL, CLICK, {action:'assertText', selector:'#total', value:'37.40'}];
const approved = report({steps:allSteps, sourceVersion:'s1'});
let pending = history.invalidate(approved, [], {root:ROOT, seq:50});
assert.equal(pending.length, 4, 'one complete scenario per viewport and motion setting');
assert(pending.every(item=>item.scenario.length===allSteps.length));
assert.equal(pending.filter(item => item.finding === 'layout').length, 4);
let changed = history.apply(pending, report({steps:[FILL], sourceVersion:'s2'}), {root:ROOT, url:PAGE, seq:51, steps:[FILL]});
assert.equal(changed.passed, false, 'a weaker rerun must not clear changed scenarios');
changed = history.apply(changed.pending, emptyPass, {root:ROOT, url:PAGE, seq:52, steps:[]});
assert.equal(changed.passed, false, 'empty steps must not clear changed scenarios');
changed = history.apply(changed.pending, report({steps:allSteps, sourceVersion:'s3'}), {root:ROOT, url:PAGE, seq:53, steps:allSteps});
assert.equal(changed.passed, true, JSON.stringify(changed.pending));
assert.equal(changed.pending.length, 0);

// 9. Restart: rebuilding the pending set from saved messages keeps a failure
// even when the latest saved audit was an empty passing run.
const savedFailure = {
  kind:'step', root:history.normalizeRoot(ROOT), page:'/sketch.html', viewport:'mobile', reduced:false,
  action:'assertText', selector:'#total', value:'37.40', seq:60};
const messages = [
  {role:'assistant', uiAudit:failed, uiAuditHistory:[savedFailure]},
  {role:'assistant', uiAudit:emptyPass}
];
const restored = history.fromMessages(messages, ROOT);
assert.equal(restored.length, 1, 'a saved empty pass does not hide the earlier failure');
assert.equal(restored[0].action, 'assertText');

// 10. A different project checkout never shares pending cases.
const otherRoot = report({steps, sourceVersion:'v9', root:'C:/work/other'});
state = ingest([], failed, {seq:70, steps});
const foreign = history.apply(state.pending, otherRoot, {root:'C:/work/other', url:PAGE, seq:71, steps});
assert.equal(foreign.pending.length, 1, 'the original checkout still needs its rerun');
assert.equal(foreign.passed, true, 'a different checkout is not blocked by the original case');

// 11. A report-level failure without runs remains an explicit pending case.
const broken = {ok:false, passed:false, root:ROOT, url:PAGE, error:'启动命令退出', sourceVersion:'b1'};
state = ingest([], broken, {seq:80});
assert.equal(state.passed, false);
assert.equal(state.pending[0].finding, 'audit');

// Preserve the selected sample across retries and persisted history, including
// two identically named samples with different project-relative paths.
const select = {action:'selectFile',selector:'#attachment',value:'samples/first/form.csv'};
const fileScenario = [select,STEP];
const fileFailure = report({steps:fileScenario,fail:{viewport:'desktop',reducedMotion:false,...STEP}});
const filePending = JSON.parse(JSON.stringify(ingest([],fileFailure,{steps:fileScenario}).pending));
const otherFile = [{...select,value:'samples/second/form.csv'},STEP];
assert.equal(ingest(filePending,report({steps:otherFile}),{steps:otherFile}).passed,false);
assert.equal(ingest(filePending,report({steps:fileScenario}),{steps:fileScenario}).passed,true);

console.log('PASS UI audit scenario history: port/page identity, weaker reruns, viewports, reduced motion, legacy receipts, source changes, selected files, restart and project scope');
