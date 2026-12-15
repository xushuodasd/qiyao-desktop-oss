using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace Qiyao
{
    // Each request is performed only in response to an explicit desktop action.
    // The browser never receives stored secrets or service access tokens.
    public sealed partial class NetworkServices : IDisposable
    {
        const int MaxBytes = 4 * 1024 * 1024;
        const string FeishuApi = "https://open.feishu.cn/open-apis/";
        readonly string settingsPath;
        readonly HttpClient http;
        readonly TimeSpan streamIdleTimeout, streamTotalTimeout;
        readonly object configLock = new object();
        readonly object pendingLock = new object();
        readonly Dictionary<string, CancellationTokenSource> pending = new Dictionary<string, CancellationTokenSource>();
        readonly CancellationTokenSource stopping = new CancellationTokenSource();
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        public NetworkServices(string dataDir) : this(dataDir, new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) { }

        internal NetworkServices(string dataDir, HttpMessageHandler handler,Action<Uri> oauthBrowser=null,
            TimeSpan? streamIdleTimeout=null,TimeSpan? streamTotalTimeout=null)
        {
            Directory.CreateDirectory(dataDir);
            settingsPath = Path.Combine(dataDir, "connections.v1.dpapi");
            http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            this.streamIdleTimeout=streamIdleTimeout??TimeSpan.FromMinutes(3);
            this.streamTotalTimeout=streamTotalTimeout??TimeSpan.FromMinutes(30);
            openMcpBrowser=oauthBrowser??OpenMcpBrowser;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        static Map Obj(params object[] fields)
        {
            var m = new Map();
            for (int i = 0; i < fields.Length; i += 2) m[(string)fields[i]] = fields[i + 1];
            return m;
        }
        static object Get(Map m, string key) { object v; return m != null && m.TryGetValue(key, out v) ? v : null; }
        static Map Sub(Map m, string key) { return Get(m, key) as Map; }
        static string Str(Map m, string key) { return Get(m, key) as string ?? ""; }
        static int Int(Map m, string key) { int v; return int.TryParse(Convert.ToString(Get(m, key), CultureInfo.InvariantCulture), out v) ? v : -1; }
        static bool Flag(Map m, string key) { return object.Equals(Get(m, key), true); }
        static IList List(Map m, string key) { return Get(m, key) as IList ?? new object[0]; }
        static JavaScriptSerializer Codec() { return new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 72 }; }
        static Map Decode(string s)
        {
            try { var m = Codec().DeserializeObject(s) as Map; if (m != null) return m; }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            throw Error("服务返回的 JSON 格式无效。");
        }
        static InvalidOperationException Error(string message) { return new InvalidOperationException(message); }
        static string Required(string val, string label, int max)
        {
            if (string.IsNullOrWhiteSpace(val) || val.Length > max) throw Error("请检查" + label + "，该项为空或过长。");
            return val;
        }
        static Uri Endpoint(string str)
        {
            Uri u;
            if (str.Length > 4096 || !Uri.TryCreate(str.Trim(), UriKind.Absolute, out u) ||
                !string.IsNullOrEmpty(u.UserInfo) || !string.IsNullOrEmpty(u.Fragment) || u.Query != "" ||
                (u.Scheme != "https" && !(u.Scheme == "http" && u.IsLoopback)))
                throw Error("服务地址应为 HTTPS 或本机 HTTP，且不能包含凭据、查询参数或片段。");
            return u;
        }
        Map ReadSettings()
        {
            if (!File.Exists(settingsPath)) return Obj("version", 1, "gateway", Obj(), "ai", Obj(), "feishu", Obj(), "wecom", Obj());
            try {
                if (new FileInfo(settingsPath).Length > 256 * 1024) throw new InvalidDataException();
                byte[] bytes = ProtectedData.Unprotect(File.ReadAllBytes(settingsPath), null, DataProtectionScope.CurrentUser);
                try {
                    var result = Decode(Utf8.GetString(bytes));
                    if (Int(result, "version") != 1 || new []{"ai","feishu","wecom"}.Any(k => Sub(result,k)==null)) throw new InvalidDataException();
                    if (Sub(result,"gateway")==null) result["gateway"]=Obj();
                    return result;
                } finally { Array.Clear(bytes, 0, bytes.Length); }
            } catch (Exception) { throw Error("连接设置无法解密或读取。请使用创建配置的 Windows 账户，或从备份恢复连接设置。"); }
        }
        static Map PublicSettings(Map all)
        {
            var a = ActiveProvider(all); var f = Sub(all, "feishu"); var w = Sub(all, "wecom");
            var gateway=Sub(all,"gateway");
            return Obj("gateway",Obj("baseUrl",Str(gateway,"baseUrl"),"hasSecret",Str(gateway,"secret").Length>0), "ai", PublicProvider(a), "modelProviders",ModelProviders(all).Select(PublicProvider).ToArray(),"activeProviderId",ActiveProviderId(all),
                "feishu",Obj("appId",Str(f,"appId"),"region",FeishuRegion(f),"hasSecret",Str(f,"secret").Length>0),
                "wecom",Obj("corpId",Str(w,"corpId"),"hasSecret",Str(w,"secret").Length>0));
        }
        static void SetField(Map dst, Map input, string name, int length)
        {
            if (!input.ContainsKey(name)) return;
            var v = Str(input,name).Trim();
            if (v.Length > length || v.Any(char.IsControl)) throw Error("设置字段包含不支持的字符或过长。");
            dst[name] = v;
        }
        object Settings(Map patch)
        {
            lock (configLock) {
                var all = ReadSettings();
                if (patch==null) return PublicSettings(all);
                var providerPatch=Sub(patch,"provider");
                if(providerPatch!=null)UpdateProvider(all,providerPatch);
                foreach (string group in new []{"ai","feishu","wecom","gateway"}) {
                    var input=Sub(patch,group); if(input==null)continue;
                    var dst=group=="ai"&&all.ContainsKey("modelProviders")?FindProvider(all,ActiveProviderId(all)):Sub(all,group);
                    if(dst==null)throw Error("请先添加模型提供商。");
                    bool endpointGroup=group=="ai"||group=="gateway";
                    string identity=endpointGroup?"baseUrl":group=="feishu"?"appId":"corpId";
                    string secret=group=="ai"?"key":"secret";
                    string before=Str(dst,identity);
                    string region=group=="feishu"?FeishuRegion(dst):"";
                    SetField(dst,input,identity,endpointGroup?2048:256);
                    if(endpointGroup) {
                        if(Str(dst,identity)!="") dst[identity]=Endpoint(Str(dst,identity)).AbsoluteUri.TrimEnd('/');
                        if(group=="ai")SetField(dst,input,"model",256);
                    }
                    if(group=="feishu"&&input.ContainsKey("region")){
                        string value=Str(input,"region");
                        if(value!="feishu"&&value!="lark")throw Error("请选择飞书或 Lark。");
                        dst["region"]=value;
                    }
                    if(before!=Str(dst,identity)||(group=="feishu"&&region!=FeishuRegion(dst)))dst.Remove(secret);
                    if(!string.IsNullOrWhiteSpace(Str(input,secret)))SetField(dst,input,secret,8192);
                    if(Flag(input,secret=="key"?"clearKey":"clearSecret"))dst.Remove(secret);
                    if(group=="ai"&&all.ContainsKey("modelProviders")&&input.ContainsKey("model")){
                        var models=ProviderModels(dst);
                        var model=ResolveModel(dst,Str(dst,"model"));
                        if(model==null&&Str(dst,"model").Length>0)models.Add(Obj("id",Str(dst,"model"),"vision",false));
                        dst["models"]=models;all["activeModel"]=Str(dst,"model");
                    }
                }
                WriteSettings(all);
                return PublicSettings(all);
            }
        }
        void WriteSettings(Map all){
            string tmp=settingsPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            byte[] raw=Utf8.GetBytes(Codec().Serialize(all));
            try {
                if(raw.Length>250*1024)throw Error("连接配置已达到本机存储上限。");
                var cipher=ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser);
                using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { fs.Write(cipher,0,cipher.Length);fs.Flush(true); }
                if(File.Exists(settingsPath))File.Replace(tmp,settingsPath,null);else File.Move(tmp,settingsPath);
            } finally {Array.Clear(raw,0,raw.Length);if(File.Exists(tmp))File.Delete(tmp);}
        }

        public Task<object> DispatchAsync(string method,Map args,Action<string> progress=null){
            return DispatchAsync(method,args,progress,null);
        }
        public async Task<object> DispatchAsync(string method, Map args, Action<string> progress,Action<string> phase)
        {
            args=args??new Map();
            if(method=="image.store")return StoreChatImage(args);
            if(method=="image.load")return Obj("url",LoadChatImage(Str(args,"id")));
            if(method=="ai.officialArtifact")return LoadOfficialArtifact(Str(args,"id"));
            if(method=="config.get")return Settings(null);
            if(method=="config.set")return Settings(args);
            if(method=="usage.read")return Obj("entries", officialUsage.Public());
            if(method.StartsWith("mcp.oauth.",StringComparison.Ordinal))return await McpOAuth(method,args).ConfigureAwait(false);
            if(method=="ai.cancel") {
                CancellationTokenSource run;bool cancelled;
                lock(pendingLock){cancelled=pending.TryGetValue(Str(args,"requestId"),out run);if(cancelled)run.Cancel();}
                return Obj("cancelled",cancelled);
            }
            bool chat=method=="ai.chat";
            bool officialChat=chat&&args.ContainsKey("officialModel")&&!args.ContainsKey("workflowModel");
            bool official=officialChat||method=="ai.officialInvoke"||method=="ai.officialStatus";
            bool tracked=chat||official||method=="web.search"||method=="web.image.search";
            bool providerStream=chat&&!official&&Flag(args,"stream");
            string id=tracked?Required(Str(args,"requestId"),"请求编号",128):null;
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stopping.Token)) {
                if(!providerStream)timeout.CancelAfter(TimeSpan.FromSeconds(chat||method=="ai.officialInvoke"?180:method=="ai.models"?20:method.StartsWith("mcp.", StringComparison.Ordinal)?30:60));
                if(tracked)lock(pendingLock){if(pending.ContainsKey(id))throw Error("请求编号重复。");pending.Add(id,timeout);}
                try {
                    if(official) return await OfficialModelAsync(method,args,timeout.Token,progress,phase).ConfigureAwait(false);
                    Map settings;
                    lock(configLock) settings=ReadSettings();
                    if(method=="web.search")return await LiveSearch(args,timeout.Token).ConfigureAwait(false);
                    if(method=="web.image.search")return await SearchImages(args,timeout.Token).ConfigureAwait(false);
                    if(method=="ai.models")return await ListProviderModels(settings,args,timeout.Token).ConfigureAwait(false);
                    if(method=="ai.test"||chat){
                        string scope=args.ContainsKey("workflowModel")?"workflowModel":"chatModel";
                        var scopedModel=Sub(args,scope);
                        bool scoped=chat&&args.ContainsKey(scope);
                        string providerId=scoped?Required(Str(scopedModel,"providerId"),"模型提供商",128):chat?"":Str(args,"providerId");
                        var provider=providerId.Length==0?ActiveProvider(settings):FindProvider(settings,providerId);
                        if(provider==null)throw Error("找不到该模型提供商。");
                        if(providerId.Length>0){
                            string modelId=scoped?Required(Str(scopedModel,"modelId"),"模型 ID",256):Str(args,"modelId");
                            var model=ResolveModel(provider,modelId);
                            if(model==null)throw Error("该模型未保存在此提供商中。");
                            provider=ModelConnection(provider,model);
                        }
                        if(providerStream)return await TimedProviderStream(provider,args,timeout.Token,progress,phase).ConfigureAwait(false);
                        return await Chat(provider,args,!chat,timeout.Token,progress,phase).ConfigureAwait(false);
                    }
                    if(method=="mcp.discover"||method=="mcp.call")return await Mcp(args,method=="mcp.call",timeout.Token).ConfigureAwait(false);
                    if(method=="gateway.test"||method=="gateway.read")return await Gateway(Sub(settings,"gateway"),args,method=="gateway.test",timeout.Token).ConfigureAwait(false);
                    if(method=="crossref.search"){
                        string query=Required(Str(args,"query"),"论文标题或关键词",300);
                        var response=await Json(HttpMethod.Get,"https://api.crossref.org/works?rows=5&select=title,author,published,DOI&query.bibliographic="+Uri.EscapeDataString(query),null,null,timeout.Token).ConfigureAwait(false);
                        var message=Sub(response,"message");
                        if(!(Get(message,"items") is IList))throw Error("Crossref 返回了无法读取的检索结果。");
                        return List(message,"items");
                    }
                    if(method=="wecom.test")return await Wecom(Sub(settings,"wecom"),timeout.Token).ConfigureAwait(false);
                    if(method=="feishu.test"||method=="feishu.read"||method=="feishu.update") {
                        if(method=="feishu.update"&&!Flag(args,"confirmed"))throw Error("请先确认需要写回的飞书段落。");
                        var feishu=Sub(settings,"feishu");
                        if(method!="feishu.test"&&FeishuRegion(feishu)!="feishu")throw Error("历史飞书副本只使用中国版飞书连接。");
                        string token=await FeishuToken(feishu,timeout.Token,FeishuApiFor(FeishuRegion(feishu))).ConfigureAwait(false);
                        if(method=="feishu.test")return Obj("ok",true);
                        string docId=DocumentId(Str(args,"document"));
                        if(method=="feishu.read")return (await ReadDocument(docId,token,timeout.Token).ConfigureAwait(false)).Public();
                        return await UpdateDocument(docId,token,args,timeout.Token).ConfigureAwait(false);
                    }
                    throw Error("未知的网络操作。");
                } catch(OperationCanceledException){if(official||chat)throw new ModelRequestException("cancelled_or_timeout");throw Error("操作已取消或超时。");}
                  catch(FormatException){throw Error("服务地址、凭据或响应头的格式无效。");}
                  catch(HttpRequestException error){if(chat)throw ModelRequestException.FromConnection(error,timeout.Token);throw Error("未能连接到服务。请检查地址、网络和 TLS 证书，再重试。");}
                  catch(IOException error){if(chat)throw ModelRequestException.FromConnection(error,timeout.Token);throw Error("服务连接已中断。请检查网络，再重试。");}
                  catch(ObjectDisposedException){throw Error("操作已取消或连接已关闭。");}
                finally{if(tracked)lock(pendingLock)pending.Remove(id);}
            }
        }
        sealed class RemoteHttpException : InvalidOperationException
        {
            public readonly int Status;
            public RemoteHttpException(int status, string message) : base(message) { Status = status; }
        }

        static RemoteHttpException HttpFailure(HttpStatusCode code)
        {
            int n=(int)code;
            string hint=n==401||n==403?"请核对凭据和所需权限。":n==404?"请核对服务地址、模型名称或文档权限。":
                n==409||n==412?"数据版本已变化，请重新读取后核对。":n==429?"请求过于频繁，请稍后再试。":
                n>=300&&n<400?"服务返回了重定向，请直接填写最终 HTTPS 地址。":"请检查服务配置或稍后重试。";
            return new RemoteHttpException(n, "远程服务返回 HTTP "+n+"。"+hint);
        }
        static HttpRequestMessage Request(HttpMethod method,Uri uri, object payload,string bearer)
        {
            var req=new HttpRequestMessage(method,uri);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if(!string.IsNullOrEmpty(bearer))req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",bearer);
            if(payload!=null)req.Content=new StringContent(Codec().Serialize(payload),Utf8,"application/json");
            return req;
        }
        static async Task<string> Body(HttpResponseMessage res,CancellationToken ct)
        {
            if(res.Content.Headers.ContentLength>MaxBytes)throw Error("响应过大，请缩小请求范围。");
            using(var reg=ct.Register(res.Dispose))
            using(var input=await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using(var mem=new MemoryStream()){
                var buf=new byte[8192];int n;
                while((n=await input.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false))>0){
                    if(mem.Length+n>MaxBytes)throw Error("响应过大，请缩小请求范围。");mem.Write(buf,0,n);
                }
                return Utf8.GetString(mem.ToArray()).TrimStart('\uFEFF');
            }
        }
        async Task<Map> Json(HttpMethod method,string url,object payload,string bearer,CancellationToken ct)
        {
            using(var req=Request(method,new Uri(url),payload,bearer))
            using(var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                if(!res.IsSuccessStatusCode)throw HttpFailure(res.StatusCode);
                return Decode(await Body(res,ct).ConfigureAwait(false));
            }
        }
        async Task<object> Gateway(Map config, Map args, bool test, CancellationToken ct)
        {
            string root=Endpoint(Required(Str(config,"baseUrl"),"设置中的应用网关地址",2048)).AbsoluteUri.TrimEnd('/');
            string token=Str(config,"secret");
            if(test){
                var info=await Json(HttpMethod.Get,root+"/v1/actions?service=github",null,token,ct).ConfigureAwait(false);
                if(!Flag(info,"success")||!info.ContainsKey("data"))throw Error("该地址没有返回 OpenConnector 动作目录。");
                return Obj("ok",true);
            }
            string service=Str(args,"service"), query=Required(Str(args,"query"),"查询内容",service=="feishu"?30:500).Trim();
            string action;
            Map input;
            switch(service){
                case "github": action="github.search_repositories";input=Obj("query",query,"perPage",5);break;
                case "feishu": action="feishu.search_documents";input=Obj("query",query,"pageSize",5);break;
                case "notion": action="notion.search";input=Obj("query",query,"pageSize",5);break;
                case "gmail": action="gmail.search_threads";input=Obj("query",query,"maxResults",5);break;
                case "hackernews":
                    int item;
                    if(!int.TryParse(query,out item)||item<=0)throw Error("请输入 Hacker News 帖子的数字编号。");
                    action="hackernews.get_item";input=Obj("id",item);break;
                default: throw Error("没有登记这个网关查询。");
            }
            var reply=await Json(HttpMethod.Post,root+"/v1/actions/"+action,Obj("input",input),token,ct).ConfigureAwait(false);
            if(!Flag(reply,"success")||!reply.ContainsKey("data"))throw Error("查询失败，请检查网关版本、默认连接和账号的读取权限。");
            return Get(reply,"data");
        }
        static void AddWorkflowModelSettings(Map payload,Map args)
        {
            var parameters=Sub(args,"completionParams");
            if(parameters!=null)foreach(var entry in parameters){
                var key=entry.Key;
                if(key!="temperature"&&key!="top_p"&&key!="max_tokens")throw Error("工作流包含未知模型参数。");
                double number;
                if(entry.Value is bool||!double.TryParse(Convert.ToString(entry.Value,CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture,out number)
                    ||Double.IsNaN(number)||Double.IsInfinity(number)||number<0||number>(key=="temperature"?2:key=="top_p"?1:128000)
                    ||(key=="max_tokens"&&(number<1||Math.Truncate(number)!=number)))throw Error("工作流模型参数无效："+key);
                payload[key]=key=="max_tokens"?(object)(int)number:number;
            }
            var schema=Sub(args,"outputSchema");
            if(schema!=null){
                if(Str(schema,"type")!="object"||Codec().Serialize(schema).Length>16000)throw Error("结构化输出需要有效的对象 Schema，长度上限为 16,000 字符。");
                payload["response_format"]=Obj("type","json_schema","json_schema",Obj("name","workflow_result","schema",schema));
            }
        }
        async Task<object> TimedProviderStream(Map provider,Map args,CancellationToken cancel,Action<string> progress,Action<string> phase)
        {
            using(var idle=new CancellationTokenSource(streamIdleTimeout))
            using(var total=new CancellationTokenSource(streamTotalTimeout))
            using(var request=CancellationTokenSource.CreateLinkedTokenSource(cancel,idle.Token,total.Token)){
                try{
                    var result=await Chat(provider,args,false,request.Token,progress,phase,
                        ()=>idle.CancelAfter(streamIdleTimeout)).ConfigureAwait(false);
                    request.Token.ThrowIfCancellationRequested();
                    return result;
                }catch(Exception){
                    // Cancelling a response stream on .NET Framework can close it with
                    // IOException or ObjectDisposedException instead of OperationCanceledException.
                    if(cancel.IsCancellationRequested)throw Error("模型请求已取消。");
                    if(total.IsCancellationRequested)throw Error("模型回复超过单次请求的总时限。");
                    if(idle.IsCancellationRequested)throw Error("模型回复超时：长时间没有收到正文、推理或工具调用增量。");
                    throw;
                }
            }
        }

        async Task<object> Chat(Map config,Map args,bool test,CancellationToken ct,Action<string> progress,Action<string> phase,Action streamProgress=null)
        {
            Uri endpoint=Endpoint(Required(Str(config,"baseUrl"),"模型服务地址",2048));
            string url=endpoint.AbsoluteUri.TrimEnd('/');
            if(!url.EndsWith("/chat/completions",StringComparison.OrdinalIgnoreCase))url+="/chat/completions";
            string model=Required(Str(config,"model"),"模型名称",256);
            if((args.ContainsKey("expectedModel") && Str(args,"expectedModel")!=model) ||
                (args.ContainsKey("expectedBaseUrl") && Str(args,"expectedBaseUrl")!=Str(config,"baseUrl")) ||
                (args.ContainsKey("expectedProviderId") && Str(args,"expectedProviderId")!=Str(config,"id")))
                throw Error("模型连接已变更，请重新核对本次上下文。");
            bool pi=!test && Flag(args,"piTurn");
            bool guardToolText=!test&&(pi||Flag(args,"guardToolText"));
            var declarations=pi&&List(args,"tools").Count>0?PiDeclarations(args):null;
            var payload=Obj("model",model,"stream",!test&&Flag(args,"stream"));
            AddWorkflowModelSettings(payload,args);
            var messages=new List<object>();
            bool visionTest=test&&Flag(args,"vision")&&Flag(config,"vision");
            if(visionTest)messages.Add(Obj("role","user","content",new[]{
                Obj("type","text","text","图片是什么颜色？只回答颜色。"),
                Obj("type","image_url","image_url",Obj("url","data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAwAAAAMCAIAAADZF8uwAAAAFUlEQVR4nGP4z8BAEBFWMapoABQBAPuQj3FCf3VbAAAAAElFTkSuQmCC"))
            }));
            else if(test)messages.Add(Obj("role","user","content","Reply OK."));
            else messages=ChatMessages(args,config,payload,declarations,pi,guardToolText);
            bool streaming=!test && Flag(args,"stream");
            payload["messages"]=messages;
            if(declarations!=null)payload["tools"]=declarations;
            Map reply;
            using(var req=Request(HttpMethod.Post,new Uri(url),payload,Str(config,"key"))){
                if(pi&&args.ContainsKey("idempotencyKey")){
                    Guid key;
                    if(!Guid.TryParseExact(Str(args,"idempotencyKey"),"D",out key))throw Error("模型请求的幂等编号无效。");
                    req.Headers.Add("Idempotency-Key",key.ToString("D"));
                }
                if(streaming)req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                using(var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                    if(!res.IsSuccessStatusCode)throw HttpFailure(res.StatusCode);
                    var type=res.Content.Headers.ContentType;
                    if(streaming&&type!=null && String.Equals(type.MediaType,"text/event-stream",StringComparison.OrdinalIgnoreCase))
                        return await StreamAnswer(res,model,progress,ct,pi,phase,guardToolText,streamProgress:streamProgress).ConfigureAwait(false);
                    reply=Decode(await Body(res,ct).ConfigureAwait(false));
                }
            }
            return ChatAnswer(reply,model,pi,guardToolText,test,visionTest);
        }

        List<object> ChatMessages(Map args,Map config,Map payload,IList declarations,bool pi,bool guardToolText,List<Map> officialAttachments=null)
        {
            var messages=new List<object>();int chars=0,imageCount=0;
            var source=List(args,"messages");
            int currentTaskStart=-1;
            if(pi&&args.ContainsKey("piCurrentTaskStart")){
                currentTaskStart=Int(args,"piCurrentTaskStart");
                if(currentTaskStart<0||currentTaskStart>=source.Count||Str(source[currentTaskStart] as Map,"role")!="user")
                    throw Error("当前任务的上下文位置无效。");
            }
            var fitted=FitChatContext(source,config,payload,declarations,currentTaskStart);
            for(int i=0;i<fitted.Count;i++){
                var item=fitted[i];
                var m=item as Map;
                string role=Str(m,"role");
                if(guardToolText&&role=="assistant"){
                    var historyText=new ModelReplyText(true);
                    string safe=historyText.Append(Str(m,"content"),true);
                    if(historyText.Malformed){
                        if(String.IsNullOrWhiteSpace(safe)&&(!pi||List(m,"tool_calls").Count==0))continue;
                        m=new Map(m);m["content"]=safe;
                    }
                }
                if(role=="user"&&Get(m,"content") is IList){
                    chars+=Codec().Serialize(m).Length;
                    if(chars>350000||messages.Count>=150)throw Error("上下文过长。");
                    if(officialAttachments==null)messages.Add(Obj("role","user","content",UserContent(m,Flag(config,"vision"),ref imageCount)));
                    else messages.Add(Obj("role","user","content",OfficialImageMessage(m,officialAttachments,i==fitted.Count-1)));
                    continue;
                }
                if(pi){
                    var message=PiHistoryMessage(m);
                    if(officialAttachments!=null)message.Remove("reasoning_content");
                    chars+=Codec().Serialize(message).Length;
                    if(chars>350000||messages.Count>=150)throw Error("上下文过长。");
                    messages.Add(message);continue;
                }
                string body=Required(Str(m,"content"),"消息内容",300000);
                if(role!="user"&&role!="assistant"&&role!="system")throw Error("消息角色不受支持。");
                chars+=body.Length;
                if(chars>350000||messages.Count>=150)throw Error("上下文过长，请减少引用资料或新建对话。");
                messages.Add(Obj("role",role,"content",body));
            }
            if(messages.Count==0)throw Error("请先输入消息。");
            return messages;
        }

        static Map ChatAnswer(Map reply,string model,bool pi,bool guardToolText,bool test=false,bool visionTest=false)
        {
            var choices=List(reply,"choices");
            var msg=choices.Count>0?Sub(choices[0] as Map,"message"):null;
            string text=Str(msg,"content");
            if(text.Length==0)text=string.Concat(List(msg,"content").Cast<object>().Select(x=>Str(x as Map,"text")));
            string finish=Str(choices.Count>0?choices[0] as Map:null,"finish_reason");
            var replyText=new ModelReplyText(guardToolText);
            text=replyText.Append(text,true);
            if(replyText.Malformed){
                string responseModel=Str(reply,"model")==""?model:Str(reply,"model");
                return pi?PiReply(text,responseModel,new object[0],"",ModelReplyText.ProtocolError):
                    Obj("text",text,"model",responseModel,"usage",Sub(reply,"usage"),"finish",ModelReplyText.ProtocolError);
            }
            if(pi)return PiReply(text,Str(reply,"model")==""?model:Str(reply,"model"),List(msg,"tool_calls"),Str(msg,"reasoning_content"),finish);
            if(string.IsNullOrWhiteSpace(text)&&finish!="length"&&finish!="content_filter")throw Error("模型已响应，但没有返回可显示的文字。请检查模型与 Chat Completions 的兼容性。");
            if(visionTest&&!text.Contains("红")&&!Regex.IsMatch(text,@"\bred\b",RegexOptions.IgnoreCase))
                throw Error("模型回复了测试请求，但没有识别出测试图的颜色。请核对模型是否支持图片。");
            return test?Obj("ok",true,"model",model,"vision",visionTest):Obj("text",text,"model",Str(reply,"model")==""?model:Str(reply,"model"),"usage",Sub(reply,"usage"),"finish",finish);
        }

        static async Task<Map> StreamAnswer(HttpResponseMessage res,string model,Action<string> progress,CancellationToken ct,bool pi=false,Action<string> phase=null,bool guardToolText=false,bool official=false,Action streamProgress=null)
        {
            var toolParts=new PiFragments();string finish="",lastPhase="",eventType="";Map usage=null,settlement=null;
            IList sources=null;
            var text=new ModelReplyText(guardToolText);
            var data=new StringBuilder();
            bool finished=false;
            using(var reg=ct.Register(res.Dispose))
            using(var stream=await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using(var line=new MemoryStream()){
                var buf=new byte[8192];int received=0;
                while(!finished){
                    int count;
                    try{count=await stream.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false);}
                    catch(IOException){ct.ThrowIfCancellationRequested();if(received>0)throw new ModelRequestException("partial_response");throw;}
                    catch(HttpRequestException){ct.ThrowIfCancellationRequested();if(received>0)throw new ModelRequestException("partial_response");throw;}
                    if(count==0)throw new ModelRequestException(received>0?"partial_response":official?"stream_interrupted":"connection_interrupted");
                    for(int i=0;i<count && !finished;i++){
                        if(buf[i]!=10){
                            if(line.Length>=MaxBytes)throw Error("模型服务返回的单条流事件过大。");
                            line.WriteByte(buf[i]);continue;
                        }
                        string s=Utf8.GetString(line.ToArray()).TrimEnd('\r').TrimStart('\uFEFF');line.SetLength(0);
                        if(s.StartsWith("data:",StringComparison.Ordinal)){
                            if((long)data.Length+s.Length>MaxBytes)throw Error("模型服务返回的单条流事件过大。");
                            data.AppendLine(s.Substring(5).TrimStart(' '));continue;
                        }
                        if(official&&s.StartsWith("event:",StringComparison.Ordinal)){eventType=s.Substring(6).Trim();continue;}
                        if(s.Length!=0)continue;
                        string currentEvent=eventType;eventType="";
                        if(data.Length==0)continue;
                        string value=data.ToString().Trim();data.Clear();
                        if(streamProgress!=null&&value.Length==0)continue;
                        if(value=="[DONE]"){finished=true;break;}
                        var chunk=Decode(value);
                        if(official){
                            if(currentEvent=="error"||chunk.ContainsKey("error")){
                                var failure=CloudWorkbench.ModelError(chunk);
                                if(received>0&&(failure.Code=="stream_interrupted"||failure.Code=="service_unavailable"))
                                    throw new ModelRequestException("partial_response");
                                throw failure;
                            }
                            if(currentEvent=="deos"){
                                settlement=OfficialSettlement(chunk);
                                usage=Sub(chunk,"usage")??usage;
                            }
                            if(List(chunk,"sources").Count>0)sources=OfficialSources(chunk);
                            if(currentEvent!=""||text.Malformed)continue;
                        }
                        if(chunk.ContainsKey("error"))throw Error("模型服务返回流式错误，请核对配置与服务状态。");
                        usage=Sub(chunk,"usage")??usage;
                        var choices=List(chunk,"choices");
                        if(choices.Count==0)continue;
                        var choice=choices[0] as Map;
                        var delta=Sub(choice,"delta");
                        string part=Str(delta,"content");
                        int added=Utf8.GetByteCount(part)+(pi?toolParts.Append(delta):0);
                        if(!pi&&streamProgress!=null)added+=Utf8.GetByteCount(Str(delta,"reasoning_content"));
                        received+=added;
                        if(received>MaxBytes)throw Error("模型输出达到七曜的接收上限。");
                        if(added>0&&streamProgress!=null)streamProgress();
                        if(part.Length>0){
                            var visible=text.Append(part);
                            if(visible.Length>0&&progress!=null)progress(visible);
                            if(text.Malformed&&!official){finished=true;break;}
                        }
                        if(pi){
                            var calls=List(delta,"tool_calls");
                            string activity=calls.Count>0?"tool":Str(delta,"reasoning_content").Length>0?"thinking":"";
                            if(activity!=""&&activity!=lastPhase){
                                lastPhase=activity;if(phase!=null)phase(activity);
                            }
                        }
                        var reason=Str(choice,"finish_reason");
                        if(reason.Length>0)finish=reason;
                        finished=!official&&finish.Length>0;
                    }
                }
            }
            string tail=text.Append("",true);
            if(tail.Length>0&&progress!=null)progress(tail);
            if(text.Malformed)finish=ModelReplyText.ProtocolError;
            Map result;
            if(pi)result=PiReply(text.Text,model,text.Malformed?new object[0]:toolParts.Calls(),text.Malformed?"":toolParts.Reasoning.ToString(),finish);
            else{
                if(String.IsNullOrWhiteSpace(text.Text)&&finish!="length"&&finish!="content_filter"&&!text.Malformed)throw Error("模型没有返回可显示的正文。");
                result=Obj("text",text.Text,"model",model,"usage",usage,"finish",finish);
            }
            if(official)AddOfficialMetadata(result,usage,settlement,sources);
            return result;
        }

        // Ignore unrelated SSE notifications. Return as soon as the matching
        // response arrives, including from servers that leave the stream open.
        static async Task<Map> EventResult(HttpResponseMessage res,int id,CancellationToken ct)
        {
            using(var reg=ct.Register(res.Dispose))
            using(var stream=await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using(var line=new MemoryStream()){
                var data=new StringBuilder();var buf=new byte[4096];int total=0;
                while(true){
                    int count=await stream.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false);
                    if(count==0)break;
                    total+=count;if(total>MaxBytes)throw Error("MCP 事件流过大。");
                    for(int i=0;i<count;i++){
                        if(buf[i]!=10){line.WriteByte(buf[i]);continue;}
                        string s=Utf8.GetString(line.ToArray()).TrimEnd('\r').TrimStart('\uFEFF');line.SetLength(0);
                        if(s.StartsWith("data:",StringComparison.Ordinal)){data.AppendLine(s.Substring(5).TrimStart(' '));}
                        else if(s.Length==0&&data.Length>0){
                            var m=Decode(data.ToString());data.Clear();if(MatchesRpc(m,id))return m;
                        }
                    }
                }
            }
            throw Error("MCP 连接中断，服务没有返回此请求的响应。");
        }
        static bool MatchesRpc(Map reply,int id)
        {
            return Str(reply,"jsonrpc")=="2.0"&&Int(reply,"id")==id&&(reply.ContainsKey("result")||reply.ContainsKey("error"));
        }
        sealed class McpSession { public string Id="", Version="",AccessToken=""; }
        static void McpHeaders(HttpRequestMessage req,McpSession s)
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            if(s.Id!="")req.Headers.Add("Mcp-Session-Id",s.Id);
            if(s.Version!="")req.Headers.Add("MCP-Protocol-Version",s.Version);
        }
        async Task<Map> McpPost(Uri uri,McpSession session,int id,string method,object args,CancellationToken ct)
        {
            var body=Obj("jsonrpc","2.0","method",method);
            if(id!=0)body["id"]=id;if(args!=null)body["params"]=args;
            using(var req=Request(HttpMethod.Post,uri,body,session.AccessToken)){
                McpHeaders(req,session);
                using(var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                    if(!res.IsSuccessStatusCode)throw ReadMcpChallenge(res)??(Exception)HttpFailure(res.StatusCode);
                    if(id==0){
                        if(res.StatusCode!=HttpStatusCode.Accepted&&res.StatusCode!=HttpStatusCode.NoContent)throw Error("MCP 服务未按协议确认初始化通知。");
                        return new Map();
                    }
                    if(method=="initialize"){
                        IEnumerable<string> vals;
                        if(res.Headers.TryGetValues("Mcp-Session-Id",out vals)){
                            string s=vals.FirstOrDefault()??"";
                            if(s.Length>2048||s.Any(ch=>ch<33||ch>126))throw Error("MCP 服务返回了无效的会话标识。");
                            session.Id=s;
                        }
                    }
                    var mt=res.Content.Headers.ContentType;
                    Map m;
                    if(mt!=null&&string.Equals(mt.MediaType,"text/event-stream",StringComparison.OrdinalIgnoreCase))m=await EventResult(res,id,ct).ConfigureAwait(false);
                    else m=Decode(await Body(res,ct).ConfigureAwait(false));
                    if(!MatchesRpc(m,id))throw Error("MCP 响应与请求标识不匹配。");
                    if(Sub(m,"error")!=null)throw Error("MCP 请求失败，协议错误码 "+Int(Sub(m,"error"),"code")+"。");
                    var result=Sub(m,"result");if(result==null)throw Error("MCP 响应缺少结果。");return result;
                }
            }
        }
        async Task<object> Mcp(Map args,bool call,CancellationToken ct,Action<Map> beforeToolCall=null)
        {
            Uri url=Endpoint(Required(Str(args,"url"),"MCP 服务地址",2048));
            var session=new McpSession{AccessToken=Str(args,"connectorId").Length==0?"":await McpAccessToken(url,ct).ConfigureAwait(false)};
            if(call&&(!Flag(args,"confirmed")||string.IsNullOrWhiteSpace(Str(args,"name"))||Sub(args,"arguments")==null))
                throw Error("调用工具前，请核对服务、工具名称和具体参数。");
            if(call&&Codec().Serialize(Sub(args,"arguments")).Length>100000)throw Error("MCP 工具参数过大。");
            object output=null;
            ExceptionDispatchInfo failure=null;
            try{
                var init=await McpPost(url,session,1,"initialize",Obj("protocolVersion","2025-11-25","capabilities",new Map(),"clientInfo",Obj("name","qiyao-desktop","version","1.0.0")),ct).ConfigureAwait(false);
                string version=Str(init,"protocolVersion");
                if(version!="2025-11-25"&&version!="2025-06-18"&&version!="2025-03-26")throw Error("双方没有共同支持的 Streamable HTTP 协议版本。");
                session.Version=version;
                var caps=Sub(init,"capabilities");var info=Sub(init,"serverInfo");
                if(caps==null||info==null||Str(info,"name")=="")throw Error("MCP 初始化结果缺少服务信息或能力声明。");
                await McpPost(url,session,0,"notifications/initialized",null,ct).ConfigureAwait(false);
                var tools=new List<Map>();int lastId=1;
                if(caps.ContainsKey("tools")){
                    var seen=new HashSet<string>();string cursor="";int totalSchema=0;
                    do{
                        if(!seen.Add(cursor)||seen.Count>30)throw Error("MCP 工具目录过大或返回了重复分页。");
                        var page=await McpPost(url,session,++lastId,"tools/list",cursor==""?new Map():Obj("cursor",cursor),ct).ConfigureAwait(false);
                        if(!(Get(page,"tools") is IList))throw Error("MCP 工具目录格式无效。");
                        foreach(var raw in List(page,"tools")){
                            var m=raw as Map;string name=Required(Str(m,"name"),"MCP 工具名称",256);
                            var schema=Sub(m,"inputSchema")??new Map();
                            var description=Str(m,"description");if(description.Length>2048)description=description.Substring(0,2048);
                            totalSchema+=Codec().Serialize(schema).Length+description.Length;
                            if(tools.Count>=1000||totalSchema>1500000)throw Error("MCP 工具目录过大。");
                            tools.Add(Obj("name",name,"description",description,"inputSchema",schema));
                        }
                        cursor=Str(page,"nextCursor");
                    }while(cursor!="");
                }
                if(call){
                    string tool=Str(args,"name");
                    var selected=FindMcpAgentTool(Obj("tools",tools),tool);
                    if(beforeToolCall!=null)beforeToolCall(selected);
                    ct.ThrowIfCancellationRequested();
                    var r=await McpPost(url,session,++lastId,"tools/call",Obj("name",tool,"arguments",Sub(args,"arguments")),ct).ConfigureAwait(false);
                    output=McpPublicResult(r);
                }else output=Obj("serverName",Str(info,"name"),"protocolVersion",version,"tools",tools,"count",tools.Count);
            }catch(McpChallenge challenge){
                if(challenge.Status==401&&session.AccessToken.Length>0)InvalidateMcpAccess(url,session.AccessToken);
                if(call)failure=ExceptionDispatchInfo.Capture(challenge);
                else output=Obj("requiresAuthorization",true,"insufficientScope",challenge.Status==403);
            }catch(Exception ex){failure=ExceptionDispatchInfo.Capture(ex);}
            if(session.Id!=""&&!ct.IsCancellationRequested){
                    using(var cleanup=CancellationTokenSource.CreateLinkedTokenSource(ct))
                    using(var req=Request(HttpMethod.Delete,url,null,session.AccessToken)){
                        cleanup.CancelAfter(1500);McpHeaders(req,session);
                        try{using(await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,cleanup.Token).ConfigureAwait(false)){}}
                        catch(HttpRequestException){}catch(OperationCanceledException){}
                    }
            }
            if(failure!=null)failure.Throw();
            return output;
        }
        internal static Map FindMcpAgentTool(Map list,string name){
            var matches=List(list,"tools").OfType<Map>().Where(t=>Str(t,"name")==name).Take(2).ToArray();
            if(matches.Length==0)throw Error("此服务的当前目录未提供该工具，请重新发现工具。");
            if(matches.Length>1)throw Error("此服务返回了重复的工具名称，请联系服务提供方。");
            return matches[0];
        }
        internal static Map McpPublicResult(Map r){
            const int textLimit=40000, typedLimit=12000, partLimit=32;
            var text=new StringBuilder();
            var content=new List<Map>();
            var codec=Codec();
            int contentSize=2, partCount=0;
            bool truncated=false, textTruncated=false;
            foreach(var part in List(r,"content").OfType<Map>()){
                var type=Str(part,"type");
                var value=type=="text"?Str(part,"text"):"〔非文本工具结果〕";
                if(partCount++>0&&text.Length<textLimit)text.Append('\n');
                int remaining=textLimit-text.Length;
                text.Append(ClipMcpResultText(value,remaining));
                if(value.Length>remaining)textTruncated=true;
                if(content.Count>=partLimit||value.Length>typedLimit-contentSize){truncated=true;continue;}
                var item=type=="text"?Obj("type","text","text",value):McpResultContentSummary(part,type);
                int size=codec.Serialize(item).Length+1;
                if(contentSize+size>typedLimit){truncated=true;continue;}
                content.Add(item);
                contentSize+=size;
            }
            var result=Obj("isError",Flag(r,"isError"),"content",content.ToArray());
            var structured=Get(r,"structuredContent");
            if(structured!=null){
                string serialized=null;
                try{serialized=codec.Serialize(structured);}
                catch(InvalidOperationException){/* The readable receipt remains usable when serialization exceeds its limit. */}
                if(serialized!=null&&serialized.Length<=typedLimit)result["structuredContent"]=structured;
                else truncated=true;
                if(partCount==0){
                    if(serialized==null)text.Append("工具返回的结构化结果过大。");
                    else{
                        text.Append(ClipMcpResultText(serialized,textLimit));
                        textTruncated=serialized.Length>textLimit;
                    }
                }
            }
            if(partCount==0&&structured==null)text.Append("工具已返回，未提供文本结果。");
            if(textTruncated)text.Append("\n〔结果已截短〕");
            result["text"]=text.ToString();
            if(truncated||textTruncated)result["truncated"]=true;
            return result;
        }
        static string ClipMcpResultText(string value,int count){
            if(value.Length<=count)return value;
            if(count>0&&Char.IsHighSurrogate(value[count-1]))count--;
            return value.Substring(0,count);
        }
        static Map McpResultContentSummary(Map part,string type){
            switch(type){
                case "image": case "audio":
                    return Obj("type",type,"mimeType",ClipMcpResultText(Str(part,"mimeType"),128),"omitted",true);
                case "resource": case "resource_link":
                    return Obj("type",type,"name",ClipMcpResultText(Str(part,"name"),256),"omitted",true);
                default:
                    return Obj("type","unknown","omitted",true);
            }
        }
        static void CheckFeishu(Map response)
        {
            int code=Int(response,"code");
            if(code==0)return;
            throw Error("飞书接口错误 "+code+"。请核对应用权限、目标文档共享范围和当前版本。");
        }
        async Task<string> FeishuToken(Map settings,CancellationToken ct,string apiBase=FeishuApi)
        {
            var id=Required(Str(settings,"appId"),"飞书 App ID",256);
            var secret=Required(Str(settings,"secret"),"飞书 App Secret",8192);
            var m=await Json(HttpMethod.Post,apiBase+"auth/v3/tenant_access_token/internal",Obj("app_id",id,"app_secret",secret),null,ct).ConfigureAwait(false);
            CheckFeishu(m);return Required(Str(m,"tenant_access_token"),"飞书应用令牌",8192);
        }
        async Task<object> Wecom(Map settings,CancellationToken ct)
        {
            string id=Required(Str(settings,"corpId"),"企业微信企业 ID",256),secret=Required(Str(settings,"secret"),"企业微信应用 Secret",8192);
            var url="https://qyapi.weixin.qq.com/cgi-bin/gettoken?corpid="+Uri.EscapeDataString(id)+"&corpsecret="+Uri.EscapeDataString(secret);
            var m=await Json(HttpMethod.Get,url,null,null,ct).ConfigureAwait(false);
            if(Int(m,"errcode")!=0||Str(m,"access_token")=="")throw Error("企业微信凭据校验失败，错误码 "+Int(m,"errcode")+"。请检查应用 Secret 和可信 IP 设置。");
            return Obj("ok",true);
        }
        static string DocumentId(string input)
        {
            string id=(input??"").Trim();
            if(Regex.IsMatch(id,"^[A-Za-z0-9]{8,128}$"))return id;
            Uri uri;
            if(Uri.TryCreate(id,UriKind.Absolute,out uri)&&uri.Scheme=="https"&&uri.UserInfo==""&&
                (uri.Host=="feishu.cn"||uri.Host.EndsWith(".feishu.cn",StringComparison.OrdinalIgnoreCase))){
                var m=Regex.Match(uri.AbsolutePath,"^/docx/([A-Za-z0-9]{8,128})/?$");
                if(m.Success)return m.Groups[1].Value;
            }
            throw Error("请填写新版飞书文档的 /docx/ 链接或文档 ID。知识库 /wiki/ 链接需要先取得对应文档 ID。");
        }
        sealed class Document
        {
            public string Id,Title;public int Revision;
            public readonly List<object> Blocks=new List<object>();
            public readonly Dictionary<string, Map> Editable=new Dictionary<string, Map>();
            public object Public(){return Obj("documentId",Id,"title",Title,"revision",Revision,"blocks",Blocks);}
        }
        static string BlockKind(int type)
        {
            if(type==2)return "text";
            if(type>=3&&type<=11)return "heading"+(type-2).ToString(CultureInfo.InvariantCulture);
            switch(type){case 12:return "bullet";case 13:return "ordered";case 14:return "code";case 15:return "quote";case 17:return "todo";default:return "";}
        }
        async Task<Document> ReadDocument(string id,string token,CancellationToken ct)
        {
            string url=FeishuApi+"docx/v1/documents/"+id;
            var envelope=await Json(HttpMethod.Get,url,null,token,ct).ConfigureAwait(false);CheckFeishu(envelope);
            var meta=Sub(Sub(envelope,"data"),"document");
            var doc=new Document{Id=id,Title=Str(meta,"title"),Revision=Int(meta,"revision_id")};
            if(doc.Revision<1)throw Error("读取文档失败：服务未提供可核对的版本号。");
            string cursor="";var seen=new HashSet<string>();int count=0,chars=0;
            do{
                if(!seen.Add(cursor)||seen.Count>100)throw Error("文档分页无效或过多。");
                var request=url+"/blocks?page_size=500&document_revision_id="+doc.Revision.ToString(CultureInfo.InvariantCulture);
                if(cursor!="")request+="&page_token="+Uri.EscapeDataString(cursor);
                var page=await Json(HttpMethod.Get,request,null,token,ct).ConfigureAwait(false);CheckFeishu(page);
                var data=Sub(page,"data");if(!(Get(data,"items") is IList))throw Error("飞书响应缺少文档块。");
                foreach(object item in List(data,"items")){
                    var block=item as Map;
                    if(++count>6000)throw Error("文档超过本版支持的 6000 个块。");
                    string kind=BlockKind(Int(block,"block_type"));if(kind=="")continue;
                    string blockId=Str(block,"block_id");if(blockId=="")throw Error("飞书文档块缺少 ID。");
                    var elements=List(Sub(block,kind),"elements");var text=new StringBuilder();
                    foreach(var r in elements){
                        var run=Sub(r as Map,"text_run");text.Append(run==null?"〔内嵌内容〕":Str(run,"content"));
                    }
                    string value=text.ToString();chars+=value.Length;
                    if(chars>1200000)throw Error("文档内容过大，本版支持最多 120 万字符。");
                    // Only a single plain text run can be replaced without flattening
                    // multiple rich-text spans, mentions, equations or inline files.
                    var single=elements.Count==1?elements[0] as Map:null;
                    bool editable=single!=null&&Sub(single,"text_run")!=null&&single.Count==1;
                    if(editable)doc.Editable[blockId]=single;
                    doc.Blocks.Add(Obj("id",blockId,"type",kind,"text",value,"editable",editable));
                }
                if(!Flag(data,"has_more"))break;
                cursor=Required(Str(data,"page_token"),"飞书分页标识",2048);
            }while(true);
            return doc;
        }
        async Task<object> UpdateDocument(string id,string token,Map args,CancellationToken ct)
        {
            var changes=List(args,"changes");
            if(changes.Count<1||changes.Count>50||Int(args,"revision")<1)throw Error("请确认 1 至 50 个修改段落并提供原始版本号。");
            var doc=await ReadDocument(id,token,ct).ConfigureAwait(false);
            if(doc.Revision!=Int(args,"revision"))throw Error("原文已被修改，请重新读取并核对最新版本。");
            var ids=new HashSet<string>();var requests=new List<object>();
            foreach(var item in changes){
                var c=item as Map;string bid=Str(c,"id");Map old;
                if(!ids.Add(bid)||!doc.Editable.TryGetValue(bid,out old))throw Error("所选块包含富文本、不是可编辑段落或重复出现。");
                var current=Sub(old,"text_run");string value=Get(c,"text") as string;
                if(!(Get(c,"oldText") is string)||Str(current,"content")!=Str(c,"oldText"))throw Error("段落内容已变化，请重新读取后核对。");
                if(value==null||value.Length>50000)throw Error("段落缺少新内容或超过长度限制。");
                var replacement=new Map(current);replacement["content"]=value;
                requests.Add(Obj("block_id",bid,"update_text_elements",Obj("elements",new[]{Obj("text_run",replacement)})));
            }
            string url=FeishuApi+"docx/v1/documents/"+id+"/blocks/batch_update?document_revision_id="+doc.Revision.ToString(CultureInfo.InvariantCulture)+"&client_token="+Guid.NewGuid().ToString();
            Map updated;
            try {
                updated=await Json(new HttpMethod("PATCH"),url,Obj("requests",requests),token,ct).ConfigureAwait(false);
            } catch(RemoteHttpException ex) {
                if(ex.Status<500 && ex.Status!=408) throw;
                throw Error("飞书写回返回 HTTP "+ex.Status+"，提交状态未知。请重新读取原文再操作。");
            } catch(Exception) {
                throw Error("未能核对写回结果，提交状态未知。请重新读取飞书原文再操作。");
            }
            CheckFeishu(updated);
            try{return (await ReadDocument(id,token,ct).ConfigureAwait(false)).Public();}
            catch(Exception){throw Error("飞书已接受写回，但刷新原文失败。请重新读取文档并核对修改结果。");}
        }
        public void Dispose(){stopping.Cancel();http.Dispose();}
    }
}
