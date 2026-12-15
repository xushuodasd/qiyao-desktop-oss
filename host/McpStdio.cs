using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    internal static class McpStdio
    {
        internal const string ConnectorId="qiyao-local-json";
        const string ScriptHash="21AD55405113D0626A70DAE41B4162F567538E30CA94EBA5B78D139FC048A075";
        const string NodeHash="5C976096E04E5C2C1F091938926234CC9FBEBFE9787DDD149351B3B0ECC707B5";
        static string Hash(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","");}

        static void CheckBinary(Stream stream){
            using(var sha=SHA256.Create())
                if(Hash(sha.ComputeHash(stream))!=NodeHash)throw new IOException("本地 MCP 运行时版本未通过七曜校验。");
        }
        static void CheckScript(Stream stream){
            if(stream.Length>8192)throw new IOException("本地 MCP 组件大小无效。");
            using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),false,4096,true))
            using(var sha=SHA256.Create()){
                var text=reader.ReadToEnd().Replace("\r\n","\n");
                if(Hash(sha.ComputeHash(Encoding.UTF8.GetBytes(text)))!=ScriptHash)throw new IOException("本地 MCP 组件版本未通过七曜校验。");
            }
        }
        static async Task<Map> Rpc(AutomationProcess worker,int id,string method,Map parameters,CancellationToken stop){
            var request=new Map{{"jsonrpc","2.0"},{"method",method}};
            if(id>0)request["id"]=id;
            if(parameters!=null)request["params"]=parameters;
            var response=await worker.Exchange(request,id>0,stop).ConfigureAwait(false);
            if(id==0)return null;
            object format,actual,result;
            if(response==null||!response.TryGetValue("jsonrpc",out format)||!Object.Equals(format,"2.0")||
                !response.TryGetValue("id",out actual)||!Object.Equals(actual,id)||
                !response.TryGetValue("result",out result)||!(result is Map))
                throw new IOException("本地 MCP 返回了无效响应。");
            return (Map)result;
        }
        internal static async Task<Map> Run(string name,Map args,Action<Map> authorize,CancellationToken stop){
            var directory=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"automation");
            var node=Path.Combine(directory,"node.exe");
            var script=Path.Combine(directory,"mcp-local-json.cjs");
            if(!File.Exists(node)||!File.Exists(script))throw new IOException("此安装包缺少经过审核的本地 MCP 组件。");
            using(var executable=new FileStream(node,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var source=new FileStream(script,FileMode.Open,FileAccess.Read,FileShare.Read)){
                CheckBinary(executable);CheckScript(source);
                stop.ThrowIfCancellationRequested();
                // Both command and executable come from fixed build paths, never from a catalog entry.
                using(var worker=new AutomationProcess(node,"mcp-local-json.cjs")){
                    var hello=new Map{{"protocolVersion","2025-11-25"},{"capabilities",new Map()},
                        {"clientInfo",new Map{{"name","qiyao-desktop"},{"version","1.0.0"}}}};
                    await Rpc(worker,1,"initialize",hello,stop).ConfigureAwait(false);
                    await Rpc(worker,0,"notifications/initialized",null,stop).ConfigureAwait(false);
                    var directoryResult=await Rpc(worker,2,"tools/list",new Map(),stop).ConfigureAwait(false);
                    if(name==null)return directoryResult;
                    var tool=NetworkServices.FindMcpAgentTool(directoryResult,name);
                    authorize(tool);
                    return NetworkServices.McpPublicResult(await Rpc(worker,3,"tools/call",new Map{{"name",name},{"arguments",args}},stop).ConfigureAwait(false));
                }
            }
        }
    }
}
