(() => {
  'use strict';
  const text = value => typeof value === 'string' ? value : '';
  const normalizeRoot = value => text(value).replaceAll('/', '\\').replace(/\\+$/, '').toLowerCase();
  function page(value) {
    try {
      const url = new URL(value || '/', 'http://127.0.0.1');
      return url.pathname + url.search + url.hash;
    } catch { return text(value); }
  }
  const canonical = step => ({action:step.action, selector:text(step.selector), value:text(step.value)});
  const applicable = (steps, view) => steps.filter(s => !s.viewport || s.viewport === view).map(canonical);
  const key = row => JSON.stringify([row.root,row.page,row.viewport,row.reduced,row.scenario ?? null,
    row.legacy ? row.auditId || [row.finding,row.action,row.selector,row.value] : null]);
  const sameSurface = (a,b) => a.root === b.root && a.page === b.page && a.viewport === b.viewport && a.reduced === b.reduced;
  const needsValue = action => ['fill','press','selectFile','assertText','assertNoOverlap'].includes(action);
  const matches = (a,b) => a.action === b.action && a.selector === b.selector && a.value === b.value;
  function stepsFromRun(run) {
    if (!Array.isArray(run.steps)) return null;
    if (run.steps.some(s => !s.action || (s.action !== 'reload' && typeof s.selector !== 'string') ||
        (needsValue(s.action) && typeof s.value !== 'string'))) return null;
    return run.steps.map(canonical);
  }
  function evidenceComplete(run, scenario) {
    return Array.isArray(scenario) && run.passed === true && !(run.findings || []).length &&
      run.steps?.length === scenario.length && run.steps.every((step,i) =>
        step.action === scenario[i].action && (step.selector === undefined || step.selector === scenario[i].selector) &&
        (step.value === undefined || step.value === scenario[i].value) &&
        (step.passed === true || (run.reducedMotion && step.action === 'assertMotion' &&
          step.status === 'skipped' && step.reason === 'reduced-motion')));
  }
  function completeSurfaces(runs) {
    return Array.isArray(runs) && runs.length === 4 && ['desktop','mobile'].every(view =>
      [false,true].every(reduced => runs.some(r => r?.viewport === view && r.reducedMotion === reduced)));
  }
  function describe(row) {
    const head = (row.viewport === 'mobile' ? '手机' : '桌面') +
      (row.reduced ? ' · 减少动态效果' : '') + ' · ' + row.page;
    const detail = row.action ? row.action+' '+row.selector+(row.value?' = '+row.value:'') : row.finding||'页面验收';
    return head+' · '+detail+(row.legacy?'（旧记录缺少完整步骤）':'');
  }
  function summary(pending = []) {
    if (!pending.length) return '';
    return '仍有 '+pending.length+' 个场景待复测：'+pending.slice(0,3).map(describe).join('；')+
      (pending.length>3?'，另有 '+(pending.length-3)+' 个。':'。');
  }
  function replacements(pending,root,url,steps) {
    const selected = normalizeRoot(root), location = page(url);
    return pending.filter(row => {
      if (!row.legacy || row.root !== selected || row.page !== location) return false;
      const plan = applicable(steps,row.viewport);
      return plan.length && plan.some(s => s.action.startsWith('assert')) &&
        (!row.action || plan.some(s => s.action === row.action && (!row.selector || s.selector === row.selector) &&
          (!row.value || s.value === row.value)));
    });
  }
  // A known failed text assertion can be corrected only inside its original,
  // full request. In particular changing viewport filters or setup is a new test.
  function correctionCases(pending,root,url,steps,proposal) {
    const index=proposal.step-1, next=steps[index], prior=text(proposal.previous);
    const norm=value=>text(value).replace(/\s+/g,' ').trim().toLowerCase();
    if (!Number.isInteger(proposal.step) || !norm(prior) || next?.action!=='assertText' ||
        !norm(next.value) || norm(prior).includes(norm(next.value))) return [];
    return pending.filter(row => {
      if (row.legacy || row.root!==normalizeRoot(root) || row.page!==page(url) ||
          row.finding!=='interaction' || row.action!=='assertText' || row.selector!==next.selector ||
          row.value!==prior || row.failedIndex!==index+1 || row.originalSteps?.length!==steps.length) return false;
      return row.originalSteps.every((original,i) => {
        const replacement=steps[i];
        return matches(canonical(original),canonical(i===index?{...replacement,value:prior}:replacement)) &&
          text(original.viewport)===text(replacement.viewport);
      });
    });
  }
  function update(existing,report,options,invalidate=false) {
    const pending = (existing || []).slice();
    const root = normalizeRoot(options.root || report?.root), location = page(options.url || report?.url);
    const submitted = options.steps ?? report?.scenarioSteps;
    const seq = options.seq ?? pending.reduce((n,r) => Math.max(n,r.seq || 0),0)+1;
    const runs = report?.runs || [];
    const complete = completeSurfaces(runs);
    const rawPassed = complete && report?.ok !== false && report?.passed === true && runs.every(r => r.passed === true);
    const replacementKeys = new Set(options.confirmedReplacements || []);
    const correctionKeys = new Set(rawPassed && Array.isArray(submitted) && runs.every(r =>
      evidenceComplete(r,applicable(submitted,r.viewport))) ? options.confirmedCorrections || [] : []);
    function add(row) {
      const id = key(row), index = pending.findIndex(other => key(other) === id);
      const old=pending[index];
      if (!invalidate && old?.reason==='step-failed' && row.reason==='step-failed' && old.auditId && row.auditId &&
          old.auditId!==row.auditId && row.failedIndex && old.failedIndex===row.failedIndex &&
          old.originalSteps?.length===row.originalSteps?.length && old.originalSteps?.every((s,i)=>{
            const next=row.originalSteps[i];
            return matches(canonical(s),canonical(next)) && text(s.viewport)===text(next.viewport);
          }) && !report.error && (!old.sourceVersion||!row.sourceVersion||old.sourceVersion===row.sourceVersion)) {
        row.previousFailure={auditId:old.auditId,sourceVersion:old.sourceVersion,
          sameSource:!!old.sourceVersion&&old.sourceVersion===row.sourceVersion,message:old.message,observation:old.observation};
      }
      if (index === -1) pending.push(row);
      else if ((pending[index].seq || 0) <= seq) pending[index] = row;
    }
    if (!runs.length && report?.passed === false) {
      add({root,page:location,viewport:'desktop',reduced:false,legacy:!Array.isArray(submitted),
        scenario:Array.isArray(submitted)?applicable(submitted,'desktop'):null,kind:'page',finding:'audit',seq});
    }
    for (const run of runs) {
      if (!['desktop','mobile'].includes(run?.viewport)) continue;
      const primary = run.findings?.find(f => f.kind === 'interaction') || run.findings?.[0];
      // Without the original request, an interrupted failed run may contain
      // only a prefix. A completed sibling in the same viewport can recover it.
      const sibling = runs.find(r => r.viewport === run.viewport && r.passed && stepsFromRun(r));
      const scenario = Array.isArray(submitted) ? applicable(submitted,run.viewport) :
        (sibling ? stepsFromRun(sibling) : run.passed ? stepsFromRun(run) : null);
      const surface = {root,page:location,viewport:run.viewport,reduced:!!run.reducedMotion};
      // A historical pass with missing arguments proves neither a new failure
      // nor a match against a previously failed scenario.
      if (!invalidate && run.passed && !Array.isArray(scenario)) continue;
      if (!invalidate && evidenceComplete(run,scenario)) {
        if (!complete) continue;
        for (let i=pending.length-1;i>=0;i--) {
          const old = pending[i];
          if (!sameSurface(old,surface) || (old.seq || 0) > seq) continue;
          const identical = Array.isArray(old.scenario) && old.scenario.length === scenario.length &&
            old.scenario.every((s,i) => matches(s,scenario[i]));
          if (identical || correctionKeys.has(key(old)) || (old.legacy && replacementKeys.has(key(old)))) pending.splice(i,1);
        }
      } else {
        const failed = (run.steps || []).find(s => s.passed === false);
        const index = failed?.index || Number(text(primary?.stage).replace('step ',''));
        const step = Array.isArray(submitted) ? submitted[index-1] : failed;
        const action = text(step?.action || primary?.action);
        add({...surface,scenario,seq,kind:action?'step':'page',action,
          selector:text(step?.selector || primary?.selector),value:text(step?.value),
          ...(['assertText','assertVisible'].includes(action) && Array.isArray(submitted) ? {failedIndex:index,originalSteps:submitted}:{}),
          ...(failed?.observation ? {observation:failed.observation}:{}),
          legacy:!Array.isArray(scenario),auditId:text(report.auditId),sourceVersion:text(report.sourceVersion),
          finding:text(primary?.kind) || (invalidate?'layout':'audit'),
          reason:invalidate?'source-changed':'step-failed',message:text(primary?.message)});
      }
    }
    return {pending,rawPassed,passed:rawPassed && !pending.some(row => row.root === root)};
  }
  const apply = (pending,report,options={}) => update(pending,report,options);
  function invalidate(report,pending,options={}) {
    return report?.passed && Array.isArray(report.runs) ? update(pending,report,options,true).pending : (pending||[]).slice();
  }
  function checkpointRequests(messages) {
    const requests = new Map();
    for (const m of messages || []) {
      const checkpoint = m.agentRun?.checkpoint;
      if (!checkpoint || !Array.isArray(checkpoint.messages)) continue;
      const calls = new Map();
      for (const entry of checkpoint.messages) {
        if (entry.role === 'assistant' && Array.isArray(entry.content)) {
          for (const c of entry.content) if (c.type==='toolCall' && c.name==='run_project_ui_audit') calls.set(c.id,c.arguments);
        }
      }
      function record(callId,content) {
        const args=calls.get(callId);
        if (!Array.isArray(args?.steps) || !Array.isArray(content)) return;
        try {
          const r=JSON.parse(content.find(c=>c.type==='text').text);
          if (r.auditId && r.root && r.url && page(r.url)===page(args.url))
            requests.set(JSON.stringify([normalizeRoot(r.root),r.auditId]),args.steps);
        } catch { /* Interrupted, compacted or unrelated tool output. */ }
      }
      for (const entry of checkpoint.messages) if (entry.role === 'toolResult') record(entry.toolCallId,entry.content);
      for (const receipt of checkpoint.receipts || []) record(receipt.id,receipt.result?.content);
    }
    return requests;
  }
  function fromMessages(messages,root) {
    const wanted=normalizeRoot(root),requests=checkpointRequests(messages);
    let pending=[];
    for (const message of messages||[]) {
      const report=message.uiAudit;
      if (normalizeRoot(report?.root || message.uiAuditHistoryRoot)!==wanted) continue;
      const snapshot=message.uiAuditHistory || report?.pendingCases;
      if (Array.isArray(snapshot)) {
        pending=snapshot.filter(row=>normalizeRoot(row.root)===wanted).map(row=>{
          if (!Array.isArray(row.scenario)) return {...row,legacy:true};
          if (row.originalSteps || row.action!=='assertText' || !row.auditId) return row;
          const original=requests.get(JSON.stringify([wanted,row.auditId])) ||
            (report?.auditId===row.auditId && page(report.url)===row.page ? report.scenarioSteps : null);
          if (!Array.isArray(original)) return row;
          const plan=applicable(original,row.viewport);
          if (plan.length!==row.scenario.length || !plan.every((s,i)=>matches(s,row.scenario[i]))) return row;
          const failed=original.map((s,i)=>(!s.viewport || s.viewport===row.viewport) && matches(canonical(s),row)?i+1:0).filter(Boolean);
          return failed.length===1 ? {...row,originalSteps:original,failedIndex:failed[0]} : row;
        });
      } else if(report) {
        pending=apply(pending,report,{root,steps:report.scenarioSteps ?? requests.get(JSON.stringify([wanted,report.auditId]))}).pending;
      }
    }
    return pending;
  }
  function reconcile(report,pending,root) {
    const wanted=normalizeRoot(root);
    const relevant=(pending || []).filter(row => row.root === wanted);
    return report && relevant.length && normalizeRoot(report.root)===wanted ?
      {...report,passed:false,pendingCases:relevant,error:report.error||summary(relevant)} : report;
  }
  globalThis.QyUiAuditHistory=Object.freeze({page,describe,summary,completeSurfaces,apply,invalidate,fromMessages,reconcile,
    replacements,correctionCases,key,normalizeRoot});
  if (typeof module==='object' && module.exports) module.exports=globalThis.QyUiAuditHistory;
})();
