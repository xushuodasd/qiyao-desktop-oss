using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Qiyao
{
    internal static partial class CodingTaskGit
    {
        static void ProtectIgnoredFiles(string root, string before, string after, CancellationToken stop)
        {
            string added = ReadGit(root, stop, "diff", "--no-renames", "--diff-filter=A", "--name-only", "-z", before, after);
            foreach (string relative in added.Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string path = LocalOperations.ReviewPath(root, Path.Combine(root, relative.Replace('/', '\\')));
                if (File.Exists(path) || (Directory.Exists(path) &&
                    ReadGit(root, stop, "ls-files", "--others", "-z", "--", relative).Length != 0))
                    throw new IOException("合入会覆盖本地已有文件，请先核对：" + relative);
            }
        }

        static void ReadTrees(string root, string index, string before, string after)
        {
            var info = GitInfo(root, false, "read-tree", "-u", "-m", before, after);
            info.EnvironmentVariables["GIT_INDEX_FILE"] = index;
            RunGit(info, CancellationToken.None).Require();
        }

        static void TransactionReply(Process transaction, Task<string> errors, string expected)
        {
            string actual = transaction.StandardOutput.ReadLine();
            if (actual == expected + ": ok") return;
            transaction.StandardInput.Close();
            string detail = errors.GetAwaiter().GetResult().Trim();
            throw new IOException("本地目标分支引用事务失败（" + expected + "）：" + detail);
        }

        // Hold Git's actual branch/HEAD transaction locks AND reserve its real index.lock.
        // read-tree operates on an alternate copy: rejection never stages user files.
        static void PublishTarget(string main, string targetRef, string candidate, string before, string after, CancellationToken stop)
        {
            string admin = Admin(main, stop);
            string index = Path.Combine(admin, "index");
            string temporary = Path.Combine(admin, "qiyao-index-" + Guid.NewGuid().ToString("N"));
            string original = temporary + ".original";
            bool keepRecovery = false;
            // Run the repository's reference-transaction hook for the exact target ref.
            // Its working directory and index are isolated from the user's checkout.
            var info = GitInfo(candidate, true, "--git-dir=" + admin, "--work-tree=" + candidate,
                "update-ref", "-m", "qiyao: verified task", "--stdin");
            info.EnvironmentVariables["GIT_INDEX_FILE"] = Path.Combine(Admin(candidate, stop), "index");
            using (var indexLock = new FileStream(index + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1, FileOptions.DeleteOnClose))
            using (var process = new Process { StartInfo = info })
            {
                process.Start();
                var errors = ReadOutput(process.StandardError);
                try
                {
                    process.StandardInput.Write("start\noption no-deref\nupdate " + targetRef + " " + after + " " + before + "\nprepare\n");
                    process.StandardInput.Flush();
                    TransactionReply(process, errors, "start");
                    TransactionReply(process, errors, "prepare");
                    if (CheckTarget(main, targetRef, stop) != before) throw new IOException("目标分支已变化，请重新验收。");
                    if (Head(candidate, stop) != after || !Clean(candidate, stop, false))
                        throw new IOException("Git 引用钩子运行后候选内容发生变化，请重新验收。");
                    ProtectIgnoredFiles(main, before, after, stop);
                    File.Copy(index, temporary);
                    stop.ThrowIfCancellationRequested();
                    // Past this point always finish or roll back; cancellation no longer interrupts the publication.
                    bool filesUpdated = false, indexUpdated = false;
                    try
                    {
                        ReadTrees(main, temporary, before, after);
                        filesUpdated = true;
                        File.Replace(temporary, index, original);
                        indexUpdated = true;
                        process.StandardInput.Write("commit\n");
                        process.StandardInput.Flush();
                        TransactionReply(process, errors, "commit");
                    }
                    catch
                    {
                        if (TargetTip(main, targetRef, CancellationToken.None) == after) return;
                        if (filesUpdated)
                        {
                            try
                            {
                                if (indexUpdated) File.Copy(index, temporary);
                                // A two-tree checkout protects any new concurrent edits during compensation.
                                ReadTrees(main, temporary, after, before);
                                if (indexUpdated) File.Replace(original, index, null);
                            }
                            catch (Exception recovery)
                            {
                                keepRecovery = true;
                                throw new IOException("合入未能完成，恢复时检测到其他改动。请保留工作区并核对原索引 " +
                                    original + " 与原提交 " + before + "。", recovery);
                            }
                        }
                        throw;
                    }
                }
                finally
                {
                    // EOF aborts a prepared but uncommitted transaction and releases Git's locks.
                    process.StandardInput.Close();
                    process.WaitForExit();
                    if (!keepRecovery)
                    {
                        if (File.Exists(temporary)) File.Delete(temporary);
                        if (File.Exists(original)) File.Delete(original);
                    }
                }
            }
        }
    }
}
