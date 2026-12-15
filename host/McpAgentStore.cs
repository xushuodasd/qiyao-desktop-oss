using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        static object CanonicalToolValue(object value){
            var map=value as Map;
            if(map!=null){
                var normalized=new SortedDictionary<string,object>(StringComparer.Ordinal);
                foreach(var entry in map)normalized.Add(entry.Key,CanonicalToolValue(entry.Value));
                return normalized;
            }
            var list=value as IList;
            if(list!=null)return list.Cast<object>().Select(CanonicalToolValue).ToArray();
            return value;
        }
        internal static Map ReviewableMcpTool(Map tool){
            string name=Str(tool,"name"),description=Str(tool,"description");
            if(name.Length>128||!Regex.IsMatch(name,@"\A[A-Za-z0-9_.:-]+\z"))throw Error("工具名称不适合供助理调用。");
            var schema=Sub(tool,"inputSchema");
            if(schema==null||Str(schema,"type")!="object"||Codec().Serialize(schema).Length>10000)
                throw Error("工具参数定义不适合供助理调用。");
            return Obj("name",name,"description",description,"inputSchema",schema);
        }
        internal static string McpToolFingerprint(Map tool){
            var key=Codec().Serialize(CanonicalToolValue(ReviewableMcpTool(tool)));
            using(var hash=SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(Utf8.GetBytes(key)));
        }

        internal Map[] McpAgentGrants(){
            lock(configLock)return List(ReadSettings(),"mcpAgentGrants").OfType<Map>().ToArray();
        }
        internal Map SaveMcpAgentGrant(Map target,Map tool,bool direct){
            var approved=ReviewableMcpTool(tool);
            lock(configLock){
                var settings=ReadSettings();
                var records=List(settings,"mcpAgentGrants").OfType<Map>().Where(item=>
                    Str(item,"connectorId")!=Str(target,"connectorId")||Str(item,"url")!=Str(target,"url")||Str(item,"name")!=Str(tool,"name")).ToList();
                if(records.Count>=12)throw Error("最多可批准 12 个 MCP 工具，请先移除不用的工具。");
                var record=Obj("id",Guid.NewGuid().ToString("N"),"connectorId",Str(target,"connectorId"),"url",Str(target,"url"),
                    "name",Str(approved,"name"),"description",Str(approved,"description"),
                    "fingerprint",McpToolFingerprint(approved),"inputSchema",Sub(approved,"inputSchema"),
                    "direct",direct);
                records.Add(record);
                settings["mcpAgentGrants"]=records;
                WriteSettings(settings);
                return record;
            }
        }
        internal bool RevokeMcpAgentGrant(string connectorId,string grantId){
            lock(configLock){
                var settings=ReadSettings();var entries=List(settings,"mcpAgentGrants");
                var kept=entries.OfType<Map>().Where(m=>Str(m,"id")!=grantId||Str(m,"connectorId")!=connectorId).ToArray();
                if(kept.Length==entries.Count)return false;
                settings["mcpAgentGrants"]=kept;WriteSettings(settings);return true;
            }
        }
        static void ForgetMcpAgentGrants(Map settings,Uri resource){
            settings["mcpAgentGrants"]=List(settings,"mcpAgentGrants").OfType<Map>()
                .Where(item=>Str(item,"url")!=resource.AbsoluteUri).ToArray();
        }

        internal async Task<Map> McpAgentRemote(Map args,bool call,Action<Map> beforeToolCall,CancellationToken stop){
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop,stopping.Token)){
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                return (Map)await Mcp(args,call,timeout.Token,beforeToolCall).ConfigureAwait(false);
            }
        }
    }
}
