using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class Services
    {
        static string McpField(Map source,string key){object value;return source.TryGetValue(key,out value)?value as string??"":"";}
        static bool McpDirect(Map value){object raw;return value.TryGetValue("direct",out raw)&&Object.Equals(raw,true);}

        Map CheckMcpAgentTarget(Map target){
            string id=McpField(target,"connectorId"),url=McpField(target,"url");
            if(id==McpStdio.ConnectorId){
                if(url!="")throw new InvalidOperationException("本地 MCP 组件不能配置服务地址。");
            }else{
                Uri parsed;
                if(!Uri.TryCreate(url,UriKind.Absolute,out parsed)||parsed.Scheme!="https"||parsed.UserInfo!=""||parsed.Query!=""||parsed.Fragment!="")
                    throw new InvalidOperationException("助理只调用已启用的 HTTPS 连接器和七曜内置本地组件。");
                url=parsed.AbsoluteUri;
            }
            lock(gate){
                EnsureLoaded();
                object rawStudio,rawEnabled,rawInstalled;
                var studio=state.TryGetValue("studio",out rawStudio)?rawStudio as Map:null;
                var enabled=studio!=null&&studio.TryGetValue("enabledExtensions",out rawEnabled)?rawEnabled as IList:null;
                var installed=studio!=null&&studio.TryGetValue("installedExtensions",out rawInstalled)?rawInstalled as IList:enabled;
                if(enabled==null||!enabled.Contains(id)||installed==null||!installed.Contains(id))
                    throw new InvalidOperationException("此连接器当前未安装或已关闭。");
                var normalized=new Map{{"connectorId",id},{"url",url}};
                if(id!=McpStdio.ConnectorId)CheckMcpAuthorizationTarget(normalized);
                return normalized;
            }
        }
        static Map PublicMcpAgentGrant(Map grant){
            return new Map{{"id",McpField(grant,"id")},{"name",McpField(grant,"name")},{"connectorId",McpField(grant,"connectorId")},
                {"description",McpField(grant,"description")},{"direct",McpDirect(grant)},{"inputSchema",grant["inputSchema"]}};
        }
        internal Map[] McpAgentTools(){
            var visible=new List<Map>();
            foreach(var grant in network.McpAgentGrants()){
                try{CheckMcpAgentTarget(grant);visible.Add(PublicMcpAgentGrant(grant));}
                catch(InvalidOperationException){}
            }
            return visible.ToArray();
        }
        internal async Task<Map> DescribeMcpAgentTools(Map input,CancellationToken cancellation){
            var target=CheckMcpAgentTarget(input);
            if(McpField(target,"connectorId")!=McpStdio.ConnectorId)
                return await network.McpAgentRemote(target,false,null,cancellation).ConfigureAwait(false);
            return await McpStdio.Run(null,null,null,cancellation).ConfigureAwait(false);
        }
        internal Map GrantMcpAgentTool(Map input,Map reviewed){
            var target=CheckMcpAgentTarget(input);
            string id=McpField(target,"connectorId"),name=McpField(reviewed,"name");
            bool direct=IsReviewedMcpRead(id,name);
            return PublicMcpAgentGrant(network.SaveMcpAgentGrant(target,reviewed,direct));
        }
        internal static bool IsReviewedMcpRead(string id,string name){
            return (id==McpStdio.ConnectorId&&name=="validate_json")||(id=="cloudflare-docs"&&name=="search_cloudflare_documentation");
        }
        static void ValidateReviewedMcpRead(string connector,string name,Map args){
            if(!IsReviewedMcpRead(connector,name))return;
            string field=connector==McpStdio.ConnectorId?"text":"query";
            string value=McpField(args,field);
            if(args.Count!=1||!args.ContainsKey(field)||!(args[field] is string)||value.Length>(field=="text"?4000:1000))
                throw new InvalidOperationException("本机核准的工具只接受限定的文本查询参数。");
        }
        internal bool RevokeMcpAgentTool(Map input){
            return network.RevokeMcpAgentGrant(McpField(input,"connectorId"),McpField(input,"id"));
        }
        internal Map RequireMcpAgentGrant(string id){
            var grant=network.McpAgentGrants().FirstOrDefault(entry=>McpField(entry,"id")==id);
            if(grant==null)throw new InvalidOperationException("此工具尚未获准供助理调用，或授权已撤销。");
            CheckMcpAgentTarget(grant);
            return grant;
        }
        internal async Task<Map> InvokeMcpAgentTool(Map grant,Map args,Action dispatch,CancellationToken stop){
            string id=McpField(grant,"id"),name=McpField(grant,"name"),connectorId=McpField(grant,"connectorId");
            var target=CheckMcpAgentTarget(RequireMcpAgentGrant(id));
            ValidateReviewedMcpRead(connectorId,name,args);
            Action<Map> recheck=current=>{
                stop.ThrowIfCancellationRequested();
                RequireMcpAgentGrant(id);
                if(NetworkServices.McpToolFingerprint(current)!=McpField(grant,"fingerprint"))
                    throw new InvalidOperationException("服务的工具定义已更新，请在连接面板重新审核。");
                dispatch();
            };
            if(connectorId==McpStdio.ConnectorId)
                return await McpStdio.Run(name,args,recheck,stop).ConfigureAwait(false);
            target["name"]=name;target["arguments"]=args;target["confirmed"]=true;
            return await network.McpAgentRemote(target,true,recheck,stop).ConfigureAwait(false);
        }
    }
}
