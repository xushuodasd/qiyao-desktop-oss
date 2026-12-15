const assert=require('node:assert/strict');
const fs=require('node:fs');
const os=require('node:os');
const path=require('node:path');
const {spawnSync}=require('node:child_process');

const tmp=fs.mkdtempSync(path.join(os.tmpdir(),'qiyao-openspec-test-'));
const root=fs.realpathSync(tmp);
const worker=process.env.QIYAO_TEST_APP_PATH?
  path.join(path.dirname(process.env.QIYAO_TEST_APP_PATH),'automation','openspec','worker.cjs'):
  path.join(__dirname,'../tools/openspec/worker.cjs');
const change='add-example';
const file=(name,text)=>{
  const target=path.join(root,name);
  fs.mkdirSync(path.dirname(target),{recursive:true});
  fs.writeFileSync(target,text,'utf8');
};
const run=(operation,which=change,expectedFingerprint)=>{
  const result=spawnSync(process.execPath,[worker],{input:JSON.stringify({operation,root,change:which,expectedFingerprint})+'\n',encoding:'utf8',timeout:30000});
  assert.equal(result.status,0,result.stderr);
  return JSON.parse(result.stdout);
};
try{
  file('openspec/changes/'+change+'/proposal.md','## Why\n\nCapture a reproducible example.\n\n## What Changes\n\n- Add example behavior.\n\n## Capabilities\n\n### New Capabilities\n\n- `example`: Demonstration.\n\n### Modified Capabilities\n\nNone.\n\n## Impact\n\nOne fixture.\n');
  file('openspec/changes/'+change+'/tasks.md','## 1. Example\n\n- [ ] 1.1 Verify example\n');
  const delta='openspec/changes/'+change+'/specs/example/spec.md';
  file(delta,'## ADDED Requirements\n\n### Requirement: Example status\n\nThe fixture SHALL provide a status.\n\n#### Scenario: Read example status\n\n- **WHEN** the fixture is opened\n- **THEN** a status is shown\n');
  const pending=run('validate').result;
  assert.equal(pending?.valid,true);
  assert.equal(run('validate','../outside').ok,false);
  assert.equal(run('archive',change,pending.fingerprint).ok,false);
  assert(fs.existsSync(path.join(root,delta)));
  file('openspec/changes/'+change+'/tasks.md','## 1. Example\n\n- [x] 1.1 Verify example\n');
  assert.equal(run('archive',change,pending.fingerprint).ok,false);
  const confirmed=run('validate').result;
  const archived=run('archive',change,confirmed.fingerprint);
  assert.equal(archived.result?.archived,true,JSON.stringify(archived));
  assert(!fs.existsSync(path.join(root,delta)));
  assert.match(fs.readFileSync(path.join(root,'openspec/specs/example/spec.md'),'utf8'),/Example status/);
  assert.equal(run('archive').ok,false);
  console.log('PASS: pinned OpenSpec validation and guarded archival');
}finally{
  if(root===path.join(fs.realpathSync(os.tmpdir()),path.basename(tmp))&&path.basename(root).startsWith('qiyao-openspec-test-'))
    fs.rmSync(root,{recursive:true,force:true});
}
