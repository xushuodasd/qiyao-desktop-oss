using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;

internal static class WorkspaceChecks
{
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };

    static object Call(Services api, string method, params object[] pairs)
    {
        var args = new Dictionary<string,object>();
        for (int i = 0; i < pairs.Length; i += 2) args.Add((string)pairs[i], pairs[i+1]);
        return api.DispatchAsync("workspace." + method, args).GetAwaiter().GetResult();
    }

    static Dictionary<string,object> Load(Services api)
    {
        return (Dictionary<string,object>)Call(api, "load");
    }

    static Dictionary<string,object> Record(string id, string draft)
    {
        return new Dictionary<string,object> { { "id", id }, { "draft", draft } };
    }

    static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception("FAILED: " + what);
    }

    static void Reject<T>(Action work, string what) where T : Exception
    {
        try { work(); } catch (T) { return; }
        throw new Exception("Expected " + typeof(T).Name + ": " + what);
    }

    static void TestPersistence(string path)
    {
        string backup;
        using (var api = new Services(path))
        {
            Check((int)Load(api)["revision"] == 0, "new workspace starts at revision zero");
            Call(api, "update", "section", "threads", "revision", 0, "value", new[] { Record("t1", "明日安排 🌙") });
            backup = (string)Call(api, "export");
            Call(api, "update", "section", "documents", "revision", 1, "value", new[] { Record("d1", "会议纪要") });
            var persisted = (string)Call(api, "export");
            Reject<InvalidOperationException>(() => Call(api, "update", "section", "settings", "revision", 1, "value", Record("s", "")), "stale write");
            Reject<InvalidDataException>(() => Call(api, "update", "section", "threads", "value", new[] { Record("dup", ""), Record("dup", "") }), "duplicate ID");
            Reject<InvalidDataException>(() => Call(api, "update", "section", "studio", "value", new string[0]), "invalid studio shape");
            Reject<InvalidOperationException>(() => Call(api, "update", "section", "unknown", "value", new object()), "unknown section");
            Reject<InvalidOperationException>(() => Call(api, "restore", "confirmed", false, "payload", backup), "unconfirmed restore");
            var imported = Json.Deserialize<Dictionary<string,object>>(backup);
            imported["schemaVersion"] = 2;
            Reject<NotSupportedException>(() => Call(api, "restore", "confirmed", true, "payload", Json.Serialize(imported)), "future backup");
            imported.Remove("studio"); imported["schemaVersion"] = 1;
            Reject<InvalidDataException>(() => Call(api, "restore", "confirmed", true, "payload", Json.Serialize(imported)), "partial backup");
            Reject<InvalidOperationException>(() => Call(api, "update", "section", "settings", "value", Record("s", new string('曜', 6 * 1024 * 1024))), "UTF-8 byte budget");
            Check(persisted == (string)Call(api, "export"), "rejected operations preserved state");
            Call(api, "restore", "confirmed", true, "payload", backup);
            Check((int)Load(api)["revision"] == 3, "restore increments live revision");
            Check(File.ReadAllText(Path.Combine(path, "workspace.before-restore.json"), Utf8) == persisted, "pre-restore copy");
        }
        using (var reopened = new Services(path))
        {
            var restored = Load(reopened);
            var threads = (object[])restored["threads"];
            Check((string)((Dictionary<string,object>)threads[0])["draft"] == "明日安排 🌙", "Unicode survives restart and restore");
            Check(((object[])restored["documents"]).Length == 0, "imported backup replaced documents");
        }
    }

    static void TestRecovery(string path)
    {
        string exported;
        using (var api = new Services(path))
        {
            Call(api, "update", "section", "settings", "value", Record("v1", "good"));
            exported = (string)Call(api, "export");
            Call(api, "update", "section", "threads", "value", new[] { Record("t", "latest") });
        }
        string file = Path.Combine(path, "workspace.json");
        File.WriteAllText(file, "{broken", Utf8);
        using (var recovered = new Services(path))
        {
            Check(!String.IsNullOrEmpty((string)Load(recovered)["recovery"]), "corruption reported");
            Check(exported == (string)Call(recovered, "export"), "last valid version recovered");
            Check(Directory.GetFiles(path, "workspace.json.damaged-*").Any(f => File.ReadAllText(f, Utf8) == "{broken"), "damaged original retained");
        }
        using (var reopened = new Services(path))
            Check(String.IsNullOrEmpty((string)Load(reopened)["recovery"]), "repair persisted across restart");

        // Power loss or a manual move can leave only the previous file.
        File.Move(file, Path.Combine(path, "moved-primary.json"));
        using (var missing = new Services(path))
            Check(exported == (string)Call(missing, "export"), "missing primary recovered");

        File.WriteAllText(file, "damaged-primary", Utf8);
        File.WriteAllText(file + ".bak", "damaged-previous", Utf8);
        using (var broken = new Services(path))
        {
            Reject<InvalidDataException>(() => Load(broken), "both stored copies invalid");
            Check(File.ReadAllText(file, Utf8) == "damaged-primary", "failed load preserved primary");
            Call(broken, "restore", "confirmed", true, "payload", exported);
            Check((int)Load(broken)["revision"] == 1, "manual restore from external backup");
        }
    }

    static void TestWorkflowBackup(string path)
    {
        string privateValue = Guid.NewGuid().ToString("D");
        var graph = new Dictionary<string,object>{{"nodes",new object[0]},{"edges",new object[0]}};
        var typed = new Dictionary<string,object>{
            {"graph",graph}, {"environmentVariables",new Dictionary<string,object>{{"connection",privateValue},{"region","东区"}}},
            {"variableTypes",new Dictionary<string,object>{{"environmentVariables",new Dictionary<string,object>{{"connection","secret"}}}}}
        };
        var legacy = new Dictionary<string,object>{
            {"graph",graph}, {"environmentVariables",new[]{
                new Dictionary<string,object>{{"name","legacy"},{"value_type","secret"},{"value",privateValue}},
                new Dictionary<string,object>{{"name","region"},{"value_type","string"},{"value","北区"}}
            }}
        };
        typed["releases"] = new[]{new Dictionary<string,object>{{"snapshot",legacy}}};
        var checkpoint = new Dictionary<string,object>{{"employee",legacy}};
        using(var api = new Services(path)){
            Call(api,"update","section","studio","value",new Dictionary<string,object>{{"employees",new[]{typed}}});
            Call(api,"update","section","threads","value",new[]{new Dictionary<string,object>{{"id","t"},{"checkpoint",checkpoint}}});
            var raw = File.ReadAllText(Path.Combine(path,"workspace.json"),Utf8);
            var backup = (string)Call(api,"export");
            Check(!backup.Contains(privateValue),"backup blanks draft, published and checkpoint workflow secrets");
            Check(backup.Contains("\"connection\":\"\"")&&backup.Contains("\"legacy\"")&&backup.Contains("\"variableTypes\""),"backup keeps typed variable names and declarations");
            Check(backup.Contains("东区")&&backup.Contains("北区"),"backup preserves public workflow variables");
            Check(raw.Contains(privateValue)&&raw==File.ReadAllText(Path.Combine(path,"workspace.json"),Utf8),"export preserves on-disk workspace");
            Check(Json.Serialize(Load(api)).Contains(privateValue),"export preserves live workspace");
        }
    }

    static void TestFutureVersion(string path)
    {
        string good;
        using (var api = new Services(path))
        {
            Call(api, "update", "section", "studio", "value", Record("s", "v1"));
            good = (string)Call(api, "export");
        }
        string file = Path.Combine(path, "workspace.json");
        var newer = Json.Deserialize<Dictionary<string,object>>(good);
        newer["schemaVersion"] = 2;
        string future = Json.Serialize(newer);
        File.WriteAllText(file + ".bak", good, Utf8);
        File.WriteAllText(file, future, Utf8);
        using (var api = new Services(path))
        {
            Reject<NotSupportedException>(() => Load(api), "future primary");
            Reject<NotSupportedException>(() => Call(api, "restore", "confirmed", true, "payload", good), "downgrade overwrite");
            Check(File.ReadAllText(file, Utf8) == future, "future primary unchanged");
        }
        File.WriteAllText(file, "{", Utf8);
        File.WriteAllText(file + ".bak", future, Utf8);
        using (var api = new Services(path))
        {
            Reject<NotSupportedException>(() => Load(api), "future recovery file");
            Reject<NotSupportedException>(() => Call(api, "restore", "confirmed", true, "payload", good), "future recovery overwrite");
            Check(File.ReadAllText(file + ".bak", Utf8) == future, "future backup unchanged");
        }
    }

    static void TestConcurrentSaves(string path)
    {
        using (var api = new Services(path))
        {
            var jobs = Enumerable.Range(0, 8).Select(n => Task.Run(() =>
            {
                try { Call(api, "update", "section", "settings", "value", Record("s", n.ToString()), "revision", 0); return 1; }
                catch (InvalidOperationException) { return 0; }
            })).ToArray();
            Task.WaitAll(jobs);
            Check(jobs.Sum(job => job.Result) == 1 && (int)Load(api)["revision"] == 1, "one competing write committed");
            Check(!Directory.GetFiles(path, "*.tmp").Any(), "no orphan temp files");
        }
    }

    static void TestReset(string path)
    {
        Directory.CreateDirectory(path);
        try
        {
            using (var api = new Services(path))
            {
                Call(api, "update", "section", "threads", "value", new[] { Record("t1", "待删除") });
                int before = (int)Load(api)["revision"];
                var result = api.DispatchAsync("data.reset", new Dictionary<string,object>()).GetAwaiter().GetResult();
                Check((bool)result, "data reset reports success");
                var loaded = Load(api);
                Check(((object[])loaded["threads"]).Length == 0, "data reset clears threads");
                Check((int)loaded["revision"] > before, "data reset increments revision");
            }
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    static void TestLibrary(string path)
    {
        Check(LibraryStore.Choose(true, "D:\\docs", "D:\\app") == "D:\\docs", "documents folder preferred");
        Check(LibraryStore.Choose(false, "D:\\docs", "D:\\app") == "D:\\app", "fallback when documents unwritable");
        string root = Path.Combine(path, "folder");
        var store = new LibraryStore(Path.Combine(path, "data"), root);
        var created = store.Write("", "第一行\n第二行", "", "会议纪要", false, ".md");
        Check((string)created["relativePath"] == "会议纪要.md", "title becomes file name");
        Check(File.ReadAllText(Path.Combine(root, "会议纪要.md"), Utf8) == "第一行\n第二行", "body stored as utf-8");
        var read = store.Read("会议纪要.md");
        Check((string)read["hash"] == (string)created["hash"] && (bool)read["missing"] == false, "hash matches the file");
        File.WriteAllText(Path.Combine(root, "会议纪要.md"), "外部修改", Utf8);
        Reject<InvalidOperationException>(() => store.Write("会议纪要.md", "应用内修改", (string)created["hash"], "会议纪要", false, ".md"), "stale hash");
        Check(File.ReadAllText(Path.Combine(root, "会议纪要.md"), Utf8) == "外部修改", "stale write left the file unchanged");
        var fresh = store.Read("会议纪要.md");
        store.Write("会议纪要.md", "核对后的正文", (string)fresh["hash"], "会议纪要", false, ".md");
        Check(File.ReadAllText(Path.Combine(root, "会议纪要.md"), Utf8) == "核对后的正文", "current hash can replace");
        var second = store.Write("", "另一份", "", "会议纪要", false, ".md");
        Check((string)second["relativePath"] == "会议纪要 2.md", "duplicate title gets another file");
        Reject<InvalidOperationException>(() => store.Write("../逃出.md", "x", "", "逃出", false, ".md"), "path escape");
        var copy = store.Write("", "只读正文", "", "飞书副本", true, ".md");
        Check(((string)copy["relativePath"]).StartsWith("只读/"), "readonly folder");
        Reject<InvalidOperationException>(() => store.Write((string)copy["relativePath"], "改", (string)copy["hash"], "飞书副本", true, ".md"), "readonly file");
        File.WriteAllBytes(Path.Combine(root, "坏.txt"), new byte[] { 0xff });
        Reject<InvalidDataException>(() => store.Read("坏.txt"), "invalid utf-8");
        File.WriteAllText(Path.Combine(root, ".secret.md"), "隐藏", Utf8);
        var names = store.List().Select(item => (string)((Dictionary<string, object>)item)["relativePath"]).ToArray();
        Check(names.Contains("会议纪要.md") && !names.Contains(".secret.md"), "dot files are not catalogued");
        string dest = Path.Combine(path, "moved");
        var moved = store.Relocate(dest, new[] { "会议纪要.md", (string)copy["relativePath"] });
        Check((string)moved["root"] == Path.GetFullPath(dest), "root follows the new folder");
        Check(File.ReadAllText(Path.Combine(dest, "会议纪要.md"), Utf8) == "核对后的正文", "relocate moved the body");
        Check(File.ReadAllText(Path.Combine(dest, "只读", "飞书副本.md"), Utf8) == "只读正文", "relocate moved the readonly copy");
        Check(!File.Exists(Path.Combine(root, "会议纪要.md")), "old folder no longer has the moved file");
        string incoming = Path.Combine(path, "incoming");
        Directory.CreateDirectory(Path.Combine(incoming, "项目"));
        File.WriteAllText(Path.Combine(incoming, "项目", "周报模板.md"), "本周结论", Utf8);
        File.WriteAllText(Path.Combine(incoming, "旁注.pdf"), "不是文本", Utf8);
        var batch = store.Import(null, incoming);
        Check((int)batch["imported"] == 2, "folder import keeps text and document files");
        Check(File.Exists(Path.Combine(dest, "旁注.pdf")), "pdf is copied with its own type");
        Check(File.ReadAllText(Path.Combine(dest, "项目", "周报模板.md"), Utf8) == "本周结论", "imported file keeps its folder");
        var again = store.Import(new[] { Path.Combine(incoming, "项目", "周报模板.md") }, "");
        Check((int)again["imported"] == 1 && File.Exists(Path.Combine(dest, "周报模板.md")), "selected file lands at the library root");
    }

    static void TestScheduledRuns(string path)
    {
        var id = Guid.NewGuid().ToString("D");
        var args = Record(id, "第一次保存");
        args["value"] = Record("node-1", "完成");
        args["plan"] = "workflow-timer-probe";args["slot"] = "2026-11-26-09:00";
        string olderWorkspace;
        using (var api = new Services(path))
        {
            olderWorkspace=(string)Call(api,"export");
            Check(api.DispatchAsync("schedule.run.read", args).GetAwaiter().GetResult() == null, "new execution has no prior checkpoint");
            api.DispatchAsync("schedule.run.write", args).GetAwaiter().GetResult();
            Check((bool)api.DispatchAsync("schedule.run.claim", args).GetAwaiter().GetResult(), "first run claims its slot");
            args["text"] = "# 已生成的文档\n内容";
            api.DispatchAsync("schedule.run.artifact", args).GetAwaiter().GetResult();
        }
        using (var api = new Services(path))
        {
            Call(api,"restore","confirmed",true,"payload",olderWorkspace);
            Check((bool)api.DispatchAsync("schedule.run.claim", args).GetAwaiter().GetResult(), "original run can resume after restart");
            var second=new Dictionary<string,object>(args);
            second["id"]=Guid.NewGuid().ToString("D");
            api.DispatchAsync("schedule.run.write",second).GetAwaiter().GetResult();
            Check(!(bool)api.DispatchAsync("schedule.run.claim",second).GetAwaiter().GetResult(), "older workspace restore cannot reclaim a recorded slot");
            second["slot"]="2026-11-27-09:00";
            Check((bool)api.DispatchAsync("schedule.run.claim",second).GetAwaiter().GetResult(), "a distinct scheduled slot can be claimed");
            var stored = (Dictionary<string,object>)api.DispatchAsync("schedule.run.read", args).GetAwaiter().GetResult();
            Check((string)stored["id"] == "node-1", "checkpoint survives opening a new service instance");
            api.DispatchAsync("schedule.run.artifact", args).GetAwaiter().GetResult();
            Check(api.ScheduleArtifact(args).Name.EndsWith(".md", StringComparison.Ordinal), "saved result is previewable");
            args["text"] = "different during recovery";
            Reject<IOException>(() => api.DispatchAsync("schedule.run.artifact", args).GetAwaiter().GetResult(), "artifact identity conflict");
            var files = Directory.GetFiles(Path.Combine(path, "scheduled-runs"), "*.md");
            Check(files.Length == 1 && File.ReadAllText(files[0], Utf8) == "# 已生成的文档\n内容", "replay preserves original file once");
            Reject<InvalidDataException>(() => api.ScheduleArtifact(Record("../other", "")), "invalid schedule run identifier");
        }
    }

    static void TestAccountLibraries(string root)
    {
        string first = Path.Combine(root, "accounts", "one");
        string second = Path.Combine(root, "accounts", "two");
        var ownerLibrary = new LibraryStore(first, null, root);
        var otherLibrary = new LibraryStore(second, null, root);
        string ownedFile = Path.Combine(ownerLibrary.Root(), "private.md");
        File.WriteAllText(ownedFile, "owner only", Utf8);
        Check(ownerLibrary.Root() == Path.Combine(first, "资料库"), "account library default is private");
        Check(otherLibrary.Root() == Path.Combine(second, "资料库") && otherLibrary.List().Length == 0,
            "second account does not inherit the first account library");
        Check((int)otherLibrary.Import(new[] {ownedFile}, null)["skipped"] == 1, "private library files cannot be imported by another account");
        Reject<InvalidOperationException>(() => otherLibrary.Relocate(ownerLibrary.Root(), null),
            "another account library cannot become a working directory");
        var files = new LocalOperations(second, Path.Combine(root, "program"), root);
        Reject<IOException>(() => files.Folder("fixture", ownerLibrary.Root()), "another account folder cannot be granted to app tools");
    }

    static int Main(string[] args)
    {
        if(args.Length>0&&args[0].StartsWith("--automation-probe",StringComparison.Ordinal))return AutomationProcessChecks.Worker(args);
        if (args.Length != 1 || !Directory.Exists(args[0]) || Directory.EnumerateFileSystemEntries(args[0]).Any()) return 2;
        GitDefaults.Configure(args[0]);
        LocalOperationsChecks.Run(Path.Combine(args[0], "files"));
        WebImageChecks.Run(Path.Combine(args[0], "web-images"));
        CodingWorkChecks.Run(Path.Combine(args[0], "coding-work"));
        CodingTaskActivityChecks.Run();
        try { CodingTaskGitChecks.Run(Path.Combine(args[0], "coding-task-git")); }
        catch (Exception error) { Console.Error.WriteLine("Coding task checks: " + error.GetType().Name + ": " + error.Message); return 1; }
        ProjectReviewChecks.Run(Path.Combine(args[0], "project-review"));
        AutomationProcessChecks.Run(args[0]);
        TestPersistence(Path.Combine(args[0], "persistence"));
        TestWorkflowBackup(Path.Combine(args[0], "workflow-backup"));
        TestRecovery(Path.Combine(args[0], "recovery"));
        TestFutureVersion(Path.Combine(args[0], "compatibility"));
        TestConcurrentSaves(Path.Combine(args[0], "concurrency"));
        TestReset(Path.Combine(args[0], "reset"));
        TestLibrary(Path.Combine(args[0], "library"));
        TestAccountLibraries(Path.Combine(args[0], "account-libraries"));
        TestScheduledRuns(Path.Combine(args[0], "scheduled"));
        UsageLedgerChecks.Run(Path.Combine(args[0], "usage-ledger"));
        try{TestMcpAgentPolicy(Path.Combine(args[0], "agent-mcp"));}
        catch(Exception error){Console.Error.WriteLine(error.GetType().Name+": "+error.Message);return 1;}
        Console.WriteLine("Workspace persistence, Unicode, import validation, recovery, version protection and concurrent writes passed.");
        return 0;
    }

    static void TestMcpAgentPolicy(string path){
        const string connector=McpStdio.ConnectorId;
        var packaged=File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"automation","mcp-local-json.cjs"));
        using(var service=new Services(path)){
            var setup=new Dictionary<string,object>{{"installedExtensions",new[]{connector}},
                {"enabledExtensions",new[]{connector}},{"customExtensions",new object[0]}};
            Call(service,"update","section","studio","value",setup);
            var target=new Dictionary<string,object>{{"connectorId",connector}};
            Reject<InvalidOperationException>(()=>service.GrantMcpAgentTool(
                new Dictionary<string,object>{{"connectorId",connector},{"url","https://fixture.invalid/mcp"}},new Dictionary<string,object>()),
                "built-in stdio refuses supplied URLs");
            var schema=new Dictionary<string,object>{{"type","object"}};
            var tool=new Dictionary<string,object>{{"name","validate_json"},{"description","fixture"},{"inputSchema",schema}};
            if(packaged)
                tool=NetworkServices.FindMcpAgentTool(service.DescribeMcpAgentTools(target,default(System.Threading.CancellationToken)).GetAwaiter().GetResult(),"validate_json");
            var approval=service.GrantMcpAgentTool(target,tool);
            var id=(string)approval["id"];
            Check((bool)approval["direct"]&&service.McpAgentTools().Length==1,"verified local read can run directly after grant");
            Check((string)service.McpAgentTools()[0]["description"]==(string)tool["description"],"reviewed description survives grant readback");
            var grant=service.RequireMcpAgentGrant(id);
            int sends=0;
            Action dispatch=()=>sends++;
            if(packaged){
                var input=new Dictionary<string,object>{{"text","{\"key\":1}"}};
                var result=service.InvokeMcpAgentTool(grant,input,dispatch,default(System.Threading.CancellationToken)).GetAwaiter().GetResult();
                var typed=(Dictionary<string,object>)result["structuredContent"];
                Check(sends==1&&(bool)typed["valid"]&&(string)typed["type"]=="object"&&(int)typed["items"]==1&&
                    ((string)result["text"]).Contains("\"valid\":true"),"packaged hash-checked stdio retains structured and text results");
            }
            setup["enabledExtensions"]=new string[0];
            Call(service,"update","section","studio","value",setup);
            Check(service.McpAgentTools().Length==0,"disabled connector hidden");
            Reject<InvalidOperationException>(()=>service.InvokeMcpAgentTool(grant,new Dictionary<string,object>{{"text","{}"}},dispatch,default(System.Threading.CancellationToken)).GetAwaiter().GetResult(),
                "disabled connector refuses stale tool call");
            setup["enabledExtensions"]=new[]{connector};
            Call(service,"update","section","studio","value",setup);
            Check(service.RevokeMcpAgentTool(new Dictionary<string,object>{{"connectorId",connector},{"id",id}}),"explicit grant revoked");
            Reject<InvalidOperationException>(()=>service.RequireMcpAgentGrant(id),"grant remains revoked after connector reenabled");
            Check(!Services.IsReviewedMcpRead("custom-mcp-fixture","validate_json"),"unreviewed remote tools never run directly");
        }
        Console.WriteLine(packaged?"PASS: MCP grants and packaged stdio round trip":"PASS: MCP grants and connector revocation");
    }
}
