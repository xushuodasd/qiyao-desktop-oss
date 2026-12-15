using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Automation;

namespace Qiyao
{
    internal static class DesktopWorker
    {
        [STAThread]
        static int Main(){
            Console.InputEncoding=new UTF8Encoding(false);Console.OutputEncoding=new UTF8Encoding(false);
            var json=new JavaScriptSerializer{MaxJsonLength=2*1024*1024};
            string line=Console.ReadLine();
            if(line==null)return 1;
            try{Console.WriteLine(json.Serialize(new {ok=true,result=Run(json.Deserialize<Dictionary<string,object>>(line))}));}
            catch(Exception e){Console.WriteLine(json.Serialize(new {ok=false,error=e.Message}));}
            return 0;
        }

        static string Id(AutomationElement element){return String.Join(".",element.GetRuntimeId().Select(x=>x.ToString(CultureInfo.InvariantCulture)));}
        static string Clip(string value,int size){value=value??"";return value.Length>size?value.Substring(0,size):value;}

        static IEnumerable<AutomationElement> Descendants(AutomationElement root,int pid){
            var walker=TreeWalker.ControlViewWalker;
            var stack=new Stack<AutomationElement>();
            var first=walker.GetFirstChild(root);
            if(first!=null)stack.Push(first);
            for(int visited=0;stack.Count>0&&visited<500;visited++){
                var item=stack.Pop();
                var sibling=walker.GetNextSibling(item);
                if(sibling!=null)stack.Push(sibling);
                if(item.Current.ProcessId!=pid||item.Current.IsPassword)continue;
                var child=walker.GetFirstChild(item);
                if(child!=null)stack.Push(child);
                if(!item.Current.IsOffscreen)yield return item;
            }
        }

        static object Run(Dictionary<string,object> request){
            int pid=Convert.ToInt32(request["pid"]);
            var handle=new IntPtr(Int64.Parse((string)request["window"],CultureInfo.InvariantCulture));
            long start=Int64.Parse((string)request["start"],CultureInfo.InvariantCulture);
            string marker=(string)request["marker"];
            var target=WindowTarget.Verify(handle,pid,start,marker);
            var root=AutomationElement.FromHandle(handle);
            if(root==null||root.Current.ProcessId!=pid)throw new InvalidOperationException("无法读取授权窗口。");
            string operation=(string)request["operation"];
            if(operation=="snapshot"){
                var controls=new List<object>();
                int remaining=9000;
                foreach(var item in Descendants(root,pid)){
                    var data=Describe(item,remaining);
                    object text;if(data.TryGetValue("text",out text))remaining-=((string)text).Length;
                    if(data.Count>0)controls.Add(data);
                    if(controls.Count>=90)break;
                }
                return new {title=target.Title,application=target.Application,controls};
            }
            string id=(string)request["id"],action=(string)request["action"];
            var selected=Descendants(root,pid).FirstOrDefault(item=>Id(item)==id);
            if(selected==null)throw new InvalidOperationException("控件已变化，请重新读取窗口。");
            var info=Describe(selected,0);
            object supported;
            if(!info.TryGetValue(action,out supported)||!Object.Equals(supported,true))throw new InvalidOperationException("控件不支持该操作。");
            if(operation=="inspect")return info;
            if(operation!="perform"||!Object.Equals(info["name"],request["name"])||!Object.Equals(info["kind"],request["kind"]))
                throw new InvalidOperationException("确认后控件发生变化，请重新读取窗口。");
            if(WindowTarget.Verify(handle,pid,start,marker).Title!=(string)request["title"])
                throw new InvalidOperationException("确认后窗口标题已变化，请重新读取窗口。");
            object pattern;
            if(action=="fill")((ValuePattern)selected.GetCurrentPattern(ValuePattern.Pattern)).SetValue((string)request["value"]);
            else if(selected.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))((InvokePattern)pattern).Invoke();
            else if(selected.TryGetCurrentPattern(TogglePattern.Pattern,out pattern))((TogglePattern)pattern).Toggle();
            else ((SelectionItemPattern)selected.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            return new {done=true,name=info["name"],title=target.Title};
        }

        static Dictionary<string,object> Describe(AutomationElement item,int remaining){
            var current=item.Current;
            var kind=current.ControlType;
            string name=Clip(current.Name,180);
            object pattern,value;
            bool fill=current.IsEnabled&&item.TryGetCurrentPattern(ValuePattern.Pattern,out value)&&!((ValuePattern)value).Current.IsReadOnly;
            bool click=current.IsEnabled&&(item.TryGetCurrentPattern(InvokePattern.Pattern,out pattern)||item.TryGetCurrentPattern(TogglePattern.Pattern,out pattern)||item.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern));
            var data=new Dictionary<string,object>();
            if(name.Length==0&&!click&&!fill&&kind!=ControlType.Document)return data;
            data["id"]=Id(item);data["name"]=name.Length>0?name:kind.ProgrammaticName;
            data["kind"]=kind.ProgrammaticName;data["click"]=click;data["fill"]=fill;
            if(remaining>0&&(kind==ControlType.Edit||kind==ControlType.Document)){
                int limit=Math.Min(5000,remaining);
                if(item.TryGetCurrentPattern(TextPattern.Pattern,out pattern))data["text"]=Clip(((TextPattern)pattern).DocumentRange.GetText(limit),limit);
                else if(item.TryGetCurrentPattern(ValuePattern.Pattern,out pattern))data["text"]=Clip(((ValuePattern)pattern).Current.Value,limit);
            }
            return data;
        }
    }
}
