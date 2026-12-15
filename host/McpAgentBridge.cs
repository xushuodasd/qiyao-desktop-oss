using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        static string McpReviewText(string text){
            return Regex.Replace(text,@"[\p{Cc}\u202a-\u202e\u2066-\u2069]",match=>"\\u"+((int)match.Value[0]).ToString("x4"));
        }
        async Task<object> GrantAgentMcpTool(Map input){
            string name=Bounded(Field(input,"name"),128);
            var directory=await Task.Run(()=>services.DescribeMcpAgentTools(input,CancellationToken.None));
            var tool=NetworkServices.ReviewableMcpTool(NetworkServices.FindMcpAgentTool(directory,name));
            string connector=Field(input,"connectorId");
            string endpoint=Field(input,"url")==""?"七曜内置本机组件":Field(input,"url");
            string mode=Services.IsReviewedMcpRead(connector,name)?"助理可以按你的请求直接读取。":"每次调用前在对话中核对发送参数并确认。";
            string body="服务："+McpReviewText(endpoint)+"\n工具："+name+"\n"+mode;
            if(modalOpen)throw new InvalidOperationException("请先处理当前确认窗口。");
            modalOpen=true;
            try{
                if(!WorkspaceDialog.Present(form,"允许助理调用此工具？",body,"允许",false))return new {allowed=false};
            }finally{modalOpen=false;}
            return await Task.Run(()=>services.GrantMcpAgentTool(input,tool));
        }
        async Task<object> RunAgentMcpTool(Map input,CoreWebView2 core){
            string chat=Field(input,"chat"),request=Bounded(Field(input,"requestId"),128),id=Field(input,"id");
            if(!Regex.IsMatch(chat,@"\A[A-Za-z0-9_-]{1,100}\z")||!Regex.IsMatch(id,@"\A[a-f0-9]{32}\z")||request==""||commands.ContainsKey(request))
                return new {notExecuted=true,error="工具请求编号无效或正在执行。"};
            bool dispatched=false;
            using(var stop=new CancellationTokenSource()){
                commands.Add(request,stop);
                try{
                    object raw;
                    var parameters=input.TryGetValue("arguments",out raw)?raw as Map:null;
                    if(parameters==null)throw new InvalidDataException("工具参数必须为 JSON 对象。");
                    var json=new JavaScriptSerializer{MaxJsonLength=4096,RecursionLimit=24};
                    string review=McpReviewText(json.Serialize(parameters));
                    if(review.Length>8000)throw new InvalidDataException("工具参数过长，无法完整核对。");
                    var tool=await Task.Run(()=>services.RequireMcpAgentGrant(id));
                    stop.Token.ThrowIfCancellationRequested();
                    string name=Field(tool,"name"),connector=Field(tool,"connectorId");
                    bool reviewedRead=Services.IsReviewedMcpRead(connector,name);
                    if(!reviewedRead){
                        string approval="服务："+McpReviewText(Field(tool,"url"))+"\n操作："+name+"\n发送参数\n"+review;
                        if(!await RequestFileApproval(core,chat,request,"确认调用连接器",approval,"确认调用"))return new {denied=true};
                    }
                    stop.Token.ThrowIfCancellationRequested();
                    var result=await Task.Run(()=>services.InvokeMcpAgentTool(tool,parameters,()=>dispatched=true,stop.Token));
                    object error;
                    bool isError=result.TryGetValue("isError",out error)&&Object.Equals(error,true);
                    if(isError&&!reviewedRead)throw new InvalidOperationException("连接器返回了错误，远端操作结果待核对。请先检查远端状态再重试。");
                    return result;
                }catch(Exception error){
                    if(dispatched)throw;
                    if(stop.IsCancellationRequested)return new {denied=true};
                    return new {notExecuted=true,error=error.Message};
                }finally{commands.Remove(request);}
            }
        }
    }
}
