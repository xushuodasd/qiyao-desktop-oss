using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal static class LocalOperationsChecks
{
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}
    static void Blocked(Action op){
        try{op();}catch(IOException){return;}catch(InvalidDataException){return;}catch(OperationCanceledException){return;}
        throw new Exception("Expected file operation to be blocked.");
    }
    static void InlineApprovals(LocalOperations fs,string folder,Func<string> version){
        fs.Folder("a",folder);
        string file=Path.Combine(folder,"reviewed.txt"),target=Path.Combine(folder,"renamed.txt");
        File.WriteAllText(file,"原始内容");
        int prompts=0,mutations=0;
        var decision=new TaskCompletionSource<bool>();
        Func<string,string,Task<bool>> ask=(title,body)=>{
            Check(title.Length>0&&body.StartsWith(file),"Approval describes the exact target");
            prompts++;
            return decision.Task;
        };
        Func<string,Map,Task<object>> run=(op,args)=>fs.RunAsync("a",version(),op,args,ask,()=>mutations++);
        var overwrite=new Map{{"path","reviewed.txt"},{"text","允许的修改"}};
        var denied=run("write",overwrite);
        Check(!denied.IsCompleted&&prompts==1&&mutations==0&&File.ReadAllText(file)=="原始内容","Waiting is asynchronous and does not write");
        decision.SetResult(false);
        Blocked(()=>denied.GetAwaiter().GetResult());
        Check(File.ReadAllText(file)=="原始内容","Reject overwriting without changing the file");

        decision=new TaskCompletionSource<bool>();
        var accepted=run("write",overwrite);
        Check(!accepted.IsCompleted&&prompts==2,"Ask once before overwrite");
        decision.SetResult(true);
        accepted.GetAwaiter().GetResult();
        Check(File.ReadAllText(file)=="允许的修改"&&prompts==2&&mutations==1,"Apply approved overwrite once");

        decision=new TaskCompletionSource<bool>();
        var stale=run("write",overwrite);
        File.WriteAllText(file,"其他程序改动后留下不同长度的内容");
        decision.SetResult(true);
        Blocked(()=>stale.GetAwaiter().GetResult());
        Check(File.ReadAllText(file)=="其他程序改动后留下不同长度的内容"&&mutations==1,"Never overwrite a file changed while awaiting approval");

        decision=new TaskCompletionSource<bool>();
        var moved=run("rename",new Map{{"path","reviewed.txt"},{"name","renamed.txt"}});
        fs.Mode("a","auto");
        decision.SetResult(true);
        Blocked(()=>moved.GetAwaiter().GetResult());
        Check(File.Exists(file)&&!File.Exists(target)&&mutations==1,"A revoked scope cannot rename files after approval");
    }
    static void ProjectSourceReads(LocalOperations fs,string root,string outside,Func<string> version){
        var json=new JavaScriptSerializer();
        Func<string,Map,Map> read=(operation,args)=>json.Deserialize<Map>(json.Serialize(
            fs.Run("a",version(),operation,args,(a,b)=>{throw new Exception("Read asked for mutation approval");},scopeOnly:true)));
        Directory.CreateDirectory(Path.Combine(root,"src"));
        Directory.CreateDirectory(Path.Combine(root,".git"));
        File.WriteAllText(Path.Combine(root,"src","实用.js"),"第一行\r\nNeedle 中文\r\n\r\n最后一行\r\n");
        File.WriteAllText(Path.Combine(root,"src","binary.js"),"needle\0not text");
        File.WriteAllText(Path.Combine(root,"src","image.png"),"needle");
        File.WriteAllText(Path.Combine(root,".git","private.txt"),"needle");
        var search=read("searchText",new Map{{"path","."},{"query","needle"}});
        var matches=(IList)search["matches"];
        Check(matches.Count==1&&!(bool)search["limited"],"Search includes supported text and excludes metadata and binary content");
        var match=(Map)matches[0];
        Check((string)match["path"]=="src/实用.js"&&(int)match["line"]==2&&(string)match["snippet"]=="Needle 中文","Search returns a root-relative path and a one-based Unicode line");
        matches=(IList)read("searchText",new Map{{"path","src"},{"query","中文"}})["matches"];
        Check(matches.Count==1&&(string)((Map)matches[0])["path"]=="src/实用.js","Subdirectory search still returns project-relative paths");
        var page=read("readLines",new Map{{"path","src/实用.js"},{"startLine","2"},{"lineCount","2"}});
        var lines=(IList)page["lines"];
        var blank=(Map)lines[1];
        Check((string)page["path"]=="src/实用.js"&&lines.Count==2&&(int)blank["line"]==3&&(string)blank["text"]==""&&
            (int)page["nextLine"]==4,"CRLF line reads preserve blank lines and expose a continuation");
        page=read("readLines",new Map{{"path","src/实用.js"},{"startLine","4"}});
        Check(((IList)page["lines"]).Count==1&&page["nextLine"]==null,"Paging stops at the last line");
        File.WriteAllText(Path.Combine(root,"src","long.txt"),new string('x',14000)+" needle\r\nlast");
        var html=new string('中',11999)+"😀"+new string('文',12003);
        File.WriteAllText(Path.Combine(root,"src","entry.html"),html,new System.Text.UTF8Encoding(false));
        Func<object,Map> chunk=offset=>read("read",new Map{{"path","src/entry.html"},{"offset",offset}});
        var first=chunk(0);
        var second=chunk(first["next"]);
        var third=chunk(second["next"]);
        Check((int)first["next"]==11999&&(int)second["next"]==23999&&third["next"]==null&&
            (string)first["text"]+(string)second["text"]+(string)third["text"]==html,"Native UTF-16 cursors round-trip across an emoji boundary");
        Check((string)chunk("0")["text"]==(string)first["text"]&&(string)chunk(html.Length)["text"]=="","Legacy string cursor and exact EOF");
        foreach(object invalid in new object[]{null,-1,html.Length+1,0.5,true,"garbage"})Blocked(()=>chunk(invalid));
        matches=(IList)read("searchText",new Map{{"path","src"},{"query","needle"}})["matches"];
        bool snippet=false;
        foreach(Map item in matches)
            if((string)item["path"]=="src/long.txt")snippet=(bool)item["truncated"]&&((string)item["snippet"]).Contains("needle");
        Check(snippet,"Long-line search snippets retain the hit and report truncation");
        page=read("readLines",new Map{{"path","src/long.txt"}});
        Check((bool)((Map)((IList)page["lines"])[0])["truncated"],"Long-line reads report clipping");
        File.WriteAllText(Path.Combine(root,"src","many.txt"),String.Concat(System.Linq.Enumerable.Repeat("many matches\n",110)));
        search=read("searchText",new Map{{"path","."},{"query","many matches"}});
        Check((bool)search["limited"]&&((IList)search["matches"]).Count==100,"Search makes the result limit explicit");
        Blocked(()=>read("searchText",new Map{{"path",outside},{"query","needle"}}));
        Blocked(()=>read("searchText",new Map{{"path",".git"},{"query","needle"}}));
        Blocked(()=>read("readLines",new Map{{"path","src/binary.js"}}));
        Blocked(()=>read("readLines",new Map{{"path","src/实用.js"},{"startLine","0"}}));
        Console.WriteLine("PASS: scoped literal source search and one-based, paged Unicode line reads");
    }
    static void ProjectDiagnosticScope(LocalOperations fs,string root,string outside,string version){
        var json=new JavaScriptSerializer();
        Func<string,ProjectDiagnosticInput> read=path=>fs.ReadProjectDiagnosticInput("a",version,root,path);
        File.WriteAllText(Path.Combine(root,"src","account.mts"),"export const income: number = 1;");
        File.WriteAllText(Path.Combine(root,"src","account.cts"),"export const income: number = 1;");
        File.WriteAllText(Path.Combine(root,"src","large.json"),new string(' ',ProjectDiagnosticInput.MaxBytes+1));
        File.WriteAllText(Path.Combine(outside,"private.js"),"var secret = ;");
        var source=read("src/account.mts");
        Check(source.Path=="src/account.mts"&&source.Language=="typescript"&&source.SourceType=="module"&&
            source.Source=="export const income: number = 1;","Diagnostics use a checked relative path, detector and bounded source");
        Check(read("src/account.cts").SourceType==null,"TypeScript CommonJS allows exports in transpiled sources");
        Func<ProjectDiagnosticInput,Map> report=input=>json.Deserialize<Map>(
            json.Serialize(input.Analyze(Path.Combine(root,"no-automation")).GetAwaiter().GetResult()));
        Check((string)report(source)["status"]=="unavailable","A missing parser is distinguishable from syntax success");
        Check((string)report(read("src/large.json"))["status"]=="unavailable","Large files are explicitly unavailable");
        Check((string)report(read("src/image.png"))["status"]=="unsupported","Non-source files are not marked checked");
        Blocked(()=>read("../private.js"));
        Blocked(()=>read(Path.Combine(outside,"private.js")));
        Blocked(()=>read(".git/private.txt"));
        Blocked(()=>fs.ReadProjectDiagnosticInput("a","stale",root,"src/account.mts"));
        Blocked(()=>fs.ReadProjectDiagnosticInput("a",version,outside,"src/account.mts"));
        Console.WriteLine("PASS: diagnostics honor project grants and separate unavailable and unsupported files");
    }
    internal static void Run(string dir){
        string data=Path.Combine(dir,"data"),outside=Path.Combine(dir,"selected"),app=Path.Combine(dir,"program");
        Directory.CreateDirectory(data);Directory.CreateDirectory(outside);
        var fs=new LocalOperations(data,app);
        var json=new JavaScriptSerializer();
        Func<string> version=()=>json.Deserialize<Map>(json.Serialize(fs.Status("a")))["version"].ToString();
        int prompts=0;bool accept=false;
        Func<string,string,bool> approve=(a,b)=>{prompts++;return accept;};
        Func<string,string,object> run=(op,path)=>fs.Run("a",version(),op,new Map{{"path",path},{"text","工作记录"},{"offset","0"}},approve);
        run("write","草稿.md");Check(prompts==0,"New sandbox files need no modal");
        Blocked(()=>run("write","草稿.md"));Check(prompts==1,"Review must ask before overwrite");
        string receipt=json.Serialize(run("write","snake.html"));
        Check(receipt.Contains("file:///")&&receipt.Contains("snake.html"),"Receipt contains real HTML path");
        run("write","Makefile");run("write",".editorconfig");
        Check(json.Serialize(run("read","Makefile")).Contains("工作记录"),"Common project files without an extension can be read and written");
        Blocked(()=>fs.CommandFolder("a",version()));run("write","launch.bat");
        run("mkdir","src");run("write","src/game.js");
        Check(json.Serialize(fs.Run("a",version(),"find",new Map{{"path","."},{"query","game"}},approve)).Contains("game.js"),"Recursive lookup");
        accept=true;
        fs.Run("a",version(),"edit",new Map{{"path","src/game.js"},{"before","工作记录"},{"after","const score=1;"}},approve);
        Check(json.Serialize(run("read","src/game.js")).Contains("const score=1;"),"Actual source edit");
        fs.Run("a",version(),"rename",new Map{{"path","src/game.js"},{"name","snake.js"}},approve);
        Check(json.Serialize(run("stat","src/snake.js")).Contains("snake.js"),"Rename receipt and stat");
        Blocked(()=>run("read",Path.Combine(dir,"outside.txt")));
        accept=true;run("write","草稿.md");Check(json.Serialize(run("read","草稿.md")).Contains("工作记录"),"Read sandbox file");
        string other=fs.CurrentFolder("b");Check(!File.Exists(Path.Combine(other,"草稿.md")),"Isolated chat sandbox");
        Check(fs.CurrentFolder("A")!=fs.CurrentFolder("a"),"Case-sensitive thread IDs must be isolated on Windows");
        string previous=version();fs.Folder("a",outside);
        Blocked(()=>fs.Run("a",previous,"list",new Map{{"path","."}},approve));
        Blocked(()=>run("read","../data/secret.txt"));Blocked(()=>run("list",dir));Blocked(()=>run("read","file.txt:stream"));
        accept=false;Blocked(()=>run("write","selected.py"));Check(!File.Exists(Path.Combine(outside,"selected.py")),"Selected project keeps review");
        fs.Mode("a","auto");int before=prompts;
        run("mkdir","test");run("write","test/auto.txt");Check(prompts==before,"Auto allows new files");
        accept=false;Blocked(()=>run("write","test/auto.txt"));Check(prompts==before+1,"Auto asks before overwriting");
        fs.Mode("a","full");Check(fs.CommandFolder("a",version())==outside,"Full grant supplies working directory");before=prompts;run("write",Path.Combine(dir,"outside.txt"));
        Check(prompts==before&&File.Exists(Path.Combine(dir,"outside.txt")),"Explicit full grants absolute paths");
        Blocked(()=>run("read",Path.Combine(data,"workspace.json")));Blocked(()=>run("write",Path.Combine(dir,"bad.exe")));
        ProjectSourceReads(fs,outside,dir,version);
        ProjectDiagnosticScope(fs,outside,dir,version());
        fs.Folder("a",null);Blocked(()=>run("read",Path.Combine(dir,"outside.txt")));
        Check(json.Serialize(fs.Status("a")).Contains("review"),"Reset drops full access");
        InlineApprovals(fs,outside,version);
        var result=json.Deserialize<Map>(json.Serialize(ProjectCommand.Run(outside,"[Console]::WriteLine((Get-Location).Path); [Console]::Error.WriteLine('检查'); exit 7",System.Threading.CancellationToken.None)));
        Check((int)result["exitCode"]==7&&result["stdout"].ToString().Contains(outside)&&result["stderr"].ToString().Contains("检查"),"Command result, Unicode and working folder");
        using(var cancel=new System.Threading.CancellationTokenSource(300)){
            bool stopped=false;
            try{ProjectCommand.Run(outside,"Start-Sleep -Seconds 10",cancel.Token);}catch(OperationCanceledException){stopped=true;}
            Check(stopped,"Cancel running command");
        }
        Blocked(()=>WorkflowHttp.Endpoint("http://localhost/api"));
        Blocked(()=>WorkflowHttp.Endpoint("https://127.0.0.1/api"));
        Check(!WorkflowHttp.PublicV4(System.Net.IPAddress.Parse("169.254.169.254")),"HTTP private destinations blocked");
        string httpText="HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nSet-Cookie: secret=test\r\n\r\n接口结果";
        string reply=json.Serialize(WorkflowHttp.Parse(System.Text.Encoding.UTF8.GetBytes(httpText)));
        Check(reply.Contains("接口结果")&&!reply.Contains("secret"),"HTTP result and header filtering");
        Console.WriteLine("PASS: isolated sandbox, reviewed writes, automatic creation, full access and revoked grants");
    }
}
