using System;
using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Qiyao
{
    internal sealed class ProjectDiagnosticInput
    {
        internal const int MaxBytes=128*1024;
        internal string Path, Language, Source, SourceType;
        internal bool Declaration;

        internal async Task<object> Analyze(string automation)
        {
            if(Language==null)return Report("unsupported",message:"此文件类型没有内置语法诊断。");
            if(Source==null)return Report("unavailable",message:"文件超过 128 KB 或无法解码。");
            string runtime=System.IO.Path.Combine(automation,"node.exe");
            string worker=System.IO.Path.Combine(automation,"project-diagnostics.cjs");
            if(!File.Exists(runtime)||!File.Exists(worker))
                return Report("unavailable",message:"此版本缺少编辑诊断组件。");
            try{
                using(var stop=new CancellationTokenSource(TimeSpan.FromSeconds(6)))
                using(var process=new AutomationProcess(runtime,"-- project-diagnostics.cjs")){
                    var result=await process.Send(new {language=Language,source=Source,sourceType=SourceType,declaration=Declaration},stop.Token)
                        .ConfigureAwait(false);
                    object status, diagnostics, limited;
                    if(result!=null&&result.TryGetValue("status",out status)&&Object.Equals(status,"checked")&&
                        result.TryGetValue("diagnostics",out diagnostics)&&diagnostics is IList)
                        return Report("checked",(IList)diagnostics,limited:result.TryGetValue("limited",out limited)&&Object.Equals(limited,true));
                }
            }catch(OperationCanceledException){
                return Report("unavailable",message:"语法诊断超时。");
            }catch(IOException){}catch(InvalidOperationException){}catch(Win32Exception){}catch(ArgumentException){}
            return Report("unavailable",message:"编辑诊断组件不可用。");
        }

        object Report(string status,IList diagnostics=null,string message=null,bool limited=false)
        {
            return new {path=Path,language=Language,status,diagnostics=diagnostics??new object[0],message,limited};
        }
    }

    internal sealed partial class LocalOperations
    {
        internal string DiagnosticProjectRoot(string chat,string version,string expectedRoot)
        {
            string root=SelectedProject(chat,version);
            if(root==null||!root.Equals(expectedRoot,StringComparison.OrdinalIgnoreCase))
                throw new IOException("诊断的授权项目目录已变化，请重新选择。");
            return root;
        }

        internal ProjectDiagnosticInput ReadProjectDiagnosticInput(string chat,string version,string expectedRoot,string relative)
        {
            string root=DiagnosticProjectRoot(chat,version,expectedRoot);
            relative=(relative??"").Replace('/','\\');
            if(String.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative))
                throw new IOException("诊断需要一个项目相对文件路径。");
            string path=ReviewPath(root,Path.Combine(root,relative));
            if(ProtectedFile(path,null,ManagedTaskFolder(For(chat))))throw new IOException("此路径超出授权项目范围。");
            string extension=Path.GetExtension(path).ToLowerInvariant();
            var input=new ProjectDiagnosticInput{Path=SourceRelativePath(root,path)};
            switch(extension){
                case ".js": case ".cjs": case ".mjs": input.Language="javascript"; break;
                case ".ts": case ".cts": case ".mts": input.Language="typescript"; break;
                case ".jsx": input.Language="jsx"; break;
                case ".tsx": input.Language="tsx"; break;
                case ".json": input.Language="json"; break;
                case ".jsonc": input.Language="jsonc"; break;
            }
            if(extension==".cjs")input.SourceType="commonjs";
            if(extension==".mjs"||extension==".mts")input.SourceType="module";
            input.Declaration=input.Language=="typescript"&&path.EndsWith(".d"+extension,StringComparison.OrdinalIgnoreCase);
            using(var folders=new DirectoryLocks(Path.GetDirectoryName(path)))
            using(var file=OpenChecked(path,false,input.Language!=null,true)){
                if(input.Language==null)return input;
                using(var stream=new FileStream(file,FileAccess.Read)){
                    if(stream.Length>ProjectDiagnosticInput.MaxBytes)return input;
                    Encoding encoding;
                    try{input.Source=DecodeText(stream,out encoding);}
                    catch(DecoderFallbackException){}
                }
            }
            return input;
        }
    }
}
