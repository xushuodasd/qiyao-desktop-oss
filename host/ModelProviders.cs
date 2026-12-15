using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        const int MaxModelTokens=4*1024*1024;
        static int TokenLimit(Map model,string key,int minimum)
        {
            int limit=Int(model,key);
            return limit>=minimum&&limit<=MaxModelTokens?limit:0;
        }

        // Compatible endpoints do not share a tokenizer. Count ASCII and
        // Unicode separately, and leave room for the model's completion.
        static int EstimateTokens(string text)
        {
            int ascii=0,unicode=0;
            foreach(char ch in text){if(ch<128)ascii++;else unicode++;}
            return (ascii+2)/3+unicode;
        }

        static IList FitChatContext(IList source,Map config,Map payload,IList tools,int currentTaskStart)
        {
            int window=TokenLimit(config,"contextWindow",1024);
            if(window==0)return source;
            int completion=Int(payload,"max_tokens");
            if(completion<1){
                completion=Math.Min(8192,Math.Max(256,window/8));
                int maximum=TokenLimit(config,"maxOutputTokens",1);
                if(maximum>0)completion=Math.Min(completion,maximum);
            }
            int budget=window-completion;
            var codec=Codec();
            int tokens=16+EstimateTokens(codec.Serialize(payload))+(tools==null?0:EstimateTokens(codec.Serialize(tools)));
            var messages=new List<Map>();
            var costs=new List<int>();
            var sizes=new List<int>();
            int chars=0;
            foreach(var item in source){
                var message=item as Map;
                if(message==null)throw Error("消息格式无效。");
                string json=codec.Serialize(message);
                int images=List(message,"content").OfType<Map>().Count(part=>Str(part,"type")=="image");
                int cost=8+EstimateTokens(json)+images*1024;
                messages.Add(message);costs.Add(cost);sizes.Add(json.Length);
                tokens+=cost;chars+=json.Length;
            }
            int kept=messages.FindIndex(m=>Str(m,"role")!="system");
            int cut=kept;
            // Drop complete old exchanges. A current tool call and its results
            // travel together, and the saved Pi checkpoint never changes here.
            while(tokens>budget||chars>350000||messages.Count-(cut-kept)>150){
                int next=cut<0||cut+1>=messages.Count?-1:messages.FindIndex(cut+1,m=>Str(m,"role")=="user");
                if(currentTaskStart>=0&&(next<0||next>currentTaskStart))
                    throw Error("当前任务超出所选模型的上下文窗口。请减少本轮资料，或选用更大上下文的模型。");
                if(next<0)throw Error("当前请求和工具结果超出所选模型的上下文窗口。请减少本轮资料，或选用更大上下文的模型。");
                for(;cut<next;cut++){tokens-=costs[cut];chars-=sizes[cut];}
            }
            if(cut>kept)messages.RemoveRange(kept,cut-kept);
            return messages;
        }

        static List<Map> ModelProviders(Map all)
        {
            if (all.ContainsKey("modelProviders")) return List(all,"modelProviders").OfType<Map>().ToList();
            var legacy=Sub(all,"ai");
            if (Str(legacy,"baseUrl").Length==0 && Str(legacy,"model").Length==0) return new List<Map>();
            var migrated=new Map(legacy);
            migrated["id"]="legacy";
            Uri endpoint;
            string name=Uri.TryCreate(Str(migrated,"baseUrl"),UriKind.Absolute,out endpoint)?endpoint.Host:"自定义模型";
            if (name.StartsWith("www.",StringComparison.OrdinalIgnoreCase)) name=name.Substring(4);
            migrated["name"]=name;
            return new List<Map>{migrated};
        }

        static string ActiveProviderId(Map all)
        {
            return all.ContainsKey("modelProviders")?Str(all,"activeModelProvider"):ModelProviders(all).Select(p=>Str(p,"id")).FirstOrDefault()??"";
        }

        static Map FindProvider(Map all,string id)
        {
            return ModelProviders(all).FirstOrDefault(p=>Str(p,"id")==id);
        }

        static List<Map> ProviderModels(Map provider)
        {
            if(Get(provider,"models") is IList)return List(provider,"models").OfType<Map>().ToList();
            string legacy=Str(provider,"model");
            return legacy.Length==0?new List<Map>():new List<Map>{Obj("id",legacy,"vision",Flag(provider,"vision"))};
        }

        static Map ResolveModel(Map provider,string id)
        {
            var models=ProviderModels(provider);
            return id.Length>0?models.FirstOrDefault(m=>Str(m,"id")==id):models.FirstOrDefault();
        }

        static Map ModelConnection(Map provider,Map model)
        {
            var connection=new Map(provider);
            connection["model"]=Str(model,"id");
            connection["vision"]=Flag(model,"vision");
            connection["contextWindow"]=TokenLimit(model,"contextWindow",1024);
            connection["maxOutputTokens"]=TokenLimit(model,"maxOutputTokens",1);
            return connection;
        }

        static List<Map> ReadModelSelection(Map patch)
        {
            IList entries=patch.ContainsKey("models")?List(patch,"models"):ProviderModels(patch);
            if(entries.Count==0||entries.Count>64)throw Error("请选择 1 至 64 个模型。");
            var ids=new HashSet<string>(StringComparer.Ordinal);
            var models=new List<Map>();
            foreach(var item in entries){
                var model=item as Map;
                string id=Required(Str(model,"id").Trim(),"模型名称",256);
                if(id.Any(char.IsControl)||!ids.Add(id))throw Error("模型名称重复或包含无效字符。");
                string label=Str(model,"label").Trim();
                if(label.Length>80||label.Any(char.IsControl))throw Error("显示名称最多 80 个字符，且不能包含控制字符。");
                int window=TokenLimit(model,"contextWindow",1024);
                if(window==0&&Int(model,"contextWindow")!=0&&model.ContainsKey("contextWindow"))
                    throw Error("上下文窗口须留空，或填写 1,024 至 4,194,304 的整数。");
                models.Add(Obj("id",id,"label",label,"vision",Flag(model,"vision"),"contextWindow",window,
                    "maxOutputTokens",TokenLimit(model,"maxOutputTokens",1)));
            }
            return models;
        }

        async Task<object> ListProviderModels(Map all,Map draft,CancellationToken ct)
        {
            string id=Str(draft,"providerId");
            var saved=FindProvider(all,id);
            if(id.Length>0&&saved==null)throw Error("找不到该模型提供商。");
            string address=Str(draft,"baseUrl");
            if(address.Length==0)address=Str(saved,"baseUrl");
            address=Endpoint(Required(address,"服务根地址",2048)).AbsoluteUri.TrimEnd('/');
            string key=Str(draft,"key").Trim();
            if(key.Length>8192||key.Any(char.IsControl))throw Error("API Key 格式无效。");
            if(key.Length==0&&!Flag(draft,"clearKey")&&address==Str(saved,"baseUrl"))key=Str(saved,"key");
            const string suffix="/chat/completions";
            string root=address.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)?address.Substring(0,address.Length-suffix.Length):address;
            Map reply;
            try{reply=await Json(HttpMethod.Get,root+"/models",null,key,ct).ConfigureAwait(false);}
            catch(RemoteHttpException e){
                if(e.Status==404||e.Status==405||e.Status==501)throw Error("此地址未提供模型列表，请手动填写模型 ID。");
                throw;
            }
            if(!(Get(reply,"data") is IList))throw Error("服务未返回兼容的模型列表，可手动填写模型 ID。");
            return List(reply,"data").OfType<Map>()
                .Where(item=>{string model=Str(item,"id");return !String.IsNullOrWhiteSpace(model)&&model.Length<=256&&!model.Any(char.IsControl);})
                .GroupBy(item=>Str(item,"id"),StringComparer.Ordinal)
                .Take(2000).Select(group=>{
                    var model=group.First();
                    var name=Str(model,"name").Trim();
                    var provider=Sub(model,"top_provider");
                    int window=TokenLimit(model,"context_length",1024),routedWindow=TokenLimit(provider,"context_length",1024);
                    if(routedWindow>0)window=window>0?Math.Min(window,routedWindow):routedWindow;
                    return Obj("id",group.Key,"name",name.Length>160?name.Substring(0,160):name,
                        "vision",List(model,"input_modalities").OfType<string>().Contains("image")||
                            List(Sub(model,"architecture"),"input_modalities").OfType<string>().Contains("image"),
                        "contextWindow",window,"maxOutputTokens",TokenLimit(provider,"max_completion_tokens",1));
                }).ToArray();
        }

        static Map ActiveProvider(Map all)
        {
            var provider=FindProvider(all,ActiveProviderId(all));
            if(provider==null)return Obj();
            return ModelConnection(provider,ResolveModel(provider,Str(all,"activeModel"))??ResolveModel(provider,""));
        }

        static Map PublicProvider(Map provider)
        {
            return Obj("id",Str(provider,"id"),"name",Str(provider,"name"),"baseUrl",Str(provider,"baseUrl"),
                "model",Str(provider,"model"),"vision",Flag(provider,"vision"),"hasKey",Str(provider,"key").Length>0,
                "contextWindow",TokenLimit(provider,"contextWindow",1024),"maxOutputTokens",TokenLimit(provider,"maxOutputTokens",1),
                "preset",Str(provider,"preset"),"models",ProviderModels(provider).ToArray());
        }

        static Map ResolveModelForSave(List<Map> available,string preferred)
        {
            return available.FirstOrDefault(model=>Str(model,"id")==preferred)??available[0];
        }

        static void UpdateProvider(Map all,Map patch)
        {
            var providers=ModelProviders(all);
            string active=ActiveProviderId(all),id=Str(patch,"id"),action=Str(patch,"action");
            string activeModel=Str(ActiveProvider(all),"model");
            var provider=providers.FirstOrDefault(p=>Str(p,"id")==id);
            if(id.Length>0&&provider==null)throw Error("找不到该模型提供商。");
            switch(action){
                case "save":
                    if(provider==null){
                        if(providers.Count>=16)throw Error("最多可以保存 16 个模型提供商。");
                        provider=Obj("id",Guid.NewGuid().ToString("N"));
                        providers.Add(provider);
                    }
                    SetField(provider,patch,"name",80);
                    Required(Str(provider,"name"),"提供商名称",80);
                    var before=Str(provider,"baseUrl");
                    var address=Endpoint(Required(Str(patch,"baseUrl").Trim(),"服务根地址",2048)).AbsoluteUri.TrimEnd('/');
                    provider["baseUrl"]=address;
                    if(before!=address)provider.Remove("key");
                    SetField(provider,patch,"preset",48);
                    var models=ReadModelSelection(patch);
                    if(models.Count==0)throw Error("请至少保存一个模型。");
                    string preferred=active==Str(provider,"id")?activeModel:Str(provider,"model");
                    var edit=Sub(patch,"modelEdit");
                    var replacement=Str(edit,"to");
                    if(preferred.Length>0&&preferred==Str(edit,"from")&&models.Any(model=>Str(model,"id")==replacement))preferred=replacement;
                    var chosen=ResolveModelForSave(models,preferred);
                    provider["models"]=models;
                    provider["model"]=Str(chosen,"id");
                    provider["vision"]=Flag(chosen,"vision");
                    if(!string.IsNullOrWhiteSpace(Str(patch,"key")))SetField(provider,patch,"key",8192);
                    if(Flag(patch,"clearKey"))provider.Remove("key");
                    if(active.Length==0)active=Str(provider,"id");
                    if(active==Str(provider,"id"))activeModel=Str(chosen,"id");
                    break;
                case "select":
                    if(provider==null)throw Error("请选择模型提供商。");
                    string requested=Str(patch,"model");
                    var selected=ResolveModel(provider,requested);
                    if(selected==null)throw Error("该模型未保存在此提供商中。");
                    active=id;activeModel=Str(selected,"id");
                    break;
                case "remove":
                    if(provider==null)throw Error("找不到该模型提供商。");
                    providers.Remove(provider);
                    if(active==id){
                        var next=providers.FirstOrDefault();
                        active=Str(next,"id");activeModel=Str(ResolveModel(next,""),"id");
                    }
                    break;
                default: throw Error("未知的模型提供商操作。");
            }
            all["ai"]=Obj();
            all["modelProviders"]=providers;
            all["activeModelProvider"]=active;
            all["activeModel"]=activeModel;
        }
    }
}
