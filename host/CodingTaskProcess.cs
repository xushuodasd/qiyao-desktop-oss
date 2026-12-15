using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Qiyao
{
    internal static partial class CodingTaskGit
    {
        sealed class GitResult
        {
            internal int Code;
            internal string Output, Error;
            internal string Require()
            {
                if (Code != 0)
                    throw new IOException("Git 操作失败：" + (String.IsNullOrWhiteSpace(Error) ? Output : Error).Trim());
                return Output;
            }
        }

        static async Task<string> ReadOutput(StreamReader reader)
        {
            var result = new StringBuilder();
            var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
            {
                int remaining = 256 * 1024 - result.Length;
                if (remaining > 0) result.Append(buffer, 0, Math.Min(count, remaining));
                if (count > remaining && result.Length <= 256 * 1024) result.Append('\u0001');
            }
            return result.ToString();
        }

        // Git owns the commit and merge hook lifecycle. Administrative and read-only
        // commands suppress hooks, in particular post-checkout in the main worktree.
        static ProcessStartInfo GitInfo(string folder, bool hooks, params string[] arguments)
        {
            var options = new List<string> { "--no-pager", "--no-optional-locks", "--literal-pathspecs",
                "-c", "core.fsmonitor=false", "-c", "submodule.recurse=false", "-c", "color.ui=false",
                "-c", "maintenance.auto=false", "-c", "gc.auto=0" };
            if (!hooks) options.AddRange(CodingGit.WithoutHooks());
            options.AddRange(arguments);
            var info = new ProcessStartInfo(CodingGit.Executable(), String.Join(" ", options.Select(CodingGit.Quote))) {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string key in info.EnvironmentVariables.Keys.Cast<string>()
                .Where(key => key.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
                info.EnvironmentVariables.Remove(key);
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            if (!hooks) info.EnvironmentVariables["GIT_NO_LAZY_FETCH"] = "1";
            return info;
        }

        static GitResult Git(string folder, CancellationToken stop, bool hooks, params string[] arguments)
        {
            return RunGit(GitInfo(folder, hooks, arguments), stop);
        }

        static GitResult RunGit(ProcessStartInfo info, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            using (var job = ProjectCommand.CreateProcessJob())
            using (var process = new Process { StartInfo = info })
            {
                process.Start();
                if (!process.HasExited) ProjectCommand.AssignToJob(job, process);
                process.StandardInput.Close();
                var output = ReadOutput(process.StandardOutput);
                var error = ReadOutput(process.StandardError);
                var elapsed = Stopwatch.StartNew();
                while (!process.WaitForExit(100))
                {
                    stop.ThrowIfCancellationRequested();
                    if (elapsed.Elapsed.TotalMinutes >= 5) throw new IOException("Git 操作超时。");
                }
                var result = new GitResult { Code = process.ExitCode,
                    Output = output.GetAwaiter().GetResult(), Error = error.GetAwaiter().GetResult() };
                if (result.Output.Length > 256 * 1024 || result.Error.Length > 256 * 1024)
                    throw new IOException("Git 输出超过可核对范围。");
                return result;
            }
        }

        static string ReadGit(string folder, CancellationToken stop, params string[] args)
        {
            return Git(folder, stop, false, args).Require();
        }

        internal static IEnumerable<string> CheckoutLineEndings(string root, CancellationToken stop)
        {
            string autocrlf = CheckoutSetting(root, stop, "core.autocrlf", "bool-or-str", "true", "false", "input");
            string eol = CheckoutSetting(root, stop, "core.eol", null, "lf", "crlf", "native");
            if (autocrlf != null) { yield return "-c"; yield return "core.autocrlf=" + autocrlf; }
            if (eol != null) { yield return "-c"; yield return "core.eol=" + eol; }
        }

        static string CheckoutSetting(string root, CancellationToken stop, string key, string type, params string[] allowed)
        {
            var result = type == null ? Git(root, stop, false, "config", "--get", key) :
                Git(root, stop, false, "config", "--type=" + type, "--get", key);
            if (result.Code == 1 && String.IsNullOrEmpty(result.Error)) return null;
            string configured = result.Require().TrimEnd('\r', '\n');
            if (!allowed.Contains(configured, StringComparer.OrdinalIgnoreCase))
                throw new IOException("无法确定任务工作树的 Git 换行设置：" + key + "。");
            return configured;
        }
    }
}
