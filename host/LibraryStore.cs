using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Qiyao
{
    // Document bodies live in a folder the user can open. The workspace keeps
    // only the catalog. A write that does not carry the current file hash is refused.
    public sealed class LibraryStore
    {
        const int MaxBytes = 8 * 1024 * 1024;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        readonly string dataDir, accountDataDirectory;
        readonly object gate = new object();
        string forced, cached;
        bool fallbackUsed;

        public LibraryStore(string dataDir) : this(dataDir, null) { }

        public LibraryStore(string dataDir, string forcedRoot, string accountDataDirectory = null)
        {
            this.dataDir = Path.GetFullPath(dataDir);
            this.accountDataDirectory = accountDataDirectory == null ? null : Path.GetFullPath(accountDataDirectory);
            if (!String.IsNullOrWhiteSpace(forcedRoot))
            {
                forced = Path.GetFullPath(forcedRoot);
                Directory.CreateDirectory(forced);
            }
        }

        public static string Choose(bool documentsWritable, string documents, string fallback)
        {
            return documentsWritable ? documents : fallback;
        }

        public static string PreferredRoot()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "七曜资料库");
        }

        public object Call(string method, Dictionary<string, object> args)
        {
            if (args == null) args = new Dictionary<string, object>();
            lock (gate)
            {
                if (method == "library.info") return Info();
                if (method == "library.read") return Read(Required(args, "relativePath"));
                if (method == "library.list") return List();
                if (method == "library.write") return Write(Optional(args, "relativePath"), Text(args), Optional(args, "expectedHash"), Optional(args, "title"), Flag(args, "readOnly"), Optional(args, "extension"));
                if (method == "library.relocate") return Relocate(Required(args, "destination"), args.ContainsKey("paths") ? args["paths"] as IList : null);
                if (method == "library.import") return Import(args.ContainsKey("paths") ? args["paths"] as IList : null, Optional(args, "folder"));
                if (method == "library.preview") return Preview(Required(args, "relativePath"));
                throw new InvalidOperationException("未知的资料库操作。");
            }
        }

        public string Root()
        {
            lock (gate) return CurrentRoot();
        }

        Dictionary<string, object> Info()
        {
            var result = new Dictionary<string, object>();
            result["root"] = CurrentRoot();
            result["fallback"] = fallbackUsed;
            return result;
        }

        string CurrentRoot()
        {
            if (forced != null) return forced;
            if (cached != null) return cached;
            string privateLibrary = Path.Combine(dataDir, "资料库");
            string saved = ReadMarker();
            if (saved != null && (LocalOperations.Inside(saved, privateLibrary) || !OverlapsAccountData(saved)) && CanHost(saved))
            {
                cached = saved;
                fallbackUsed = !String.Equals(saved, PreferredRoot(), StringComparison.OrdinalIgnoreCase);
                return cached;
            }
            string preferred = PreferredRoot();
            if (accountDataDirectory == null && CanHost(preferred))
            {
                cached = preferred;
                fallbackUsed = false;
                WriteMarker(cached);
                return cached;
            }
            cached = privateLibrary;
            if (!CanHost(cached)) throw new InvalidOperationException("无法创建资料库文件夹。");
            fallbackUsed = true;
            WriteMarker(cached);
            return cached;
        }

        bool OverlapsAccountData(string path)
        {
            return accountDataDirectory != null && (LocalOperations.Inside(path, accountDataDirectory) ||
                LocalOperations.Inside(accountDataDirectory, path));
        }

        string MarkerPath()
        {
            return Path.Combine(dataDir, "library-root.txt");
        }

        string ReadMarker()
        {
            if (!File.Exists(MarkerPath())) return null;
            string saved = File.ReadAllText(MarkerPath(), Utf8).Trim();
            if (saved.Length == 0 || !Path.IsPathRooted(saved)) return null;
            return Path.GetFullPath(saved);
        }

        void WriteMarker(string path)
        {
            Directory.CreateDirectory(dataDir);
            File.WriteAllText(MarkerPath(), path, Utf8);
        }

        static bool CanHost(string directory)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, ".qiyao-write-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "ok", Utf8);
                File.Delete(probe);
                return true;
            }
            catch (Exception) { return false; }
        }

        public object Preview(string relativePath)
        {
            string relative = Normalize(relativePath);
            string full = Full(relative);
            if (!File.Exists(full)) throw new FileNotFoundException("文件已不在资料库文件夹中。");
            using (var stream = File.OpenRead(full))
            {
                PreviewFile file = PreviewFile.Read(Path.GetFileName(full), stream);
                if (file.Media != null && file.Media.StartsWith("application/pdf", StringComparison.Ordinal) && file.Bytes != null)
                {
                    var pdf = new Dictionary<string, object>();
                    pdf["kind"] = "pdf";
                    pdf["name"] = file.Name;
                    pdf["base64"] = Convert.ToBase64String(file.Bytes);
                    return pdf;
                }
                return file.Describe("library");
            }
        }

        public Dictionary<string, object> Read(string relativePath)
        {
            string relative = Normalize(relativePath);
            string full = Full(relative);
            var result = new Dictionary<string, object>();
            result["relativePath"] = relative;
            if (!File.Exists(full))
            {
                result["missing"] = true;
                result["text"] = "";
                result["hash"] = "";
                return result;
            }
            byte[] bytes = File.ReadAllBytes(full);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("文档超过 8 MiB。");
            result["missing"] = false;
            result["hash"] = Hash(bytes);
            if (!IsText(Path.GetExtension(relative)))
            {
                result["text"] = "";
                result["binary"] = true;
                return result;
            }
            result["text"] = Decode(bytes);
            result["binary"] = false;
            return result;
        }

        public Dictionary<string, object> Write(string relativePath, string text, string expectedHash, string title, bool readOnly, string extension)
        {
            if (text == null) throw new InvalidDataException("缺少文档正文。");
            byte[] bytes;
            try { bytes = Utf8.GetBytes(text); }
            catch (EncoderFallbackException) { throw new InvalidDataException("文档含有无法保存的字符。"); }
            if (bytes.Length > MaxBytes) throw new InvalidOperationException("文档超过 8 MiB。");
            string relative = String.IsNullOrWhiteSpace(relativePath) ? Allocate(title, readOnly, extension) : Normalize(relativePath);
            if (readOnly && !relative.StartsWith("只读/", StringComparison.Ordinal)) relative = "只读/" + relative;
            string full = Full(relative);
            bool exists = File.Exists(full);
            if (relative.StartsWith("只读/", StringComparison.Ordinal) && exists)
                throw new InvalidOperationException("这份文档只能查阅。");
            string current = exists ? Hash(File.ReadAllBytes(full)) : "";
            string expected = expectedHash ?? "";
            if (exists && !String.Equals(expected, current, StringComparison.Ordinal))
                throw new InvalidOperationException("文件已在磁盘上更新。");
            if (!exists && expected.Length > 0)
                throw new InvalidOperationException("文件已不在资料库文件夹中。");
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string tmp = Path.Combine(Path.GetDirectoryName(full), ".qiyao-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (exists) File.Replace(tmp, full, null, true);
                else File.Move(tmp, full);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            var result = new Dictionary<string, object>();
            result["relativePath"] = relative;
            result["hash"] = Hash(bytes);
            return result;
        }

        public object[] List()
        {
            var found = new List<object>();
            string root = CurrentRoot();
            if (Directory.Exists(root)) Walk(root, "", found);
            return found.ToArray();
        }

        void Walk(string directory, string prefix, List<object> found)
        {
            foreach (string file in Directory.GetFiles(directory))
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                string ext = Path.GetExtension(name).ToLowerInvariant();
                if (!IsCatalog(ext)) continue;
                if ((File.GetAttributes(file) & FileAttributes.Hidden) != 0) continue;
                byte[] bytes = File.ReadAllBytes(file);
                var item = new Dictionary<string, object>();
                item["relativePath"] = prefix + name;
                item["hash"] = bytes.Length > MaxBytes ? "" : Hash(bytes);
                found.Add(item);
            }
            foreach (string child in Directory.GetDirectories(directory))
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                Walk(child, prefix + name + "/", found);
            }
        }

        public Dictionary<string, object> Relocate(string destination, IList paths)
        {
            if (String.IsNullOrWhiteSpace(destination) || !Path.IsPathRooted(destination))
                throw new InvalidDataException("请选择一个本机文件夹。");
            string target = Path.GetFullPath(destination);
            string source = CurrentRoot();
            if (OverlapsAccountData(target)) throw new InvalidOperationException("请选择七曜账号数据目录以外的位置。");
            if (String.Equals(target, source, StringComparison.OrdinalIgnoreCase) || Within(target, source))
                throw new InvalidOperationException("请选择资料库文件夹以外的位置。");
            if (!CanHost(target)) throw new InvalidOperationException("无法使用这个文件夹。");
            var moving = new List<string>();
            if (paths != null)
            {
                foreach (object item in paths)
                {
                    string relative = Normalize(Convert.ToString(item));
                    string from = Full(relative);
                    string to = Path.GetFullPath(Path.Combine(target, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!Within(to, target)) throw new InvalidOperationException("资料库路径无效。");
                    if (File.Exists(from) && File.Exists(to)) throw new InvalidOperationException("目标位置已有同名文件：" + relative);
                    if (File.Exists(from)) moving.Add(relative);
                }
            }
            foreach (string relative in moving)
            {
                string from = Full(relative);
                string to = Path.GetFullPath(Path.Combine(target, relative.Replace('/', Path.DirectorySeparatorChar)));
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Move(from, to);
            }
            if (forced != null) forced = target;
            else
            {
                cached = target;
                fallbackUsed = !String.Equals(target, PreferredRoot(), StringComparison.OrdinalIgnoreCase);
                WriteMarker(target);
            }
            var result = new Dictionary<string, object>();
            result["root"] = target;
            return result;
        }

        public Dictionary<string, object> Import(IList paths, string folder)
        {
            var copied = new List<string>();
            int skipped = 0;
            if (!String.IsNullOrWhiteSpace(folder)) CollectFolder(folder, "", copied, ref skipped);
            else if (paths != null)
            {
                foreach (object item in paths)
                {
                    string source = Convert.ToString(item);
                    if (String.IsNullOrWhiteSpace(source)) continue;
                    if (CopyIn(source, Path.GetFileName(source), copied)) continue;
                    skipped++;
                }
            }
            var result = new Dictionary<string, object>();
            result["imported"] = copied.Count;
            result["skipped"] = skipped;
            result["paths"] = copied.ToArray();
            return result;
        }

        void CollectFolder(string folder, string prefix, List<string> copied, ref int skipped)
        {
            if (copied.Count >= 200) return;
            string root = Path.GetFullPath(folder);
            if (!Directory.Exists(root) || OverlapsAccountData(root) || Within(root, CurrentRoot()) ||
                String.Equals(root, CurrentRoot(), StringComparison.OrdinalIgnoreCase)) return;
            foreach (string file in Directory.GetFiles(root))
            {
                if (copied.Count >= 200) return;
                string name = Path.GetFileName(file);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                string relative = (prefix.Length == 0 ? "" : prefix + "/") + name;
                if (!CopyIn(file, relative, copied)) skipped++;
            }
            foreach (string child in Directory.GetDirectories(root))
            {
                string name = Path.GetFileName(child);
                if (name.StartsWith(".", StringComparison.Ordinal)) continue;
                CollectFolder(child, (prefix.Length == 0 ? "" : prefix + "/") + name, copied, ref skipped);
            }
        }

        bool CopyIn(string source, string relativeName, List<string> copied)
        {
            if (copied.Count >= 200 || String.IsNullOrWhiteSpace(source) || !File.Exists(source)) return false;
            string fullSource = Path.GetFullPath(source);
            if (OverlapsAccountData(fullSource) || Within(fullSource, CurrentRoot())) return false;
            string ext = Path.GetExtension(relativeName).ToLowerInvariant();
            if (!IsCatalog(ext)) return false;
            byte[] bytes;
            try { bytes = File.ReadAllBytes(fullSource); }
            catch (IOException) { return false; }
            if (bytes.Length > MaxBytes) return false;
            if (IsText(ext))
            {
                try { Decode(bytes); }
                catch (InvalidDataException) { return false; }
            }
            string leaf = Path.GetFileName(relativeName);
            string folder = "";
            int slash = relativeName.Replace('\\', '/').LastIndexOf('/');
            if (slash >= 0) folder = relativeName.Replace('\\', '/').Substring(0, slash + 1);
            string relative = Unique(folder + leaf, bytes);
            string destination = Full(relative);
            if (File.Exists(destination) && Hash(File.ReadAllBytes(destination)) == Hash(bytes))
            {
                if (!copied.Contains(relative)) copied.Add(relative);
                return true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            string tmp = Path.Combine(Path.GetDirectoryName(destination), ".qiyao-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(destination)) File.Replace(tmp, destination, null, true);
                else File.Move(tmp, destination);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            copied.Add(relative);
            return true;
        }

        string Unique(string relative, byte[] bytes)
        {
            string current = Normalize(relative);
            string hash = Hash(bytes);
            int number = 2;
            while (File.Exists(Full(current)) && Hash(File.ReadAllBytes(Full(current))) != hash)
            {
                string ext = Path.GetExtension(relative);
                string stem = current.Substring(0, current.Length - ext.Length);
                current = Normalize(stem + " " + number.ToString() + ext);
                number++;
            }
            return current;
        }

        string Allocate(string title, bool readOnly, string extension)
        {
            string ext = Extension(extension);
            string name = SafeName(title);
            string folder = readOnly ? "只读/" : "";
            string relative = folder + name + ext;
            int number = 2;
            while (File.Exists(Full(relative)))
            {
                relative = folder + name + " " + number.ToString() + ext;
                number++;
            }
            return relative;
        }

        static string Extension(string extension)
        {
            if (String.IsNullOrWhiteSpace(extension) || String.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase)) return ".md";
            if (String.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase)) return ".txt";
            throw new InvalidDataException("资料库只保存 Markdown 或纯文本。");
        }

        static string SafeName(string title)
        {
            string name = (title ?? "").Trim();
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c.ToString(), "_");
            name = name.TrimEnd(' ', '.');
            if (name.Length == 0) name = "未命名";
            if (name.Length > 80) name = name.Substring(0, 80).TrimEnd(' ', '.');
            if (name.Length == 0) name = "未命名";
            return name;
        }

        string Full(string relative)
        {
            string root = CurrentRoot();
            string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!Within(full, root)) throw new InvalidOperationException("资料库路径无效。");
            return full;
        }

        static string Normalize(string relativePath)
        {
            if (String.IsNullOrWhiteSpace(relativePath)) throw new InvalidDataException("缺少资料库路径。");
            string relative = relativePath.Replace('\\', '/').Trim();
            if (Path.IsPathRooted(relativePath) || relative.StartsWith("/", StringComparison.Ordinal))
                throw new InvalidOperationException("资料库路径无效。");
            string[] parts = relative.Split('/');
            var kept = new List<string>();
            foreach (string part in parts)
            {
                if (part.Length == 0 || part == "." || part == "..") throw new InvalidOperationException("资料库路径无效。");
                kept.Add(part);
            }
            relative = String.Join("/", kept.ToArray());
            string ext = Path.GetExtension(relative).ToLowerInvariant();
            if (!IsCatalog(ext)) throw new InvalidDataException("资料库不接收这种文件。");
            return relative;
        }

        static bool IsText(string ext)
        {
            switch (ext)
            {
                case ".md": case ".txt": case ".csv": case ".tsv": case ".json": case ".html": case ".htm": return true;
                default: return false;
            }
        }

        static bool IsCatalog(string ext)
        {
            if (IsText(ext)) return true;
            switch (ext)
            {
                case ".pdf": case ".doc": case ".docx": case ".ppt": case ".pptx": case ".xls": case ".xlsx": return true;
                default: return false;
            }
        }

        static bool Within(string path, string directory)
        {
            string root = Path.GetFullPath(directory).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }

        static string Decode(byte[] bytes)
        {
            try { return Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { throw new InvalidDataException("这份文件不是 UTF-8 文本。"); }
        }

        static string Hash(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte part in hash) builder.Append(part.ToString("x2"));
                return builder.ToString();
            }
        }

        static string Required(Dictionary<string, object> args, string key)
        {
            string value = Optional(args, key);
            if (value.Length == 0) throw new InvalidDataException("资料库参数不完整。");
            return value;
        }

        static string Optional(Dictionary<string, object> args, string key)
        {
            object value;
            if (!args.TryGetValue(key, out value) || value == null) return "";
            return Convert.ToString(value);
        }

        static string Text(Dictionary<string, object> args)
        {
            object value;
            if (!args.TryGetValue("text", out value) || !(value is string)) throw new InvalidDataException("缺少文档正文。");
            return (string)value;
        }

        static bool Flag(Dictionary<string, object> args, string key)
        {
            object value;
            return args.TryGetValue(key, out value) && value is bool && (bool)value;
        }
    }
}
