using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        async Task<object> RunLocalAsync(Dictionary<string,object> args,CoreWebView2 core){
            string operation=Field(args,"operation"),chat=Field(args,"chat"),version=Field(args,"version");
            if(operation=="openHtml"||operation=="preview"||operation=="panelPreview")throw new InvalidOperationException("请使用文件预览入口。");
            if(operation=="workbookPlan"||operation=="workbookApply")throw new InvalidOperationException("Excel 写入需要在对话中确认。");
            object raw,scope;
            var parameters=args.TryGetValue("parameters",out raw)?raw as Dictionary<string,object>:null;
            if(parameters==null)throw new InvalidDataException("缺少工具参数。");
            bool writes=operation=="write"||operation=="edit"||operation=="rename"||operation=="mkdir"||operation=="applyPatch";
            bool scopeOnly=args.TryGetValue("scopeOnly",out scope)&&Object.Equals(scope,true);
            string request=Bounded(Field(args,"requestId"),128);
            if(writes&&request.Length==0)throw new InvalidDataException("缺少文件操作的请求编号。");
            if(writes&&commands.ContainsKey(request))return new {notExecuted=true,error="当前请求已有本机操作正在执行。"};
            bool started=false;
            using(var stop=new CancellationTokenSource()){
                if(writes)commands.Add(request,stop);
                try{
                    return await local.RunAsync(chat,version,operation,parameters,(title,body)=>{
                        stop.Token.ThrowIfCancellationRequested();
                        return RequestFileApproval(core,chat,request,title,body,title,true);
                    },()=>{stop.Token.ThrowIfCancellationRequested();started=true;},scopeOnly,record:ProjectRecorder(args));
                }catch(OperationCanceledException){return new {denied=true};}
                catch(LocalOperations.ProjectPatchRolledBack error){return new {notExecuted=true,error=error.Message};}
                catch(Exception error){
                    if(started||!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is InvalidOperationException))throw;
                    return new {notExecuted=true,error=error.Message};
                }finally{if(writes)commands.Remove(request);}
            }
        }
    }
}
