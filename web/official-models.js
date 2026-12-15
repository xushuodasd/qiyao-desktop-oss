(() => {
  'use strict';

  const capabilities=Object.freeze({
    chat:'文字对话',reasoning:'深度推理',tools:'本机工具',web_search:'联网搜索',file_parse:'文件解析',
    image_understanding:'图片理解',video_understanding:'视频理解',transcription:'录音转写',
    image_generation:'图片生成',speech:'语音合成'
  });
  const units=Object.freeze({
    input_token:'输入 Token',output_token:'输出 Token',cached_input_token:'缓存输入 Token',token:'Token',
    input_tokens_1k:'1,000 输入 Token',output_tokens_1k:'1,000 输出 Token',cached_input_tokens_1k:'1,000 缓存输入 Token',
    input_1k_tokens:'1,000 输入 Token',output_1k_tokens:'1,000 输出 Token',cached_input_1k_tokens:'1,000 缓存输入 Token',
    minute:'分钟',second:'秒',page:'页',image:'张',character:'字符',characters_1k:'1,000 字符',call:'次',request:'次',token_1k:'1,000 Token'
  });
  const labels={
    insufficient_balance:'七曜点数不足。可以查看额度，或手动切换模型后重新发送。',
    budget_exceeded:'当前空间的调用预算已用完。',
    invite_required:'请先兑换邀请码，再使用官方模型。',
    pilot_required:'请先兑换邀请码，再使用官方模型。',
    pilot_access_required:'请先兑换邀请码，再使用官方模型。',
    pilot_expired:'当前通行证已到期。请兑换有效的邀请码。',
    invite_expired:'当前通行证已到期。请兑换有效的邀请码。',
    session_expired:'账号会话已过期。请重新登录七曜。',
    unauthenticated:'账号会话已过期。请重新登录七曜。',
    forbidden:'当前账号没有使用此模型的权限。',
    permission_denied:'当前账号没有使用此模型的权限。',
    official_model_unavailable:'所选官方模型当前不可用，请切换模型后再发送。',
    model_unavailable:'所选官方模型当前不可用，请切换模型后再发送。',
    capability_unavailable:'所选模型不支持本次请求，请切换到支持此能力的模型。',
    rate_limited:'官方模型请求过于频繁，请稍后重试。',
    official_rate_limited:'官方模型请求过于频繁，请稍后重试。',
    stream_interrupted:'官方模型连接已中断。可重新发送原提问。'
  };
  const formatPoints=new Intl.NumberFormat('zh-CN',{maximumFractionDigits:4});
  const formatPrice=new Intl.NumberFormat('zh-CN',{maximumFractionDigits:6});
  const number=value=>typeof value==='number'&&Number.isFinite(value)&&value>=0;
  const empty=()=>({session:null,checking:true,catalogState:'idle',balanceState:'idle',models:[],pilot:null});
  let current=empty(),key='',sessionRead,catalogRequest=0,balanceRequest=0;
  const call=(method,args)=>window.qy.call(method,args);
  const identity=session=>session?.endpoint&&session?.user?.id&&session?.user?.orgId?
    JSON.stringify([session.endpoint,session.user.orgId,session.user.id]):'';
  function publish(patch){
    current={...current,...patch};
    window.dispatchEvent(new Event('qy:official-models'));
  }
  function scope(session){
    const next=identity(session);
    if(next!==key){
      key=next;catalogRequest++;balanceRequest++;
      publish({...empty(),session,checking:false});
    }else if(current.checking||current.session?.offline!==session?.offline){
      publish({session,checking:false});
    }
    return key;
  }
  function readSession(){
    if(!sessionRead)sessionRead=call('cloud.session').catch(()=>null).then(scope).finally(()=>{sessionRead=null;});
    return sessionRead;
  }
  function parseModels(data){
    if(!Array.isArray(data?.models))throw Error('目录响应无效。');
    const seen=new Set();
    return data.models.filter(model=>{
      if(typeof model?.id!=='string'||!model.id||seen.has(model.id))return false;
      seen.add(model.id);return true;
    }).map(model=>({
      ...model,displayName:typeof model.displayName==='string'&&model.displayName.trim()?model.displayName:model.id,
      enabled:model.enabled===true,default:model.default===true,
      capabilities:Array.isArray(model.capabilities)?model.capabilities.filter(value=>Object.hasOwn(capabilities,value)):[],
      prices:Array.isArray(model.prices)?model.prices.filter(price=>typeof price?.unit==='string'&&number(price.pointsMicros)):[]
    }));
  }
  async function refresh({catalog=true,balance=true}={}){
    const expected=await readSession();
    if(!expected||current.session.offline)return current;
    const requests=[];
    if(catalog)requests.push(readCatalog(expected));
    if(balance)requests.push(readBalance(expected));
    await Promise.all(requests);return current;
  }
  async function readCatalog(expected){
    const turn=++catalogRequest,valid=()=>expected===key&&turn===catalogRequest;
    publish({catalogState:'loading'});
    try{
      const models=parseModels(await call('cloud.models'));
      if(valid())publish({models,catalogState:'ready'});
    }catch{
      if(valid())publish({models:[],catalogState:'error'});
    }
  }
  async function readBalance(expected){
    const turn=++balanceRequest,valid=()=>expected===key&&turn===balanceRequest;
    publish({balanceState:'loading'});
    try{
      const pilot=await call('cloud.pilot');
      if(pilot===null||pilot?.supported===false){
        if(valid())publish({pilot:null,balanceState:'unsupported'});
        return;
      }
      if(!pilot||typeof pilot!=='object')throw Error('点数响应无效。');
      if(valid())publish({pilot,balanceState:'ready'});
    }catch{
      if(valid())publish({pilot:null,balanceState:'error'});
    }
  }
  function points(pilot=current.pilot){
    const value=pilot?.wallet?.availablePoints;
    return number(value)?value:null;
  }
  function pilotEligibility(pilot=current.pilot){
    const value=pilot?.eligibility?.status||pilot?.pass?.status||
      pilot?.eligibilityStatus||pilot?.passStatus||pilot?.status;
    if(['expired','pilot_expired'].includes(value)||pilot?.pass?.expired===true)return 'expired';
    if(['invite_required','pilot_required','unredeemed','uninvited','invited','required','inactive','missing'].includes(value)||
      pilot?.eligible===false)return 'redeem';
    return '';
  }
  const choices=()=>current.session?.offline?[]:current.models.filter(model=>model.enabled);
  const defaultModel=()=>choices().find(model=>model.default&&model.capabilities.includes('chat'));
  function errorDetails(error){
    const code=typeof error?.code==='string'?error.code.toLowerCase():'';
    const tracked=typeof error?.traceId==='string'&&/^[a-z0-9._:-]{1,128}$/i.test(error.traceId)?error.traceId:'';
    let category=code;
    if(!Object.hasOwn(labels,category)){
      category=({401:'session_expired',402:'insufficient_balance',403:'forbidden',429:'rate_limited'})[error?.status]||category;
    }
    return {code:category,traceId:tracked,message:labels[category]||error?.message||'官方模型请求失败。'};
  }
  function priceLabel(price){
    const capability=Object.hasOwn(capabilities,price.capability)?capabilities[price.capability]+' · ':'';
    return capability+'每 '+(units[price.unit]||price.unit)+' '+formatPrice.format(price.pointsMicros/1000000)+' 点';
  }
  function safeLink(value){
    try{
      const url=new URL(value);
      return ['https:','http:'].includes(url.protocol)&&!url.username&&!url.password?url.href:'';
    }catch{return '';}
  }
  function metadata(value){
    const sources=Array.isArray(value?.sources)?value.sources.slice(0,16).flatMap(source=>{
      const url=typeof source?.url==='string'&&safeLink(source.url);
      return url?[{url,title:typeof source.title==='string'?source.title.slice(0,240):url}]:[];
    }):[];
    const settlement=value?.settlement,usage={...settlement?.usageUnits,...value?.usageUnits,...value?.usage};
    const charged=[settlement?.chargedPoints,settlement?.settledPoints,settlement?.points,usage.chargedPoints].find(number);
    const micros=[settlement?.chargedPointsMicros,settlement?.pointsMicros,value?.pointsMicros].find(number);
    const count=(names,thousands)=>{
      const direct=names.map(name=>usage[name]).find(number);
      return direct??(number(usage[thousands])?usage[thousands]*1000:undefined);
    };
    const input=count(['prompt_tokens','input_tokens','inputTokens'],'input_tokens_1k');
    const output=count(['completion_tokens','output_tokens','outputTokens'],'output_tokens_1k');
    const values=[
      [input,'输入 Token'],[output,'输出 Token'],
      [input===undefined&&output===undefined?count(['total_tokens','totalTokens','token'],'token_1k'):undefined,'Token'],
      [count(['minute','minutes']),'分钟'],[count(['second','seconds']),'秒'],[count(['page','pages']),'页'],
      [count(['image','images']),'张'],[count(['character','characters'],'characters_1k'),'字符'],
      [count(['call']),'次']
    ].filter(([value])=>number(value)).map(([value,label])=>formatPoints.format(value)+' '+label);
    const paid=charged??(micros===undefined?null:micros/1000000);
    if(paid!==null)values.unshift('消耗 '+formatPoints.format(paid)+' 七曜点数');
    return {sources,usage:values.join(' · ')};
  }
  function settlementChanged(){
    window.dispatchEvent(new Event('qy:official-settlement'));
    void refresh({catalog:false});
  }
  window.QyOfficialModels=Object.freeze({capabilities,refresh,scope,identity,choices,defaultModel,points,pilotEligibility,
    errorDetails,priceLabel,formatPoints:value=>formatPoints.format(value),safeLink,metadata,settlementChanged,
    state:()=>current,billing:()=>call('cloud.openBilling'),redeem:()=>call('cloud.openPilot',{target:'redeem'}),
    credits:()=>call('cloud.openPilot',{target:'credits'})});
})();
