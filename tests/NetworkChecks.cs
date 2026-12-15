using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class NetworkChecks
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    static Map M(params object[] pairs)
    {
        var result = new Map();
        for (int i = 0; i < pairs.Length; i += 2) result.Add((string)pairs[i], pairs[i + 1]);
        return result;
    }
    static Map Sub(Map row, string name) { return (Map)row[name]; }
    static IList Items(Map row, string name) { return (IList)row[name]; }
    static void Assert(bool value, string note) { if (!value) throw new Exception(note); }
    static Map Call(NetworkServices api, string name, Map args = null)
    {
        return (Map)api.DispatchAsync(name, args).GetAwaiter().GetResult();
    }
    static void Reject(Action action, string expected)
    {
        try { action(); }
        catch (InvalidOperationException ex) {
            Assert(ex.Message.Contains(expected), "Unexpected error: " + ex.Message);
            Assert(!ex.Message.Contains("fixture-private"), "Credential in error");
            return;
        }
        throw new Exception("Missing expected rejection");
    }
    static Map Message(string text)
    {
        return M("requestId", text, "messages", new[] { M("role", "user", "content", text) });
    }
    static void StreamDeadlines(string directory,string url)
    {
        using(var api=new NetworkServices(directory,new HttpClientHandler {UseProxy=false},
            streamIdleTimeout:TimeSpan.FromMilliseconds(600),streamTotalTimeout:TimeSpan.FromSeconds(2.5))){
            Call(api,"config.set",M("ai", M("baseUrl",url+"/v1","model","fixture","key","fixture-private")));
            const string idempotencyId="db2ef170-712d-4d0c-b1b3-ddc492f57cb2";
            var reset=Message("transport-reset");reset["idempotencyKey"]=idempotencyId;reset["piTurn"]=true;reset["stream"]=true;
            bool interrupted=false;
            try{Call(api,"ai.chat",reset);}catch(ModelRequestException error){
                Assert(error.Code=="connection_interrupted","TCP reset classification was "+error.Code);
                interrupted=true;
            }
            Assert(interrupted,"Expected a failed first request to the loopback fixture");
            Assert((string)Call(api,"ai.chat",reset)["text"]=="network recovered","Streaming retry on same key");
            var plain=Message("transport-plain");plain["idempotencyKey"]=idempotencyId;plain["piTurn"]=true;
            Assert((string)Call(api,"ai.chat",plain)["text"]=="network recovered","Non-streaming transport forwarded the key");
            var auth=Message("transport-auth");auth["idempotencyKey"]=idempotencyId;auth["piTurn"]=true;
            Reject(()=>Call(api,"ai.chat",auth),"HTTP 401");
            foreach(var status in new[]{WebExceptionStatus.TrustFailure,WebExceptionStatus.SecureChannelFailure,
                WebExceptionStatus.NameResolutionFailure,WebExceptionStatus.ConnectFailure}){
                var failure=new HttpRequestException("transport",new WebException("network",status));
                Assert(ModelRequestException.FromConnection(failure,CancellationToken.None).Code=="connection_failed","Permanent "+status);
            }
            Assert(ModelRequestException.FromConnection(new HttpRequestException("unknown"),CancellationToken.None).Code=="connection_failed","Unclassified exception");
            Assert(ModelRequestException.FromConnection(new HttpRequestException("cancelled"),new CancellationToken(true)).Code=="cancelled_or_timeout","Cancelled socket");
            Func<string,Map> request=kind=>{
                var message=Message("deadline-"+kind);
                message["stream"]=true;
                message["piTurn"]=kind!="thinking"; // Reasoning-only activity also extends ordinary chat.
                return message;
            };
            foreach(var kind in new[]{"text","thinking"}){
                var reply=Call(api,"ai.chat",request(kind));
                Assert(((string)reply["text"]).EndsWith("done"),kind+" stream outlasts idle window");
            }
            var toolReply=Call(api,"ai.chat",request("tool"));
            var call=(Map)Items(toolReply,"toolCalls")[0];
            Assert((string)call["id"]=="test-call"&&((string)Sub(call,"function")["arguments"]).Trim()=="{}","Tool argument fragments renew the idle deadline");
            foreach(var kind in new[]{"idle","heartbeat"})
                Reject(()=>Call(api,"ai.chat",request(kind)),"没有收到正文、推理或工具调用增量");
            Reject(()=>Call(api,"ai.chat",request("total")),"总时限");
            Reject(()=>Call(api,"ai.chat",request("disconnect")),"传输中断");
            try{Call(api,"ai.chat",request("partial-tool"));throw new Exception("Incomplete tool accepted");}
            catch(ModelRequestException error){Assert(error.Code=="partial_response","Do not replay a response that already streamed tool fragments");}
            using(var started=new ManualResetEventSlim()){
                var turn=api.DispatchAsync("ai.chat",request("cancel"),part=>started.Set());
                Assert(started.Wait(2000),"Streaming cancellation did not start");
                Assert((bool)Call(api,"ai.cancel",M("requestId","deadline-cancel"))["cancelled"],"Cancelled active stream");
                Reject(()=>turn.GetAwaiter().GetResult(),"模型请求已取消");
                Assert(!(bool)Call(api,"ai.cancel",M("requestId","deadline-cancel"))["cancelled"],"Released streaming request ID");
            }
        }
    }

    static void Local(string directory, string url)
    {
        using (var api = new NetworkServices(directory)) {
            Assert(!(bool)Sub(Call(api, "config.get"), "ai")["hasKey"], "Initial settings");
            Reject(() => Call(api, "ai.test"), "模型服务地址");
            Reject(() => Call(api, "config.set", M("ai", M("baseUrl", "http://example.org/v1"))), "HTTPS");
            Reject(() => Call(api, "config.set", M("ai", M("baseUrl", "https://user@example.org/v1"))), "HTTPS");
            Reject(() => Call(api, "mcp.discover", M("url", url + "/mcp?token=fixture-private")), "查询参数");
            Reject(() => Call(api,"gateway.test"), "网关地址");
            var gw=Sub(Call(api,"config.set",M("gateway",M("baseUrl",url,"secret","read-only"))),"gateway");
            Assert((bool)gw["hasSecret"]&&!Json.Serialize(gw).Contains("read-only"),"Gateway credential privacy");
            Assert((bool)Call(api,"gateway.test")["ok"],"Gateway discovery");
            foreach(string svc in new[]{"github","notion","feishu","gmail","hackernews"}){
                var res=Call(api,"gateway.read",M("service",svc,"query",svc=="hackernews"?"8863":"roadmap"));
                Assert(((string)res["checked"]).StartsWith(svc+"."),"Gateway read contract "+svc);
            }
            Reject(() => Call(api,"gateway.read",M("service","gmail.send","query","hello")),"没有登记");
            Assert(!(bool)Sub(Call(api,"config.set",M("gateway",M("baseUrl",url+"/other"))),"gateway")["hasSecret"],"New host clears bearer");
            var initial = Call(api, "config.set", M("ai", M("baseUrl", url + "/v1", "model", "fixture", "key", "fixture-private")));
            Assert(!Json.Serialize(initial).Contains("fixture-private"), "Credential in public settings");
            Assert((bool)Sub(initial, "ai")["hasKey"], "DPAPI saved key");
            string disk = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "connections.v1.dpapi")));
            Assert(!disk.Contains("fixture-private"), "Credential on disk");
            Assert((bool)Sub(Call(api, "config.set", M("ai", M("key", ""))), "ai")["hasKey"], "Empty key must preserve");
            var workflow=Message("workflow-result");
            workflow["completionParams"]=M("temperature",0.3,"max_tokens",250,"top_p",1);
            workflow["outputSchema"]=M("type","object","properties",M("result",M("type","string")));
            var workflowResult=Call(api,"ai.chat",workflow);
            Assert((string)workflowResult["text"]=="{}"&&(int)Sub(workflowResult,"usage")["total_tokens"]==5,"Workflow model parameters and usage");
            workflow["completionParams"]=M("top_p",1.1);
            Reject(()=>Call(api,"ai.chat",workflow),"参数无效");
            Assert((string)Call(api, "ai.chat", Message("hello"))["text"] == "answer", "Actual chat");
            var streamArgs=Message("stream");streamArgs["stream"]=true;
            var chunks=new List<string>();
            using(var first=new ManualResetEventSlim()){
                var chat=api.DispatchAsync("ai.chat",streamArgs,part=>{chunks.Add(part);first.Set();});
                Assert(first.Wait(2000) && !chat.IsCompleted,"First delta must precede completion");
                var answer=(Map)chat.GetAwaiter().GetResult();
                Assert(chunks.Count==2 && (string)answer["text"]=="第一段 🍵","Stream assembly");
            }
            var pi=Message("Pi fragmented tool");pi["stream"]=true;pi["piTurn"]=true;
            pi["tools"]=new[]{M("name","search_workspace","description","lookup","parameters",M("type","object"))};
            var piResult=Call(api,"ai.chat",pi);
            var dense=Message("pi-dense-stream");dense["stream"]=true;dense["piTurn"]=true;
            var denseResult=Call(api,"ai.chat",dense);
            Assert((string)denseResult["text"]=="Ready done"&&(string)denseResult["finish"]=="stop","SSE overhead does not count towards the model reply limit");
            foreach(string prompt in new[]{"pi-length-empty","pi-length-partial"}){
                var request=Message(prompt);request["stream"]=true;request["piTurn"]=true;
                var cut=Call(api,"ai.chat",request);
                Assert((string)cut["finish"]=="length"&&(string)cut["text"]==(prompt.EndsWith("empty")?"":"半截正文"),"Pi preserves incomplete output with or without displayable text");
            }
            var fn=Sub((Map)Items(piResult,"toolCalls")[0],"function");
            Assert((string)fn["arguments"]=="{\"query\":\"会议\"}"&&(string)piResult["reasoning"]=="xx","Pi fragmented calls and reasoning");
            foreach(bool inStream in new[]{false,true}){
                var stray=Message(inStream?"unframed-tool-stream":"unframed-tool-json");
                stray["guardToolText"]=true;stray["piTurn"]=inStream;stray["stream"]=inStream;
                var visible=new List<string>();
                var result=(Map)api.DispatchAsync("ai.chat",stray,visible.Add).GetAwaiter().GetResult();
                Assert((string)result["finish"]=="tool_protocol_error"&&(string)result["text"]=="可保留正文。\n",
                    "Raw model tool protocol must terminate the reply and preserve safe text.");
                if(inStream)Assert(String.Concat(visible)=="可保留正文。\n"&&Items(result,"toolCalls").Count==0,
                    "A tool marker split across SSE events must be withheld before display.");
            }
            var quoted=Message("quoted-tool");quoted["guardToolText"]=true;
            var quotedResult=Call(api,"ai.chat",quoted);
            Assert((string)quotedResult["finish"]=="stop"&&((string)quotedResult["text"]).Contains("DSML"),
                "A fenced protocol example remains ordinary output.");
            var history=Message("guarded-history");history["guardToolText"]=true;
            history["messages"]=new[]{M("role","user","content","历史问题"),
                M("role","assistant","content","保留的历史正文。\n<｜｜DSML｜｜ calls>"),
                M("role","user","content","guarded-history")};
            Assert((string)Call(api,"ai.chat",history)["text"]=="历史已核对","Legacy raw DSML must not be sent back as assistant history.");
            var catalog=Message("Pi expanded catalog");catalog["piTurn"]=true;
            var declarations=new List<Map>();
            for(int i=0;i<40;i++)declarations.Add(M("name","fixture_tool_"+i,"description","fixture","parameters",M("type","object")));
            catalog["tools"]=declarations;
            Assert((string)Call(api,"ai.chat",catalog)["text"]=="answer","Built-in and approved tools fit in the same Pi catalog");
            while(declarations.Count<65)declarations.Add(M("name","extra_tool_"+declarations.Count,"description","fixture","parameters",M("type","object")));
            Reject(()=>Call(api,"ai.chat",catalog),"工具过多");
            DateTimeOffset cutoff=DateTimeOffset.Now.AddHours(-2);
            string date=DateTimeOffset.Now.ToString("R");
            string feed="<rss><channel><item><title>今日</title><link>https://news.example/item</link><pubDate>"+date+"</pubDate></item>"
                +"<item><title>旧闻</title><link>https://news.example/old</link><pubDate>Mon, 01 Jan 2024 00:00:00 GMT</pubDate></item>"
                +"<item><title>无日期</title><link>https://news.example/unknown</link></item></channel></rss>";
            Assert(NetworkServices.ReadFeed(feed,cutoff).Count==1,"Current news excludes old and undated items");
            var changed = Message("never send"); changed["expectedModel"]="different-model";
            Reject(() => Call(api, "ai.chat", changed), "重新核对");
            changed["expectedModel"]="fixture"; changed["expectedBaseUrl"]="https://different.example/v1";
            Reject(() => Call(api, "ai.chat", changed), "重新核对");
            Assert((bool)Call(api, "ai.test")["ok"], "Actual test");
            var migrated=Items(Call(api,"config.get"),"modelProviders");
            Assert(migrated.Count==1&&(string)((Map)migrated[0])["id"]=="legacy","Existing model in provider list");
            var list=Call(api,"config.set",M("provider",M("action","save","name","视觉","baseUrl",url+"/v1",
                "models",new[]{M("id","fixture","vision",true,"contextWindow",8192),
                    M("id","fixture-alt","label"," 图片分析 ","vision",true,"contextWindow",2048)},"key","fixture-vision")));
            Assert((string)list["activeProviderId"]=="legacy"&&!Json.Serialize(list).Contains("fixture-vision"),"Provider secret isolation");
            string visual=(string)((Map)Items(list,"modelProviders")[1])["id"];
            var visualProvider=(Map)Items(Call(api,"config.get"),"modelProviders")[1];
            Assert((string)((Map)Items(visualProvider,"models")[1])["label"]=="图片分析","Model display name persisted separately from request ID");
            var discovered=(IList)api.DispatchAsync("ai.models",M("providerId",visual,"baseUrl",url+"/v1")).GetAwaiter().GetResult();
            Assert(discovered.Count==2&&(bool)((Map)discovered[1])["vision"],"Model discovery normalizes image capability and duplicates");
            var discoveredSmall=(Map)discovered[1];
            Assert((int)discoveredSmall["contextWindow"]==2048&&(int)discoveredSmall["maxOutputTokens"]==512,"Discovery reads usable model limits");
            foreach(string selectedModel in new[]{"fixture-alt","fixture"}){
                var messages=new[]{M("role","system","content","rules"),M("role","user","content",new string('会',2500)),
                    M("role","assistant","content","earlier answer"),M("role","user","content","budget-current"),
                    M("role","assistant","content","", "tool_calls",new[]{M("id","budget-call","function",M("name","search_workspace","arguments","{}"))}),
                    M("role","tool","content","budget-tool-receipt","tool_call_id","budget-call")};
                var request=M("requestId","compact-test","piTurn",true,"messages",messages,
                    "workflowModel",M("providerId",visual,"modelId",selectedModel));
                Assert((string)Call(api,"ai.chat",request)["text"]=="model budget verified","Model-specific budget retains the active tool exchange");
            }
            var amendedTask=new[]{M("role","system","content","rules"),M("role","user","content",new string('会',2500)),
                M("role","assistant","content","earlier answer"),M("role","user","content","budget-original"),
                M("role","assistant","content","", "tool_calls",new[]{M("id","amended-call","function",M("name","search_workspace","arguments","{}"))}),
                M("role","tool","content","amended-tool-receipt","tool_call_id","amended-call"),
                M("role","user","content","budget-amendment")};
            var amended=M("requestId","amended-task","piTurn",true,"piCurrentTaskStart",3,"messages",amendedTask,
                "workflowModel",M("providerId",visual,"modelId","fixture-alt"));
            Assert((string)Call(api,"ai.chat",amended)["text"]=="amended budget verified","Old exchanges can still be dropped");
            amendedTask[3]["content"]=new string('会',2500);
            amendedTask[6]["content"]="oversized-protected-amendment";
            Reject(()=>Call(api,"ai.chat",amended),"当前任务超出所选模型的上下文窗口");
            Assert(!(bool)Sub(Call(api,"config.get"),"ai")["vision"],"Discovery does not change active model");
            Assert((bool)Call(api,"ai.test",M("providerId",visual,"modelId","fixture-alt","vision",true))["vision"],"Test a saved non-default model");
            Reject(()=>Call(api,"config.set",M("provider",M("action","select","id",visual,"model","missing"))),"未保存在");
            var image=Call(api,"image.store",M("dataUrl","data:image/jpeg;base64,/9j/4AAA/9k="));
            var withImage=M("requestId","vision-turn","messages",new[]{
                M("role","user","content",new[]{M("type","text","text","vision-turn"),M("type","image","id",image["id"])})
            });
            Reject(()=>Call(api,"ai.chat",withImage),"未启用图片");
            withImage["workflowModel"]=M("providerId",visual,"modelId","fixture-alt");
            withImage["expectedModel"]="fixture-alt";
            Assert((string)Call(api,"ai.chat",withImage)["text"]=="红色","Workflow selects a saved non-default model");
            Assert((string)Call(api,"config.get")["activeProviderId"]=="legacy","Workflow does not switch the global default");
            withImage["workflowModel"]=M("providerId",visual,"modelId","missing");
            Reject(()=>Call(api,"ai.chat",withImage),"未保存在");
            withImage.Remove("workflowModel");
            var enabled=Call(api,"config.set",M("provider",M("action","select","id",visual,"model","fixture-alt")));
            Assert((string)Sub(enabled,"ai")["model"]=="fixture-alt","Select a model inside the provider");
            withImage["expectedProviderId"]="legacy";
            Reject(()=>Call(api,"ai.chat",withImage),"重新核对");
            withImage["expectedProviderId"]=visual;
            withImage["expectedModel"]="fixture";
            Reject(()=>Call(api,"ai.chat",withImage),"重新核对");
            withImage["expectedModel"]="fixture-alt";
            Assert((string)Call(api,"ai.chat",withImage)["text"]=="红色","Image content forwarded");
            withImage["piTurn"]=true;
            Assert((string)Call(api,"ai.chat",withImage)["text"]=="红色","Pi image content forwarded");
            var renamed=Call(api,"config.set",M("provider",M("action","save","id",visual,"name","视觉","baseUrl",url+"/v1",
                "models",new[]{M("id","fixture"),M("id","fixture-new","label","图片分析","vision",true)},
                "modelEdit",M("from","fixture-alt","to","fixture-new"))));
            Assert((string)Sub(renamed,"ai")["model"]=="fixture-new","Changing the active mapping updates its request model");
            Reject(()=>Call(api,"image.load",M("id","../connections.v1.dpapi")),"图片引用无效");
            var removed=Call(api,"config.set",M("provider",M("action","remove","id",visual)));
            Assert((string)removed["activeProviderId"]=="legacy"&&(bool)Sub(removed,"ai")["hasKey"],"Deleting default falls back to existing provider");
            Reject(() => Call(api, "ai.chat", Message("401")), "401");
            Reject(() => Call(api, "ai.chat", Message("redirect")), "307");
            Reject(() => Call(api, "ai.chat", Message("oversize")), "过大");
            var slow = api.DispatchAsync("ai.chat", Message("slow"));
            Thread.Sleep(300);
            Assert((bool)Call(api, "ai.cancel", M("requestId", "slow"))["cancelled"], "Cancellation handle");
            Reject(() => slow.GetAwaiter().GetResult(), "取消");
            Assert(!(bool)Call(api, "ai.cancel", M("requestId", "slow"))["cancelled"], "Released request ID");
            var discover = Call(api, "mcp.discover", M("url", url + "/mcp"));
            Assert((int)discover["count"] == 2 && (string)discover["serverName"] == "fixture", "MCP paged discovery");
            var invoke = M("url", url + "/mcp", "name", "echo", "arguments", M("value", "hello"));
            Reject(() => Call(api, "mcp.call", invoke), "核对");
            invoke["confirmed"] = true;
            Assert((string)Call(api, "mcp.call", invoke)["text"] == "hello", "MCP call");
            invoke["name"] = "not-exposed";
            Reject(() => Call(api, "mcp.call", invoke), "未提供");
            var moved = Call(api, "config.set", M("ai", M("baseUrl", url + "/other")));
            Assert(!(bool)Sub(moved, "ai")["hasKey"], "Key removed for new endpoint");
            Call(api, "config.set", M("ai", M("key", "fixture-private")));
            Assert(!(bool)Sub(Call(api, "config.set", M("ai", M("clearKey", true))), "ai")["hasKey"], "Explicit key removal");
        }
        using (var api = new NetworkServices(directory))
            Assert((string)Sub(Call(api, "config.get"), "ai")["model"] == "fixture", "DPAPI persistence");
    }

    sealed class Enterprise : HttpMessageHandler
    {
        public int Patches, Requests, Revision = 1;
        public string Content = "old";
        public bool ServerError;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            Requests++;
            string path = req.RequestUri.AbsolutePath;
            Map body = req.Content == null ? null : Json.Deserialize<Map>(await req.Content.ReadAsStringAsync());
            Map response;
            if (req.RequestUri.Host == "qyapi.weixin.qq.com") {
                Assert(path == "/cgi-bin/gettoken" && req.RequestUri.Query.Contains("corpsecret=fixture-private"), "WeCom request");
                response = M("errcode", 0, "access_token", "hidden-token");
            } else if (path.EndsWith("/tenant_access_token/internal")) {
                Assert(req.RequestUri.Host == "open.feishu.cn" && (string)body["app_secret"] == "fixture-private", "Feishu auth");
                response = M("code", 0, "tenant_access_token", "hidden-token");
            } else {
                Assert(req.RequestUri.Scheme == "https" && req.Headers.Authorization.Parameter == "hidden-token", "Feishu bearer");
                if (path.EndsWith("/batch_update")) {
                    Assert(req.Method.Method == "PATCH" && req.RequestUri.Query.Contains("document_revision_id=1"), "Revision guard");
                    if (ServerError)
                        return new HttpResponseMessage(HttpStatusCode.BadGateway) {
                            Content = new StringContent("fixture-private")
                        };
                    var operation = (Map)Items(body, "requests")[0];
                    var run = Sub((Map)Items(Sub(operation, "update_text_elements"), "elements")[0], "text_run");
                    Assert((bool)Sub(run, "text_element_style")["bold"], "Style retained");
                    Assert((string)operation["block_id"] == "simple-block", "Correct target");
                    Content = (string)run["content"];
                    Revision++; Patches++;
                    response = M("code", 0, "data", M());
                } else if (path.EndsWith("/blocks")) {
                    Assert(req.RequestUri.Query.Contains("document_revision_id=" + Revision), "Pinned read");
                    var simple = M("text_run", M("content", Content, "text_element_style", M("bold", true)));
                    var mixed = M("mention_user", M("user_id", "a"));
                    var blocks = new[] {
                        M("block_id", "simple-block", "block_type", 2, "text", M("elements", new[] { simple })),
                        M("block_id", "mixed-block", "block_type", 2, "text", M("elements", new[] { simple, mixed }))
                    };
                    response = M("code", 0, "data", M("items", blocks, "has_more", false));
                } else {
                    Assert(path.EndsWith("/docx/v1/documents/document123"), "Feishu doc ID");
                    response = M("code", 0, "data", M("document", M("title", "Fixture", "revision_id", Revision)));
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(Json.Serialize(response), Encoding.UTF8, "application/json")
            };
        }
    }

    static void Connectors(string directory)
    {
        var upstream = new Enterprise();
        using (var api = new NetworkServices(directory, upstream)) {
            Call(api, "config.set", M("feishu", M("appId", "fixture", "secret", "fixture-private"),
                                      "wecom", M("corpId", "fixture", "secret", "fixture-private")));
            Assert((bool)Call(api, "wecom.test")["ok"], "WeCom");
            Assert((bool)Call(api, "feishu.test")["ok"], "Feishu");
            const string target = "https://fixture.feishu.cn/docx/document123";
            var doc = Call(api, "feishu.read", M("document", target));
            var blocks = Items(doc, "blocks");
            Assert(blocks.Count == 2 && (bool)((Map)blocks[0])["editable"] && !(bool)((Map)blocks[1])["editable"], "Rich text protected");
            var change = M("id", "simple-block", "oldText", "old", "text", "new");
            var patch = M("document", target, "revision", 3, "changes", new[] { change });
            int before = upstream.Requests;
            Reject(() => Call(api, "feishu.update", patch), "确认");
            Assert(upstream.Requests == before, "No unconfirmed I/O");
            patch["confirmed"] = true;
            Reject(() => Call(api, "feishu.update", patch), "版本");
            patch["revision"] = 1; change["oldText"] = "stale";
            Reject(() => Call(api, "feishu.update", patch), "已变化");
            change["id"] = "mixed-block";
            Reject(() => Call(api, "feishu.update", patch), "富文本");
            Assert(upstream.Patches == 0, "Unsafe write was sent");
            change["id"] = "simple-block"; change["oldText"] = "old";
            upstream.ServerError = true;
            Reject(() => Call(api, "feishu.update", patch), "提交状态未知");
            upstream.ServerError = false;
            var updated = Call(api, "feishu.update", patch);
            Assert(upstream.Patches == 1 && (int)updated["revision"] == 2 && upstream.Content == "new", "Actual PATCH and refresh");
            var cleared = Call(api, "config.set", M("feishu", M("clearSecret", true), "wecom", M("corpId", "another")));
            Assert(!(bool)Sub(cleared, "feishu")["hasSecret"] && !(bool)Sub(cleared, "wecom")["hasSecret"], "Secret clear/identity change");
        }
    }
    public static int Main(string[] args)
    {
        try{
            Local(Path.Combine(args[0], "local"), args[1]);
            StreamDeadlines(Path.Combine(args[0],"stream-deadlines"),args[1]);
            Connectors(Path.Combine(args[0], "enterprise"));
            McpOAuthChecks.Run(Path.Combine(args[0], "mcp-oauth"));
            FeishuReportsChecks.Run(Path.Combine(args[0], "feishu-reports"));
            return 0;
        }catch(Exception error){Console.Error.WriteLine(error.GetType().Name+": "+error.Message);Console.Error.WriteLine(error.StackTrace);return 1;}
    }
}
