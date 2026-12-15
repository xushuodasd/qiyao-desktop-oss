using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Qiyao
{
    internal static class GitDefaults
    {
        const int FileLimit = 64 * 1024;
        const string FileName = "git-defaults.json";
        static readonly object Gate = new object();
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Regex BranchPattern = new Regex(@"\A[A-Za-z0-9][A-Za-z0-9._/-]{0,79}\z", RegexOptions.CultureInvariant);

        static string branch = "main";
        static string authorName = "";
        static string authorEmail = "";
        static string worktreeRoot = "";
        static string managedWorktreeRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Qiyao-OSS", "worktrees");
        static string protectedWorktreeStore, programDirectory;
        static string checkCommand = "";

        internal static string Branch { get { lock (Gate) { return branch; } } }
        internal static string AuthorName { get { lock (Gate) { return authorName; } } }
        internal static string AuthorEmail { get { lock (Gate) { return authorEmail; } } }
        internal static string WorktreeRoot { get { lock (Gate) { return worktreeRoot; } } }
        internal static string ManagedWorktreeRoot { get { lock (Gate) { return managedWorktreeRoot; } } }
        internal static string CheckCommand { get { lock (Gate) { return checkCommand; } } }

        internal static string MainRef { get { return "refs/heads/" + Branch; } }

        internal static void Configure(string dataRoot, string accountDataDirectory=null)
        {
            string nextBranch = "main", nextName = "", nextEmail = "", nextRoot = "", nextCommand = "";
            try
            {
                string file = Path.Combine(dataRoot, FileName);
                if (File.Exists(file))
                {
                    if (new FileInfo(file).Length <= FileLimit)
                    {
                        var map = new JavaScriptSerializer { MaxJsonLength = FileLimit }
                            .Deserialize<Dictionary<string, object>>(File.ReadAllText(file, Utf8));
                        if (map != null)
                        {
                            try { nextBranch = ValidateBranch(Text(map, "branch")); }
                            catch (Exception) { }
                            try { nextName = ValidateName(Text(map, "authorName")); }
                            catch (Exception) { }
                            try { nextEmail = ValidateEmail(Text(map, "authorEmail")); }
                            catch (Exception) { }
                            try { nextRoot = ValidateRoot(Text(map, "worktreeRoot")); }
                            catch (Exception) { }
                            try { nextCommand = ValidateCommand(Text(map, "checkCommand")); }
                            catch (Exception) { }
                        }
                    }
                }
            }
            catch (Exception) { }
            lock (Gate)
            {
                managedWorktreeRoot = Path.Combine(Path.GetFullPath(dataRoot), "worktrees");
                protectedWorktreeStore = Path.GetFullPath(accountDataDirectory??dataRoot);
                programDirectory = null;
                branch = nextBranch;
                authorName = nextName;
                authorEmail = nextEmail;
                worktreeRoot = nextRoot;
                checkCommand = nextCommand;
            }
        }

        internal static void ProtectProgramDirectory(string directory)
        {
            lock (Gate) { programDirectory = Path.GetFullPath(directory); }
        }

        internal static Dictionary<string, object> Save(string dataRoot, Dictionary<string, object> patch)
        {
            string nextBranch, nextName, nextEmail, nextRoot, nextCommand;
            lock (Gate)
            {
                nextBranch = branch;
                nextName = authorName;
                nextEmail = authorEmail;
                nextRoot = worktreeRoot;
                nextCommand = checkCommand;
            }
            if (patch != null)
            {
                string value;
                value = PatchText(patch, "branch");
                if (value != null) nextBranch = ValidateBranch(value);
                value = PatchText(patch, "authorName");
                if (value != null) nextName = ValidateName(value);
                value = PatchText(patch, "authorEmail");
                if (value != null) nextEmail = ValidateEmail(value);
                value = PatchText(patch, "worktreeRoot");
                if (value != null)
                {
                    nextRoot = ValidateRoot(value);
                    lock (Gate) RequireAllowedRoot(nextRoot);
                }
                value = PatchText(patch, "checkCommand");
                if (value != null) nextCommand = ValidateCommand(value);
            }
            var values = new Dictionary<string, object> {
                {"branch", nextBranch}, {"authorName", nextName}, {"authorEmail", nextEmail},
                {"worktreeRoot", nextRoot}, {"checkCommand", nextCommand}
            };
            string json = new JavaScriptSerializer { MaxJsonLength = FileLimit }.Serialize(values);
            Directory.CreateDirectory(dataRoot);
            WriteAtomic(Path.Combine(dataRoot, FileName), Utf8.GetBytes(json));
            lock (Gate)
            {
                branch = nextBranch;
                authorName = nextName;
                authorEmail = nextEmail;
                worktreeRoot = nextRoot;
                checkCommand = nextCommand;
            }
            return Public();
        }

        internal static Dictionary<string, object> Public()
        {
            lock (Gate)
            {
                return new Dictionary<string, object> {
                    {"branch", branch}, {"authorName", authorName}, {"authorEmail", authorEmail},
                    {"worktreeRoot", worktreeRoot}, {"defaultWorktreeRoot", managedWorktreeRoot}, {"checkCommand", checkCommand}
                };
            }
        }

        internal static string Group(string main)
        {
            string full = Path.GetFullPath(main).TrimEnd('\\', '/');
            string root;
            lock (Gate)
            {
                RequireAllowedRoot(worktreeRoot);
                root = String.IsNullOrEmpty(worktreeRoot) ? managedWorktreeRoot : worktreeRoot;
                if (String.Equals(root.TrimEnd('\\'),managedWorktreeRoot,StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(root,ManagedGroupName(full));
            }
            return Path.Combine(root, GroupName(full));
        }

        internal static string ManagedGroup(string main)
        {
            return Path.Combine(ManagedWorktreeRoot,ManagedGroupName(Path.GetFullPath(main).TrimEnd('\\', '/')));
        }

        internal static string LegacyGroup(string main)
        {
            return Path.GetFullPath(main).TrimEnd('\\', '/') + ".qiyao-worktrees";
        }

        internal static bool IsRegisteredGroupName(string main, string group)
        {
            string full = Path.GetFullPath(main).TrimEnd('\\', '/');
            return String.Equals(group, GroupName(full), StringComparison.OrdinalIgnoreCase)||
                String.Equals(group, ManagedGroupName(full), StringComparison.OrdinalIgnoreCase);
        }

        internal static void EnsureManagedRoot(string group)
        {
            string root = Path.GetDirectoryName(group);
            if (!String.Equals(root, ManagedWorktreeRoot, StringComparison.OrdinalIgnoreCase)) return;
            using (var workspace = new LocalOperations.DirectoryLocks(Path.GetDirectoryName(root)))
                Directory.CreateDirectory(root);
        }

        internal static bool IsEmptyWorktreeDirectory(string path)
        {
            if (!Regex.IsMatch(Path.GetFileName(path), @"\A(?:(?:task|main|validation)-[0-9a-f]{32}|[0-9a-f]{12}-[0-9a-f]{8}|[0-9]{8}-[0-9a-f]{8})\z") ||
                !Directory.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                return false;
            using (var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
                return !entries.MoveNext();
        }

        static string ManagedGroupName(string full)
        {
            return "w-"+Digest(full,8);
        }

        static string GroupName(string full)
        {
            return Path.GetFileName(full) + "-" + Digest(full,4) + ".qiyao-worktrees";
        }

        static string Digest(string full,int bytes)
        {
            using (var sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(full.ToLowerInvariant()));
                var text = new StringBuilder(bytes*2);
                for (int i = 0; i < bytes; i++) text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }

        static string Text(Dictionary<string, object> map, string key)
        {
            object value;
            return map.TryGetValue(key, out value) ? value as string : null;
        }

        static string PatchText(Dictionary<string, object> patch, string key)
        {
            object value;
            if (!patch.TryGetValue(key, out value)) return null;
            string text = value as string;
            if (text == null) throw new InvalidDataException("Git 设置格式无效。");
            return text;
        }

        static string Clean(string value)
        {
            return value == null ? "" : value.Trim();
        }

        static string ValidateBranch(string value)
        {
            string text = Clean(value);
            if (!ValidBranch(text)) throw new InvalidDataException("默认分支无效。");
            return text;
        }

        internal static bool ValidBranch(string text)
        {
            return BranchPattern.IsMatch(text) && !text.Contains("..") && !text.Contains("//") &&
                !text.EndsWith("/", StringComparison.Ordinal) && !text.EndsWith(".lock", StringComparison.Ordinal);
        }

        static string ValidateName(string value)
        {
            string text = Clean(value);
            if (text.Length > 100) throw new InvalidDataException("提交作者名称过长。");
            return text;
        }

        static string ValidateEmail(string value)
        {
            string text = Clean(value);
            if (text.Length > 200 || (text.Length > 0 && text.IndexOf('@') < 0))
                throw new InvalidDataException("提交作者邮箱无效。");
            return text;
        }

        static string ValidateRoot(string value)
        {
            string text = Clean(value);
            if (text.Length > 400) throw new InvalidDataException("工作树存放目录无效。");
            if (text.Length > 0)
            {
                bool rooted;
                try { rooted = Path.IsPathRooted(text); }
                catch (ArgumentException) { rooted = false; }
                if (!rooted || !Regex.IsMatch(text, @"\A(?:[A-Za-z]:[\\/]|[\\/]{2}[^\\/]+[\\/])"))
                    throw new InvalidDataException("请输入工作树存放目录的绝对路径。");
                text = Path.GetFullPath(text);
            }
            return text;
        }

        static void RequireAllowedRoot(string root)
        {
            if (String.IsNullOrEmpty(root)) return;
            if ((protectedWorktreeStore!=null&&LocalOperations.Inside(root,protectedWorktreeStore)&&
                !String.Equals(root.TrimEnd('\\'),managedWorktreeRoot,StringComparison.OrdinalIgnoreCase))||
                (programDirectory!=null&&LocalOperations.Inside(root,programDirectory)))
                throw new IOException("工作树存放目录须位于应用数据和安装目录之外，或使用默认位置。");
        }

        static string ValidateCommand(string value)
        {
            string text = value == null ? "" : value;
            if (text.Length > 2000) throw new InvalidDataException("默认检查命令过长。");
            return text;
        }

        static void WriteAtomic(string file, byte[] bytes)
        {
            string temporary = Path.Combine(Path.GetDirectoryName(file), Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }
}
