using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Qiyao
{
    internal sealed class OfficeEditor : IDisposable
    {
        const string Origin="https://office.qiyao.invalid";
        const int MessageLimit=56*1024*1024;
        static readonly Dictionary<string,string> Assets=new Dictionary<string,string>(StringComparer.Ordinal){
            {"editor.js","text/javascript"},{"word.js","text/javascript"},{"slides.js","text/javascript"},
            {"word.css","text/css"},{"harfbuzz.wasm","application/wasm"}
        };
        sealed class Session
        {
            internal PreviewFile File;
            internal string Path;
            internal Action<Action> Publish;
            internal WebView2 View;
            internal Task<WebView2> Loading;
            internal bool Closed, Saving;
        }

        readonly Form form;
        readonly WebView2 shell;
        readonly string directory, dataDir, appDir;
        readonly Action<string,PreviewFile> update;
        readonly Dictionary<string,Session> sessions=new Dictionary<string,Session>();
        WebView2 visible;
        bool picking,disposed;
        Task<CoreWebView2Environment> environment;

        internal OfficeEditor(Form form,WebView2 shell,string webDir,string dataDir,Action<string,PreviewFile> update)
        {
            this.form=form;this.shell=shell;this.dataDir=dataDir;this.update=update;
            directory=Path.Combine(webDir,"vendor","office-editor");
            appDir=Path.GetDirectoryName(webDir);
        }

        internal void Register(string id,PreviewFile file,string source,Action<Action> publish)
        {
            sessions.Add(id,new Session{File=file,Path=source,Publish=publish});
        }
        internal void Hide(){if(visible!=null&&!visible.IsDisposed)visible.Visible=false;visible=null;}
        internal void Close(string id)
        {
            Session session;
            if(!sessions.TryGetValue(id,out session))return;
            sessions.Remove(id);session.Closed=true;
            if(visible==session.View)Hide();
            if(session.View!=null&&!session.View.IsDisposed)session.View.Dispose();
            if(sessions.Values.All(item=>item.View==null||item.View.IsDisposed))environment=null;
        }
        internal void Reset(){foreach(var id in sessions.Keys.ToArray())Close(id);}

        internal async Task Show(string id,Rectangle bounds,Func<bool> current)
        {
            Session session;
            if(!sessions.TryGetValue(id,out session))throw new IOException("文档已关闭，请重新打开。");
            if(visible!=session.View)Hide();
            var task=session.Loading??(session.Loading=Open(id,session));
            WebView2 view;
            try{view=await task;}
            catch{if(session.Loading==task)session.Loading=null;if(!current()||session.Closed)return;throw;}
            if(!current()||session.Closed||disposed)return;
            if(visible!=view)Hide();
            visible=view;
            view.Bounds=bounds;
            view.Visible=view.Width>0&&view.Height>0;
            if(view.Visible)view.BringToFront();
        }
        async Task<WebView2> Open(string id,Session session)
        {
            string page=Origin+"/edit/"+id;
            var loading=environment??(environment=CoreWebView2Environment.CreateAsync(null,Path.Combine(dataDir,"OfficeWebView")));
            CoreWebView2Environment env;
            try{env=await loading;}catch{if(environment==loading)environment=null;throw;}
            if(disposed||session.Closed)throw new ObjectDisposedException("Office");
            var view=new WebView2{Visible=false,DefaultBackgroundColor=Color.White};
            session.View=view;form.Controls.Add(view);
            try{
                await view.EnsureCoreWebView2Async(env);
                if(disposed||session.Closed)throw new ObjectDisposedException("Office");
                var core=view.CoreWebView2;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultScriptDialogsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.AreBrowserAcceleratorKeysEnabled=false;
                core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){e.State=CoreWebView2PermissionState.Deny;};
                core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e){e.Cancel=true;};
                core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){e.Handled=true;};
                core.LaunchingExternalUriScheme+=delegate(object sender,CoreWebView2LaunchingExternalUriSchemeEventArgs e){e.Cancel=true;};
                core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){e.Cancel=e.Uri!=page;};
                core.FrameNavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){e.Cancel=true;};
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
                core.WebResourceRequested+=delegate(object sender,CoreWebView2WebResourceRequestedEventArgs e){
                    e.Response=Response(env,session,e.Request.Uri,page);
                };
                core.WebMessageReceived+=async delegate(object sender,CoreWebView2WebMessageReceivedEventArgs e){
                    if(e.Source==page&&core.Source==page&&!session.Closed)await Message(id,session,core,e.WebMessageAsJson);
                };
                core.Navigate(page);
                return view;
            }catch{if(environment==loading)environment=null;view.Dispose();throw;}
        }

        CoreWebView2WebResourceResponse Response(CoreWebView2Environment env,Session session,string url,string page)
        {
            try{
                const string common="\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store";
                if(url==page){
                    bool word=session.File.OfficeFormat=="docx";
                    string nonce=Guid.NewGuid().ToString("N");
                    string html=File.ReadAllText(Path.Combine(directory,"editor.html"))
                        .Replace("__EDITOR_CSS__",word?"<link rel=\"stylesheet\" href=\"/_editor/word.css\">":"")
                        .Replace("__EDITOR_BUNDLE__",word?"/_editor/word.js":"/_editor/slides.js")
                        .Replace("__OFFICE_NONCE__",nonce).Replace("__OFFICE_BYTES__",Convert.ToBase64String(session.File.Bytes))
                        .Replace("__OFFICE_CAN_SAVE__",session.Path==null?"0":"1")
                        .Replace("__OFFICE_NAME__",WebUtility.HtmlEncode(session.File.Name));
                    return env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html),false),200,"OK",
                        "Content-Type: text/html; charset=utf-8"+common+"\r\nContent-Security-Policy: sandbox allow-scripts allow-same-origin; "+
                        "default-src 'none'; script-src 'self' 'nonce-"+nonce+"' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; "+
                        "connect-src "+Origin+"/_editor/harfbuzz.wasm data:; img-src data: blob:; font-src data: blob:; form-action 'none'; base-uri 'none'");
                }
                const string prefix=Origin+"/_editor/";
                string content;
                if(url.StartsWith(prefix,StringComparison.Ordinal)&&Assets.TryGetValue(url.Substring(prefix.Length),out content)){
                    var bytes=File.ReadAllBytes(Path.Combine(directory,url.Substring(prefix.Length)));
                    return env.CreateWebResourceResponse(new MemoryStream(bytes,false),200,"OK","Content-Type: "+content+common);
                }
            }catch(IOException){}
            return env.CreateWebResourceResponse(null,403,"Blocked","Content-Length: 0");
        }

        void Post(string id,bool? dirty=null,bool ready=false,string name=null,bool? saving=null)
        {
            if(disposed||shell.IsDisposed||!DesktopForm.IsTrustedPage(shell.CoreWebView2.Source))return;
            shell.CoreWebView2.PostWebMessageAsJson(new JavaScriptSerializer().Serialize(new {@event="office-state",id,dirty,ready,name,saving}));
        }
        async Task Message(string id,Session session,CoreWebView2 core,string raw)
        {
            if(raw.Length>MessageLimit)return;
            var json=new JavaScriptSerializer{MaxJsonLength=MessageLimit,RecursionLimit=8};
            Dictionary<string,object> message;
            try{message=json.Deserialize<Dictionary<string,object>>(raw);}catch{return;}
            object type,value;
            if(message==null||!message.TryGetValue("type",out type))return;
            if(Object.Equals(type,"ready")){Post(id,ready:true);return;}
            if(Object.Equals(type,"dirty")&&message.TryGetValue("dirty",out value)&&value is bool){Post(id,(bool)value);return;}
            if(!Object.Equals(type,"save")||session.Saving||!message.TryGetValue("base64",out value)||!(value is string))return;
            session.Saving=true;
            Post(id,saving:true);
            object result;
            try{
                string path=session.Path,kind=session.File.OfficeFormat;
                bool copy=path==null||(message.ContainsKey("copy")&&Object.Equals(message["copy"],true));
                if(copy)path=Pick(session.File.Name,kind);
                if(path==null)result=new {type="save-result",ok=false};
                else{
                    string revision=copy?LocalOperations.OfficeRevision(path):LocalOperations.OfficeRevision(session.File.Bytes);
                    var data=await Task.Run(()=>Convert.FromBase64String((string)value));
                    var updated=await Task.Run(()=>{
                        using(var source=new MemoryStream(data,false))return PreviewFile.Read(path,source,true);
                    });
                    if(updated.OfficeFormat!=kind)throw new IOException("保存的格式与原文档不一致。");
                    if(session.Closed||disposed)throw new IOException("文档标签已关闭。");
                    Action<Action> publish=(!copy&&session.Publish!=null)?session.Publish:(Action<Action>)(replace=>replace());
                    await Task.Run(()=>LocalOperations.SaveOffice(path,data,revision,publish));
                    if(!session.Closed){
                        session.Path=path;session.File=updated;
                        if(copy)session.Publish=null;
                        update(id,updated);Post(id,name:updated.Name);
                    }
                    result=new {type="save-result",ok=true,name=updated.Name};
                }
            }catch(Exception error){result=new {type="save-result",ok=false,error=error.Message};}
            finally{session.Saving=false;if(!session.Closed)Post(id,saving:false);}
            if(!session.Closed&&!disposed)core.PostWebMessageAsJson(json.Serialize(result));
        }

        string Pick(string name,string kind)
        {
            if(picking)throw new IOException("请先完成当前文件选择。");
            picking=true;
            try{
                using(var picker=new SaveFileDialog{Title="另存 Office 文档",Filter=kind.ToUpperInvariant()+" 文件|*."+kind,
                    FileName=name,DefaultExt=kind,OverwritePrompt=true,RestoreDirectory=true,AddExtension=true}){
                    if(picker.ShowDialog(form)!=DialogResult.OK)return null;
                    string path=Path.GetFullPath(picker.FileName);
                    if(!String.Equals(Path.GetExtension(path),"."+kind,StringComparison.OrdinalIgnoreCase)||
                        !LocalOperations.IsOfficeDestination(path,dataDir,appDir))
                        throw new IOException("请选择应用目录之外、扩展名匹配的文件。");
                    return path;
                }
            }finally{picking=false;}
        }

        public void Dispose(){if(disposed)return;disposed=true;Reset();}
    }
}
