using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Qiyao
{
    internal sealed class ScheduledRuns
    {
        const int Limit = 16 * 1024 * 1024;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        readonly string root;
        readonly object gate = new object();

        internal ScheduledRuns(string dataDir)
        {
            root = Path.Combine(dataDir, "scheduled-runs");
        }

        internal object Dispatch(string method, Dictionary<string, object> args)
        {
            object raw;
            string id = RunId(args);
            string path = Path.Combine(root, id + ".json");
            var json = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 96 };
            lock (gate)
            {
                switch (method)
                {
                    case "schedule.run.claim":
                        if (!File.Exists(path)) throw new IOException("定时任务的检查点尚未保存。");
                        return Claim(args, id);
                    case "schedule.run.read":
                        if (!File.Exists(path)) return null;
                        if (new FileInfo(path).Length > Limit) throw new InvalidDataException("定时任务的检查点超过大小限制。");
                        return json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Utf8));
                    case "schedule.run.write":
                        if (!args.TryGetValue("value", out raw) || !(raw is Dictionary<string, object>))
                            throw new InvalidDataException("无效的定时任务检查点。");
                        byte[] data = Utf8.GetBytes(json.Serialize(raw));
                        if (data.Length > Limit) throw new InvalidDataException("定时任务的检查点超过大小限制。");
                        Directory.CreateDirectory(root);
                        WriteAtomic(path, data);
                        return true;
                    case "schedule.run.remove":
                        File.Delete(path);
                        return true;
                    case "schedule.run.artifact":
                        if (!File.Exists(path) || !args.TryGetValue("text", out raw) || !(raw is string) || String.IsNullOrWhiteSpace((string)raw))
                            throw new InvalidDataException("定时任务没有可保存的内容。");
                        var text = (string)raw;
                        var artifact = Path.Combine(root, id + ".md");
                        if (Utf8.GetByteCount(text) > Limit) throw new InvalidDataException("定时任务的产物超过大小限制。");
                        if (File.Exists(artifact))
                        {
                            if (new FileInfo(artifact).Length > Limit || File.ReadAllText(artifact, Utf8) != text)
                                throw new IOException("该运行的产物已变化，请先核对已有文件。");
                        }
                        else WriteAtomic(artifact, Utf8.GetBytes(text), false);
                        return true;
                    default:
                        throw new InvalidOperationException("未知的定时任务操作。");
                }
            }
        }

        bool Claim(Dictionary<string, object> args, string runId)
        {
            object rawPlan, rawSlot;
            string plan = args.TryGetValue("plan", out rawPlan) ? rawPlan as string : null;
            string slot = args.TryGetValue("slot", out rawSlot) ? rawSlot as string : null;
            if (String.IsNullOrWhiteSpace(plan) || plan.Length > 160 || plan.IndexOf('\0') >= 0 ||
                slot == null || !Regex.IsMatch(slot, @"\A[0-9]{4}-[0-9]{1,2}-[0-9]{1,2}-(?:[01][0-9]|2[0-3]):[0-5][0-9]\z"))
                throw new InvalidDataException("无效的定时任务时点。");
            string name;
            using (var sha = SHA256.Create()) name = BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(plan + "\0" + slot))).Replace("-", "");
            string folder = Path.Combine(root, "claims");
            Directory.CreateDirectory(folder);
            string destination = Path.Combine(folder, name + ".txt");
            if (!File.Exists(destination))
            {
                try { WriteAtomic(destination, Utf8.GetBytes(runId), false); }
                catch (IOException) { if (!File.Exists(destination)) throw; }
            }
            return new FileInfo(destination).Length == 36 && File.ReadAllText(destination, Utf8) == runId;
        }

        static string RunId(Dictionary<string, object> args)
        {
            object value;
            Guid id;
            if (!args.TryGetValue("id", out value) || !Guid.TryParseExact(value as string, "D", out id) || id == Guid.Empty)
                throw new InvalidDataException("无效的定时任务运行编号。");
            return id.ToString("D");
        }

        internal PreviewFile OpenArtifact(Dictionary<string, object> args)
        {
            lock (gate)
            {
                var path = Path.Combine(root, RunId(args) + ".md");
                if (!File.Exists(path)) throw new FileNotFoundException("这次运行的产物无法打开。");
                using (var input = File.OpenRead(path)) return PreviewFile.Read("定时任务结果.md", input);
            }
        }

        static void WriteAtomic(string path, byte[] bytes, bool replace = true)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (replace && File.Exists(path)) File.Replace(temporary, path, null, true);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
