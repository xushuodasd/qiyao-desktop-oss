using System.Collections.Generic;
using System.IO;

namespace Qiyao
{
    internal sealed class CodingTaskActivity
    {
        readonly object gate=new object();
        readonly HashSet<string> changing=new HashSet<string>();
        readonly Dictionary<string,int> active=new Dictionary<string,int>();

        static bool Observes(string method,string operation)
        {
            switch(method){
                case "local.status": case "project.git": case "project.gitDiff": case "project.read": case "project.diagnostics": case "project.review": case "project.uiAuditVersion":
                case "preview.listFiles": case "preview.taskFile": case "preview.layout": case "preview.history":
                case "preview.release": case "preview.closeWeb": case "preview.cancelCommand":
                    return true;
                case "local.run":
                    return operation=="list"||operation=="find"||operation=="read"||operation=="searchText"||operation=="readLines"||operation=="stat"||
                        operation=="imageReceipt"||operation=="workbookList"||operation=="workbookRead"||operation=="previewPatch";
                default:return false;
            }
        }
        internal bool Enter(string chat,string method,string operation,bool hasChildren)
        {
            if(string.IsNullOrEmpty(chat)||Observes(method,operation))return false;
            if(!method.StartsWith("local.")&&!method.StartsWith("coding.")&&!method.StartsWith("project.")&&
               !method.StartsWith("preview.")&&!method.StartsWith("automation.")&&method!="workbook.write"&&method!="web.image.save")return false;
            bool change=method=="project.taskPrepare"||method=="project.taskIntegrate"||method=="project.uiAudit"||method=="project.attach"||method=="local.folder";
            lock(gate){
                if(changing.Contains(chat))throw new IOException("正在切换或合入此任务，请等待操作结束。");
                int count;active.TryGetValue(chat,out count);
                if(change){
                    if(count!=0||hasChildren)throw new IOException("请先完成当前文件、命令或子任务操作。");
                    changing.Add(chat);
                }
                active[chat]=count+1;
                return true;
            }
        }
        internal void Leave(string chat)
        {
            lock(gate){
                if(--active[chat]==0)active.Remove(chat);
                changing.Remove(chat);
            }
        }
    }
}
