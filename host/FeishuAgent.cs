using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;

namespace Qiyao
{
    public sealed partial class Services
    {
        bool FeishuAgentEnabled(){
            lock(gate){
                EnsureLoaded();
                object rawStudio,rawInstalled,rawEnabled;
                var studio=state.TryGetValue("studio",out rawStudio)?rawStudio as Dictionary<string,object>:null;
                if(studio==null||!studio.TryGetValue("installedExtensions",out rawInstalled)||!studio.TryGetValue("enabledExtensions",out rawEnabled))return false;
                var installed=rawInstalled as IList;
                var enabled=rawEnabled as IList;
                return installed!=null&&enabled!=null&&installed.Contains(NetworkServices.FeishuAgentExtension)&&enabled.Contains(NetworkServices.FeishuAgentExtension);
            }
        }
        void RequireFeishuAgent(){
            if(!FeishuAgentEnabled())throw new InvalidOperationException("请在扩展中心安装并开启飞书文档。");
        }
        internal object FeishuAgentStatus(){
            bool enabled=FeishuAgentEnabled();
            return new {enabled,connected=enabled&&network.HasFeishuCredentials()};
        }
        internal Task<object> ReadMeetingDocument(string input,CancellationToken token){
            return network.ReadMeetingDocument(input,RequireFeishuAgent,token);
        }
        internal Task<NetworkServices.FeishuReport> PrepareFeishuReport(string input,string text,CancellationToken token){
            return network.PrepareFeishuReport(input,text,RequireFeishuAgent,token);
        }
        internal Task<object> CommitFeishuReport(NetworkServices.FeishuReport report,Action beforeSend,CancellationToken token){
            return network.CommitFeishuReport(report,RequireFeishuAgent,beforeSend,token);
        }
    }

    internal sealed partial class NativeBridge
    {
        async Task<object> RunFeishuAgentAsync(string method,Dictionary<string,object> args,CoreWebView2 core){
            if(form.IsDisposed||form.Disposing||!DesktopForm.IsTrustedPage(core.Source))return new {denied=true};
            if(method=="feishu.agent.status")return services.FeishuAgentStatus();
            string chat=Bounded(Field(args,"chat"),128),request=Bounded(Field(args,"requestId"),128);
            string document=Bounded(Field(args,"document"),2048);
            if(chat.Length==0||request.Length==0||commands.ContainsKey(request))
                return new {notExecuted=true,error="该对话已有操作在执行。"};
            bool started=false;
            using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(45))){
                commands.Add(request,stop);
                try{
                    if(method=="feishu.agent.read")return await services.ReadMeetingDocument(document,stop.Token);
                    var report=await services.PrepareFeishuReport(document,Field(args,"text"),stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    if(!report.AlreadyPresent){
                        stop.CancelAfter(Timeout.Infinite);
                        if(!await RequestFileApproval(core,chat,request,"写回飞书周报？",report.ApprovalBody()))
                            return new {denied=true};
                        stop.CancelAfter(TimeSpan.FromSeconds(45));
                    }
                    stop.Token.ThrowIfCancellationRequested();
                    return await services.CommitFeishuReport(report,()=>started=true,stop.Token);
                }catch(OperationCanceledException){
                    if(started)throw new InvalidOperationException("飞书写回结果未知，请打开目标文档核对。");
                    return new {notExecuted=true,error="飞书操作已停止或超时。"};
                }catch(Exception error){
                    if(started)throw;
                    if(error is InvalidOperationException||error is ArgumentException)return new {notExecuted=true,error=error.Message};
                    if(error is HttpRequestException||error is IOException)return new {notExecuted=true,error="无法连接飞书或 Lark。请检查网络和应用授权。"};
                    throw;
                }finally{commands.Remove(request);}
            }
        }
    }
}
