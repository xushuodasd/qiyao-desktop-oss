'use strict';
// Exercise the same history entry points used by the coding conversation.
// An optional module path allows running the acceptance suite on a pending branch.
const assert = require('node:assert/strict');
const path = require('node:path');
const {test} = require('node:test');
const history = require(process.env.QIYAO_AUDIT_HISTORY_MODULE
  ? path.resolve(process.env.QIYAO_AUDIT_HISTORY_MODULE) : '../web/ui-audit-history.js');

const project = 'C:\\fixture\\ledger';
const home = 'http://127.0.0.1:48123/#/ledger';
const newPort = 'http://127.0.0.1:53123/#/ledger';
const receiptPage = 'http://127.0.0.1:48123/#/receipts';
const workflow = [
  {action:'fill', selector:'#note', value:'Reference-' + '1234567890'.repeat(14)},
  {action:'click', selector:'#save'},
  {action:'assertText', selector:'#total', value:'37.40'}
];
const failure = {kind:'overflow', stage:'step 2', viewportWidth:390, scrollWidth:1299,
  elements:[{target:'span.note', left:46, right:1200}]};
const assertion = {kind:'interaction', stage:'step 3', action:'assertText', selector:'#total', message:'Expected 37.40'};

function run(pending, steps, finding, url = home) {
  const runs = ['desktop','mobile'].flatMap(viewport => [false,true].map(reducedMotion => {
    const failed = viewport === 'mobile' && !reducedMotion && !!finding;
    return {viewport, reducedMotion, size:viewport === 'mobile' ? {width:390,height:844} : {width:1440,height:900},
      passed:!failed, findings:failed ? [finding] : [], steps:steps.map(({action}, index) => ({
        action, index:index + 1, passed:!(failed && finding.kind === 'interaction' && index === 2)
      })), motion:{samples:[]}, screenshot:viewport + (reducedMotion ? '-reduced' : '') + '.png'};
  }));
  const report = {ok:true, passed:!finding, root:project, url, sourceVersion:'c'.repeat(64), runs};
  const result = history.apply(pending,report,{root:project,url,steps});
  return {...result, report};
}

test('interaction-triggered overflow survives an empty layout check and a shorter note', () => {
  let current = run([],workflow,failure);
  assert.equal(current.passed,false);
  current = run(current.pending,[],null);
  assert.equal(current.passed,false,'loading an empty ledger did not exercise the long note');
  const shorter = [{...workflow[0],value:'ok'},...workflow.slice(1)];
  current = run(current.pending,shorter,null);
  assert.equal(current.passed,false,'the shorter input cannot clear the original overflow');
  current = run(current.pending,workflow,null,newPort);
  assert.equal(current.passed,true,'port changes are expected when restarting a repaired project');
});

test('a different SPA route cannot resolve the same named assertion', () => {
  let current = run([],workflow,assertion);
  current = run(current.pending,workflow,null,receiptPage);
  assert.equal(current.passed,false,'different hash route must retain the failure');
  assert.equal(run(current.pending,workflow,null,newPort).passed,true);
});

test('the selected original checkout restores pending scenarios and keeps other projects separate', () => {
  const broken = run([],workflow,failure);
  // Original-directory mode sends messages without a managed-worktree identifier.
  const messages = JSON.parse(JSON.stringify([{role:'assistant',uiAudit:broken.report,uiAuditHistory:broken.pending}]));
  const restored = history.fromMessages(messages,project);
  assert(restored.length);
  assert.equal(history.fromMessages(messages,'C:\\fixture\\different').length,0);
  assert.equal(run(restored,[],null).passed,false);
  assert.equal(run(restored,workflow,null,newPort).passed,true);
});

test('an ordinary message from a different checkout cannot reset a saved failure', () => {
  const broken = run([],workflow,assertion);
  const messages = [{role:'assistant',uiAudit:broken.report,uiAuditHistory:broken.pending},
    {role:'assistant',content:'Reviewed the other project',uiAuditHistory:[]}];
  assert(history.fromMessages(messages,project).length,
    'a message with no project-qualified audit receipt cannot clear another checkout');
});

test('earlier unresolved failures are retained when many scenarios fail', () => {
  let current = {pending:[]};
  for (let i = 0; i < 68; i++) current = run(current.pending, workflow, assertion, home + '/' + i);
  for (let i = 1; i < 68; i++) current = run(current.pending, workflow, null, home + '/' + i);
  assert.equal(current.passed, false, 'the first failure was never retried');
  assert.equal(run(current.pending, workflow, null, home + '/0').passed, true);
});

test('unknown historical text cannot be silently replaced by an easier assertion', () => {
  const {report} = run([],workflow,assertion);
  const stored = history.fromMessages([{uiAudit:report}],project);
  const easier = [...workflow.slice(0,-1),{action:'assertText',selector:'#total',value:'0.00'}];
  assert.equal(run(stored,easier,null).passed,false);
});

test('checkpoint arguments are restored only for the original checkout, audit id and URL', () => {
  const {report} = run([],workflow,assertion);
  report.auditId = 'old-ledger-audit';
  const call = {type:'toolCall',name:'run_project_ui_audit',id:'tool-1',arguments:{url:home,steps:workflow}};
  const restore = result => {
    const content=[{type:'text',text:JSON.stringify(result)}];
    return history.fromMessages([{agentRun:{checkpoint:{messages:[{role:'assistant',content:[call]}],
      receipts:[{id:call.id,result:{content}}]}}},{uiAudit:report}],project);
  };
  const recovered = restore(report);
  assert.equal(recovered.length,1);
  assert.equal(recovered[0].legacy,false);
  assert.equal(run(recovered,workflow.slice(1),null).passed,false);
  assert.equal(run(recovered,workflow,null,newPort).passed,true);
  for (const unrelated of [{root:'C:/other'}, {auditId:'other'}, {url:receiptPage}]) {
    assert.equal(restore({...report,...unrelated})[0].legacy,true);
  }
});

test('different step order, query or duplicate viewport groups cannot clear an outstanding failure', () => {
  const original=run([],workflow,failure,home.replace('/#','/?view=ledger#'));
  assert.equal(run(original.pending,workflow,null,home.replace('/#','/?view=receipts#')).passed,false);
  const reordered=[workflow[1],workflow[0],workflow[2]];
  assert.equal(run(original.pending,reordered,null,original.report.url).passed,false);
  const {report}=run([],workflow,null,original.report.url);
  report.runs[3]=report.runs[2];
  const incomplete=history.apply(original.pending,report,{root:project,url:report.url,steps:workflow});
  assert.equal(incomplete.passed,false);
  assert.equal(incomplete.pending.length,1);
});

test('the desktop audit tool shows the legacy replacement, respects cancellation and requires a passing host run', async () => {
  // Use the production tool and its native confirmation boundary. The host
  // returns worker-shaped receipts so both consent and execution are observable.
  const fs=require('node:fs'), vm=require('node:vm');
  const app=fs.readFileSync(path.join(__dirname,'../web/app.js'),'utf8');
  const start=app.indexOf('  function restoreUiAuditHistory(');
  const end=app.indexOf('  async function reviewCodingIntake(',start);
  assert(start>=0 && end>start);
  const {report}=run([],workflow,assertion);
  report.auditId='legacy-needs-human';
  const thread={id:'chat',messages:[{uiAudit:report}]};
  const calls=[], confirmations=[];
  let approve=false, issue=assertion;
  const context=vm.createContext({
    QyUiAuditHistory:history,
    QyTaskAccess:{
      scope:async()=>({selected:true,root:project}),
      samePath:(a,b)=>history.normalizeRoot(a)===history.normalizeRoot(b),
      project:async(chat,method,args)=>{
        assert.equal(chat,thread.id);
        assert.equal(method,'project.uiAudit');
        calls.push(args);
        return run([],args.steps,issue,args.url).report;
      }
    },
    confirm:async(title,message,action)=>{confirmations.push({title,message,action});return approve;},
    err:error=>String(error)
  });
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../web/pi-engine.js'),'utf8'),context);
  vm.runInContext(app.slice(start,end),context);
  const req=()=>({id:'request',controller:new AbortController()});
  const execute=async(request,steps,url=newPort)=>{
    const tool=context.projectUiAuditTool(thread,request);
    const {content}=await tool.execute('tool-1',{command:'start fixture',url,steps},request.controller.signal);
    return JSON.parse(content[0].text);
  };
  let request=req();
  assert.equal((await execute(request,workflow)).denied,true);
  assert.equal(calls.length,0);
  assert.equal(request.uiAuditHistory.length,1);
  assert.match(confirmations[0].message,/#\/ledger/);
  assert.match(confirmations[0].message,/#total/);
  assert.match(confirmations[0].message,/37\.40/);
  assert.equal(confirmations[0].action,'确认替代并复测');
  approve=true;
  assert.equal((await execute(request,workflow)).denied,true,'the same turn cannot reprompt after cancellation');
  assert.equal(confirmations.length,1);
  request=req();
  const failed=await execute(request,workflow);
  assert.equal(failed.passed,false);
  assert(failed.pendingCases.some(row=>row.legacy));
  issue=null;
  const other=await execute(request,workflow,receiptPage);
  assert.equal(other.passed,false);
  assert.equal(confirmations.length,2,'a different page is not offered as a replacement');
  const fixed=await execute(request,workflow);
  assert.equal(calls.length,3);
  assert.equal(fixed.passed,true);
  assert.deepEqual(fixed.pendingCases,[]);
});

test('a corrected text expectation requires the original plan, source evidence, consent and all four successful runs',async()=>{
  const fs=require('node:fs'), vm=require('node:vm');
  const original=run([],workflow,assertion);
  const thread={id:'chat',messages:[{uiAudit:{...original.report,scenarioSteps:workflow},uiAuditHistory:original.pending}]};
  const fixed=[...workflow.slice(0,-1),{...workflow[2],value:'53.00'}];
  const proposal={step:3,previous:'37.40',sourcePath:'data/legacy.json',line:4,reason:'原始资料中的合计为 53.00'};
  let consent=false, denySource=false, failOtherView=false, calls=0;
  const prompts=[];
  const context=vm.createContext({QyUiAuditHistory:history,err:String,
    confirm:async(title,body)=>{prompts.push(body);return consent;},
    QyTaskAccess:{scope:async()=>({selected:true,root:project}),samePath:(a,b)=>history.normalizeRoot(a)===history.normalizeRoot(b),
      project:async(_id,method,args)=>{
        assert.equal(args.expectedRoot,project);
        if(method==='project.read'){
          assert.equal(args.parameters.path,'data/legacy.json');
          return {lines:denySource?[]:[{line:4,text:'{"total":"53.00"}'}]};
        }
        assert.equal(method,'project.uiAudit');calls++;
        assert.equal(args.expectationCorrection,undefined);
        const {report}=run([],args.steps,null,args.url);
        if(failOtherView){report.passed=false;report.runs[0].passed=false;report.runs[0].findings=[failure];}
        return {...report,auditId:'new-'+calls};
      }}});
  const app=fs.readFileSync(path.join(__dirname,'../web/app.js'),'utf8');
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../web/pi-engine.js'),'utf8'),context);
  vm.runInContext(app.slice(app.indexOf('  function restoreUiAuditHistory('),app.indexOf('  async function reviewCodingIntake(')),context);
  const req=()=>({id:'request',controller:new AbortController()});
  const execute=async(request,steps=fixed,correction=proposal,url=newPort)=>{
    const args={command:'start fixture',url,steps,...(correction?{expectationCorrection:correction}:{})};
    const result=await context.projectUiAuditTool(thread,request).execute('tool',args,request.controller.signal);
    return JSON.parse(result.content[0].text);
  };
  for (const steps of [fixed.slice(1),[fixed[1],fixed[0],fixed[2]],
    [{...fixed[0],value:'short'},...fixed.slice(1)],[{...fixed[0],viewport:'mobile'},...fixed.slice(1)],
    [...fixed.slice(0,-1),{...fixed[2],selector:'#generic'}],
    ...['','37'].map(value=>[...fixed.slice(0,-1),{...fixed[2],value}])]) {
    assert.equal((await execute(req(),steps)).notExecuted,true);
  }
  assert.equal((await execute(req(),fixed,proposal,receiptPage)).notExecuted,true);
  assert.equal((await execute(req(),fixed,{...proposal,sourcePath:'../other.json'})).notExecuted,true);
  denySource=true;
  assert.equal((await execute(req())).notExecuted,true);
  denySource=false;
  assert.equal(prompts.length,0);
  let request=req();
  assert.equal((await execute(request)).denied,true);
  assert.equal(calls,0);
  assert.match(prompts[0],/37\.40/);
  assert.match(prompts[0],/53\.00/);
  assert.match(prompts[0],/data\/legacy\.json/);
  assert.match(prompts[0],/#total/);
  consent=true;
  assert.equal((await execute(request)).denied,true);
  request=req();
  const immediate=await execute(request,fixed,null);
  assert.equal(immediate.passed,false);
  assert.match(immediate.nextAction,/expectationCorrection/);
  failOtherView=true;
  const incomplete=await execute(request);
  assert.equal(incomplete.corrections[0].resolved,false);
  assert(incomplete.pendingCases.some(r=>r.value==='37.40'));
  thread.messages.push({uiAudit:incomplete,uiAuditHistory:incomplete.pendingCases});
  request={...req(),uiAudit:incomplete};
  failOtherView=false;
  const cleared=await execute(request);
  assert.equal(cleared.passed,true);
  assert.equal(cleared.corrections.length,2);
  const record=cleared.corrections[1];
  assert.equal(record.resolved,true);
  assert.equal(record.previous,'37.40');
  assert.equal(record.next,'53.00');
  assert.equal(record.sourcePath,'data/legacy.json');
  assert.equal(record.reason,proposal.reason);
  assert.match(record.excerpt,/53\.00/);
  thread.messages.push({uiAudit:cleared,uiAuditHistory:cleared.pendingCases});
  assert.deepEqual(history.fromMessages(thread.messages,project),[]);
});
