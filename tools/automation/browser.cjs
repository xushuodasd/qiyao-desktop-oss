'use strict';

const {chromium}=require('playwright-core');
const {lookup}=require('node:dns/promises');
const {existsSync}=require('node:fs');
const http=require('node:http');
const net=require('node:net');
const path=require('node:path');
const readline=require('node:readline');
const {randomUUID}=require('node:crypto');
const {readArticle}=require('./article-reader.cjs');

const blocked=new net.BlockList();
for(const [address,bits] of [['0.0.0.0',8],['10.0.0.0',8],['100.64.0.0',10],['127.0.0.0',8],['169.254.0.0',16],['172.16.0.0',12],['192.0.0.0',24],['192.0.2.0',24],['192.88.99.0',24],['192.168.0.0',16],['198.18.0.0',15],['198.51.100.0',24],['203.0.113.0',24],['224.0.0.0',3]]){
  blocked.addSubnet(address,bits);
}

let browser,context,page,authority,source='',proxy,proxyPort,controlRegistry;
const sockets=new Set(),controls=new Map();

// Chromium can connect only through this proxy. We resolve and dial a public IP
// ourselves, so redirects and later DNS changes cannot escape the approved host.
function startProxy(){
  proxy=http.createServer((_,reply)=>{reply.writeHead(403);reply.end();});
  proxy.on('connect',async (request,client,head)=>{
    client.on('error',()=>client.destroy());
    const authorized=authority;
    if(!authorized||request.url.toLowerCase()!==authorized.hostname+':443')return client.destroy();
    sockets.add(client);client.on('close',()=>sockets.delete(client));
    let upstream;
    try{
      const addresses=await lookup(authorized.hostname,{family:4,all:true});
      if(authority!==authorized||!addresses.length||addresses.some(x=>blocked.check(x.address)))return client.destroy();
      if(client.destroyed)return;
      upstream=net.connect({host:addresses[0].address,port:443});
      client.on('close',()=>upstream.destroy());
      upstream.on('error',()=>client.destroy());
      upstream.on('close',()=>client.destroy());
      upstream.once('connect',()=>{
        if(client.destroyed||authority!==authorized)return upstream.destroy();
        client.write('HTTP/1.1 200 Connection Established\r\n\r\n');
        if(head.length)upstream.write(head);
        client.pipe(upstream).pipe(client);
      });
    }catch{client.destroy();upstream?.destroy();}
  });
  return new Promise((resolve,reject)=>{
    proxy.once('error',reject);
    proxy.listen(0,'127.0.0.1',()=>resolve(proxy.address().port));
  });
}

function installedBrowser(){
  for(const root of [process.env.ProgramFiles,process.env['ProgramFiles(x86)'],process.env.LOCALAPPDATA].filter(Boolean)){
    for(const name of ['Microsoft/Edge/Application/msedge.exe','Google/Chrome/Application/chrome.exe']){
      const filename=path.join(root,name);
      if(existsSync(filename))return filename;
    }
  }
  throw Error('请先安装 Microsoft Edge 或 Google Chrome。');
}

async function openPage(url,html,label){
  if(context&&browser?.isConnected())await context.close();
  controls.clear();
  controlRegistry='qiyao_'+randomUUID();
  for(const socket of sockets)socket.destroy();
  authority=url?new URL(url):null;
  source=label||'';
  if(!browser?.isConnected()){
    proxyPort||=await startProxy();
    browser=await chromium.launch({executablePath:installedBrowser(),headless:true,chromiumSandbox:true,
      proxy:{server:`http://127.0.0.1:${proxyPort}`,bypass:'<-loopback>'},
      args:['--disable-quic','--force-webrtc-ip-handling-policy=disable_non_proxied_udp','--disable-notifications']});
  }
  context=await browser.newContext({acceptDownloads:false,serviceWorkers:'block',javaScriptEnabled:!!url,offline:!url});
  await context.route('**/*',route=>{
    const request=route.request(),requested=new URL(request.url());
    const read=request.method()==='GET'||request.method()==='HEAD';
    return authority&&requested.origin===authority.origin&&read?route.continue():route.abort();
  });
  await context.routeWebSocket('**/*',socket=>socket.close());
  page=await context.newPage();
  page.setDefaultTimeout(5000);
  context.on('page',other=>{if(other!==page)other.close().catch(()=>{});});
  if(url){
    await page.goto(url,{waitUntil:'domcontentloaded',timeout:12000});
    if(new URL(page.url()).origin!==authority.origin)throw Error('导航超出授权站点。');
  }else await page.setContent(html,{waitUntil:'domcontentloaded',timeout:7000});
  return snapshot();
}

function pageOpen(){
  if(!page||page.isClosed())throw Error('网页会话已结束，请重新打开。');
}

function info(element){
  const clean=value=>String(value||'').replace(/\s+/g,' ').trim().slice(0,180);
  const tag=element.tagName.toLowerCase();
  if((tag==='button'||tag==='input')&&element.form&&['submit','image'].includes(element.type))return null;
  const field=tag==='textarea'||(tag==='input'&&['text','search','email','url','tel','number'].includes(element.type));
  const kind=field?'field':(tag==='a'?'link':'button');
  const name=clean(element.getAttribute('aria-label')||element.labels?.[0]?.textContent||element.innerText||element.getAttribute('title')||element.getAttribute('placeholder')||(!field&&element.value));
  if(field&&(/\b(password|passcode|one-time-code|secret|api[-_ ]?key|token|cvv)\b|密码|验证码|密钥|令牌/i.test(name)||/password|one-time-code|cc-/i.test(element.autocomplete||'')))return null;
  const link=kind==='link'?element.href:'';
  if(link&&(!link.startsWith('https:')||link.length>1200||element.hasAttribute('download')))return null;
  return {kind,name,link};
}

async function snapshot(){
  pageOpen();
  for(const item of controls.values())await item.handle.dispose();
  controls.clear();
  const url=page.url(), readOnly=!authority, visibleControls=[];
  const group=await page.evaluateHandle(({key,readOnly})=>{
    const registry=readOnly?null:(globalThis[key]??={ids:new WeakMap(),next:0,documentId:Math.random().toString(36).slice(2)});
    return Array.from(document.querySelectorAll('a[href],button,input:not([type=password]):not([type=file]):not([type=hidden]),textarea,[role=button]'))
      .filter(item=>!item.disabled&&item.getClientRects().length&&getComputedStyle(item).visibility==='visible').slice(0,45).map(item=>{
        if(readOnly)return {item};
        if(!registry.ids.has(item))registry.ids.set(item,registry.documentId+'-'+ ++registry.next);
        return {id:registry.ids.get(item),item};
      });
  },{key:controlRegistry,readOnly});
  try{
    for(const handle of (await group.getProperties()).values()){
      const id=readOnly?null:await handle.evaluate(value=>value.id);
      const element=(await handle.getProperty('item')).asElement();
      await handle.dispose();
      const target=await element.evaluate(info);
      if(!target?.name){await element.dispose();continue;}
      if(readOnly){
        visibleControls.push({kind:target.kind,name:target.name});
        await element.dispose();
      }else controls.set(id,{handle:element,target,url});
    }
  }finally{await group.dispose();}
  const material=await page.evaluate(()=>({title:document.title.slice(0,250),text:(document.querySelector('main')||document.body)?.innerText.slice(0,9500)||''}));
  if(readOnly)return {readOnly,...material,extraction:'snapshot',url,source,controls:[],visibleControls};
  const article=new URL(url).origin===authority.origin?await readArticle(browser,page):null;
  const content=article&&page.url()===url?{...article,title:article.title||material.title,extraction:'article'}:{...material,extraction:'snapshot'};
  return {...content,url,source,controls:[...controls].map(([id,{target}])=>({id,...target}))};
}

async function inspect(id,action){
  pageOpen();
  if(!authority)throw Error('文件预览只读。');
  const item=controls.get(id);
  if(!item||item.url!==page.url()||!await item.handle.isVisible())throw Error('控件已变化，请重新读取页面。');
  const current=await item.handle.evaluate(info);
  if(JSON.stringify(current)!==JSON.stringify(item.target))throw Error('控件已变化，请重新读取页面。');
  if(action==='fill'&&current.kind!=='field'||action==='click'&&current.kind==='field')throw Error('该控件不支持这个操作。');
  if(current.link&&new URL(current.link).origin!==authority.origin)throw Error('链接指向其他站点，请使用打开网址并单独授权。');
  return {...current,url:item.url};
}

async function dispatch(request){
  switch(request.operation){
    case 'open':{
      const url=new URL(request.url);
      if(url.protocol!=='https:'||url.port||url.username||url.password||net.isIP(url.hostname)||!url.hostname.includes('.'))throw Error('仅可打开公开 HTTPS 站点。');
      return openPage(url.href);
    }
    case 'preview':return openPage(null,request.html,request.source);
    case 'snapshot':return snapshot();
    case 'inspect':return inspect(request.id,request.action);
    case 'perform':{
      const target=await inspect(request.id,request.action);
      if(JSON.stringify(target)!==JSON.stringify(request.target))throw Error('确认后页面状态发生变化，请重新读取。');
      const {handle}=controls.get(request.id);
      if(request.action==='click')await handle.click({timeout:5000});
      else await handle.fill(request.value,{timeout:5000});
      return {done:true,url:page.url(),name:target.name};
    }
    default:throw Error('未知浏览器操作。');
  }
}

async function main(){
  const input=readline.createInterface({input:process.stdin,crlfDelay:Infinity});
  for await(const line of input){
    try{console.log(JSON.stringify({ok:true,result:await dispatch(JSON.parse(line))}));}
    catch(error){console.log(JSON.stringify({ok:false,error:String(error.message).slice(0,1200)}));}
  }
}
main().finally(async()=>{
  for(const socket of sockets)socket.destroy();
  proxy?.close();
  await browser?.close();
});
