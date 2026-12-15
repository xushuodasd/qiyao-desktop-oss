using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Web.WebView2.Core;

namespace Qiyao
{
    internal sealed partial class NativeBridge
    {
        sealed class WorkbookApproval
        {
            internal readonly TaskCompletionSource<bool> Decision=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal string Chat,Request;
            internal bool ReplyOnly, HostExecution;
        }
        readonly Dictionary<string,WorkbookApproval> workbookApprovals=new Dictionary<string,WorkbookApproval>();

        void CancelWorkbookApprovals(string request){
            foreach(var approval in workbookApprovals.Values)
                if(request==null||approval.Request==request)approval.Decision.TrySetResult(false);
        }

        bool DecideWorkbook(Dictionary<string,object> args){
            WorkbookApproval approval;
            object reply, allow, authorization;
            if(!workbookApprovals.TryGetValue(Field(args,"id"),out approval)||approval.Chat!=Field(args,"chat"))return false;
            bool byReply=args.TryGetValue("reply",out reply)&&Object.Equals(reply,true);
            if(byReply!=approval.ReplyOnly)return false;
            args.TryGetValue("allow",out allow);
            if(approval.ReplyOnly&&!(allow is bool))return false;
            bool accepted=Object.Equals(allow,true);
            if(accepted&&approval.HostExecution&&(!args.TryGetValue("hostExecution",out authorization)||!Object.Equals(authorization,true)))
                return false;
            return approval.Decision.TrySetResult(accepted);
        }

        async Task<bool> RequestFileApproval(CoreWebView2 core,string chat,string request,string title,string body,string confirmLabel="确认保存",bool compact=false,
            string actionSummary=null,object presentation=null,bool hostExecution=false){
            if(form.IsDisposed||form.Disposing||!DesktopForm.IsTrustedPage(core.Source))return false;
            foreach(var entry in workbookApprovals.Values)
                if(entry.Chat==chat)throw new InvalidOperationException("此对话已有待确认的文件修改。");
            string id=Guid.NewGuid().ToString("N");
            var approval=new WorkbookApproval{Chat=chat,Request=request,ReplyOnly=actionSummary!=null,HostExecution=hostExecution};
            var json=new JavaScriptSerializer();
            workbookApprovals.Add(id,approval);
            try{
                object message=approval.ReplyOnly
                    ? (object)new {@event="workbook-approval-request",id,chat,requestId=request,title,body,replyOnly=true,actionSummary,presentation,hostExecution}
                    : new {@event="workbook-approval-request",id,chat,requestId=request,title,body,confirmLabel,compact,hostExecution};
                core.PostWebMessageAsJson(json.Serialize(message));
                using(var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                using(timeout.Token.Register(()=>approval.Decision.TrySetResult(false)))
                    return await approval.Decision.Task&&!form.IsDisposed&&!form.Disposing&&DesktopForm.IsTrustedPage(core.Source);
            }finally{
                workbookApprovals.Remove(id);
                if(!form.IsDisposed&&!form.Disposing&&DesktopForm.IsTrustedPage(core.Source))
                    core.PostWebMessageAsJson(json.Serialize(new {@event="workbook-approval-resolved",id,chat}));
            }
        }

        async Task<object> RunWorkbookOperation(Dictionary<string,object> args,CoreWebView2 core,bool write){
            string chat=Field(args,"chat"),request=Bounded(Field(args,"requestId"),128),version=Field(args,"version");
            object value;
            var parameters=args.TryGetValue("parameters",out value)?value as Dictionary<string,object>:null;
            if(parameters==null||request.Length==0)throw new InvalidDataException("缺少 Excel 操作参数。");
            if(commands.ContainsKey(request))return new {notExecuted=true,error="当前请求已有本机操作正在执行。"};
            bool started=false;
            using(var stop=new CancellationTokenSource()){
                commands.Add(request,stop);
                try{
                    string operation=write?"workbookPlan":Field(args,"operation");
                    var prepared=await Task.Run(()=>local.Run(chat,version,operation,parameters,(a,b)=>false),stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    if(!write)return prepared;
                    var review=(LocalOperations.WorkbookReview)prepared;
                    if(!await RequestFileApproval(core,chat,request,review.Title,review.Body))return new {denied=true};
                    return await Task.Run(()=>local.Run(chat,version,"workbookApply",parameters,(a,b)=>true,()=>{
                        stop.Token.ThrowIfCancellationRequested();started=true;
                    }),stop.Token);
                }catch(OperationCanceledException){return new {denied=true};}
                catch(Exception error){
                    if(started||!(error is IOException||error is InvalidDataException||error is UnauthorizedAccessException||error is ArgumentException||error is InvalidOperationException))throw;
                    return new {notExecuted=true,error=error.Message};
                }finally{commands.Remove(request);}
            }
        }
    }
}
