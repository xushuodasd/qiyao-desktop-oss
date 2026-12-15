using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class McpOAuthChecks
{
    const string Resource="https://mcp.fixture.test/mcp",Issuer="https://login.fixture.test/team",Client="fixture-public";
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static void Check(bool result,string label){if(!result)throw new Exception(label);}
    static Map Fields(params object[] fields){var m=new Map();for(int n=0;n<fields.Length;n+=2)m.Add((string)fields[n],fields[n+1]);return m;}
    static Dictionary<string,string> Query(string text){
        var result=new Dictionary<string,string>();
        foreach(string field in text.TrimStart('?').Split('&')){int split=field.IndexOf('=');if(split>0)result.Add(field.Substring(0,split),Uri.UnescapeDataString(field.Substring(split+1).Replace('+',' ')));}
        return result;
    }
    static Map Run(NetworkServices network,string operation,Map fields){return (Map)network.DispatchAsync(operation,fields).GetAwaiter().GetResult();}
    static object RunRaw(NetworkServices network,string operation,Map fields){return network.DispatchAsync(operation,fields).GetAwaiter().GetResult();}
    static HttpResponseMessage Reply(HttpStatusCode status,object body=null){return new HttpResponseMessage(status){Content=new StringContent(body==null?"":Json.Serialize(body),Encoding.UTF8,"application/json")};}

    sealed class Provider:HttpMessageHandler
    {
        internal string Challenge, Redirect;
        internal int Refreshes, Invocations, Deletes, Begins;
        internal bool Revoked,ChangedTool;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            string url=request.RequestUri.AbsoluteUri;
            if(url=="https://mcp.fixture.test/.well-known/oauth-protected-resource/mcp")return Reply(HttpStatusCode.OK,Fields("resource",Resource,"authorization_servers",new[]{Issuer}));
            if(url=="https://login.fixture.test/.well-known/oauth-authorization-server/team")return Reply(HttpStatusCode.OK,
                Fields("issuer",Issuer,"authorization_endpoint","https://login.fixture.test/authorize","token_endpoint","https://login.fixture.test/token",
                    "code_challenge_methods_supported",new[]{"S256"}));
            if(url=="https://login.fixture.test/token"){
                Check(request.Headers.Authorization==null,"Bearer not passed to token host");
                var fields=Query(await request.Content.ReadAsStringAsync());
                Check(fields["resource"]==Resource&&fields["client_id"]==Client,"Audience-bound exchange");
                if(fields["grant_type"]=="refresh_token"){
                    Check(fields["refresh_token"]=="refresh-fixture","Refresh from DPAPI");Refreshes++;
                    return Revoked?Reply(HttpStatusCode.BadRequest,Fields("error","invalid_grant")):
                        Reply(HttpStatusCode.OK,Fields("access_token","refresh-access-fixture","token_type","Bearer","expires_in",1));
                }
                string digest;
                using(var sha=SHA256.Create())digest=Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(fields["code_verifier"]))).TrimEnd('=').Replace('+','-').Replace('/','_');
                Check(fields["code"]=="fixture-code"&&fields["redirect_uri"]==Redirect&&digest==Challenge,"Signed-in callback bound by state and PKCE");
                return Reply(HttpStatusCode.OK,Fields("access_token","access-fixture","token_type","Bearer","refresh_token","refresh-fixture","expires_in",1));
            }
            Check(url==Resource,"Call to an unexpected origin or path");
            if(request.Headers.Authorization==null){
                var reply=Reply(HttpStatusCode.Unauthorized);
                reply.Headers.TryAddWithoutValidation("WWW-Authenticate","Bearer resource_metadata=\"https://mcp.fixture.test/.well-known/oauth-protected-resource/mcp\", scope=\"tools:read\"");
                return reply;
            }
            string auth=request.Headers.Authorization.ToString();
            Check(auth=="Bearer access-fixture"||auth=="Bearer refresh-access-fixture","Only scoped access bearer is attached");
            if(request.Method==HttpMethod.Delete){Deletes++;return Reply(HttpStatusCode.NoContent);}
            var body=Json.Deserialize<Map>(await request.Content.ReadAsStringAsync());var method=(string)body["method"];
            if(method=="notifications/initialized")return Reply(HttpStatusCode.Accepted);
            object result;
            if(method=="initialize"){
                Begins++;result=Fields("protocolVersion","2025-11-25","serverInfo",Fields("name","OAuth fixture"),"capabilities",Fields("tools",new Map()));
            }else if(method=="tools/list")result=Fields("tools",new[]{Fields("name","echo","description","Echo fixture","inputSchema",
                Fields("type","object","properties",Fields("attempt",Fields("type",ChangedTool?"string":"integer"))))});
            else if(method=="tools/call"){
                Invocations++;
                var args=(Map)((Map)body["params"])["arguments"];
                Check((int)args["attempt"]==3,"Native MCP call retains typed arguments");
                result=Fields("content",new[]{Fields("type","text","text","授权工具结果")},"structuredContent",Fields("attempt",3,"ok",true));
            }
            else throw new Exception("Unexpected fixture method");
            var rpc=Reply(HttpStatusCode.OK,Fields("jsonrpc","2.0","id",body["id"],"result",result));
            if(method=="initialize")rpc.Headers.Add("Mcp-Session-Id","fixture-oauth-session");
            return rpc;
        }
    }
    internal static void Run(string directory){
        var bounded=NetworkServices.McpPublicResult(Fields("content",new[]{
            Fields("type","image","mimeType","image/png","data",new string('X',20000)),
            Fields("type","text","text",new string('你',45000))
        },"structuredContent",Fields("oversize",new string('Y',18000))));
        var output=(Map[])bounded["content"];
        Check(output.Length==1&&(string)output[0]["type"]=="image"&&(bool)output[0]["omitted"]&&!output[0].ContainsKey("data")&&
            !bounded.ContainsKey("structuredContent")&&(bool)bounded["truncated"]&&((string)bounded["text"]).Length<40030,
            "MCP receipt limits text, discards over-budget structured results, and omits binary payloads");
        var fallback=NetworkServices.McpPublicResult(Fields("structuredContent",Fields("plain",true)));
        Check((string)fallback["text"]=="{\"plain\":true}"&&(bool)((Map)fallback["structuredContent"])["plain"],"Structured-only result retains a text fallback");
        var handler=new Provider();Task browser=null;
        var args=Fields("url",Resource,"connectorId","custom-mcp-fixture","clientId",Client);
        using(var network=new NetworkServices(directory,handler,uri=>{
            var parameters=Query(uri.Query);
            Check(uri.Host=="login.fixture.test"&&parameters["resource"]==Resource&&parameters["code_challenge_method"]=="S256"&&parameters["scope"]=="tools:read","Discovered authorization and minimum scope");
            handler.Challenge=parameters["code_challenge"];handler.Redirect=parameters["redirect_uri"];
            browser=Task.Run(async()=>{
                using(var client=new HttpClient(new HttpClientHandler{UseProxy=false})){
                    string prefix=handler.Redirect+"?iss="+Uri.EscapeDataString(Issuer)+"&code=fixture-code&state=";
                    Check((await client.GetAsync(prefix+"invalid")).StatusCode==HttpStatusCode.BadRequest,"Mismatched state is ignored");
                    Check((await client.GetAsync(prefix+parameters["state"])).StatusCode==HttpStatusCode.OK,"Loopback approval callback");
                }
            });
        })){
            Check((bool)Run(network,"mcp.discover",args)["requiresAuthorization"],"Discovery asks for authorization");
            try{Run(network,"mcp.oauth.authorize",args);throw new Exception("Cross-origin issuer not checked");}
            catch(InvalidOperationException e){Check(e.Message.Contains("不同域名"),"Cross-origin requires an explicit issuer");}
            args["issuer"]=Issuer;
            Check((bool)Run(network,"mcp.oauth.authorize",args)["connected"],"Auth resolves to a connected status");
            browser.GetAwaiter().GetResult();
            Check((bool)Run(network,"mcp.oauth.status",args)["refreshable"],"Refresh persisted");
            var listed=(object[])RunRaw(network,"mcp.oauth.list",new Map());
            Check(listed.Length==1&&(string)((Map)listed[0])["url"]==Resource,"OAuth list exposes the authorized resource");
            string publicList=Json.Serialize(listed);
            Check(!publicList.Contains("access-fixture")&&!publicList.Contains("refresh-fixture"),"OAuth list omits credentials");
            Check(!Json.Serialize(Run(network,"config.get",new Map())).Contains("refresh-fixture"),"Public settings omit credentials");
            Thread.Sleep(1200);
            Check((int)Run(network,"mcp.discover",args)["count"]==1&&handler.Refreshes==1,"Refresh before rediscovery");
            args["name"]="echo";args["arguments"]=Fields("attempt",3);args["confirmed"]=true;
            Check((string)Run(network,"mcp.call",args)["text"]=="授权工具结果"&&handler.Invocations==1&&handler.Deletes==handler.Begins,"Authorized standalone tool call and cleanup");
            var tool=NetworkServices.FindMcpAgentTool(Run(network,"mcp.discover",args),"echo");
            var grant=network.SaveMcpAgentGrant(args,tool,false);
            Check(network.McpAgentGrants().Length==1,"Reviewed grant stored privately");
            Action<Map> enforce=current=>{
                if(NetworkServices.McpToolFingerprint(current)!=(string)grant["fingerprint"])
                    throw new InvalidOperationException("Unreviewed tool definition");
            };
            handler.ChangedTool=true;
            try{network.McpAgentRemote(args,true,enforce,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("Unreviewed tool dispatched");}
            catch(InvalidOperationException e){Check(e.Message=="Unreviewed tool definition"&&handler.Invocations==1,"Changed definition blocked before dispatch");}
            handler.ChangedTool=false;
            var receipt=network.McpAgentRemote(args,true,enforce,CancellationToken.None).GetAwaiter().GetResult();
            Check(handler.Invocations==2&&(int)((Map)receipt["structuredContent"])["attempt"]==3&&
                (string)((Map[])receipt["content"])[0]["text"]=="授权工具结果","Approved tool keeps structured and text results with current definition");
            handler.Revoked=true;Thread.Sleep(1200);
            Check((bool)Run(network,"mcp.discover",args)["requiresAuthorization"]&&!(bool)Run(network,"mcp.oauth.status",args)["refreshable"],"Remote revocation clears unusable credentials");
            Check((bool)Run(network,"mcp.oauth.authorize",args)["connected"],"Reauthorization succeeds");browser.GetAwaiter().GetResult();
            Check(!(bool)Run(network,"mcp.oauth.disconnect",args)["connected"]&&(bool)Run(network,"mcp.discover",args)["requiresAuthorization"],"Disconnect removes the bearer");
            Check(((object[])RunRaw(network,"mcp.oauth.list",new Map())).Length==0,"Disconnect clears the OAuth list");
            Check(network.McpAgentGrants().Length==0,"Disconnect removes prior assistant tool grants");
            Check((bool)Run(network,"mcp.oauth.authorize",args)["connected"],"Reauthorization before forget succeeds");browser.GetAwaiter().GetResult();
            Check(!(bool)Run(network,"mcp.oauth.forget",args)["connected"],"Forget reports a disconnected status");
            Check(((object[])RunRaw(network,"mcp.oauth.list",new Map())).Length==0,"Forget removes the local OAuth entry");
            Check(network.McpAgentGrants().Length==0,"Forget removes assistant tool grants");
        }
        Console.WriteLine("PASS: verified OAuth issuer, loopback state, PKCE, resource binding, refresh, revocation and MCP bearer transport");
    }
}
