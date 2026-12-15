using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal sealed class AutomationHost : IDisposable
    {
        sealed class Grant {
            internal WindowTarget Window;
            internal string Marker;
        }
        readonly string runtime;
        readonly LocalOperations local;
        readonly Dictionary<string,Grant> windows=new Dictionary<string,Grant>();
        readonly Dictionary<string,AutomationProcess> browsers=new Dictionary<string,AutomationProcess>();

        internal AutomationHost(string application,LocalOperations local){
            runtime=Path.Combine(application,"automation");this.local=local;
        }

        static string Field(Map args,string key){object raw;return args.TryGetValue(key,out raw)?raw as string??"":"";}
        static string Chat(Map args){
            string chat=Field(args,"chat");
            if(!Regex.IsMatch(chat,@"\A[a-zA-Z0-9_-]{1,100}\z"))throw new InvalidDataException("对话编号无效。");
            return chat;
        }
        static string Text(Map args,string key,int max,bool allowEmpty=false){
            string text=Field(args,key);
            if(text.Length>max||(!allowEmpty&&String.IsNullOrWhiteSpace(text))||Regex.IsMatch(text,@"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f\u202a-\u202e\u2066-\u2069]"))
                throw new InvalidDataException("窗口操作参数无效。");
            return text;
        }
        static string Label(string value){
            return Regex.Replace(value,@"[\p{Cc}\u202a-\u202e\u2066-\u2069]"," ");
        }

        void Revoke(string chat){
            Grant previous;
            if(windows.TryGetValue(chat,out previous)){windows.Remove(chat);previous.Window.Revoke(previous.Marker);}
        }

        internal static WindowTarget ChooseDesktopWindow(Form owner,string requested,CancellationToken stop){
            stop.ThrowIfCancellationRequested();
            var windows=WindowTarget.Running(Process.GetCurrentProcess().Id);
            using(var picker=new Form{Text="授权一个窗口",FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
                ClientSize=new Size(510,348),MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,Font=new Font("Microsoft YaHei UI",9F)})
            using(var list=new ListBox{IntegralHeight=false})
            using(var intro=new Label{Text="请选择本次对话要操作的窗口。点击和输入会另行确认。",AutoEllipsis=true})
            using(var hint=new Label{Text=requested.Length==0?"选中后，七曜可以读取该窗口的文字和控件。":"对话中请求的窗口："+Label(requested),AutoEllipsis=true})
            using(var allow=new Button{Text="授权窗口",DialogResult=DialogResult.OK,Enabled=false})
            using(var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel}){
                intro.SetBounds(18,18,474,23);hint.SetBounds(18,44,474,23);list.SetBounds(18,77,474,208);
                allow.SetBounds(384,299,108,33);cancel.SetBounds(272,299,104,33);
                foreach(var window in windows)list.Items.Add(Label(window.ToString()));
                if(windows.Count==0)intro.Text="没有可授权的窗口。请先打开要操作的应用。";
                list.ClearSelected();
                list.SelectedIndexChanged+=delegate{allow.Enabled=list.SelectedIndex>=0;};
                picker.Controls.AddRange(new Control[]{intro,hint,list,allow,cancel});picker.AcceptButton=allow;picker.CancelButton=cancel;
                picker.Shown+=delegate{if(stop.IsCancellationRequested)picker.Close();};
                using(stop.Register(()=>{
                    if(!picker.IsHandleCreated)return;
                    try{picker.BeginInvoke((Action)(()=>picker.Close()));}catch(InvalidOperationException){}
                })){
                    var result=picker.ShowDialog(owner);
                    stop.ThrowIfCancellationRequested();
                    return result==DialogResult.OK&&list.SelectedIndex>=0?windows[list.SelectedIndex]:null;
                }
            }
        }

        static string ConfirmText(string location,string target,string value){
            return "位置\n"+Label(location)+"\n\n控件\n"+Label(target)+(value==null?"":"\n\n输入内容\n"+value);
        }

        internal async Task<object> Browser(Map args,Func<string,string,string,bool> confirm,Action dispatchAction,CancellationToken stop){
            string chat=Chat(args),op=Field(args,"operation");
            AutomationProcess worker;
            browsers.TryGetValue(chat,out worker);
            if(op=="close"){
                if(worker!=null){browsers.Remove(chat);worker.Dispose();}
                return new {closed=true};
            }
            if(op=="open"||op=="preview"){
                object command;
                if(op=="open"){
                    Uri url;
                    if(!Uri.TryCreate(Text(args,"url",2600),UriKind.Absolute,out url)||url.Scheme!="https"||url.HostNameType!=UriHostNameType.Dns||
                        !url.IsDefaultPort||url.UserInfo.Length>0||!url.Host.Contains("."))throw new InvalidDataException("请输入公开 HTTPS 网址。");
                    if(!confirm("打开并授权浏览器窗口？",url.AbsoluteUri+"\n\n七曜将在右侧打开该网址，并让助理读取公开内容。","打开并授权"))return new {denied=true};
                    command=new {operation="open",url=url.AbsoluteUri};
                }else{
                    string name=Text(args,"path",250);
                    stop.ThrowIfCancellationRequested();
                    command=local.Run(chat,Field(args,"version"),"preview",new Map{{"path",name}},(a,b)=>false);
                }
                stop.ThrowIfCancellationRequested();
                if(worker==null||!worker.Alive){
                    if(worker!=null)worker.Dispose();
                    worker=new AutomationProcess(Path.Combine(runtime,"node.exe"),"browser.cjs");browsers[chat]=worker;
                }
                return await worker.Send(command,stop);
            }
            if(worker==null||!worker.Alive)throw new InvalidOperationException("请先打开并授权浏览器窗口。");
            if(op=="snapshot")return await worker.Send(new {operation=op},stop);
            if(op!="click"&&op!="fill")throw new InvalidDataException("未知浏览器操作。");
            string id=Text(args,"id",90),value=op=="fill"?Text(args,"value",1000,true):null;
            var target=await worker.Send(new {operation="inspect",id,action=op},stop);
            string verb=op=="fill"?"输入文字":"点击控件";
            string destination=Field(target,"link");
            string detail=ConfirmText(Field(target,"url"),Field(target,"name"),value)+(destination.Length>0?"\n\n打开链接\n"+Label(destination):"");
            if(!confirm("在浏览器中"+verb+"？",detail+"\n\n七曜浏览器仅发送网页读取请求。",verb))return new {denied=true};
            stop.ThrowIfCancellationRequested();
            dispatchAction();
            return await worker.Send(new {operation="perform",id,action=op,value,target},stop);
        }

        internal async Task<object> Desktop(Map args,Func<string,WindowTarget> choose,Func<string,string,string,bool> confirm,Action dispatchAction,CancellationToken stop){
            string chat=Chat(args),op=Field(args,"operation");
            stop.ThrowIfCancellationRequested();
            if(op=="release"){
                Revoke(chat);
                return new {released=true};
            }
            if(op!="snapshot"&&op!="click"&&op!="fill")throw new InvalidDataException("未知桌面操作。");
            Grant grant;
            WindowTarget window=null;
            if(windows.TryGetValue(chat,out grant)){
                try{window=WindowTarget.Verify(grant.Window.Handle,grant.Window.ProcessId,grant.Window.ProcessStart,grant.Marker);}
                catch(InvalidOperationException){Revoke(chat);}
            }
            if(op=="snapshot"){
                string requested=Text(args,"window",160,true).Trim();
                if(window==null||requested.Length>0){
                    var selected=choose(requested);
                    stop.ThrowIfCancellationRequested();
                    if(selected==null)return new {denied=true};
                    var marker=selected.Grant();
                    Revoke(chat);
                    windows[chat]=grant=new Grant{Window=selected,Marker=marker};
                    window=selected;
                }
            }
            if(window==null)throw new InvalidOperationException("请先读取桌面窗口并按提示完成授权。");
            var request=new Map{{"window",window.Handle.ToInt64().ToString(CultureInfo.InvariantCulture)},{"pid",window.ProcessId},
                {"start",window.ProcessStart.ToString(CultureInfo.InvariantCulture)},{"marker",grant.Marker}};
            if(op=="snapshot"){
                request["operation"]=op;
                var snapshot=await DesktopSend(request,stop);
                foreach(Map control in (IEnumerable)snapshot["controls"])control["id"]=grant.Marker+":"+Field(control,"id");
                return snapshot;
            }
            string locator=Text(args,"id",260),prefix=grant.Marker+":";
            if(!locator.StartsWith(prefix,StringComparison.Ordinal))throw new InvalidOperationException("控件不属于当前授权窗口，请重新读取。");
            string id=locator.Substring(prefix.Length),value=op=="fill"?Text(args,"value",1000,true):null;
            request["operation"]="inspect";request["id"]=id;request["action"]=op;
            var target=await DesktopSend(request,stop);
            string verb=op=="fill"?"输入文字":"点击控件";
            if(!confirm("在桌面窗口中"+verb+"？",ConfirmText(window.ToString(),Field(target,"name"),value),verb))return new {denied=true};
            Grant current;
            if(!windows.TryGetValue(chat,out current)||!Object.ReferenceEquals(grant,current))throw new InvalidOperationException("窗口授权已撤销。");
            stop.ThrowIfCancellationRequested();
            request["operation"]="perform";request["value"]=value;request["name"]=target["name"];request["kind"]=target["kind"];request["title"]=window.Title;
            dispatchAction();
            return await DesktopSend(request,stop);
        }

        async Task<Map> DesktopSend(Map request,CancellationToken stop){
            stop.ThrowIfCancellationRequested();
            using(var worker=new AutomationProcess(Path.Combine(runtime,"Qiyao.DesktopWorker.exe"),""))return await worker.Send(request,stop);
        }

        public void Dispose(){
            foreach(var browser in browsers.Values)browser.Dispose();
            foreach(var grant in windows.Values)grant.Window.Revoke(grant.Marker);
            browsers.Clear();windows.Clear();
        }
    }
}
