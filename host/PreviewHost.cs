using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Qiyao
{
    internal sealed class PreviewHost : IDisposable
    {
        const string Assets="preview.qiyao.invalid";
        const string HtmlQuery="?run=1";
        const string HtmlPreviewStyle=@"(() => {
            if (self !== top || location.origin !== 'https://"+Assets+@"' || location.search !== '"+HtmlQuery+@"') return;
            addEventListener('DOMContentLoaded', () => {
                const style = document.createElement('style');
                style.textContent = `
                    @media (forced-colors: none) {
                        :root::-webkit-scrollbar { width: 9px; height: 9px; }
                        :root::-webkit-scrollbar-track, :root::-webkit-scrollbar-corner { background: transparent; }
                        :root::-webkit-scrollbar-button { display: none; }
                        :root::-webkit-scrollbar-thumb {
                            background: rgba(127, 127, 127, .6);
                            border: 2px solid transparent;
                            border-radius: 9px;
                            background-clip: padding-box;
                        }
                        :root::-webkit-scrollbar-thumb:hover { background-color: rgba(127, 127, 127, .8); }
                    }
                `;
                (document.head || document.documentElement).append(style);
            }, {once: true});
        })();";
        readonly Form form;
        readonly WebView2 shell;
        readonly string dataDir,wordDir,slidesDir;
        static readonly HashSet<string> WordScripts=new HashSet<string>(new[]{"jszip.min.js","docx-preview.min.js","viewer.js"},StringComparer.Ordinal);
        static readonly HashSet<string> SlideScripts=new HashSet<string>(new[]{"office-kit.bundle.js","viewer.js"},StringComparer.Ordinal);
        readonly Dictionary<string,PreviewFile> files=new Dictionary<string,PreviewFile>();
        readonly Dictionary<string,Func<string,FileStream>> imageReaders=new Dictionary<string,Func<string,FileStream>>();
        readonly OfficeEditor office;
        Task<CoreWebView2Environment> environment;
        sealed class BrowserTab {
            internal Task<WebView2> Loading;
            internal WebView2 View;
            internal long Navigation=-1;
            internal readonly HashSet<string> LocalOrigins=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal string ActiveLocalOrigin="",ExplicitAddress="";
            internal bool GoingThroughHistory,Closed;
        }
        readonly Dictionary<string,BrowserTab> browsers=new Dictionary<string,BrowserTab>();
        Task<WebView2> assetTask;
        WebView2 asset,visibleBrowser;
        string assetKey="";
        long layoutRevision=-1;
        bool disposed;
        long retained;

        internal PreviewHost(Form form,WebView2 shell,string dataDir,string webDir){
            this.form=form;this.shell=shell;this.dataDir=dataDir;
            wordDir=Path.Combine(webDir,"vendor","word-preview");
            slidesDir=Path.Combine(webDir,"vendor","slide-preview");
            office=new OfficeEditor(form,shell,webDir,dataDir,UpdateOffice);
            shell.Disposed+=delegate{Dispose();};
        }

        internal object Register(PreviewFile file,Func<string,FileStream> readImage=null,string source=null,Action<Action> publish=null){
            if(disposed)throw new ObjectDisposedException("PreviewHost");
            if(file.Bytes==null)return file.Describe(null);
            if(retained+file.Bytes.Length>100L*1024*1024)throw new IOException("预览空间已满，请关闭几个文件标签后再打开。");
            string id=Guid.NewGuid().ToString("N");files.Add(id,file);retained+=file.Bytes.Length;
            if(file.IsHtml&&readImage!=null)imageReaders.Add(id,readImage);
            if(file.OfficeFormat!=null)office.Register(id,file,source,publish);
            return file.Describe(id);
        }
        void UpdateOffice(string id,PreviewFile next){
            PreviewFile prior;
            if(!files.TryGetValue(id,out prior))return;
            retained+=next.Bytes.Length-prior.Bytes.Length;files[id]=next;
            if(assetKey==id)assetKey="";
        }
        internal void Release(string id){
            office.Close(id);
            PreviewFile file;
            imageReaders.Remove(id);
            if(files.TryGetValue(id,out file)){files.Remove(id);retained-=file.Bytes.Length;}
            if(assetKey==id){assetKey="";Hide(asset);if(asset!=null&&!asset.IsDisposed)asset.CoreWebView2.Navigate("about:blank");}
        }

        internal void CloseWeb(string id){
            BrowserTab tab;
            if(!browsers.TryGetValue(id,out tab))return;
            browsers.Remove(id);
            tab.Closed=true;
            if(tab.View==visibleBrowser)visibleBrowser=null;
            if(tab.View!=null&&!tab.View.IsDisposed)tab.View.Dispose();
        }
        internal void Reset(){
            layoutRevision++;
            office.Reset();
            foreach(string key in browsers.Keys.ToArray())CloseWeb(key);
            files.Clear();imageReaders.Clear();retained=0;assetKey="";
            Hide(asset);
            if(asset!=null&&!asset.IsDisposed)asset.CoreWebView2.Navigate("about:blank");
        }

        static bool WebUrl(string value,out Uri url){
            url=null;
            return value.Length<=4096&&Uri.TryCreate(value,UriKind.Absolute,out url)&&(url.Scheme=="https"||url.Scheme=="http")&&
                url.Host.Length>0&&url.UserInfo.Length==0&&!String.Equals(url.IdnHost,DesktopForm.OriginHost,StringComparison.OrdinalIgnoreCase)&&
                !String.Equals(url.IdnHost,Assets,StringComparison.OrdinalIgnoreCase);
        }

        static bool Local(Uri url){return url.HostNameType!=UriHostNameType.Dns||!url.Host.Contains(".")||url.IsLoopback||url.Host.EndsWith(".local",StringComparison.OrdinalIgnoreCase);}
        static bool AllowedNetwork(BrowserTab tab,string value){
            Uri url;
            return WebUrl(value,out url)&&(!Local(url)||url.GetLeftPart(UriPartial.Authority)==tab.ActiveLocalOrigin);
        }
        static void Hide(WebView2 view){if(view!=null&&!view.IsDisposed)view.Visible=false;}

        internal async Task<object> Layout(Dictionary<string,object> args){
            long revision=(long)Number(args,"revision");
            if(revision<=layoutRevision)return true;
            layoutRevision=revision;
            string mode=Field(args,"mode"),key=Field(args,"id"),source=Field(args,"url");
            if(mode!="web"&&mode!="native"&&mode!="office"){Hide(visibleBrowser);Hide(asset);office.Hide();return true;}
            if(mode=="office"){
                Hide(visibleBrowser);Hide(asset);
                await office.Show(key,Bounds(args),()=>revision==layoutRevision);
                return true;
            }
            office.Hide();
            Uri initial=null;
            if(mode=="web"&&source.Length>0&&!WebUrl(source,out initial)){
                Hide(visibleBrowser);Hide(asset);throw new InvalidOperationException("请输入有效的 HTTP 或 HTTPS 网址。");
            }
            if(mode=="native"&&!files.ContainsKey(key)){
                Hide(visibleBrowser);Hide(asset);throw new IOException("文件预览已关闭，请重新打开文件。");
            }
            BrowserTab tab=null;
            if(mode=="web"){
                Hide(asset);
                if(!Regex.IsMatch(key,@"\A[a-zA-Z0-9-]{1,80}\z")){
                    Hide(visibleBrowser);throw new InvalidOperationException("浏览器标签无效。");
                }
                if(!browsers.TryGetValue(key,out tab)){
                    Hide(visibleBrowser);
                    if(browsers.Count>=24)throw new InvalidOperationException("请先关闭几个浏览器标签。");
                    browsers.Add(key,tab=new BrowserTab());
                }
                if(visibleBrowser!=tab.View)Hide(visibleBrowser);
            }else{
                Hide(visibleBrowser);
                if(assetKey!=key)Hide(asset);
            }
            WebView2 view;
            try{view=await GetView(key,tab);}
            catch{if(disposed||revision!=layoutRevision||(tab!=null&&tab.Closed))return true;throw;}
            if(disposed||revision!=layoutRevision||(tab!=null&&tab.Closed))return true;
            view.Bounds=Bounds(args);
            if(mode=="web"){
                long navigation=(long)Number(args,"navigation");
                visibleBrowser=view;
                if(tab.Navigation!=navigation){
                    tab.Navigation=navigation;
                    if(initial!=null&&Local(initial))tab.LocalOrigins.Add(initial.GetLeftPart(UriPartial.Authority));
                    tab.ExplicitAddress=initial==null?"about:blank":initial.AbsoluteUri;
                    view.CoreWebView2.Navigate(tab.ExplicitAddress);
                }
            }else{
                PreviewFile file;
                if(!files.TryGetValue(key,out file)){Hide(asset);return true;}
                if(assetKey!=key){
                    assetKey=key;
                    view.CoreWebView2.Settings.IsScriptEnabled=file.IsHtml||file.OfficeFormat!=null;
                    view.CoreWebView2.Navigate("https://"+Assets+"/"+key+"/"+Uri.EscapeDataString(file.Name)+(file.IsHtml?HtmlQuery:""));
                }
            }
            view.Visible=view.Width>0&&view.Height>0;
            if(view.Visible)view.BringToFront();
            return true;
        }
        Rectangle Bounds(Dictionary<string,object> args){
            int width=(int)Math.Max(0,Number(args,"width")),height=(int)Math.Max(0,Number(args,"height"));
            var bounds=new Rectangle(shell.Left+(int)Number(args,"x"),shell.Top+(int)Number(args,"y"),width,height);
            return Rectangle.Intersect(shell.Bounds,bounds);
        }

        internal bool History(string key,string action){
            BrowserTab tab;
            if(!browsers.TryGetValue(key,out tab)||tab.View==null||!tab.View.Visible||tab.View!=visibleBrowser)return false;
            var core=tab.View.CoreWebView2;
            if(action=="back"&&core.CanGoBack){tab.GoingThroughHistory=true;core.GoBack();}
            else if(action=="forward"&&core.CanGoForward){tab.GoingThroughHistory=true;core.GoForward();}
            else if(action=="reload")core.Reload();
            else return false;
            return true;
        }

        static string Field(Dictionary<string,object> args,string name){object value;return args.TryGetValue(name,out value)?value as string??"":"";}
        static double Number(Dictionary<string,object> args,string name){
            object value;double number;
            return args.TryGetValue(name,out value)&&Double.TryParse(Convert.ToString(value,System.Globalization.CultureInfo.InvariantCulture),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out number)&&
                !Double.IsInfinity(number)&&!Double.IsNaN(number)?Math.Max(-30000,Math.Min(name=="revision"||name=="navigation"?9007199254740991d:30000d,number)):0;
        }

        async Task<WebView2> GetView(string key,BrowserTab tab){
            var task=tab==null?assetTask:tab.Loading;
            if(task==null){
                task=CreateView(key,tab);
                if(tab==null)assetTask=task;else tab.Loading=task;
            }
            try{return await task;}
            catch{if(tab==null&&assetTask==task)assetTask=null;if(tab!=null&&tab.Loading==task)tab.Loading=null;throw;}
        }

        async Task<WebView2> CreateView(string key,BrowserTab tab){
            bool web=tab!=null;
            environment=environment??CoreWebView2Environment.CreateAsync(null,Path.Combine(dataDir,"PreviewWebView"));
            CoreWebView2Environment env;
            try{env=await environment;}catch{environment=null;throw;}
            if(disposed||(web&&tab.Closed))throw new ObjectDisposedException("PreviewHost");
            var view=new WebView2{Visible=false,DefaultBackgroundColor=Color.White};
            if(web)tab.View=view;
            form.Controls.Add(view);
            try{
                await view.EnsureCoreWebView2Async(env);
                if(disposed||(web&&tab.Closed))throw new ObjectDisposedException("PreviewHost");
                var core=view.CoreWebView2;
                core.Settings.AreHostObjectsAllowed=false;
                core.Settings.IsWebMessageEnabled=false;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultScriptDialogsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.IsPasswordAutosaveEnabled=false;
                core.Settings.IsGeneralAutofillEnabled=false;
                core.Settings.IsScriptEnabled=web;
                core.Settings.IsStatusBarEnabled=web;
                core.PermissionRequested+=delegate(object sender,CoreWebView2PermissionRequestedEventArgs e){e.State=CoreWebView2PermissionState.Deny;};
                core.DownloadStarting+=delegate(object sender,CoreWebView2DownloadStartingEventArgs e){e.Cancel=true;};
                core.LaunchingExternalUriScheme+=delegate(object sender,CoreWebView2LaunchingExternalUriSchemeEventArgs e){e.Cancel=true;};
                core.NewWindowRequested+=delegate(object sender,CoreWebView2NewWindowRequestedEventArgs e){
                    e.Handled=true;
                    if(web&&e.IsUserInitiated&&AllowedNetwork(tab,e.Uri))core.Navigate(e.Uri);
                };
                core.NavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
                    if(!web){e.Cancel=e.Uri!="about:blank"&&FindAsset(e.Uri)==null;return;}
                    bool explicitLoad=tab.GoingThroughHistory||e.Uri==tab.ExplicitAddress;
                    tab.GoingThroughHistory=false;tab.ExplicitAddress="";
                    if(e.Uri=="about:blank"){tab.ActiveLocalOrigin="";return;}
                    Uri url;
                    if(!WebUrl(e.Uri,out url)){e.Cancel=true;return;}
                    string address=Local(url)?url.GetLeftPart(UriPartial.Authority):"";
                    if(address.Length>0&&address!=tab.ActiveLocalOrigin&&(!explicitLoad||!tab.LocalOrigins.Contains(address))){e.Cancel=true;return;}
                    tab.ActiveLocalOrigin=address;
                };
                core.FrameNavigationStarting+=delegate(object sender,CoreWebView2NavigationStartingEventArgs e){
                    if(web)e.Cancel=e.Uri!="about:blank"&&!AllowedNetwork(tab,e.Uri);
                };
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
                core.WebResourceRequested+=delegate(object sender,CoreWebView2WebResourceRequestedEventArgs e){
                    if(web&&AllowedNetwork(tab,e.Request.Uri))return;
                    PreviewFile file=web?null:FindAsset(e.Request.Uri);
                    if(!web){
                        if(file!=null&&file.OfficeFormat!=null){e.Response=OfficePage(env,file);return;}
                        var script=OfficeScript(env,e.Request.Uri);
                        if(script!=null){e.Response=script;return;}
                    }
                    if(file!=null){
                        string imageScope=imageReaders.ContainsKey(assetKey)?" https://"+Assets+"/"+assetKey+"/":"";
                        e.Response=Response(env,file,e.Request.Headers,imageScope);
                    }else if(!web&&e.ResourceContext==CoreWebView2WebResourceContext.Image){
                        e.Response=FindImage(env,e.Request.Uri);
                    }else e.Response=Blocked(env);
                };
                if(web){
                    core.SourceChanged+=delegate{Notify(key,tab,core,null);};
                    core.DocumentTitleChanged+=delegate{Notify(key,tab,core,null);};
                    core.HistoryChanged+=delegate{Notify(key,tab,core,null);};
                    core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){Notify(key,tab,core,e.IsSuccess||e.WebErrorStatus==CoreWebView2WebErrorStatus.OperationCanceled?null:"网页加载失败（"+e.WebErrorStatus+"）");};
                }else{
                    await core.AddScriptToExecuteOnDocumentCreatedAsync(HtmlPreviewStyle);
                    if(disposed)throw new ObjectDisposedException("PreviewHost");
                    asset=view;
                    core.DocumentTitleChanged+=delegate{
                        var file=FindAsset(core.Source);
                        if(file==null||file.OfficeFormat==null)return;
                        string title=core.DocumentTitle;
                        if(title==file.OfficeLabel+" 文档已加载")NotifyAsset(core,true,null);
                        if(title==file.OfficeLabel+" 文档无法显示")NotifyAsset(core,false,file.OfficeLabel+" 文档无法显示。");
                    };
                    core.NavigationCompleted+=delegate(object sender,CoreWebView2NavigationCompletedEventArgs e){
                        var file=FindAsset(core.Source);
                        if(file==null||file.OfficeFormat!=null&&e.IsSuccess)return;
                        NotifyAsset(core,e.IsSuccess,e.IsSuccess?null:"无法预览此文件（"+e.WebErrorStatus+"）");
                    };
                }
                return view;
            }catch{view.Dispose();throw;}
        }

        void Notify(string key,BrowserTab tab,CoreWebView2 core,string error){
            if(tab.Closed)return;
            Post(new {@event="preview-state",id=key,navigation=tab.Navigation,url=core.Source,title=core.DocumentTitle,
                back=core.CanGoBack,forward=core.CanGoForward,error});
        }
        void NotifyAsset(CoreWebView2 core,bool ready,string error){
            Post(new {@event="preview-file-state",id=assetKey,title=core.DocumentTitle,ready,error});
        }
        void Post(object value){
            if(disposed||shell.IsDisposed||shell.CoreWebView2==null||!DesktopForm.IsTrustedPage(shell.CoreWebView2.Source))return;
            var json=new System.Web.Script.Serialization.JavaScriptSerializer();
            shell.CoreWebView2.PostWebMessageAsJson(json.Serialize(value));
        }

        PreviewFile FindAsset(string address){
            Uri url;PreviewFile file;
            if(!Uri.TryCreate(address,UriKind.Absolute,out url)||url.Scheme!="https"||!url.IsDefaultPort||url.UserInfo.Length!=0||url.Host!=Assets)return null;
            var parts=url.AbsolutePath.Split('/');
            return parts.Length==3&&parts[1]==assetKey&&files.TryGetValue(parts[1],out file)&&
                url.Query==(file.IsHtml?HtmlQuery:"")&&Uri.UnescapeDataString(parts[2])==file.Name?file:null;
        }
        CoreWebView2WebResourceResponse OfficeScript(CoreWebView2Environment env,string address){
            PreviewFile file;
            if(!files.TryGetValue(assetKey,out file)||file.OfficeFormat==null)return null;
            bool word=file.OfficeFormat=="docx";
            string prefix=word?"/_word/":"/_slides/";
            Uri url;
            if(!Uri.TryCreate(address,UriKind.Absolute,out url)||url.Scheme!="https"||url.Host!=Assets||!url.IsDefaultPort||url.UserInfo.Length!=0||
                url.Query.Length!=0||!url.AbsolutePath.StartsWith(prefix,StringComparison.Ordinal))return null;
            string name=url.AbsolutePath.Substring(prefix.Length);
            if(!(word?WordScripts:SlideScripts).Contains(name))return null;
            string script=Path.Combine(word?wordDir:slidesDir,name);
            if(!File.Exists(script))return null;
            byte[] bytes=File.ReadAllBytes(script);
            return env.CreateWebResourceResponse(new MemoryStream(bytes,false),200,"OK",
                "Content-Type: text/javascript; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
        }
        CoreWebView2WebResourceResponse OfficePage(CoreWebView2Environment env,PreviewFile file){
            bool word=file.OfficeFormat=="docx";
            string template=Path.Combine(word?wordDir:slidesDir,"viewer.html");
            if(!File.Exists(template))return env.CreateWebResourceResponse(null,500,"Preview unavailable","Content-Length: 0");
            string nonce=Guid.NewGuid().ToString("N");
            string html=File.ReadAllText(template).Replace("__OFFICE_NONCE__",nonce).Replace("__OFFICE_BYTES__",Convert.ToBase64String(file.Bytes));
            byte[] data=Encoding.UTF8.GetBytes(html);
            return env.CreateWebResourceResponse(new MemoryStream(data,false),200,"OK",
                "Content-Type: text/html; charset=utf-8\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\n"+
                "Content-Security-Policy: sandbox allow-scripts; default-src 'none'; script-src 'nonce-"+nonce+"'; "+
                "style-src 'unsafe-inline'; img-src data: blob:; font-src data: blob:; form-action 'none'; base-uri 'none'");
        }

        static CoreWebView2WebResourceResponse Blocked(CoreWebView2Environment env){
            return env.CreateWebResourceResponse(null,403,"Blocked","Content-Length: 0");
        }

        CoreWebView2WebResourceResponse FindImage(CoreWebView2Environment env,string address){
            Uri url;Func<string,FileStream> read;
            if(!imageReaders.TryGetValue(assetKey,out read)||!Uri.TryCreate(address,UriKind.Absolute,out url)||
               url.Scheme!="https"||!url.IsDefaultPort||url.UserInfo!=""||url.Host!=Assets||url.Query!="")return Blocked(env);
            string prefix="/"+assetKey+"/";
            if(!url.AbsolutePath.StartsWith(prefix,StringComparison.Ordinal))return Blocked(env);
            string path=PreviewFile.ImagePath(url.AbsolutePath.Substring(prefix.Length));
            if(path==null)return Blocked(env);
            try{
                using(var input=read(path)){
                    if(input.Length>WebImage.MaxBytes)return Blocked(env);
                    var image=PreviewFile.Read(path,input);
                    return env.CreateWebResourceResponse(new MemoryStream(image.Bytes,false),200,"OK",
                        "Content-Type: "+image.Media+"\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nContent-Length: "+image.Bytes.Length);
                }
            }catch(IOException){return Blocked(env);}
            catch(UnauthorizedAccessException){return Blocked(env);}
            catch(ArgumentException){return Blocked(env);}
        }

        static CoreWebView2WebResourceResponse Response(CoreWebView2Environment env,PreviewFile file,CoreWebView2HttpRequestHeaders headers,string imageScope){
            var bytes=file.Bytes;int begin=0,last=bytes.Length-1,status=200;
            string info="Content-Type: "+file.Media+"\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nAccept-Ranges: bytes";
            // Let inline scripts handle submit events while form-action blocks all submissions.
            if(file.IsHtml)info+="\r\nContent-Security-Policy: sandbox allow-scripts allow-forms; script-src 'unsafe-inline'; "+
                "default-src 'none'; img-src data:"+imageScope+"; style-src 'unsafe-inline'; font-src data:; form-action 'none'; base-uri 'none'";
            if(headers.Contains("Range")){
                var match=Regex.Match(headers.GetHeader("Range"),@"\Abytes=(\d*)-(\d*)\z");
                int first,end;
                if(match.Success&&Int32.TryParse(match.Groups[1].Value,out first)&&first<bytes.Length){
                    begin=first;if(Int32.TryParse(match.Groups[2].Value,out end))last=Math.Min(last,end);
                }else if(match.Success&&match.Groups[1].Value==""&&Int32.TryParse(match.Groups[2].Value,out end)&&end>0)
                    begin=Math.Max(0,bytes.Length-end);
                else last=-1;
                if(last<begin)return env.CreateWebResourceResponse(null,416,"Range Not Satisfiable","Content-Range: bytes */"+bytes.Length);
                status=206;info+="\r\nContent-Range: bytes "+begin+"-"+last+"/"+bytes.Length;
            }
            int count=last-begin+1;
            return env.CreateWebResourceResponse(new MemoryStream(bytes,begin,count,false),status,status==206?"Partial Content":"OK",info+"\r\nContent-Length: "+count);
        }

        public void Dispose(){
            if(disposed)return;disposed=true;files.Clear();imageReaders.Clear();
            office.Dispose();
            foreach(string key in browsers.Keys.ToArray())CloseWeb(key);
            if(asset!=null&&!asset.IsDisposed)asset.Dispose();
        }
    }
}
