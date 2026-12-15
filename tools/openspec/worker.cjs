'use strict';

const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const readline = require('node:readline');
const {spawnSync} = require('node:child_process');
const {pathToFileURL} = require('node:url');
const {createHash} = require('node:crypto');
const {parse} = require('yaml');

const cli = path.join(__dirname,'node_modules','@fission-ai','openspec','bin','openspec.js');
const taskProgress = pathToFileURL(path.join(path.dirname(cli),'../dist/utils/task-progress.js')).href;
const changeName = /^[a-z0-9][a-z0-9-]{0,79}$/;

function projectTree(root) {
  const specs = path.join(root,'openspec');
  if (!fs.existsSync(specs)) throw Error('此项目没有 openspec 目录。');
  const queue = [specs];
  let count = 0, bytes = 0;
  const hash=createHash('sha256');
  while (queue.length) {
    const file = queue.pop();
    const info = fs.lstatSync(file);
    if (++count > 2400 || (bytes += info.isFile()?info.size:0) > 24e6) throw Error('OpenSpec 目录超过检查范围。');
    if (info.isFile()&&info.size>2*1024*1024) throw Error('单个规格文件超过可审查范围。');
    if (info.isSymbolicLink() || (!info.isFile()&&!info.isDirectory()) ||
        path.relative(root,fs.realpathSync(file)).startsWith('..')) throw Error('OpenSpec 目录包含链接或超出项目范围的路径。');
    if (info.isDirectory()) queue.push(...fs.readdirSync(file).sort().map(name=>path.join(file,name)));
    else hash.update(JSON.stringify(path.relative(specs,file))).update(createHash('sha256').update(fs.readFileSync(file)).digest());
  }
  const config = path.join(specs,'config.yaml');
  if (fs.existsSync(config) && parse(fs.readFileSync(config,'utf8'))?.store)
    throw Error('请选择包含实际规格文件的项目目录。');
  return {specs,fingerprint:hash.digest('hex')};
}

function runCli(root,home,args) {
  const env = Object.fromEntries(Object.entries(process.env).filter(([key])=>!/^OPENSPEC_|^NODE_OPTIONS$|^NODE_PATH$/i.test(key)));
  Object.assign(env,{OPENSPEC_TELEMETRY:'0',OPENSPEC_NO_UPDATE_CHECK:'1',XDG_CONFIG_HOME:home,XDG_DATA_HOME:home,NO_COLOR:'1'});
  const child = spawnSync(process.execPath,[cli,...args],{cwd:root,env,encoding:'utf8',windowsHide:true,timeout:9500,maxBuffer:750000});
  if (child.error) throw Error('OpenSpec 未完成检查。');
  let data;
  try {data=JSON.parse(child.stdout);}
  catch {throw Error('OpenSpec 未返回可核实的结果。');}
  if (!data.root?.path || path.relative(root, data.root.path)) throw Error('无法确认 OpenSpec 选中的项目目录。');
  return {data,code:child.status};
}

function validate(root,home,change) {
  const {data,code}=runCli(root,home,['validate',change,'--type','change','--strict','--json','--no-interactive']);
  const item=data.items?.length===1?data.items[0]:null;
  if (item?.id!==change||item.type!=='change') throw Error('OpenSpec 找不到此变更，或返回的变更编号不一致。');
  const issues=(item.issues||[]).slice(0,30).map(({level,path,message})=>({level,path,message:String(message).slice(0,1000)}));
  return {version:'2.0.0',change,valid:code===0&&item.valid===true,issues};
}

async function execute({operation,root,change,expectedFingerprint}) {
  if (!changeName.test(change||'') || !['validate','archive'].includes(operation)) throw Error('OpenSpec 变更编号或操作无效。');
  root=fs.realpathSync(root);
  const {specs,fingerprint}=projectTree(root);
  const home=fs.mkdtempSync(path.join(os.tmpdir(),'qiyao-spec-'));
  try {
    const report={...validate(root,home,change),fingerprint};
    if (operation==='validate') return report;
    if (!report.valid) throw Error('OpenSpec 校验未通过，请修正后再归档。');
    const metadata=path.join(specs,'changes',change,'.openspec.yaml');
    if(fs.existsSync(metadata)&&parse(fs.readFileSync(metadata,'utf8'))?.retire_capabilities)
      throw Error('这项变更会移除正式能力规格，请单独审查并处理。');
    const {getTaskProgressDetailForChange}=await import(taskProgress);
    const tasks=await getTaskProgressDetailForChange(path.join(specs,'changes'),change,root);
    if (!tasks.total||tasks.unreadable.length||tasks.completed!==tasks.total)
      throw Error('请核对任务清单，确认实现与验收都已完成。');
    if (expectedFingerprint!==fingerprint || projectTree(root).fingerprint!==fingerprint)
      throw Error('规格在校验后发生变化，请重新核对并校验。');
    const {data,code}=runCli(root,home,['archive',change,'--yes','--json']);
    if(code!==0||!data.archive)throw Error('OpenSpec 未确认归档完成，请先检查项目变更再重试。');
    return {...report,archived:true};
  } finally {
    const expected=path.join(fs.realpathSync(os.tmpdir()),path.basename(home));
    if (fs.realpathSync(home)===expected&&path.basename(home).startsWith('qiyao-spec-')) fs.rmSync(home,{recursive:true,force:true});
  }
}

readline.createInterface({input:process.stdin}).once('line',async line=>{
  try {process.stdout.write(JSON.stringify({ok:true,result:await execute(JSON.parse(line))})+'\n');}
  catch(error){process.stdout.write(JSON.stringify({ok:false,error:error.code?'无法读取项目规格或任务清单。':error.message})+'\n');}
});
