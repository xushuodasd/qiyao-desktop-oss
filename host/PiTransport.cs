using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    public sealed partial class NetworkServices
    {
        static string PiName(Map item)
        {
            var name=Str(item,"name");
            if (!Regex.IsMatch(name,@"\A[A-Za-z0-9_-]{1,64}\z")) throw Error("模型工具名称无效。");
            return name;
        }

        static IList PiDeclarations(Map args)
        {
            var items=List(args,"tools");
            if(items.Count>64)throw Error("单次请求的工具过多。");
            var result=new List<object>();
            foreach(var value in items){
                var tool=value as Map;
                var schema=Sub(tool,"parameters");
                if(Str(schema,"type")!="object" || Codec().Serialize(schema).Length>16000)throw Error("工具声明无效。");
                result.Add(Obj("type","function","function",Obj("name",PiName(tool),"description",Str(tool,"description"),"parameters",schema)));
            }
            return result;
        }

        static Map PiHistoryMessage(Map m)
        {
            string role=Str(m,"role"),text=Str(m,"content");
            var result=Obj("role",role,"content",text);
            if(role=="tool")result["tool_call_id"]=Required(Str(m,"tool_call_id"),"工具调用编号",256);
            else if(role=="assistant"){
                var calls=List(m,"tool_calls");
                if(calls.Count>0){
                    if(calls.Count>16)throw Error("工具调用过多。");
                    var normalized=new List<object>();
                    foreach(var value in calls){
                        var call=value as Map;var fn=Sub(call,"function");
                        normalized.Add(Obj("id",Required(Str(call,"id"),"调用编号",256),"type","function","function",Obj("name",PiName(fn),"arguments",Str(fn,"arguments"))));
                    }
                    result["tool_calls"]=normalized;
                }
                if(m.ContainsKey("reasoning_content"))result["reasoning_content"]=Str(m,"reasoning_content");
            }else if(role!="user"&&role!="system")throw Error("不支持的消息角色。");
            return result;
        }

        static Map PiReply(string text,string model,IList calls,string reasoning,string finish)
        {
            if(calls.Count>16)throw Error("模型一次请求了过多工具。");
            if(String.IsNullOrWhiteSpace(text)&&calls.Count==0&&finish!="length"&&finish!="content_filter"&&finish!=ModelReplyText.ProtocolError)
                throw Error("模型没有返回正文或工具调用。");
            return Obj("text",text,"model",model,"toolCalls",calls,"reasoning",reasoning,"finish",finish);
        }

        sealed class ModelReplyText
        {
            internal const string ProtocolError="tool_protocol_error";
            const string Marker="<|DSML|";
            static readonly Regex Tag=new Regex(@"<[｜|]{1,2}DSML[｜|]",RegexOptions.IgnoreCase);
            static readonly Regex NormalizePrefix=new Regex(@"\|(?=\|)");
            readonly StringBuilder text=new StringBuilder();
            readonly bool guarded;
            string pending="";
            bool fenced,inlineCode,linePrefix=true;
            int lineTicks;
            internal bool Malformed {get;private set;}
            internal string Text {get{return text.ToString();}}

            internal ModelReplyText(bool guarded){this.guarded=guarded;}

            // Match the chat renderer's backtick fences and track the context once
            // across chunks, including when a fence's ticks arrive separately.
            void Advance(string value,int start,int end)
            {
                for(int i=start;i<end;i++){
                    char ch=value[i];
                    if(ch=='\n'){linePrefix=true;lineTicks=0;inlineCode=false;continue;}
                    if(linePrefix){
                        if(ch=='`'){if(++lineTicks==3)fenced=!fenced;continue;}
                        if(lineTicks==0&&Char.IsWhiteSpace(ch))continue;
                        linePrefix=false;
                        if(lineTicks==1&&!fenced)inlineCode=true;
                    }
                    if(ch=='`'&&!fenced&&lineTicks<3)inlineCode=!inlineCode;
                }
            }

            bool InCode {get{return fenced||inlineCode||lineTicks>=3||(linePrefix&&lineTicks==1);}}

            internal string Append(string part,bool final=false)
            {
                if(Malformed)return "";
                string next=pending+part;
                pending="";
                if(guarded){
                    int processed=0;
                    foreach(Match match in Tag.Matches(next)){
                        Advance(next,processed,match.Index);
                        processed=match.Index;
                        if(InCode)continue;
                        next=next.Substring(0,match.Index);
                        Malformed=true;
                        break;
                    }
                    int last=Malformed?-1:next.LastIndexOf('<');
                    if(last>=0 && next.Length-last<=64){
                        string tail=next.Substring(last);
                        string key=NormalizePrefix.Replace(tail.Replace('｜','|'),"");
                        if(key.Length<Marker.Length&&Marker.StartsWith(key,StringComparison.OrdinalIgnoreCase)){
                            if(!final){pending=tail;next=next.Substring(0,last);}
                            else if(key.Length==Marker.Length-1){
                                Advance(next,processed,last);processed=last;
                                if(!InCode){Malformed=true;next=next.Substring(0,last);}
                            }
                        }
                    }
                    Advance(next,processed,next.Length);
                }
                text.Append(next);
                return next;
            }
        }

        sealed class PiFragments
        {
            sealed class Parts { public string Id="",Name="";public readonly StringBuilder Args=new StringBuilder(); }
            readonly SortedDictionary<int,Parts> parts=new SortedDictionary<int,Parts>();
            public readonly StringBuilder Reasoning=new StringBuilder();
            public int Append(Map delta)
            {
                string reasoning=Str(delta,"reasoning_content");
                int bytes=Utf8.GetByteCount(reasoning);
                Reasoning.Append(reasoning);
                foreach(var item in List(delta,"tool_calls")){
                    var call=item as Map;int index=Int(call,"index");
                    if(index<0||index>=16)throw Error("模型返回了无效的工具序号。");
                    Parts p;if(!parts.TryGetValue(index,out p))parts.Add(index,p=new Parts());
                    var fn=Sub(call,"function");
                    string id=Str(call,"id"),name=Str(fn,"name"),args=Str(fn,"arguments");
                    if(p.Id.Length+id.Length>256||p.Name.Length+name.Length>64)throw Error("模型返回了无效的工具调用。");
                    p.Id+=id;p.Name+=name;p.Args.Append(args);
                    bytes+=Utf8.GetByteCount(id)+Utf8.GetByteCount(name)+Utf8.GetByteCount(args);
                }
                return bytes;
            }
            public IList Calls()
            {
                return parts.Values.Select(p=>Obj("id",p.Id,"type","function","function",Obj("name",p.Name,"arguments",p.Args.ToString()))).ToArray();
            }
        }
    }
}
