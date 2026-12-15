using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace Qiyao
{
    // Grants live in the native process. Paths/modes supplied as tool arguments
    // never define the boundary. A new process always starts with review enabled.
    internal sealed partial class LocalOperations
    {
        sealed class Grant {
            public string Folder,TaskMain,TaskProject,Workbook,WorkbookReference,Mode="review",Version=Guid.NewGuid().ToString("N");
            public bool CodingChild;
            internal Grant Copy(){return (Grant)MemberwiseClone();}
        }
        readonly Dictionary<string,Grant> grants=new Dictionary<string,Grant>();
        readonly object grantLock=new object();
        readonly string store,app,protectedStore;
        readonly Func<string,bool> validateManagedTask;
        internal LocalOperations(string data,string program,string accountDataDirectory=null,Func<string,bool> validateManagedTask=null){
            store=Path.GetFullPath(data);app=Path.GetFullPath(program);
            protectedStore=accountDataDirectory==null?store:Path.GetFullPath(accountDataDirectory);
            this.validateManagedTask=validateManagedTask;
        }
        Grant For(string chat){
            if(!Regex.IsMatch(chat??"",@"\A[a-zA-Z0-9_-]{1,100}\z"))throw new InvalidOperationException("对话编号无效。");
            lock(grantLock){
                Grant g;if(!grants.TryGetValue(chat,out g))grants[chat]=g=new Grant();return g;
            }
        }
        void ChangeGrant(string chat,Action<Grant> update){
            lock(grantLock){
                var next=For(chat).Copy();
                update(next);
                grants[chat]=next;
            }
        }
        void WithWorkbookAccess(string chat,Grant initial,Action action=null){
            lock(grantLock){
                var current=For(chat);
                if(current.Version!=initial.Version||current.WorkbookReference!=initial.WorkbookReference)
                    throw new IOException("工作簿的访问授权已变化，请重新检查后重试。");
                if(action!=null)action();
            }
        }
        string Sandbox(string chat){
            using(var hash=System.Security.Cryptography.SHA256.Create()){
                var id=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(chat))).Replace("-","");
                return Path.Combine(store,"task-files","t-"+id);
            }
        }
        internal object Status(string chat,string taskMain=null,string taskRoot=null,string taskCommit=null,string check=null,bool needsTask=false,string taskProject=null,string taskTargetRef=null,string taskTargetBranch=null,string[] acceptedDocuments=null,string projectEnvironment=null,string projectFolder=null){
            var g=For(chat);
            return new {folder=g.Folder??"",root=g.Folder??Sandbox(chat),mode=g.Mode,version=g.Version,
                taskMain,taskRoot,taskCommit,taskProject,taskTargetRef,
                taskTargetBranch,acceptedDocuments,taskActive=g.TaskMain!=null,suggestedCheck=check,needsTask,projectEnvironment,projectFolder};
        }
        internal string GrantedFolder(string chat){return For(chat).Folder;}
        internal bool HasTaskGrant(string chat){return For(chat).TaskMain!=null;}
        static bool IsWorkbook(string path){return Path.GetExtension(path).Equals(".xlsx",StringComparison.OrdinalIgnoreCase);}
        internal object AttachWorkbook(string chat,string path){
            path=ValidatePath(path);
            if(!IsWorkbook(path)||ProtectedFile(path,Sandbox(chat),ManagedTaskFolder(For(chat))))throw new IOException("请选择可访问的 Excel (.xlsx) 工作簿。");
            using(var directories=new DirectoryLocks(Path.GetDirectoryName(path)))
            using(var handle=OpenChecked(path,false,true)){}
            string reference="workbook-"+Guid.NewGuid().ToString("N");
            ChangeGrant(chat,g=>{g.Workbook=path;g.WorkbookReference=reference;});
            return new {name=Path.GetFileName(path),reference};
        }
        internal void ReleaseWorkbook(string chat,string reference){
            ChangeGrant(chat,g=>{if(g.WorkbookReference==reference)g.Workbook=g.WorkbookReference=null;});
        }
        internal string WorkbookPreviewName(string chat,string reference){
            var g=For(chat);
            return g.WorkbookReference==reference?Path.GetFileName(g.Workbook):reference;
        }
        internal string CurrentFolder(string chat,string version=null){
            var g=For(chat);
            if(version!=null&&g.Version!=version)throw new IOException("文件访问范围已变化，请重试。");
            if(g.Folder==null)Run(chat,g.Version,"list",new Map{{"path","."}},(a,b)=>false);
            string path=g.Folder??Sandbox(chat);
            using(var dirs=new DirectoryLocks(path))return path;
        }
        internal void Folder(string chat,string path,string taskMain=null,string taskProject=null){
            if(path!=null){
                path=ProjectFolder(path,allowManagedTask:taskMain!=null);
            }
            ChangeGrant(chat,g=>{g.Folder=path;g.TaskMain=taskMain;g.TaskProject=taskProject;g.Mode="review";g.Version=Guid.NewGuid().ToString("N");});
        }
        bool InManagedWorktrees(string path){
            return Inside(path,Path.Combine(store,"worktrees"));
        }
        string ManagedTaskFolder(Grant grant){
            return (grant.TaskMain!=null||grant.CodingChild)&&grant.Folder!=null&&InManagedWorktrees(grant.Folder)?grant.Folder:null;
        }
        bool ProtectedFile(string path,string sandbox,string managedTask){
            return Inside(path,app)||(Inside(path,protectedStore)&&(sandbox==null||!Inside(path,sandbox))&&
                (managedTask==null||!Inside(path,managedTask)));
        }
        internal string CommandFolder(string chat,string version){
            var g=For(chat);
            if(g.Mode!="full"||g.Version!=version)throw new IOException("运行本机命令需要本轮的完全访问授权。");
            return CurrentFolder(chat);
        }
        internal void Mode(string chat,string mode){
            if(mode!="review"&&mode!="auto"&&mode!="full")throw new IOException("未知访问模式。");
            ChangeGrant(chat,g=>{g.Mode=mode;g.Version=Guid.NewGuid().ToString("N");});
        }
        internal static bool Inside(string path,string parent){
            string prefix=parent.TrimEnd('\\');
            return path.TrimEnd('\\').Equals(prefix,StringComparison.OrdinalIgnoreCase)||path.StartsWith(prefix+"\\",StringComparison.OrdinalIgnoreCase);
        }
        internal static string ValidatePath(string path){
            if(path.Length>250 || !Regex.IsMatch(path,@"\A[A-Za-z]:\\")||path.Substring(2).Contains(':'))throw new IOException("需要本机磁盘上的普通路径。");
            foreach(string part in path.Substring(3).Split('\\')){
                if(part==""||part==".")continue;
                if(part==".."||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||part.EndsWith(" ")||part.EndsWith(".")||
                    part.Contains("~")||Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])(\.|$)",RegexOptions.IgnoreCase))
                    throw new IOException("路径包含不支持的名称。");
            }
            string full=Path.GetFullPath(path);
            if(new DriveInfo(Path.GetPathRoot(full)).DriveType==DriveType.Network)throw new IOException("请选择本机磁盘。");
            return full.Length==3?full:full.TrimEnd('\\');
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Info{
            public uint Attr; public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
            public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
        }
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info info);
        static SafeFileHandle OpenChecked(string path,bool directory,bool read,bool denyWrites=false,bool allowRename=false){
            uint share=denyWrites?1u:3u;
            if(allowRename)share|=4u;
            var h=CreateFile(path,read?0x80000000u:0x80u,share,IntPtr.Zero,3,0x00200000u|(directory?0x02000000u:0),IntPtr.Zero);
            Info i;
            if(h.IsInvalid||!GetFileInformationByHandle(h,out i)||(i.Attr&1024)!=0||((i.Attr&16)!=0)!=directory||(!directory&&i.Links>1)){
                h.Dispose();throw new IOException("无法访问该路径，或路径包含链接。");
            }
            return h;
        }
        internal sealed class DirectoryLocks:IDisposable{
            readonly List<SafeFileHandle> held=new List<SafeFileHandle>();
            internal DirectoryLocks(string directory){
                try{
                    string path=Path.GetPathRoot(directory);
                    held.Add(OpenChecked(path,true,false));
                    foreach(string part in directory.Substring(path.Length).Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries)){
                        path=Path.Combine(path,part);held.Add(OpenChecked(path,true,false));
                    }
                }catch{Dispose();throw;}
            }
            public void Dispose(){foreach(var h in held)h.Dispose();}
        }
        static string Arg(Map args,string key){object value;return args.TryGetValue(key,out value)?value as string??"":"";}
        internal static bool TextFile(string path){
            if(Regex.IsMatch(Path.GetFileName(path),@"\A(Makefile|Dockerfile|Gemfile|Rakefile|Procfile|\.gitignore|\.gitattributes|\.editorconfig|\.dockerignore)\z",RegexOptions.IgnoreCase))return true;
            return Regex.IsMatch(Path.GetExtension(path),@"^\.(txt|md|csv|tsv|log|json|jsonc|ya?ml|xml|html?|css|scss|js|mjs|cjs|jsx|ts|mts|cts|tsx|py|cs|java|go|rs|c|h|cpp|hpp|sql|toml|ini|vue|svelte|bat|cmd|ps1|sh|kt|swift|rb|php)$",RegexOptions.IgnoreCase);
        }
        static object Receipt(string path,string change=null,string previousPath=null,object patch=null){
            return new {path,change,previousPath,patch,name=Path.GetFileName(path),url=new Uri(path).AbsoluteUri,html=Regex.IsMatch(path,@"\.html?$",RegexOptions.IgnoreCase)};
        }
        const int TextBytesLimit=512*1024;
        static string DecodeText(Stream stream,out Encoding encoding){
            using(var reader=new StreamReader(stream,new UTF8Encoding(false,true),true)){
                string text=reader.ReadToEnd();encoding=reader.CurrentEncoding;return text;
            }
        }
        static string ReadText(string path){Encoding encoding;return ReadText(path,out encoding);}
        static string ReadText(string path,out Encoding encoding){
            using(var handle=OpenChecked(path,false,true))
            using(var stream=new FileStream(handle,FileAccess.Read)){
                if(stream.Length>TextBytesLimit)throw new IOException("文本超过 512 KB。");
                return DecodeText(stream,out encoding);
            }
        }
        static string ProjectSourceText(string path,ref int remainingBytes){
            using(var handle=OpenChecked(path,false,true,true))
            using(var stream=new FileStream(handle,FileAccess.Read)){
                long size=stream.Length;
                if(size>TextBytesLimit)throw new IOException("文本超过 512 KB。");
                if(size>remainingBytes)return null;
                remainingBytes-=(int)size;
                Encoding encoding;
                string text;
                try{text=DecodeText(stream,out encoding);}
                catch(DecoderFallbackException error){throw new IOException("文件不是支持的文本编码。",error);}
                if(text.Any(character=>Char.IsControl(character)&&character!='\r'&&character!='\n'&&character!='\t'))
                    throw new IOException("文件包含二进制或不支持的控制字符。");
                return text;
            }
        }
        static string SourceRelativePath(string root,string path){return path.Substring(root.TrimEnd('\\').Length+1).Replace('\\','/');}
        static string SourceExcerpt(string line,int start,int length){
            if(start>0&&Char.IsLowSurrogate(line[start]))start--;
            int end=Math.Min(start+length,line.Length);
            if(end<line.Length&&Char.IsHighSurrogate(line[end-1]))end--;
            return line.Substring(start,end-start);
        }
        object SearchProjectText(string root,string start,string query,string sandbox,string managedTask){
            if(String.IsNullOrWhiteSpace(query)||query.Length>200||query.Any(Char.IsControl))
                throw new IOException("请输入 1–200 个字符的单行正文关键词。");
            var folders=new Queue<string>();folders.Enqueue(start);
            var matches=new List<object>();
            int entries=0,skipped=0,remainingBytes=8*1024*1024;
            const int snippetLength=300;
            while(folders.Count>0){
                string folder=folders.Dequeue();
                try{
                    using(var dirs=new DirectoryLocks(folder)){
                        foreach(var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos()){
                            if(++entries>5000)return new {matches,limited=true,skipped};
                            string path=entry.FullName;
                            var attributes=entry.Attributes;
                            if((attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0||
                               entry.Name.Equals(".git",StringComparison.OrdinalIgnoreCase)||
                               ProtectedFile(path,sandbox,managedTask))continue;
                            if((attributes&FileAttributes.Directory)!=0){folders.Enqueue(path);continue;}
                            if(!TextFile(path))continue;
                            try{
                                string text=ProjectSourceText(ReviewPath(root,path),ref remainingBytes);
                                if(text==null)return new {matches,limited=true,skipped};
                                string relative=SourceRelativePath(root,path);
                                using(var reader=new StringReader(text)){
                                    string line;
                                    for(int number=1;(line=reader.ReadLine())!=null;number++){
                                        int index=line.IndexOf(query,StringComparison.OrdinalIgnoreCase);
                                        if(index<0)continue;
                                        if(matches.Count==100)return new {matches,limited=true,skipped};
                                        bool truncated=line.Length>snippetLength;
                                        int offset=Math.Min(Math.Max(0,index-(snippetLength-query.Length)/2),Math.Max(0,line.Length-snippetLength));
                                        matches.Add(new {path=relative,line=number,snippet=SourceExcerpt(line,offset,snippetLength),truncated});
                                    }
                                }
                            }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
                        }
                    }
                }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
            }
            return new {matches,limited=false,skipped};
        }
        static object ReadProjectLines(string root,string path,Map args){
            string start=Arg(args,"startLine"),count=Arg(args,"lineCount");
            int first=1,take=80;
            if((start.Length!=0&&(!Int32.TryParse(start,out first)||first<1))||
               (count.Length!=0&&(!Int32.TryParse(count,out take)||take<1||take>200)))
                throw new IOException("起始行从 1 开始，每次可读取 1–200 行。");
            int bytes=TextBytesLimit,characters=12000,number=1;
            var lines=new List<object>();
            using(var reader=new StringReader(ProjectSourceText(path,ref bytes))){
                string line=reader.ReadLine();
                while(line!=null&&number<first){line=reader.ReadLine();number++;}
                while(line!=null&&lines.Count<take){
                    string text=SourceExcerpt(line,0,2000);
                    if(text.Length>characters)break;
                    lines.Add(new {line=number,text,truncated=text.Length!=line.Length});
                    characters-=text.Length;
                    line=reader.ReadLine();number++;
                }
                return new {path=SourceRelativePath(root,path),lines,nextLine=line==null?(int?)null:number};
            }
        }
        object Find(string start,string query,string sandbox,string managedTask){
            if(String.IsNullOrWhiteSpace(query))throw new IOException("请输入文件名关键词，* 表示所有文件。");
            var matches=new List<string>();
            var queue=new Queue<string>();queue.Enqueue(start);
            int visited=0,skipped=0;
            while(queue.Count>0){
                string folder=queue.Dequeue();
                try{
                    using(var locks=new DirectoryLocks(folder)){
                        foreach(var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos()){
                            if(++visited>5000)return new {matches,limited=true,skipped};
                            string child=entry.FullName;
                            if((entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0||
                               ProtectedFile(child,sandbox,managedTask))continue;
                            if((entry.Attributes&FileAttributes.Directory)!=0)queue.Enqueue(child);
                            if(query=="*"||entry.Name.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0)matches.Add(child);
                            if(matches.Count==150)return new {matches,limited=true,skipped};
                        }
                    }
                }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
            }
            return new {matches,limited=false,skipped};
        }
        internal object Run(string chat,string version,string operation,Map args,Func<string,string,bool> confirm,Action beforeMutation=null,bool scopeOnly=false,
            Func<string[],Func<object>,object> record=null){
            var g=For(chat);
            if(g.Version!=version)throw new IOException("文件访问范围已变化，请重新发送。");
            return RunScoped(chat,g,operation,args,confirm,beforeMutation,scopeOnly,record:record).GetAwaiter().GetResult();
        }
        internal Task<object> RunAsync(string chat,string version,string operation,Map args,Func<string,string,Task<bool>> confirm,
            Action beforeMutation=null,bool scopeOnly=false,Func<string[],Func<object>,object> record=null){
            var g=For(chat);
            if(g.Version!=version)throw new IOException("文件访问范围已变化，请重新发送。");
            return RunScoped(chat,g,operation,args,(title,body)=>false,beforeMutation,scopeOnly,confirm,record);
        }
        internal object RunCodingWorktree(string root,string operation,Map args,Action beforeMutation=null){
            var grant=new Grant{Folder=ValidatePath(root),Mode="auto",CodingChild=true};
            return RunScoped("isolated-coding",grant,operation,args,(a,b)=>true,beforeMutation,true).GetAwaiter().GetResult();
        }
        internal static byte[] CodingFileBytes(string root,string relative,int limit=512*1024){
            string path=ValidatePath(Path.Combine(root,relative.Replace('/','\\')));
            if(!Inside(path,root)||String.Equals(path,root,StringComparison.OrdinalIgnoreCase))throw new IOException("文件不在项目内。");
            using(var dirs=new DirectoryLocks(Path.GetDirectoryName(path))){
                try{File.GetAttributes(path);}
                catch(FileNotFoundException){return null;}
                using(var handle=OpenChecked(path,false,true))
                using(var stream=new FileStream(handle,FileAccess.Read)){
                    if(stream.Length>limit)throw new IOException("文件超过 "+(limit/1024)+" KB。");
                    var bytes=new byte[stream.Length];int position=0;
                    while(position<bytes.Length){
                        int count=stream.Read(bytes,position,bytes.Length-position);
                        if(count==0)throw new IOException("文件读取期间发生变化。");
                        position+=count;
                    }
                    if(stream.ReadByte()!=-1)throw new IOException("文件读取期间发生变化。");
                    return bytes;
                }
            }
        }
        static Info FileIdentity(string path){
            using(var handle=OpenChecked(path,false,false)){
                Info state;
                if(!GetFileInformationByHandle(handle,out state))throw new IOException("无法核对当前文件版本。");
                return state;
            }
        }
        static bool UnchangedFile(string path,Info? before){
            if(!before.HasValue)return !File.Exists(path)&&!Directory.Exists(path);
            var prior=before.Value;
            var current=FileIdentity(path);
            return current.Volume==prior.Volume&&current.IndexHigh==prior.IndexHigh&&current.IndexLow==prior.IndexLow&&
                current.SizeHigh==prior.SizeHigh&&current.SizeLow==prior.SizeLow&&
                current.Written.dwHighDateTime==prior.Written.dwHighDateTime&&current.Written.dwLowDateTime==prior.Written.dwLowDateTime;
        }
        async Task ApproveFileChange(string chat,Grant grant,Func<string,string,bool> confirm,Func<string,string,Task<bool>> inlineConfirm,
            string title,string body,string path,Info? before){
            // Keep the checked parent directories open while awaiting a decision so the path cannot be redirected.
            bool accepted=inlineConfirm==null?confirm(title,body):await inlineConfirm(title,body);
            if(!accepted)throw new OperationCanceledException("用户取消了文件操作。");
            if(inlineConfirm!=null&&For(chat).Version!=grant.Version)throw new IOException("文件访问范围已变化，请重试。");
            if(!UnchangedFile(path,before))throw new IOException("文件在等待确认期间已变化，请重新读取。");
        }
        async Task<object> RunScoped(string chat,Grant g,string operation,Map args,Func<string,string,bool> confirm,Action beforeMutation,bool scopeOnly,
            Func<string,string,Task<bool>> inlineConfirm=null,Func<string[],Func<object>,object> record=null){
            if(operation=="previewPatch"||operation=="applyPatch")
                return await RunProjectPatch(chat,g,operation,args,confirm,inlineConfirm,beforeMutation,record);
            string sandbox=Sandbox(chat),root=g.Folder??sandbox,managedTask=ManagedTaskFolder(g);
            if(g.Folder==null){
                using(var hold=new DirectoryLocks(store)){
                    string container=Path.GetDirectoryName(sandbox);
                    Directory.CreateDirectory(container);
                    using(var parent=new DirectoryLocks(container))Directory.CreateDirectory(sandbox);
                }
            }
            string input=Arg(args,"path").Trim().Replace('/','\\');
            if(input.Length==0)throw new IOException("缺少文件路径。");

            bool searching=operation=="searchText",sourceRead=searching||operation=="readLines";
            if(sourceRead){
                if(g.Folder==null)throw new IOException("请先选择项目目录。");
                scopeOnly=true;
            }
            bool workbookMutation=operation=="workbookPlan"||operation=="workbookApply";
            bool workbook=operation=="workbookList"||operation=="workbookRead"||workbookMutation;
            if(g.TaskMain!=null)scopeOnly=true;
            bool mayUseAttachment=!scopeOnly&&(workbook||operation=="panelPreview");
            if(mayUseAttachment&&Regex.IsMatch(input,@"\Aworkbook-[a-f0-9]{32}\z")&&input!=g.WorkbookReference)
                throw new IOException("该工作簿的授权已失效，请从聊天重新选择文件。");
            bool byReference=mayUseAttachment&&g.WorkbookReference==input;
            string path=ValidatePath(byReference?g.Workbook:Path.IsPathRooted(input)?input:Path.Combine(root,input));
            if(g.TaskMain!=null){
                if(!Inside(path,root)){
                    string original=Inside(path,g.TaskMain)?g.TaskMain:null;
                    if(g.TaskProject!=null&&Inside(path,g.TaskProject)&&(original==null||g.TaskProject.Length>original.Length))
                        original=g.TaskProject;
                    if(original!=null)path=ValidatePath(root+path.Substring(original.Length));
                }
                if(!Inside(path,root))throw new IOException("请在当前任务工作树中操作项目文件。");
                if(!String.Equals(path,root,StringComparison.OrdinalIgnoreCase))ReviewPath(root,path);
            }
            bool attached=mayUseAttachment&&String.Equals(g.Workbook,path,StringComparison.OrdinalIgnoreCase);
            if(((scopeOnly||operation=="imageReceipt"||g.Mode!="full")&&!Inside(path,root)&&!attached)||ProtectedFile(path,sandbox,managedTask))
                throw new IOException("该路径超出本次文件访问范围。");
            if(sourceRead&&!path.Equals(root,StringComparison.OrdinalIgnoreCase))ReviewPath(root,path);
            bool list=operation=="list"||operation=="find"||searching;
            if(!list&&path.Length==3)throw new IOException("请选择具体文件或子目录。");
            using(var dirs=new DirectoryLocks(list?path:Path.GetDirectoryName(path))){
                if(operation=="find")return Find(path,Arg(args,"query"),sandbox,managedTask);
                if(searching)return SearchProjectText(root,path,Arg(args,"query"),sandbox,managedTask);
                if(list){
                    var entries=new List<object>();
                    foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos()){
                        if((entry.Attributes&(FileAttributes.ReparsePoint|FileAttributes.System))!=0)continue;
                        if(ProtectedFile(entry.FullName,sandbox,managedTask))continue;
                        entries.Add(new {name=entry.Name,directory=(entry.Attributes&FileAttributes.Directory)!=0});
                        if(entries.Count==150)break;
                    }
                    return new {path,entries,limited=entries.Count==150};
                }
                if(operation=="mkdir"){
                    if(Directory.Exists(path)){using(var checkedDir=new DirectoryLocks(path))return new {created=false};}
                    if(g.Folder!=null&&g.Mode=="review")
                        await ApproveFileChange(chat,g,confirm,inlineConfirm,"创建文件夹",path,path,null);
                    if(beforeMutation!=null)beforeMutation();
                    Directory.CreateDirectory(path);return new {created=true};
                }
                if(operation=="panelPreview"){
                    var handle=OpenChecked(path,false,true);
                    try{return new FileStream(handle,FileAccess.Read);}catch{handle.Dispose();throw;}
                }
                if(operation=="saveImage"){
                    object value;
                    var image=args.TryGetValue("image",out value)?value as WebImage:null;
                    if(image==null)throw new IOException("缺少已核验的下载图片。");
                    return SaveImage(path,root,image,g.Folder!=null&&g.Mode=="review",confirm,beforeMutation);
                }
                if(operation=="imageReceipt")return ReadImageReceipt(path,root);
                if(workbook){
                    if(!IsWorkbook(path))throw new IOException("Excel 工具支持 .xlsx 工作簿。");
                    if(workbookMutation){
                        var outcome=EditWorkbook(root,sandbox,managedTask,path,operation,args,confirm,publish=>WithWorkbookAccess(chat,g,()=>{
                            if(beforeMutation!=null)beforeMutation();
                            publish();
                        }));
                        if(operation=="workbookPlan")WithWorkbookAccess(chat,g);
                        return outcome;
                    }
                    using(var handle=OpenChecked(path,false,true,true))
                    using(var inputStream=new FileStream(handle,FileAccess.Read)){
                        string revision=WorkbookFile.Revision(inputStream),reference=byReference?input:path;
                        using(var book=new WorkbookFile(inputStream)){
                            var outcome=operation=="workbookList"?book.Describe(reference,revision):book.Read(reference,Arg(args,"sheet"),Arg(args,"range"),revision);
                            WithWorkbookAccess(chat,g);
                            return outcome;
                        }
                    }
                }
                if(!TextFile(path))throw new IOException("此类型不属于支持的文本或程序源文件，请保留原扩展名并向用户说明。");
                if(operation=="stat"||operation=="openHtml"){
                    using(var handle=OpenChecked(path,false,false)){
                        if(operation=="openHtml"){
                            if(!Regex.IsMatch(path,@"\.html?$",RegexOptions.IgnoreCase))throw new IOException("仅可打开 HTML 页面。");
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(new Uri(path).AbsoluteUri){UseShellExecute=true});
                        }
                        return Receipt(path);
                    }
                }
                if(operation=="rename"){
                    string name=Arg(args,"name");
                    if(name!=Path.GetFileName(name)||String.IsNullOrWhiteSpace(name))throw new IOException("请输入同目录的新文件名。");
                    string dest=ValidatePath(Path.Combine(Path.GetDirectoryName(path),name));
                    if(!TextFile(dest))throw new IOException("请选择文本或源代码扩展名。");
                    var before=FileIdentity(path);
                    if(g.Mode!="full"&&g.Folder!=null)
                        await ApproveFileChange(chat,g,confirm,inlineConfirm,"重命名文件",path+" → "+name,path,before);
                    Func<object> rename=()=>{
                        if(!UnchangedFile(path,before))throw new IOException("文件在重命名之前已变化，请重新读取。");
                        if(beforeMutation!=null)beforeMutation();
                        File.Move(path,dest);
                        var receipt=Receipt(dest,"renamed",path);
                        return record==null?receipt:new RecordedMutation{Receipt=receipt};
                    };
                    return record==null?rename():record(new[]{path,dest},rename);
                }
                if(operation=="readLines")return ReadProjectLines(root,ReviewPath(root,path),args);
                if(operation=="read"){
                    var text=ReadText(path);
                    object position;args.TryGetValue("offset",out position);
                    int offset;
                    if(position is int)offset=(int)position;
                    else if(!int.TryParse(position as string,out offset))offset=-1;
                    if(offset<0||offset>text.Length)throw new IOException("读取位置无效。");
                    int size=Math.Min(12000,text.Length-offset);
                    if(size>0&&offset+size<text.Length&&Char.IsSurrogatePair(text,offset+size-1))size--;
                    return new {path,text=text.Substring(offset,size),next=offset+size<text.Length?(int?)(offset+size):null};
                }
                if(operation=="preview"){
                    if(!Regex.IsMatch(path,@"\.html?$",RegexOptions.IgnoreCase))throw new IOException("预览支持 HTML 文件。");
                    return new {operation="preview",source=path,html=ReadText(path)};
                }
                if(operation!="write"&&operation!="edit")throw new IOException("不支持该文件操作。");
                bool exists=File.Exists(path);
                Encoding encoding=new UTF8Encoding(false);
                string body=Arg(args,"text"),original=null;
                object patch=null;
                if(operation=="edit"){
                    original=ReadText(path,out encoding);
                    string before=Arg(args,"before"),after=Arg(args,"after");
                    int pos=original.IndexOf(before,StringComparison.Ordinal);
                    if(before.Length==0||pos<0||original.IndexOf(before,pos+1,StringComparison.Ordinal)>=0)
                        throw new IOException("旧文本必须在文件中精确且唯一匹配，请重新读取该段。");
                    body=original.Substring(0,pos)+after+original.Substring(pos+before.Length);
                    const int excerpt=3000;
                    patch=new {before=before.Substring(0,Math.Min(excerpt,before.Length)),after=after.Substring(0,Math.Min(excerpt,after.Length)),
                        truncated=before.Length>excerpt||after.Length>excerpt};
                }else if(exists)using(var handle=OpenChecked(path,false,false)){}
                if(body.Length>128000)throw new IOException("写入内容过长。");
                if(g.Mode!="full"&&(exists||(g.Folder!=null&&g.Mode=="review"))){
                    await ApproveFileChange(chat,g,confirm,inlineConfirm,exists?"修改文件":"新建文件",
                        path+"\n\n将写入 "+body.Length+" 个字符。",path,exists?(Info?)FileIdentity(path):null);
                }
                Func<object> write=()=>{
                    if(beforeMutation!=null)beforeMutation();
                    string temp=Path.Combine(Path.GetDirectoryName(path),".qiyao-"+Guid.NewGuid().ToString("N")+".tmp");
                    string backup=record!=null&&exists?temp+".bak":null;
                    bool capturedBackup=false;
                    try{
                        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        using(var writer=new StreamWriter(stream,encoding))writer.Write(body);
                        if(original!=null&&original!=ReadText(path))throw new IOException("文件在修改期间已变化，请重新读取。");
                        byte[] written=record==null?null:ReadBytes(temp,ProjectReview.FileLimit),replaced=null;
                        if(exists)File.Replace(temp,path,backup);else File.Move(temp,path);
                        if(backup!=null){replaced=ReadBytes(backup,ProjectReview.FileLimit);capturedBackup=true;}
                        var receipt=Receipt(path,exists?"modified":"created",patch:patch);
                        return record==null?receipt:new RecordedMutation{Receipt=receipt,Written=written,Replaced=replaced};
                    }finally{
                        if(File.Exists(temp))File.Delete(temp);
                        if(capturedBackup)File.Delete(backup);
                    }
                };
                return record==null?write():record(new[]{path},write);
            }
        }

        internal sealed class WorkbookReview
        {
            internal string Title, Body;
        }

        object EditWorkbook(string root,string sandbox,string managedTask,string source,string operation,Map args,Func<string,string,bool> confirm,Action<Action> publish){
            string destination=Arg(args,"destination").Trim().Replace('/','\\');
            bool overwrite=destination=="overwrite";
            if(overwrite)destination=source;
            else{
                if(destination.Length==0)throw new IOException("请输入新工作簿名称，覆盖原文件请指定 overwrite。");
                destination=ValidatePath(Path.IsPathRooted(destination)?destination:Path.Combine(root,destination));
                if(!Inside(destination,root)||!IsWorkbook(destination)||ProtectedFile(destination,sandbox,managedTask))
                    throw new IOException("副本必须保存到当前工作目录中的 .xlsx 文件。");
            }
            string revision=Arg(args,"revision"),title=overwrite?"覆盖 Excel 工作簿？":"保存 Excel 工作簿副本？";
            string sheet=Arg(args,"sheet"),changes=Arg(args,"changes");
            if(!Regex.IsMatch(revision,@"\A[a-f0-9]{64}\z"))throw new InvalidDataException("请先读取要修改的 Excel 区域。");
            using(var directories=new DirectoryLocks(Path.GetDirectoryName(destination))){
                if(!overwrite&&File.Exists(destination))throw new IOException("副本文件已存在，请选择另一个名称。");
                if(operation=="workbookPlan"){
                    using(var handle=OpenChecked(source,false,true,true))
                    using(var stream=new FileStream(handle,FileAccess.Read)){
                        if(WorkbookFile.Revision(stream)!=revision)throw new IOException("工作簿已变化，请重新读取再提交修改。");
                        using(var book=new WorkbookFile(stream))return new WorkbookReview{Title=title,Body=destination+"\n\n"+book.EditCells(sheet,changes,false)};
                    }
                }
                if(!confirm(title,destination))throw new OperationCanceledException("用户取消了 Excel 写入。");
                string temp=Path.Combine(Path.GetDirectoryName(destination),".qiyao-"+Guid.NewGuid().ToString("N")+".tmp");
                try{
                    using(var handle=OpenChecked(source,false,true,true))
                    using(var input=new FileStream(handle,FileAccess.Read))
                    using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)){
                        if(WorkbookFile.Revision(input)!=revision)throw new IOException("工作簿已变化，请重新读取再提交修改。");
                        input.CopyTo(output);output.Position=0;
                        using(var book=new WorkbookFile(output,ZipArchiveMode.Update))book.EditCells(sheet,changes,true);
                        output.Flush(true);
                    }
                    if(overwrite)ReplaceWorkbook(temp,destination,revision,publish);
                    else publish(()=>File.Move(temp,destination));
                    return Receipt(destination,overwrite?"modified":"created");
                }finally{if(File.Exists(temp))File.Delete(temp);}
            }
        }

        static void ReplaceWorkbook(string temporary,string destination,string revision,Action<Action> publish){
            string backup=Path.Combine(Path.GetDirectoryName(destination),".qiyao-recovery-"+Guid.NewGuid().ToString("N")+".xlsx");
            using(var handle=OpenChecked(destination,directory:false,read:true,denyWrites:true,allowRename:true))
            using(var current=new FileStream(handle,FileAccess.Read)){
                if(WorkbookFile.Revision(current)!=revision)throw new IOException("工作簿已变化，请重新读取再提交修改。");
                // Keep the exact file displaced by the atomic replacement, even if another app renamed it after validation.
                try{publish(()=>File.Replace(temporary,destination,backup));}
                catch(Exception error){
                    if(!(error is IOException||error is UnauthorizedAccessException))throw;
                    if(File.Exists(backup))throw new IOException("无法确认 Excel 覆盖结果。被替换的工作簿保存在："+backup,error);
                    throw;
                }
            }
            bool verified;
            try{
                using(var handle=OpenChecked(backup,false,true,true))
                using(var displaced=new FileStream(handle,FileAccess.Read))verified=WorkbookFile.Revision(displaced)==revision;
            }catch(Exception error){
                if(!(error is IOException||error is UnauthorizedAccessException))throw;
                throw new IOException("已写入目标文件，但无法核对被替换的工作簿。请保留并检查："+backup,error);
            }
            if(!verified)throw new IOException("另一程序在覆盖时保存了工作簿。七曜的修改已写入原路径，另一程序的版本保存在："+backup);
            try{File.Delete(backup);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
