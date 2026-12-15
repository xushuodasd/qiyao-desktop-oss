const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const root=path.join(__dirname,'../web');
global.window=global;
for(const file of ['extensions/curated/catalog.js','extensions/curated/guide-lock.js','content-plugins.js','market-adapters.js']){
  vm.runInThisContext(fs.readFileSync(path.join(root,file),'utf8'),{filename:file});
}
async function check(){
  const id='prioritization-frameworks', installedId='content-'+id;
  const state={installedExtensions:['find-skills'],enabledExtensions:['find-skills']};
  const context={userQuery:'帮我找给需求排序的技能'};
  let reply=id,tamper=false;
  global.qy={call:async(method,args)=>{
    if(method==='ai.chat')return {text:JSON.stringify({id:reply})};
    assert.equal(method,'skill.contentGuide');
    return fs.readFileSync(path.join(root,'extensions/curated/guides',args.id+'.md'),'utf8')+(tamper?'changed':'');
  }};
  for(const key of Object.keys(QyGuideLock))await QyAdapters.verifiedGuide(key);
  const install=()=>QyAdapters.find(context,state,async patch=>Object.assign(state,patch));
  reply='../foreign';
  await install();
  assert.deepEqual(state.installedExtensions,['find-skills']);
  reply=id; tamper=true;
  await assert.rejects(install,/内容与发布版本不一致/);
  assert(!state.installedExtensions.includes(installedId));
  tamper=false; await install(); await install();
  assert.deepEqual(state.enabledExtensions,['find-skills',installedId]);
  state.enabledExtensions.pop(); await install(); assert(!state.enabledExtensions.includes(installedId));
  await assert.rejects(()=>QyAdapters.find({},state,()=>{}),/请在对话里/);
  await assert.rejects(()=>QyAdapters.find({...context,stopped:()=>true},state,()=>{}),/已停止/);
  const samples={
    github:{repositories:[{full_name:'example/notes',html_url:'https://github.com/example/notes'}]},
    notion:{results:[{properties:{Name:{type:'title',title:[{plain_text:'项目计划'}]}}}]},
    gmail:{threads:[{threadId:'a',snippet:'会议时间'}]},
    feishu:{results:[{title_highlighted:'<h>预算</h>',result_meta:{url:'https://example.org/doc'}}]},
    hackernews:{id:8863,title:'My YC app',by:'dhouston'}
  };
  assert(QyAdapters.format('feishu',samples.feishu).includes('预算'));
  for(const [svc,data] of Object.entries(samples))assert(QyAdapters.format(svc,data).length>5);
  for(const id of [...Object.keys(QyAdapters.definitions),...QyContentCatalog.items.map(i=>i.id)]){
    assert.equal(fs.readFileSync(path.join(root,'extensions/art',id+'.webp')).toString('ascii',8,12),'WEBP');
  }
  console.log('PASS: skill integrity, scoped installation, disabled skills, connector results and packaged art');
}
check().catch(err=>{console.error(err);process.exitCode=1;});
