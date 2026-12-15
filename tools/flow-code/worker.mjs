import {newQuickJSWASMModuleFromVariant} from 'quickjs-emscripten-core';
import variant from '@jitl/quickjs-singlefile-browser-release-sync';

function pythonProgram(data){
  // Skulpt itself runs inside QuickJS, including its Python-to-JS compiler and FFI.
  return 'var self=globalThis;\n'+data.python+'\n;'+
    'Sk.configure({__future__:Sk.python3,output:function(){},read:function(p){'+
    'if(!Object.prototype.hasOwnProperty.call(Sk.builtinFiles.files,p))throw Error("没有安装该 Python 模块："+p);return Sk.builtinFiles.files[p];}});'+
    'try{var pyModule=Sk.importMainWithBody("workflow",false,'+JSON.stringify(data.code)+',false);'+
    'var fn=pyModule.$d.main;if(!fn)throw Error("需要定义 main(inputs)");'+
    'JSON.stringify(Sk.ffi.remapToJs(Sk.misceval.callsimArray(fn,[Sk.ffi.remapToPy(JSON.parse('+JSON.stringify(data.inputs)+'))])));'+
    '}catch(error){throw Error(String(error));}';
}
// The guest receives JSON values only. No host calls or module loader are exposed.
self.onmessage=async({data})=>{
  try{
    const module=await newQuickJSWASMModuleFromVariant(variant);
    const runtime=module.newRuntime();
    try{
      runtime.setMemoryLimit((data.python?40:12)*1024*1024);
      runtime.setMaxStackSize(256*1024);
      const deadline=Date.now()+data.timeout;
      runtime.setInterruptHandler(()=>Date.now()>deadline);
      const vm=runtime.newContext();
      try{
        const program=data.python?pythonProgram(data):data.templating?
          'var self=globalThis;\n'+data.templating+'\n;JSON.stringify(new nunjucks.Environment([],{autoescape:false,throwOnUndefined:true}).renderString('+JSON.stringify(data.code)+',JSON.parse('+JSON.stringify(data.inputs)+')));':
          '(function(){"use strict";\n'+data.code+'\n;return JSON.stringify(main(JSON.parse('+JSON.stringify(data.inputs)+')));})()';
        const result=vm.evalCode(program,'workflow.js',{type:'global'});
        if(result.error){
          let message;
          try{message=vm.dump(result.error)?.message||'代码运行失败。';}
          finally{result.error.dispose();}
          throw Error(message);
        }
        try{
          if(vm.typeof(result.value)!=='string')throw Error('main(inputs) 必须返回具名 JSON 对象。');
          const output=vm.getString(result.value);
          if(output.length>250000)throw Error('代码输出超过 250,000 字符。');
          self.postMessage({ok:true,result:JSON.parse(output)});
        }finally{result.value.dispose();}
      }finally{vm.dispose();}
    }finally{runtime.dispose();}
  }catch(e){self.postMessage({ok:false,error:String(e.message||e).slice(0,1200)});}
};
