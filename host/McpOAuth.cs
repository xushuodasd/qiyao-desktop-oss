using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        sealed class McpChallenge : InvalidOperationException
        {
            internal readonly int Status;
            internal readonly string Metadata, Scope;
            internal McpChallenge(int status,string metadata,string scope):base(status==403?"此 MCP 工具需要其他授权范围。请在连接面板重新授权。":"此 MCP 服务需要授权。请在连接面板授权或重新授权。"){
                Status=status;Metadata=metadata;Scope=scope;
            }
        }
        readonly Action<Uri> openMcpBrowser;
        readonly Dictionary<string,CancellationTokenSource> mcpAuthorization=new Dictionary<string,CancellationTokenSource>();
        readonly SemaphoreSlim mcpRefresh=new SemaphoreSlim(1,1);

        static string ChallengeValue(string parameters,string name){
            var match=Regex.Match(parameters??"","(?:^|,)\\s*"+name+"\\s*=\\s*(?:\"([^\"\\r\\n]*)\"|([^, \\r\\n]+))",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
            return match.Success?(match.Groups[1].Success?match.Groups[1].Value:match.Groups[2].Value):"";
        }
        static McpChallenge ReadMcpChallenge(HttpResponseMessage response){
            int status=(int)response.StatusCode;
            if(status!=401&&status!=403)return null;
            var bearer=response.Headers.WwwAuthenticate.FirstOrDefault(h=>h.Scheme.Equals("Bearer",StringComparison.OrdinalIgnoreCase));
            string args=bearer==null?"":bearer.Parameter;
            if(status==403&&ChallengeValue(args,"error")!="insufficient_scope")return null;
            return new McpChallenge(status,ChallengeValue(args,"resource_metadata"),ChallengeValue(args,"scope"));
        }
        static void OpenMcpBrowser(Uri uri){
            using(var process=Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true})){}
        }
        static Uri OAuthEndpoint(string address){
            Uri uri;
            if(address.Length>2048||!Uri.TryCreate(address,UriKind.Absolute,out uri)||uri.Scheme!="https"||uri.IsLoopback||
                uri.UserInfo.Length>0||uri.Query.Length>0||uri.Fragment.Length>0||uri.HostNameType!=UriHostNameType.Dns||!uri.IdnHost.Contains("."))
                throw Error("远程 MCP OAuth 地址需要使用无凭据、查询或片段的 HTTPS 域名。");
            return uri;
        }
        static bool SameOrigin(Uri first,Uri second){
            return first.Scheme==second.Scheme&&first.Port==second.Port&&String.Equals(first.IdnHost,second.IdnHost,StringComparison.OrdinalIgnoreCase);
        }
        static Uri OnOrigin(string address,Uri origin){
            var result=OAuthEndpoint(address);
            if(!SameOrigin(result,origin))throw Error("OAuth 服务提供了未经确认的跨域地址。");
            return result;
        }
        static string Origin(Uri uri){return uri.GetLeftPart(UriPartial.Authority);}
        static string SafeScope(string value){
            if(value.Length>500||!Regex.IsMatch(value,@"\A[\x20\x21\x23-\x5b\x5d-\x7e]*\z"))throw Error("服务返回了无效的 OAuth 权限范围。");
            return String.Join(" ",value.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries).Distinct());
        }
        static string RandomOAuthValue(){
            var bytes=new byte[32];using(var random=RandomNumberGenerator.Create())random.GetBytes(bytes);return Base64Url(bytes);
        }
        static string Base64Url(byte[] value){return Convert.ToBase64String(value).TrimEnd('=').Replace('+','-').Replace('/','_');}
        static long Epoch(){return (long)(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;}
        static long Expiry(Map credential){long seconds;return Int64.TryParse(Str(credential,"expires"),NumberStyles.None,CultureInfo.InvariantCulture,out seconds)?seconds:0;}

        Map ReadMcpCredential(Uri resource){lock(configLock)return Sub(Sub(ReadSettings(),"mcpOAuth"),resource.AbsoluteUri);}
        bool SaveMcpCredential(Uri resource,Map credential,string expectedAccess=null){
            lock(configLock){
                var settings=ReadSettings();var entries=Sub(settings,"mcpOAuth");
                if(entries==null)settings["mcpOAuth"]=entries=new Map();
                if(expectedAccess!=null){var previous=Sub(entries,resource.AbsoluteUri);if(previous==null||Str(previous,"access")!=expectedAccess)return false;}
                if(credential==null){if(!entries.Remove(resource.AbsoluteUri))return false;}
                else entries[resource.AbsoluteUri]=credential;
                WriteSettings(settings);return true;
            }
        }
        void InvalidateMcpAccess(Uri resource,string access){
            var credential=ReadMcpCredential(resource);
            if(credential==null||Str(credential,"access")!=access)return;
            if(Str(credential,"refresh").Length==0)SaveMcpCredential(resource,null,access);
            else{credential["expires"]="0";SaveMcpCredential(resource,credential,access);}
        }
        async Task<string> McpAccessToken(Uri resource,CancellationToken cancellation){
            var credential=ReadMcpCredential(resource);
            if(credential==null)return "";
            if(Expiry(credential)>Epoch())return Str(credential,"access");
            await mcpRefresh.WaitAsync(cancellation).ConfigureAwait(false);
            try{
                credential=ReadMcpCredential(resource);
                if(credential==null)return "";
                string access=Str(credential,"access"),refresh=Str(credential,"refresh");
                if(Expiry(credential)>Epoch())return access;
                if(refresh.Length==0){SaveMcpCredential(resource,null,access);return "";}
                Uri issuer=OAuthEndpoint(Str(credential,"issuer")),token=OnOrigin(Str(credential,"token"),issuer);
                try{
                    var next=await Redeem(resource,issuer,token,Str(credential,"client"),Str(credential,"scope"),
                        new Dictionary<string,string>{{"grant_type","refresh_token"},{"refresh_token",refresh}},refresh,cancellation).ConfigureAwait(false);
                    return SaveMcpCredential(resource,next,access)?Str(next,"access"):"";
                }catch(InvalidMcpGrant){SaveMcpCredential(resource,null,access);return "";}
            }finally{mcpRefresh.Release();}
        }

        async Task<Map> OAuthMetadata(Uri url,CancellationToken cancellation){
            try{return await Json(HttpMethod.Get,url.AbsoluteUri,null,null,cancellation).ConfigureAwait(false);}
            catch(RemoteHttpException error){if(error.Status==404||error.Status==410)return null;throw;}
        }
        async Task<Map> ProtectedMcpMetadata(Uri resource,string hinted,CancellationToken cancellation){
            string root=Origin(resource)+"/.well-known/oauth-protected-resource";
            string suffix=resource.AbsolutePath=="/"?"":resource.AbsolutePath;
            var urls=new List<Uri>();
            if(hinted.Length>0)urls.Add(OnOrigin(hinted,resource));
            urls.Add(new Uri(root+suffix));urls.Add(new Uri(root));
            foreach(var url in urls.Distinct()){
                var data=await OAuthMetadata(url,cancellation).ConfigureAwait(false);
                if(data==null)continue;
                Uri identifier;
                if(!Uri.TryCreate(Str(data,"resource"),UriKind.Absolute,out identifier)||identifier!=resource)throw Error("授权元数据中的资源与当前 MCP 地址不一致。");
                return data;
            }
            throw Error("该 MCP 服务未发布可读取的受保护资源元数据。");
        }
        async Task<Map> IssuerMetadata(Uri issuer,CancellationToken cancellation){
            string origin=Origin(issuer),suffix=issuer.AbsolutePath=="/"?"":issuer.AbsolutePath.TrimEnd('/');
            var urls=new[]{origin+"/.well-known/oauth-authorization-server"+suffix,origin+"/.well-known/openid-configuration"+suffix,
                origin+suffix+"/.well-known/openid-configuration"};
            foreach(string url in urls.Distinct()){
                var data=await OAuthMetadata(new Uri(url),cancellation).ConfigureAwait(false);
                if(data==null)continue;
                if(OAuthEndpoint(Str(data,"issuer"))!=issuer)throw Error("OAuth 发行方地址与授权元数据不一致。");
                if(!List(data,"code_challenge_methods_supported").Cast<object>().Any(v=>Object.Equals(v,"S256")))throw Error("该 OAuth 服务没有声明支持 PKCE S256。");
                return data;
            }
            throw Error("找不到 OAuth 授权服务器元数据。");
        }
        sealed class InvalidMcpGrant : InvalidOperationException {
            internal InvalidMcpGrant():base("授权已过期或被撤销，请重新授权。"){}
        }
        async Task<Map> Redeem(Uri resource,Uri issuer,Uri token,string client,string scope,Dictionary<string,string> fields,string oldRefresh,CancellationToken cancellation){
            fields["client_id"]=client;fields["resource"]=resource.AbsoluteUri;
            using(var request=Request(HttpMethod.Post,token,null,null)){
                request.Content=new FormUrlEncodedContent(fields);
                using(var reply=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancellation).ConfigureAwait(false)){
                    if(!reply.IsSuccessStatusCode){
                        if((int)reply.StatusCode==400&&Str(Decode(await Body(reply,cancellation).ConfigureAwait(false)),"error")=="invalid_grant")throw new InvalidMcpGrant();
                        throw Error("OAuth 令牌服务返回 HTTP "+(int)reply.StatusCode+"。请核对授权配置。");
                    }
                    var next=Decode(await Body(reply,cancellation).ConfigureAwait(false));
                    string access=Str(next,"access_token"),refresh=Str(next,"refresh_token");
                    if(!Str(next,"token_type").Equals("Bearer",StringComparison.OrdinalIgnoreCase)||access.Length<1||access.Length>8192||!Regex.IsMatch(access,@"\A[A-Za-z0-9._~+/=-]+\z")||refresh.Length>8192||refresh.Any(Char.IsControl))
                        throw Error("OAuth 服务返回的访问凭据格式无效。");
                    int seconds=Int(next,"expires_in");if(seconds<=0)seconds=3600;
                    return Obj("access",access,"refresh",refresh.Length>0?refresh:oldRefresh,"expires",(Epoch()+seconds).ToString(CultureInfo.InvariantCulture),
                        "issuer",issuer.AbsoluteUri,"token",token.AbsoluteUri,"client",client,"scope",SafeScope(Str(next,"scope").Length>0?Str(next,"scope"):scope));
                }
            }
        }
        async Task<object> McpOAuth(string method,Map args){
            if(method=="mcp.oauth.list"){
                lock(configLock){
                    var entries=Sub(ReadSettings(),"mcpOAuth");
                    var result=new List<Map>();
                    if(entries!=null){
                        foreach(var pair in entries){
                            Uri address;
                            if(!Uri.TryCreate(pair.Key,UriKind.Absolute,out address)||address.Scheme!="https")continue;
                            var entry=pair.Value as Map;
                            if(entry==null)continue;
                            result.Add(Obj("url",pair.Key,"connected",Expiry(entry)>Epoch(),
                                "refreshable",Str(entry,"refresh").Length>0,"issuer",Str(entry,"issuer"),
                                "scope",Str(entry,"scope"),"expires",Expiry(entry)));
                        }
                    }
                    return result.OrderBy(item=>Str(item,"url"),StringComparer.Ordinal).ToArray();
                }
            }
            string raw=Required(Str(args,"url"),"MCP 地址",2048);
            if(method=="mcp.oauth.status"){
                var entry=ReadMcpCredential(Endpoint(raw));return Obj("connected",entry!=null&&Expiry(entry)>Epoch(),"refreshable",entry!=null&&Str(entry,"refresh").Length>0);
            }
            Uri resource=OAuthEndpoint(raw);string key=resource.AbsoluteUri;
            if(method=="mcp.oauth.cancel"||method=="mcp.oauth.disconnect"||method=="mcp.oauth.forget"){
                lock(configLock){CancellationTokenSource pendingAuth;if(mcpAuthorization.TryGetValue(key,out pendingAuth))pendingAuth.Cancel();}
                if(method=="mcp.oauth.disconnect"||method=="mcp.oauth.forget"){
                    lock(configLock){
                        var settings=ReadSettings();
                        var entries=Sub(settings,"mcpOAuth");
                        if(entries!=null)entries.Remove(resource.AbsoluteUri);
                        ForgetMcpAgentGrants(settings,resource);
                        WriteSettings(settings);
                    }
                }
                return Obj("connected",false);
            }
            if(method!="mcp.oauth.authorize")throw Error("未知的 MCP 授权操作。");
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stopping.Token)){
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                lock(configLock){if(mcpAuthorization.ContainsKey(key))throw Error("该连接器正在授权。");mcpAuthorization.Add(key,timeout);}
                try{return await AuthorizeMcp(resource,args,timeout.Token).ConfigureAwait(false);}
                catch(OperationCanceledException){throw Error("授权已取消或超时。");}
                catch(HttpRequestException){throw Error("未能连接授权服务，请检查网络和 TLS 证书。");}
                finally{lock(configLock)mcpAuthorization.Remove(key);}
            }
        }
        async Task<object> AuthorizeMcp(Uri resource,Map args,CancellationToken cancellation){
            McpChallenge challenge=null;
            try{await McpPost(resource,new McpSession(),1,"initialize",Obj("protocolVersion","2025-11-25","capabilities",new Map(),"clientInfo",Obj("name","qiyao-desktop","version","1.0.0")),cancellation).ConfigureAwait(false);}
            catch(McpChallenge required){challenge=required;}
            if(challenge==null)return Obj("connected",false,"publicService",true);
            var protectedResource=await ProtectedMcpMetadata(resource,challenge.Metadata,cancellation).ConfigureAwait(false);
            string configured=Str(args,"issuer").Trim();Uri allowed=configured.Length>0?OAuthEndpoint(configured):null;
            var issuers=List(protectedResource,"authorization_servers").Cast<object>().Select(v=>v as string??"").ToArray();
            Uri issuer=null;
            foreach(var address in issuers){
                Uri option;if(!Uri.TryCreate(address,UriKind.Absolute,out option))continue;
                if(allowed!=null?option==allowed:SameOrigin(option,resource)){issuer=OAuthEndpoint(address);break;}
            }
            if(issuer==null)throw Error("该服务使用不同域名的授权服务器。请填写服务提供方公布的 OAuth 发行方地址，再重试。");
            var metadata=await IssuerMetadata(issuer,cancellation).ConfigureAwait(false);
            Uri authorization=OnOrigin(Str(metadata,"authorization_endpoint"),issuer),token=OnOrigin(Str(metadata,"token_endpoint"),issuer);
            string client=Str(args,"clientId").Trim(),scope=SafeScope(challenge.Scope);
            if(client.Length>300||client.Any(Char.IsControl))throw Error("OAuth 客户端 ID 无效。");
            using(var callback=new McpLoopback(RandomOAuthValue())){
                if(client.Length==0){
                    string registration=Str(metadata,"registration_endpoint");
                    if(registration.Length==0)throw Error("该授权服务需要事先登记客户端。请填写公共 OAuth 客户端 ID。");
                    var response=await Json(HttpMethod.Post,OnOrigin(registration,issuer).AbsoluteUri,Obj("client_name","Qiyao Desktop","redirect_uris",new[]{callback.Address},
                        "token_endpoint_auth_method","none","grant_types",new[]{"authorization_code","refresh_token"},"response_types",new[]{"code"}),null,cancellation).ConfigureAwait(false);
                    client=Required(Str(response,"client_id"),"OAuth 客户端 ID",300);
                    if(client.Any(Char.IsControl)||Str(response,"client_secret").Length>0)throw Error("此授权服务没有登记为桌面公共客户端。");
                }
                string verifier=RandomOAuthValue(),proof;
                using(var hash=SHA256.Create())proof=Base64Url(hash.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
                var fields=new Dictionary<string,string>{{"response_type","code"},{"client_id",client},{"redirect_uri",callback.Address},
                    {"resource",resource.AbsoluteUri},{"code_challenge_method","S256"},{"code_challenge",proof},{"state",callback.State}};
                if(scope.Length>0)fields.Add("scope",scope);
                string query=String.Join("&",fields.Select(p=>p.Key+"="+Uri.EscapeDataString(p.Value)));
                cancellation.ThrowIfCancellationRequested();openMcpBrowser(new Uri(authorization.AbsoluteUri+"?"+query));
                string code=await callback.Wait(issuer,cancellation).ConfigureAwait(false);
                var credential=await Redeem(resource,issuer,token,client,scope,new Dictionary<string,string>{{"grant_type","authorization_code"},
                    {"code",code},{"redirect_uri",callback.Address},{"code_verifier",verifier}},"",cancellation).ConfigureAwait(false);
                lock(configLock){cancellation.ThrowIfCancellationRequested();SaveMcpCredential(resource,credential);}
                return Obj("connected",true);
            }
        }
    }
}
