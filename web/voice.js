(() => {
  'use strict';

  const AudioCtx=window.AudioContext||window.webkitAudioContext;
  const maximumSeconds=60, minimumSeconds=0.5, textLimit=4000, targetRate=16000;

  function speechSupported(){return !!window.speechSynthesis}

  function supported(){
    return !!(navigator.mediaDevices&&typeof navigator.mediaDevices.getUserMedia==='function'&&AudioCtx);
  }

  function voices(){
    return speechSupported()?Array.from(window.speechSynthesis.getVoices()):[];
  }

  function emit(){window.dispatchEvent(new CustomEvent('qy:voice-state'));}

  function clean(value){
    let text=String(value==null?'':value);
    text=text.replace(/```[\s\S]*?```/g,' ').replace(/`([^`]*)`/g,'$1');
    text=text.replace(/!\[[^\]]*\]\([^)]*\)/g,' ').replace(/\[([^\]]*)\]\([^)]*\)/g,'$1');
    text=text.replace(/^\s{0,3}(?:#{1,6}|>|[-*+]|\d+[.)])\s+/gm,'');
    text=text.replace(/[*_~]+/g,'').replace(/\|/g,' ');
    return Array.from(text.replace(/\s+/g,' ').trim()).slice(0,textLimit).join('');
  }

  let activeUtterance=null, speakingFlag=false;

  function speaking(){return !!(window.speechSynthesis&&window.speechSynthesis.speaking)||speakingFlag}

  function stop(){
    speakingFlag=false;activeUtterance=null;
    if(speechSupported()){try{window.speechSynthesis.cancel();}catch(e){}}
    emit();
  }

  function speak(text){
    if(!speechSupported())return false;
    const content=clean(text);
    if(!content)return false;
    const prefs=(window.QyApp&&window.QyApp.preferences&&window.QyApp.preferences())||{};
    try{window.speechSynthesis.cancel();}catch(e){}
    const utterance=new SpeechSynthesisUtterance(content);
    const list=voices();
    const voice=typeof prefs.voiceName==='string'&&prefs.voiceName?list.find(item=>item.name===prefs.voiceName):null;
    if(voice)utterance.voice=voice;
    const rate=Number(prefs.voiceRate);
    utterance.rate=rate>0?rate:1;
    utterance.lang=voice&&voice.lang?voice.lang:'zh-CN';
    utterance.onstart=()=>{speakingFlag=true;emit();};
    utterance.onend=()=>{speakingFlag=false;activeUtterance=null;emit();};
    utterance.onerror=()=>{speakingFlag=false;activeUtterance=null;emit();};
    activeUtterance=utterance;speakingFlag=true;
    try{window.speechSynthesis.speak(utterance);}
    catch(e){speakingFlag=false;activeUtterance=null;emit();return false;}
    emit();
    return true;
  }

  let session=null,starting=false;

  function recording(){return !!session}

  async function release(current){
    if(!current||current.released)return;
    current.released=true;
    try{clearTimeout(current.timer);}catch(e){}
    try{if(current.processor){current.processor.onaudioprocess=null;current.processor.disconnect();}}catch(e){}
    try{if(current.source)current.source.disconnect();}catch(e){}
    try{if(current.gain)current.gain.disconnect();}catch(e){}
    try{if(current.stream)current.stream.getTracks().forEach(track=>track.stop());}catch(e){}
    try{if(current.context&&current.context.state!=='closed')await current.context.close();}catch(e){}
  }

  function haltCapture(current){
    if(!current||current.halted)return;
    current.halted=true;
    try{clearTimeout(current.timer);}catch(e){}
    try{if(current.processor){current.processor.onaudioprocess=null;current.processor.disconnect();}}catch(e){}
    try{if(current.source)current.source.disconnect();}catch(e){}
    try{if(current.gain)current.gain.disconnect();}catch(e){}
    try{if(current.stream)current.stream.getTracks().forEach(track=>track.stop());}catch(e){}
    if(current.context&&current.context.state!=='closed')current.context.close().catch(()=>{});
    emit();
  }

  async function startRecording(){
    if(!supported())throw Error('当前环境不支持录音。');
    if(session||starting)return;
    starting=true;
    let stream=null,context=null,source=null,processor=null,gain=null;
    try{
      stream=await navigator.mediaDevices.getUserMedia({audio:{channelCount:1,echoCancellation:true,noiseSuppression:true}});
      context=new AudioCtx();
      if(context.state==='suspended')await context.resume();
      source=context.createMediaStreamSource(stream);
      processor=context.createScriptProcessor(4096,1,1);
      const samples=[];let length=0;
      processor.onaudioprocess=event=>{
        const data=event.inputBuffer.getChannelData(0);
        samples.push(new Float32Array(data));
        length+=data.length;
      };
      source.connect(processor);
      gain=context.createGain();
      gain.gain.value=0;
      processor.connect(gain);gain.connect(context.destination);
      const current={stream,context,source,processor,gain,samples,length,sampleRate:context.sampleRate,
        released:false,halted:false,timer:0};
      current.timer=setTimeout(()=>haltCapture(current),maximumSeconds*1000);
      session=current;
      emit();
    }catch(error){
      try{if(processor){processor.onaudioprocess=null;processor.disconnect();}}catch(e){}
      try{if(source)source.disconnect();}catch(e){}
      try{if(gain)gain.disconnect();}catch(e){}
      try{if(stream)stream.getTracks().forEach(track=>track.stop());}catch(e){}
      try{if(context&&context.state!=='closed')await context.close();}catch(e){}
      const name=error&&error.name;
      if(name==='NotAllowedError'||name==='SecurityError')throw Error('麦克风权限被拒绝，请在系统设置中允许七曜使用麦克风。');
      if(name==='NotFoundError')throw Error('未找到可用的麦克风。');
      throw Error(error&&error.message?error.message:'无法启动录音。');
    }finally{starting=false;}
  }

  function merge(samples){
    let length=0;for(const item of samples)length+=item.length;
    const out=new Float32Array(length);let offset=0;
    for(const item of samples){out.set(item,offset);offset+=item.length;}
    return out;
  }

  function downsample(samples,inRate,outRate){
    if(!(inRate>0)||outRate>=inRate)return samples;
    const ratio=inRate/outRate,length=Math.max(1,Math.round(samples.length/ratio)),out=new Float32Array(length);
    for(let i=0;i<length;i++){
      const start=Math.floor(i*ratio),end=Math.min(samples.length,Math.floor((i+1)*ratio));
      let sum=0,count=0;
      for(let j=start;j<end;j++){sum+=samples[j];count++;}
      out[i]=count?sum/count:(samples[Math.min(samples.length-1,start)]||0);
    }
    return out;
  }

  function writeText(view,offset,text){
    for(let i=0;i<text.length;i++)view.setUint8(offset+i,text.charCodeAt(i));
  }

  function encodeWav(samples,sampleRate,outRate){
    const rate=Number(outRate)||Number(sampleRate)||targetRate;
    const count=samples.length,dataSize=count*2,buffer=new ArrayBuffer(44+dataSize),view=new DataView(buffer);
    writeText(view,0,'RIFF');view.setUint32(4,36+dataSize,true);writeText(view,8,'WAVE');
    writeText(view,12,'fmt ');view.setUint32(16,16,true);view.setUint16(20,1,true);view.setUint16(22,1,true);
    view.setUint32(24,rate,true);view.setUint32(28,rate*2,true);view.setUint16(32,2,true);view.setUint16(34,16,true);
    writeText(view,36,'data');view.setUint32(40,dataSize,true);
    let offset=44;
    for(let i=0;i<count;i++){
      const value=Math.max(-1,Math.min(1,Number(samples[i])||0));
      view.setInt16(offset,value<0?value*0x8000:value*0x7fff,true);
      offset+=2;
    }
    return new Uint8Array(buffer);
  }

  function base64(bytes){
    let out='';const chunk=0x8000;
    for(let i=0;i<bytes.length;i+=chunk)out+=String.fromCharCode.apply(null,bytes.subarray(i,i+chunk));
    return btoa(out);
  }

  async function stopRecording(){
    const current=session;
    if(!current)throw Error('当前没有录音。');
    haltCapture(current);
    session=null;
    await release(current);
    const seconds=current.sampleRate>0?current.length/current.sampleRate:0;
    if(seconds<minimumSeconds)throw Error('录音太短，请重试。');
    const pcm=downsample(merge(current.samples),current.sampleRate,targetRate);
    const bytes=encodeWav(pcm,targetRate,targetRate);
    emit();
    return {name:'voice.wav',mediaType:'audio/wav',data:base64(bytes)};
  }

  async function cancelRecording(){
    const current=session;
    session=null;
    if(!current)return;
    haltCapture(current);
    await release(current);
  }

  window.QyVoice=Object.freeze({speechSupported,supported,voices,speak,speaking,stop,startRecording,stopRecording,
    cancelRecording,recording,encodeWav});
})();
