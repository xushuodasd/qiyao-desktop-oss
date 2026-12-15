using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qiyao
{
    // One application instance owns a workspace. A completed update is on disk
    // before the WebView is told that it succeeded.
    public sealed partial class Services : IDisposable
    {
        public const string Version = "1.0.0";
        const int Schema = 1;
        const int MaxBytes = 16 * 1024 * 1024;
        readonly string root;
        readonly string path;
        readonly object gate = new object();
        readonly NetworkServices network;
        readonly LibraryStore library;
        readonly ScheduledRuns scheduledRuns;
        Dictionary<string, object> state;
        string recovery = "";
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly string[] Sections = { "threads", "documents", "studio", "settings" };
        static readonly string[] WorkflowVariableSections = { "environmentVariables", "conversationVariables" };

        public Services(string dataDir, string accountDataDirectory = null)
        {
            root = Path.GetFullPath(dataDir);
            Directory.CreateDirectory(root);
            GitDefaults.Configure(root, accountDataDirectory);
            path = Path.Combine(root, "workspace.json");
            network = new NetworkServices(root);
            library = new LibraryStore(root, null, accountDataDirectory);
            scheduledRuns = new ScheduledRuns(root);
        }

        internal string Root { get { return root; } }

        public string LibraryFolder()
        {
            return library.Root();
        }

        static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 96 };
        }

        static Dictionary<string, object> Empty()
        {
            return new Dictionary<string, object> {
                {"schemaVersion",Schema}, {"version",Version}, {"revision",0},
                {"threads",new object[0]}, {"documents",new object[0]},
                {"studio",new Dictionary<string,object>()}, {"settings",new Dictionary<string,object>()}
            };
        }

        static int Number(Dictionary<string,object> obj, string k)
        {
            int value;
            if (!obj.ContainsKey(k) || !Int32.TryParse(Convert.ToString(obj[k]), out value) || value < 0)
                throw new InvalidDataException("工作区数据的版本标识无效。");
            return value;
        }

        static void ValidateSection(string section, object value)
        {
            if (section == "threads" || section == "documents") {
                var items = value as IList;
                if (items == null || items.Count > 10000) throw new InvalidDataException("工作区列表无效或记录过多。");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (object item in items) {
                    var record = item as Dictionary<string, object>;
                    if (record == null || !record.ContainsKey("id") || String.IsNullOrWhiteSpace(Convert.ToString(record["id"])) ||
                        !seen.Add(Convert.ToString(record["id"]))) throw new InvalidDataException("工作区记录标识缺失或重复。");
                }
            } else if (section == "studio" || section == "settings") {
                if (!(value is Dictionary<string,object>)) throw new InvalidDataException("工作区设置格式无效。");
            } else throw new InvalidOperationException("未知的工作区分区。");
        }

        static Dictionary<string,object> Parse(string raw)
        {
            if (Utf8.GetByteCount(raw) > MaxBytes) throw new InvalidDataException("工作区超过 16 MiB 上限。");
            var obj = Json().DeserializeObject(raw) as Dictionary<string,object>;
            if (obj == null) throw new InvalidDataException("这不是七曜工作区备份。");
            int schema = Number(obj,"schemaVersion");
            if (schema > Schema) throw new NotSupportedException("此工作区由新版七曜创建，请使用新版打开。");
            if (schema != Schema) throw new InvalidDataException("无法识别工作区结构版本。");
            var safe = Empty();
            safe["revision"] = Number(obj,"revision");
            foreach (string k in Sections) {
                object value;
                if (!obj.TryGetValue(k,out value)) throw new InvalidDataException("备份缺少工作区分区：" + k);
                ValidateSection(k,value); safe[k] = value;
            }
            return safe;
        }

        static Dictionary<string,object> Read(string file)
        {
            if (new FileInfo(file).Length > MaxBytes) throw new InvalidDataException("工作区超过容量上限。");
            return Parse(File.ReadAllText(file,Utf8));
        }

        void EnsureLoaded()
        {
            if (state != null) return;
            if (!File.Exists(path) && !File.Exists(path+".bak")) {state=Empty(); return;}
            try {state=Read(path);}
            catch (NotSupportedException) {throw;}
            catch (Exception) {
                Dictionary<string,object> recovered;
                try {recovered=Read(path+".bak");}
                catch (NotSupportedException) {throw;}
                catch (Exception) {throw new InvalidDataException("工作区无法读取，原文件已保留。请在设置中导入之前导出的备份，或检查数据目录权限。");}
                if (File.Exists(path)) File.Copy(path,path+".damaged-"+DateTime.UtcNow.Ticks,false);
                Persist(recovered,false);
                state=recovered;recovery="上一次保存的数据无法读取，已恢复到最近的有效备份。";
            }
        }

        void Persist(Dictionary<string,object> next, bool rotate)
        {
            string payload=Json().Serialize(next);
            byte[] bytes=Utf8.GetBytes(payload);
            if (bytes.Length>MaxBytes) throw new InvalidOperationException("本机工作区将超过 16 MiB。请先导出备份并清理不再使用的资料。");
            string tmp=Path.Combine(root,"workspace."+Guid.NewGuid().ToString("N")+".tmp");
            try {
                using(var stream=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                    stream.Write(bytes,0,bytes.Length);stream.Flush(true);
                }
                if(File.Exists(path)) File.Replace(tmp,path,rotate?path+".bak":null,true);
                else File.Move(tmp,path);
            } finally {if(File.Exists(tmp)) File.Delete(tmp);}
        }

        static void RedactWorkflowSecrets(object value)
        {
            var record = value as Dictionary<string,object>;
            if (record == null) {
                var list = value as IList;
                if (list != null) foreach (object item in list) RedactWorkflowSecrets(item);
                return;
            }

            object graph, metadata;
            if (record.TryGetValue("graph",out graph) && graph is Dictionary<string,object>) {
                var declared = record.TryGetValue("variableTypes",out metadata) ? metadata as Dictionary<string,object> : null;
                foreach (string scope in WorkflowVariableSections) {
                    object section, scopeMetadata;
                    if (!record.TryGetValue(scope,out section)) continue;
                    var values = section as Dictionary<string,object>;
                    var types = declared != null && declared.TryGetValue(scope,out scopeMetadata) ? scopeMetadata as Dictionary<string,object> : null;
                    if (values != null && types != null) {
                        foreach (var entry in types) {
                            if (Object.Equals(entry.Value,"secret") && values.ContainsKey(entry.Key)) values[entry.Key] = "";
                        }
                    }
                    var legacy = section as IList;
                    if (legacy != null) foreach (object entry in legacy) {
                        var variable = entry as Dictionary<string,object>;
                        object type;
                        if (variable != null && variable.TryGetValue("value_type",out type) && Object.Equals(type,"secret")) variable["value"] = "";
                    }
                }
            }
            foreach (object item in record.Values) RedactWorkflowSecrets(item);
        }

        string ExportWorkspace()
        {
            var json = Json();
            var copy = json.DeserializeObject(json.Serialize(state));
            RedactWorkflowSecrets(copy);
            return json.Serialize(copy);
        }

        static void TryDeleteFile(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); }
            catch (Exception) { }
        }

        static void TryDeleteFolder(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder,true); }
            catch (Exception) { }
        }

        internal void ResetWorkspace()
        {
            lock(gate) {
                EnsureLoaded();
                var next=Empty();
                next["revision"]=Number(state,"revision")+1;
                Persist(next,false);
                state=next;recovery="";
                TryDeleteFile(path+".bak");
                try {foreach (string file in Directory.GetFiles(root,"workspace.json.damaged-*")) TryDeleteFile(file);}
                catch (Exception) { }
                TryDeleteFile(Path.Combine(root,"official-usage.v1.json"));
                TryDeleteFile(Path.Combine(root,"official-usage.v1.json.tmp"));
                TryDeleteFolder(Path.Combine(root,"scheduled-runs"));
            }
        }

        object Workspace(string method, Dictionary<string,object> args)
        {
            lock(gate) {
                if(method=="workspace.info")return new {dataDir=root,version=Version,schemaVersion=Schema,limitBytes=MaxBytes};
                if(method=="workspace.restore") {
                    object value;
                    if(!args.TryGetValue("confirmed",out value) || !(value is bool) || !(bool)value)throw new InvalidOperationException("请先确认恢复备份。");
                    if(!args.TryGetValue("payload",out value) || !(value is string))throw new InvalidDataException("需要七曜的 JSON 备份。");
                    var imported=Parse((string)value);
                    // Refuse to overwrite an on-disk schema from a future release.
                    try{EnsureLoaded();}catch(InvalidDataException){if(File.Exists(path))File.Copy(path,path+".damaged-"+DateTime.UtcNow.Ticks,false);}
                    if(File.Exists(path))File.Copy(path,Path.Combine(root,"workspace.before-restore.json"),true);
                    imported["revision"]=state==null?1:Number(state,"revision")+1;
                    Persist(imported,true);state=imported;recovery="";return new {revision=state["revision"]};
                }
                EnsureLoaded();
                if(method=="workspace.load"){
                    var result=new Dictionary<string,object>(state);result["recovery"]=recovery;return result;
                }
                if(method=="workspace.export")return ExportWorkspace();
                if(method=="workspace.update"){
                    object sectionRaw,val;
                    if(!args.TryGetValue("section",out sectionRaw)||!args.TryGetValue("value",out val))throw new InvalidDataException("保存参数不完整。");
                    string section=sectionRaw as string;
                    ValidateSection(section,val);
                    if(args.ContainsKey("revision")&&Number(args,"revision")!=Number(state,"revision"))throw new InvalidOperationException("工作区已有更新，请重新载入后再保存。");
                    var next=new Dictionary<string,object>(state);
                    next[section]=val;next["revision"]=Number(state,"revision")+1;
                    Persist(next,true);state=next;return new {revision=next["revision"]};
                }
                throw new InvalidOperationException("未知的工作区操作。");
            }
        }

        internal Task<WebImage> FetchImage(string title,string revision,System.Threading.CancellationToken token){
            return network.FetchImage(title,revision,token);
        }
        internal void AttachOfficialModels(CloudWorkbench cloud) { network.AttachOfficialModels(cloud); }
        public Task<object> DispatchAsync(string method, Dictionary<string,object> args, Action<string> progress=null,Action<string> phase=null)
        {
            if(String.IsNullOrEmpty(method))throw new ArgumentException("缺少操作名称。");
            if(method=="data.reset")return Task.Run<object>(()=>{ResetWorkspace();return true;});
            if (method.StartsWith("workspace.",StringComparison.Ordinal)) return Task.Run<object>(()=>Workspace(method,args));
            if (method.StartsWith("library.",StringComparison.Ordinal)) return Task.Run<object>(()=>library.Call(method,args));
            if (method.StartsWith("schedule.run.",StringComparison.Ordinal)) return Task.Run(()=>scheduledRuns.Dispatch(method,args));
            if(method=="feishu.update")throw new InvalidOperationException("请使用飞书文档连接器并在对话中确认写回。");
            bool oauthTarget=method.StartsWith("mcp.oauth.",StringComparison.Ordinal)&&method!="mcp.oauth.list"&&method!="mcp.oauth.forget";
            if(oauthTarget||((method=="mcp.discover"||method=="mcp.call")&&args!=null&&args.ContainsKey("connectorId")))
                CheckMcpAuthorizationTarget(args);
            return network.DispatchAsync(method,args,progress,phase);
        }
        internal PreviewFile ScheduleArtifact(Dictionary<string,object> args) { return scheduledRuns.OpenArtifact(args); }

        void CheckMcpAuthorizationTarget(Dictionary<string,object> args){
            object idValue,urlValue,studioValue,listValue;
            string id=args!=null&&args.TryGetValue("connectorId",out idValue)?idValue as string:null;
            Uri requested;
            if(String.IsNullOrEmpty(id)||!args.TryGetValue("url",out urlValue)||!Uri.TryCreate(urlValue as string,UriKind.Absolute,out requested))
                throw new InvalidOperationException("请先选择已安装的连接器。");
            lock(gate){
                EnsureLoaded();
                var studio=state.TryGetValue("studio",out studioValue)?studioValue as Dictionary<string,object>:null;
                var enabled=studio!=null&&studio.TryGetValue("enabledExtensions",out listValue)?listValue as IList:null;
                if(enabled!=null&&enabled.Contains(id)){
                    if(id=="cloudflare-docs"&&requested==new Uri("https://docs.mcp.cloudflare.com/mcp"))return;
                    var custom=studio.TryGetValue("customExtensions",out listValue)?listValue as IList:null;
                    if(id.StartsWith("custom-mcp-",StringComparison.Ordinal)&&custom!=null){
                        foreach(var item in custom){
                            var entry=item as Dictionary<string,object>;
                            object entryId,type,endpoint;Uri saved;
                            if(entry!=null&&entry.TryGetValue("id",out entryId)&&Object.Equals(entryId,id)&&entry.TryGetValue("type",out type)&&Object.Equals(type,"MCP")&&
                                entry.TryGetValue("endpoint",out endpoint)&&Uri.TryCreate(endpoint as string,UriKind.Absolute,out saved)&&saved==requested)return;
                        }
                    }
                }
            }
            throw new InvalidOperationException("该连接器未开启或其服务地址已变化，请在扩展中心确认。");
        }
        public void Dispose()
        {
            var disposable=(object)network as IDisposable;
            if(disposable!=null)disposable.Dispose();
        }
    }
}
