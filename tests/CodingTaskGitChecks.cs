using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Qiyao;
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static class CodingTaskGitChecks
{
    static readonly CancellationToken Running = CancellationToken.None;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly string[] Hooks = { "pre-commit", "commit-msg", "pre-merge-commit" };
    static readonly string GitExe = new[] {
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
    }.Select(folder => Path.Combine(folder, @"Git\cmd\git.exe")).FirstOrDefault(File.Exists);

    static void Expect(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    static void Refused(Action operation, string message)
    {
        try { operation(); }
        catch (IOException) { return; }
        catch (InvalidOperationException) { return; }
        catch (OperationCanceledException) { return; }
        throw new Exception(message);
    }

    static string Git(string folder, string arguments)
    {
        var start = new ProcessStartInfo(GitExe, arguments) {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.EnvironmentVariables["GIT_CONFIG_GLOBAL"] = "NUL";
        start.EnvironmentVariables["GIT_CONFIG_NOSYSTEM"] = "1";
        start.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
        using (var process = Process.Start(start)) {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(20000)) {
                process.Kill();
                throw new TimeoutException("Fixture git " + arguments);
            }
            Expect(process.ExitCode == 0, "Fixture git " + arguments + ": " + stderr.Result);
            return stdout.Result.TrimEnd('\r', '\n');
        }
    }

    static void Write(string folder, string file, string value)
    {
        File.WriteAllText(Path.Combine(folder, file), value, Utf8);
    }

    static string Repository(string directory)
    {
        string root = Path.Combine(directory, "main project");
        Directory.CreateDirectory(root);
        Git(root, "init -q -b main");
        Git(root, "config user.name Fixture");
        Git(root, "config user.email fixture@example.invalid");
        Git(root, "config commit.gpgSign false");
        Git(root, "config core.autocrlf false");
        foreach (string file in new[] { "parent.txt", "child.txt", "personal.txt" })
            Write(root, file, "base\n");
        Directory.CreateDirectory(Path.Combine(root, ".test-hooks"));
        foreach (string hook in Hooks) {
            string body = "#!/bin/sh\ncommon=$(git rev-parse --path-format=absolute --git-common-dir) || exit 3\n" +
                "git rev-parse --show-toplevel >> \"$common/seen-" + hook + "\" || exit 4\n" +
                "test ! -f \"$common/refuse-" + hook + "\"\n";
            Write(root, ".test-hooks/" + hook, body);
        }
        Write(root, ".test-hooks/reference-transaction", "#!/bin/sh\n" +
            "test \"$1\" = prepared || exit 0\ncommon=$(git rev-parse --path-format=absolute --git-common-dir) || exit 3\n" +
            "while read -r old new ref; do\n" +
            "  if test \"$ref\" = refs/heads/main && test -f \"$common/refuse-main\"; then\n" +
            "    pwd -W > \"$common/refused-main-cwd\" || exit 4\n" +
            "    printf '%s %s %s\\n' \"$old\" \"$new\" \"$ref\" > \"$common/refused-main\"; exit 37\n  fi\ndone\nexit 0\n");
        Git(root, "add --all");
        foreach (string hook in Hooks) Git(root, "update-index --chmod=+x -- .test-hooks/" + hook);
        Git(root, "update-index --chmod=+x -- .test-hooks/reference-transaction");
        Git(root, "commit -qm baseline");
        Git(root, "config core.hooksPath .test-hooks");
        return root;
    }

    // Inspect file bytes directly so line-ending changes cannot disappear through Git normalization.
    static string MainState(string root)
    {
        var result = new StringBuilder();
        foreach (string arguments in new[] { "symbolic-ref HEAD", "rev-parse HEAD", "ls-files --stage" })
            result.AppendLine(Git(root, arguments));
        foreach (string file in Git(root, "ls-files --cached --others --exclude-standard").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
            string path = Path.Combine(root, file);
            result.AppendLine(file + " " + (File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : "missing"));
        }
        return result.ToString();
    }

    static string PsLiteral(string value) { return "'" + value.Replace("'", "''") + "'"; }

    static string WithPausedCheck(string task, string directory, CancellationToken stop, Action duringCheck)
    {
        string id = Guid.NewGuid().ToString("N");
        string started = Path.Combine(directory, id + ".started");
        string released = Path.Combine(directory, id + ".released");
        string check = "[IO.File]::WriteAllText(" + PsLiteral(started) + ", 'ready'); " +
            "while (!(Test-Path -LiteralPath " + PsLiteral(released) + ")) { Start-Sleep -Milliseconds 50 }; exit 0";
        var attempt = Task.Run(() => CodingTaskGit.Integrate(task, check, stop));
        var elapsed = Stopwatch.StartNew();
        try {
            while (!File.Exists(started)) {
                if (attempt.IsCompleted) {
                    attempt.GetAwaiter().GetResult();
                    throw new Exception("Integration returned without running the project check.");
                }
                if (elapsed.Elapsed.TotalSeconds > 40) throw new TimeoutException("Project check did not start.");
                Thread.Sleep(40);
            }
            duringCheck();
        } finally {
            File.WriteAllText(released, "go", Utf8);
        }
        return attempt.GetAwaiter().GetResult();
    }

    static string GateFile(string root, string name) { return Path.Combine(root, ".git", name); }

    static void HappyPathAndRetries(string directory)
    {
        string root = Repository(directory);
        string initial = MainState(root);
        string task = CodingTaskGit.Start(root);
        Expect(!CodingTaskGit.IsTask(root) && CodingTaskGit.IsTask(task), "Only the task worktree should be identified as a task.");
        Expect(Git(task, "rev-parse HEAD") == Git(root, "rev-parse HEAD"), "Task must start at the selected main commit.");

        string store = Path.Combine(directory, "store");
        Directory.CreateDirectory(store);
        var local = new LocalOperations(store, Path.Combine(directory, "app"));
        local.Folder("lead", task, root);
        local.Mode("lead", "full");
        var json = new JavaScriptSerializer();
        string version = (string)json.Deserialize<Map>(json.Serialize(local.Status("lead")))["version"];
        local.Run("lead", version, "write", new Map { { "path", Path.Combine(root, "parent.txt") }, { "text", "lead\n" } }, (title, detail) => true);
        Expect(File.ReadAllText(Path.Combine(task, "parent.txt")).Trim() == "lead", "Lead file tool must edit the task.");
        string outside = Path.Combine(directory, "other-project.txt");
        Refused(() => local.Run("lead", version, "write", new Map { { "path", outside }, { "text", "outside\n" } }, (title, detail) => true),
            "Task file tools were able to write an unrelated file with full access.");
        Expect(!File.Exists(outside), "A file outside the task was created.");
        Refused(() => local.Run("lead", version, "read", new Map { { "path", ".git" } }, (title, detail) => true),
            "Task file tools could access the Git worktree pointer.");

        var work = new CodingWork(store, local);
        var jobs = CodingWork.Parse("[{\"label\":\"child\",\"prompt\":\"update child file\",\"paths\":[\"child.txt\"]}]");
        var children = work.Create("lead", task, CodingGit.Head(task, Running), jobs, Running);
        work.FileOperation(children, jobs[0], "write", new Map { { "path", "child.txt" }, { "text", "child\n" } });
        Expect(File.ReadAllText(Path.Combine(task, "child.txt")).Trim() == "base", "Child draft must remain isolated.");
        work.Finish(children, jobs[0], "done", "Child draft ready for review.");
        work.Publish(children, work.Select(children, "", "", false), false);
        Expect(File.ReadAllText(Path.Combine(task, "child.txt")).Trim() == "child", "Reviewed child must publish into the lead task.");
        Expect(MainState(root) == initial, "Lead edits and reviewed child edits must leave main untouched.");

        Refused(() => CodingTaskGit.Integrate(task, "  ", Running), "Integration accepted a missing project check.");
        Expect(MainState(root) == initial, "Missing check changed main.");
        foreach (string hook in Hooks) {
            string rejection = GateFile(root, "refuse-" + hook);
            string observed = GateFile(root, "seen-" + hook);
            if (File.Exists(observed)) File.Delete(observed);
            File.WriteAllText(rejection, "refuse", Utf8);
            Refused(() => CodingTaskGit.Integrate(task, "exit 0", Running), "Integration ignored " + hook);
            Expect(File.Exists(observed), "The real " + hook + " was never executed.");
            Expect(MainState(root) == initial, hook + " rejection changed main.");
            File.Delete(rejection);
        }
        string failedCheck = GateFile(root, "check-failed");
        Refused(() => CodingTaskGit.Integrate(task, "[IO.File]::WriteAllText(" + PsLiteral(failedCheck) + ", 'ran'); exit 19", Running),
            "A failing project check was allowed to publish.");
        Expect(File.Exists(failedCheck) && MainState(root) == initial, "Failed check did not run against an isolated candidate.");
        Refused(() => CodingTaskGit.Integrate(task, "[IO.File]::AppendAllText('parent.txt', 'rewritten by check'); exit 0", Running),
            "A check that modified the tracked candidate was allowed to publish.");
        Expect(MainState(root) == initial, "A modified candidate reached main.");
        using (var stop = new CancellationTokenSource()) {
            Refused(() => WithPausedCheck(task, directory, stop.Token, stop.Cancel), "Cancelling a running check published main.");
        }
        Expect(MainState(root) == initial, "Cancelled check changed main.");

        File.WriteAllText(GateFile(root, "refuse-main"), "refuse only refs/heads/main during prepare", Utf8);
        string refCheck = GateFile(root, "before-ref-check");
        Refused(() => CodingTaskGit.Integrate(task, "[IO.File]::WriteAllText(" + PsLiteral(refCheck) + ", 'passed'); exit 0", Running),
            "A project reference-transaction hook veto on main was bypassed.");
        string refReceipt = File.ReadAllText(GateFile(root, "refused-main")).Trim();
        string refFolder = Path.GetFullPath(File.ReadAllText(GateFile(root, "refused-main-cwd")).Trim());
        Expect(File.Exists(refCheck) && refReceipt.StartsWith(Git(root, "rev-parse HEAD") + " ", StringComparison.Ordinal) &&
            refReceipt.EndsWith(" refs/heads/main", StringComparison.Ordinal) && !String.Equals(refFolder, task, StringComparison.OrdinalIgnoreCase) &&
            String.Equals(Path.GetDirectoryName(refFolder), Path.GetDirectoryName(task), StringComparison.OrdinalIgnoreCase) && MainState(root) == initial,
            "The prepared reference transaction must preserve main when its project hook rejects publication.");
        File.Delete(GateFile(root, "refuse-main"));

        // A later main commit is valid input. The check must run against its combined tree with the repaired task.
        Write(task, "parent.txt", "repaired\n");
        Write(root, "latest.txt", "new main\n");
        Git(root, "add -- latest.txt");
        Git(root, "commit -qm later-main");
        string parent = Git(root, "rev-parse HEAD");
        foreach (string hook in Hooks) File.Delete(GateFile(root, "seen-" + hook));
        string checkedTree = GateFile(root, "checked-tree");
        string check = "if ((Get-Content parent.txt -Raw).Trim() -ne 'repaired' -or " +
            "(Get-Content child.txt -Raw).Trim() -ne 'child' -or (Get-Content latest.txt -Raw).Trim() -ne 'new main') { exit 7 }; " +
            "[IO.File]::WriteAllText((Join-Path $PWD 'test-report.txt'), 'passed'); " +
            "$tree = git write-tree; if ($LASTEXITCODE -ne 0) { exit 8 }; " +
            "[IO.File]::WriteAllText(" + PsLiteral(checkedTree) + ", $tree.Trim()); exit 0";
        string sha = CodingTaskGit.Integrate(task, check, Running);
        foreach (string hook in Hooks)
            Expect(File.Exists(GateFile(root, "seen-" + hook)), "Successful integration skipped " + hook);
        string mergeFolder = File.ReadAllLines(GateFile(root, "seen-pre-merge-commit")).Last().Replace('/', '\\');
        Expect(!String.Equals(mergeFolder, root, StringComparison.OrdinalIgnoreCase) && !String.Equals(mergeFolder, task, StringComparison.OrdinalIgnoreCase),
            "The merge hook must run in the candidate worktree.");
        Expect(sha == Git(root, "rev-parse HEAD") && parent == Git(root, "rev-parse HEAD^1"), "Published merge must have latest main as its first parent.");
        Expect(File.ReadAllText(checkedTree) == Git(root, "rev-parse HEAD^{tree}"), "Published tree differs from the one that passed checks.");
        Expect(Git(root, "show HEAD:parent.txt") == "repaired" && Git(root, "show HEAD:child.txt") == "child" &&
            Git(root, "show HEAD:latest.txt") == "new main", "Main does not contain all accepted changes.");
        Expect(Git(root, "status --porcelain") == "" && !File.Exists(Path.Combine(root, "test-report.txt")) &&
            !File.Exists(Path.Combine(task, "test-report.txt")), "The untracked validation report must stay in the disposable candidate.");
        string accepted = MainState(root);
        Expect(CodingTaskGit.Integrate(task, check, Running) == sha && MainState(root) == accepted,
            "Retrying an already accepted task must return the checked commit without a second merge.");
        Console.WriteLine("PASS lead/child worktree isolation, hook rejection, failed/missing/cancelled checks, retry and checked merge with latest main");
    }

    static void ConcurrentChanges(string directory)
    {
        string root = Repository(directory);
        Write(root, "personal.txt", "already staged\n");
        Git(root, "add -- personal.txt");
        Write(root, "personal.txt", "later unstaged\n");
        Write(root, "private.txt", "untracked personal data\n");
        string dirty = MainState(root);
        string task = CodingTaskGit.Start(root);
        Expect(MainState(root) == dirty && Git(task, "rev-parse HEAD") == Git(root, "rev-parse HEAD") &&
            Git(task, "status --porcelain") == "" && File.ReadAllText(Path.Combine(task, "personal.txt")).Trim() == "base" &&
            !File.Exists(Path.Combine(task, "private.txt")), "Starting a task on dirty main must only copy the committed baseline.");
        Git(root, "worktree add -q -b local-side ../selected-side");
        string side = Path.Combine(directory, "selected-side");
        Write(side, "side-only.txt", "another branch\n");
        Git(side, "add -- side-only.txt");
        Git(side, "commit -qm independent");
        string sideTask = CodingTaskGit.Start(side);
        Expect(CodingTaskGit.IsTask(sideTask) && Git(sideTask, "rev-parse HEAD") == Git(root, "rev-parse HEAD") &&
            !File.Exists(Path.Combine(sideTask, "side-only.txt")) && MainState(root) == dirty,
            "Selecting another worktree must fork from the registered main worktree's committed head.");
        Write(task, "parent.txt", "task edit\n");
        Refused(() => CodingTaskGit.Integrate(task, "exit 0", Running), "Dirty main was overwritten.");
        Expect(MainState(root) == dirty, "Dirty main changed its HEAD, index, unstaged or untracked data.");
        Git(root, "add -- personal.txt private.txt");
        Git(root, "commit -qm personal-work");

        string beforeTaskEdit = MainState(root);
        Refused(() => WithPausedCheck(task, directory, Running, () =>
            Write(task, "child.txt", "late task edit\n")), "Integration ignored edits made in the task during validation.");
        Expect(MainState(root) == beforeTaskEdit && File.ReadAllText(Path.Combine(task, "child.txt")) == "late task edit\n",
            "A concurrent task edit reached main or was lost.");
        string newer = null;
        Refused(() => WithPausedCheck(task, directory, Running, () => {
            Write(root, "concurrent.txt", "arrived during check\n");
            Git(root, "add -- concurrent.txt");
            Git(root, "commit -qm concurrent-main");
            newer = MainState(root);
        }), "A candidate tested on a stale main was published.");
        Expect(newer != null && MainState(root) == newer, "A concurrent main commit was lost.");

        Write(root, "parent.txt", "different main edit\n");
        Git(root, "add -- parent.txt");
        Git(root, "commit -qm conflicting-main");
        string conflicting = MainState(root);
        Refused(() => CodingTaskGit.Integrate(task, "exit 0", Running), "A conflicting candidate was silently published.");
        Expect(MainState(root) == conflicting, "Merge conflict damaged main.");
        Expect(File.ReadAllText(Path.Combine(task, "parent.txt")).Trim() == "task edit", "Conflict lost the retryable task.");
        Console.WriteLine("PASS staged/unstaged/untracked personal data, stale candidate detection, competing main commit and merge conflict");
    }

    static void UnavailableProjectHook(string directory)
    {
        string root = Repository(directory);
        File.AppendAllText(Path.Combine(root, ".git/info/exclude"), "\n.local-hooks/\n", Utf8);
        Directory.CreateDirectory(Path.Combine(root, ".local-hooks"));
        Write(root, ".local-hooks/pre-commit", "#!/bin/sh\nexit 23\n");
        Git(root, "config core.hooksPath .local-hooks");
        string main = MainState(root);
        string task = CodingTaskGit.Start(root);
        Write(task, "child.txt", "requires a local hook\n");
        Refused(() => CodingTaskGit.Integrate(task, "exit 0", Running), "Integration silently skipped a configured local-only pre-commit hook.");
        Expect(MainState(root) == main, "A missing project hook changed main.");
        Git(root, "config core.hooksPath .test-hooks");
        Expect(CodingTaskGit.Integrate(task, "exit 0", Running) == Git(root, "rev-parse HEAD"),
            "Repairing the project's hooks must make the existing task retryable.");
        Console.WriteLine("PASS locally installed project hook must remain enforceable in the candidate");
    }

    static void ChildCheckoutLineEndings(string directory)
    {
        string root = Repository(directory);
        Git(root, "config extensions.worktreeConfig true");
        string main = MainState(root);
        string task = CodingTaskGit.Start(root);
        Git(task, "config --worktree core.autocrlf true");
        string file = Path.Combine(task, "child.txt");
        File.Delete(file);
        Git(task, "checkout-index -- child.txt");
        Expect(File.ReadAllText(file) == "base\r\n", "Fixture task must check out CRLF while the shared config calls for LF.");

        string store = Path.Combine(directory, "store");
        Directory.CreateDirectory(store);
        var work = new CodingWork(store, new LocalOperations(store, Path.Combine(directory, "app")));
        var jobs = CodingWork.Parse("[{\"label\":\"child\",\"prompt\":\"update child file\",\"paths\":[\"child.txt\"]}]");
        var children = work.Create("lead", task, CodingGit.Head(task, Running), jobs, Running);
        work.FileOperation(children, jobs[0], "edit", new Map { { "path", "child.txt" }, { "before", "base" }, { "after", "child" } });
        work.Finish(children, jobs[0], "done", "Child draft ready for review.");
        var selected = work.Select(children, "", "", false);
        Write(task, "child.txt", "base\n");
        Refused(() => work.Select(children, "", "", false), "A user line-ending change after starting the child must conflict.");
        Write(task, "child.txt", "base\r\n");
        work.Publish(children, selected, false);
        Expect(File.ReadAllText(file) == "child\r\n" && MainState(root) == main,
            "The child must keep the task's line endings, with no update to main.");
        Console.WriteLine("PASS child checkout uses the task's line endings and protects later byte edits");
    }

    static void ChildCheckoutConfigIncludes(string directory)
    {
        string root = Repository(directory);
        string admin = Path.Combine(root, ".git");
        Write(root, ".gitattributes", "child.txt filter=fixture\n");
        Write(root, ".test-hooks/post-checkout", "#!/bin/sh\nprintf hook > checkout-hook-ran.txt\n");
        Git(root, "add --all");
        Git(root, "commit -qm attributes");
        Git(root, "config --unset core.autocrlf");
        Write(admin, "shared-safety.conf", "[core]\n\tautocrlf = true\n");
        Write(admin, "branch-safety.conf", "[filter \"branch-only\"]\n\trequired = true\n");
        Write(admin, "child-safety.conf", "[filter \"fixture\"]\n\tsmudge = \"sh -c 'printf filter > external-filter-ran.txt; cat'\"\n");
        Write(admin, "blocked-safety.conf", "[filter \"fixture\"]\n\trequired = true\n");
        Git(root, "config --add include.path shared-safety.conf");
        Git(root, "config --add includeIf.gitdir/i:**/worktrees/included-child.path child-safety.conf");
        Git(root, "config --add includeIf.gitdir/i:**/worktrees/blocked-child.path child-safety.conf");
        Git(root, "config --add includeIf.gitdir/i:**/worktrees/blocked-child.path blocked-safety.conf");
        string mainBefore = MainState(root);
        string task = CodingTaskGit.Start(root);
        Git(root, "config --add includeIf.onbranch:qiyao/task-*.path branch-safety.conf");
        string taskBefore = MainState(task);
        string head = CodingGit.Head(task, Running);
        string group = Path.GetDirectoryName(task);
        string child = Path.Combine(group, "included-child");
        Expect(Git(task, "config --get filter.branch-only.required") == "true", "The original task must activate the onbranch include.");

        CodingGit.AddWorktree(task, child, head, true, Running);
        Expect(CodingGit.MatchesDetachedChild(task, child, head, Running), "The included config changed the child's baseline.");
        Expect(Git(child, "config --get filter.fixture.smudge").Contains("external-filter-ran.txt"),
            "The fixture must activate the external filter only in the actual child.");
        Expect(!File.Exists(Path.Combine(child, "external-filter-ran.txt")) && !File.Exists(Path.Combine(child, "checkout-hook-ran.txt")),
            "Creating a child with included configuration must not run its filter or checkout hook.");
        Expect(File.ReadAllBytes(Path.Combine(child, "child.txt")).SequenceEqual(File.ReadAllBytes(Path.Combine(task, "child.txt"))) &&
               File.ReadAllText(Path.Combine(child, "child.txt")) == "base\r\n",
            "The checkout must preserve the line endings from the ordinary include.");
        Expect(!Directory.GetDirectories(admin, "qiyao-checkout-*").Any(),
            "The projected checkout config must be cleaned up after success.");

        string blocked = Path.Combine(group, "blocked-child");
        string registrations = Git(task, "worktree list --porcelain");
        string reason = null;
        try { CodingGit.AddWorktree(task, blocked, head, true, Running); }
        catch (IOException error) { reason = error.Message; }
        Expect(reason != null && reason.Contains("filter.fixture.required"),
            "The target's conditional required filter must block the checkout with a concrete reason.");
        Expect(!Directory.Exists(blocked) && Git(task, "worktree list --porcelain") == registrations,
            "A required filter must leave neither an incomplete directory nor a linked worktree registration.");
        string store = Path.Combine(directory, "store");
        Directory.CreateDirectory(store);
        var work = new CodingWork(store, new LocalOperations(store, Path.Combine(directory, "app")));
        var jobs = CodingWork.Parse("[{\"label\":\"first\",\"prompt\":\"first working tree\",\"paths\":[\"child.txt\"]}," +
            "{\"label\":\"second\",\"prompt\":\"blocked working tree\",\"paths\":[\"parent.txt\"]}]");
        Git(root, "config --add includeIf.gitdir/i:**/worktrees/*-" + jobs[1].Id.Substring(0, 8) + ".path blocked-safety.conf");
        Refused(() => work.Create("lead", task, head, jobs, Running), "A batch with a blocked child was created.");
        Expect(Git(task, "worktree list --porcelain") == registrations &&
               !Directory.EnumerateFileSystemEntries(Path.Combine(store, "coding-work")).Any(),
            "A failed batch left a registered worktree or partial review data.");
        Expect(MainState(root) == mainBefore && MainState(task) == taskBefore,
            "Child creation or failure changed main or the original task.");
        Console.WriteLine("PASS child checkout with ordinary and conditional Git includes, isolated helpers and registration cleanup");
    }

    static void PanelCheckoutLineEndings(string directory)
    {
        string root = Repository(directory);
        Git(root, "config extensions.worktreeConfig true");
        Git(root, "config --unset core.autocrlf");
        string main = MainState(root);
        string task = CodingTaskGit.Start(root);
        string path = Path.Combine(task, "child.txt");
        if (File.ReadAllText(path) != "base\r\n") {
            Git(task, "config --worktree core.autocrlf true");
            File.Delete(path);
            Git(task, "checkout-index -- child.txt");
        }
        Expect(File.ReadAllText(path) == "base\r\n", "Fixture needs a CRLF checkout of an LF blob.");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-2));
        var json = new JavaScriptSerializer();
        Func<object, Map> review = value => json.Deserialize<Map>(json.Serialize(value));
        Expect((int)review(ProjectGit.Status(task))["total"] == 0,
            "Git panel must not report a CRLF checkout as modified after its index stat cache is invalidated.");

        Write(task, "child.txt", "lead edit\r\n");
        Expect((int)review(ProjectGit.Status(task))["total"] == 1, "Git panel must still list a real edit.");
        string diff = (string)review(ProjectGit.Diff(task, "child.txt", false))["diff"];
        Expect(diff.Contains("-base\n+lead edit\n"), "Git panel diff must show the text change with normalized line endings.");
        ProjectGit.SetStaged(task, ProjectGit.IndexReview(task, "child.txt", true), true);
        string normalized = Path.Combine(directory, "normalized.txt");
        File.WriteAllText(normalized, "lead edit\n", Utf8);
        Expect(Git(task, "rev-parse :child.txt") == Git(task, "hash-object --no-filters -- " + CodingGit.Quote(normalized)),
            "Stage must record the same content that the Git panel previews.");
        Expect(MainState(root) == main, "Git panel review and staging in the task changed main.");
        Console.WriteLine("PASS Git panel status, working diff and staged content agree with Windows line endings");
    }

    static void MainWithoutCheckout(string directory)
    {
        string root = Repository(directory);
        string main = Git(root, "rev-parse main");
        Git(root, "switch -qc personal-feature");
        Write(root, "feature-only.txt", "personal commit\n");
        Git(root, "add -- feature-only.txt");
        Git(root, "commit -qm feature-work");
        Write(root, "personal.txt", "staged feature work\n");
        Git(root, "add -- personal.txt");
        Write(root, "personal.txt", "unstaged feature work\n");
        Write(root, "private.txt", "untracked feature work\n");
        string feature = MainState(root);

        string task = CodingTaskGit.Start(root);
        Expect(Git(task, "rev-parse HEAD") == main && !File.Exists(Path.Combine(task, "feature-only.txt")) &&
            MainState(root) == feature, "Task creation must use main without switching the user's active feature.");
        Write(task, "child.txt", "accepted while on feature\n");
        Refused(() => CodingTaskGit.Integrate(task, "exit 14", Running), "A failing check updated unchecked-out main.");
        string[] worktrees = Git(root, "worktree list --porcelain").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        Expect(Git(root, "rev-parse main") == main && MainState(root) == feature && !worktrees.Contains("branch refs/heads/main"),
            "Failed integration disturbed the selected feature or left main checked out.");
        string sha = CodingTaskGit.Integrate(task, "if ((Get-Content child.txt -Raw).Trim() -ne 'accepted while on feature') { exit 6 }; exit 0", Running);
        Expect(Git(root, "rev-parse main") == sha && Git(root, "rev-parse main^1") == main &&
            Git(root, "show main:child.txt") == "accepted while on feature" && MainState(root) == feature,
            "Updating main must preserve the feature's commit, index and all working files.");
        Git(root, "switch -q main");
        Expect(Git(root, "rev-parse HEAD") == sha && Git(root, "show :personal.txt") == "staged feature work" &&
            File.ReadAllText(Path.Combine(root, "personal.txt")).Trim() == "unstaged feature work" &&
            File.ReadAllText(Path.Combine(root, "private.txt")).Trim() == "untracked feature work",
            "The user must be able to switch to main after integration without a leftover main worktree.");
        Console.WriteLine("PASS unchecked-out main, dirty personal feature preservation, retry and normal switch back to main");
    }

    static void ExpectCheckSummary(Map result, int? executions, int? reuses, params int[] codes)
    {
        var summary = (Map)result["checkSummary"];
        Expect(Equals(summary["executionCount"], executions) && Equals(summary["reusedReceiptCount"], reuses) &&
            ((System.Collections.IEnumerable)summary["exitCodes"]).Cast<int>().SequenceEqual(codes),
            "Expected independent execution count, ordered exit codes, and reuse count.");
    }

    static void ChildStepResume(string directory)
    {
        string root = Repository(directory);
        string initial = MainState(root);
        string task = CodingTaskGit.Start(root);
        string head = CodingGit.Head(task, Running);
        string store = Path.Combine(directory, "child progress");
        Directory.CreateDirectory(store);
        var work = new CodingWork(store, new LocalOperations(store, Path.Combine(directory, "app")));
        var jobs = CodingWork.Parse("[{\"label\":\"first\",\"prompt\":\"continue editing\",\"paths\":[\"child.txt\"]},{\"label\":\"second\",\"prompt\":\"keep separate\",\"paths\":[\"parent.txt\"]}]");
        var run = work.Create("lead", task, head, jobs, Running);
        var first = jobs[0];
        var other = jobs[1];
        string child = work.CommandFolder(run, first);
        string folderBeforePause = work.CommandFolder(run, other);
        const string Checkpoint = "{\"checkpoint\":{\"messages\":[],\"receipts\":[{\"data\":\"saved tool receipt\"}]},\"wireTarget\":\"model identity\",\"limits\":{},\"checksDenied\":false}";
        var json = new JavaScriptSerializer();
        Func<object, Map> jsonObject = value => json.Deserialize<Map>(json.Serialize(value));
        Func<object, Map> firstJob = value => ((System.Collections.IEnumerable)jsonObject(value)["jobs"]).Cast<Map>().First();
        ExpectCheckSummary(firstJob(work.Review(run, "", "", true)), 0, 0);
        Refused(() => work.Finish(run, first, "paused", "no checkpoint"), "An unstored child was allowed to pause as resumable.");
        Write(child, "child.txt", "saved draft\n");
        work.RecordCheck(run, first, 0);
        work.SaveCheckpoint(run, first, Checkpoint, 0);
        string encrypted = Directory.GetFiles(Path.Combine(store, "coding-work", run.Id), "*-checkpoint.dpapi").Single();
        Expect(!Encoding.UTF8.GetString(File.ReadAllBytes(encrypted)).Contains("saved tool receipt"), "Child progress was persisted as plaintext.");
        Refused(() => work.SaveCheckpoint(run, first, "{"+new string('x',8*1024*1024)+"}"), "An oversized checkpoint replaced the durable receipt.");
        Expect(!json.Serialize(work.Review(run,"","",true)).Contains("\"resumable\":true"), "A live batch advertised a concurrent resume.");
        ExpectCheckSummary(jsonObject(work.Finish(run, first, "paused", "step window used")), 1, 0, 0);
        Refused(() => work.FileOperation(run, first, "write", new Map { { "path", "child.txt" }, { "text", "paused write" } }), "A paused job remained writable.");

        work = new CodingWork(store, new LocalOperations(store, Path.Combine(directory, "app")));
        Refused(() => work.Load("another-chat", run.Id), "Another chat could open progress.");
        run = work.Load("lead", run.Id);
        first = run.Jobs[0];
        other = run.Jobs[1];
        object reviewResult = work.Review(run, "", "");
        ExpectCheckSummary(firstJob(reviewResult), 1, 0, 0);
        string review = json.Serialize(reviewResult);
        Expect(review.Contains("\"status\":\"paused\",\"resumable\":true")&&review.Contains("\"status\":\"interrupted\",\"resumable\":false"),
            "Paused and legacy-interrupted states were indistinguishable after reopening.");
        Refused(() => work.Select(run,first.Id,"",false), "A paused draft was publishable.");
        Refused(() => work.Resume(run,other,task,Running), "A sibling without a checkpoint was resumed.");
        Refused(() => work.Resume(run,first,root,Running), "The child resumed in the main checkout.");
        Write(child,"child.txt","external edit after pause\n");
        Refused(() => work.Resume(run,first,task,Running), "External edits were accepted as the previously reviewed draft.");
        Expect(File.ReadAllText(Path.Combine(child,"child.txt"))=="external edit after pause\n"&&first.Status=="paused",
            "A rejected resume changed the draft or its state.");
        Write(child,"child.txt","saved draft\n");
        Expect(work.Resume(run,first,task,Running)==Checkpoint&&work.CommandFolder(run,first)==child&&
            File.ReadAllText(Path.Combine(child,"child.txt"))=="saved draft\n"&&first.Checks.SequenceEqual(new[]{0})&&
            work.CommandFolder(run,other)==folderBeforePause, "Resuming did not preserve the selected child's worktree and prior check.");
        Refused(() => work.FileOperation(run, first, "write", new Map { { "path", "parent.txt" }, { "text", "wrong file" } }),
            "The resumed child was allowed to modify a sibling's scoped file.");

        // Abrupt exit after writing a progress checkpoint, before any finish/close receipt.
        const string NextCheckpoint = "{\"checkpoint\":{\"messages\":[\"next saved turn\"],\"receipts\":[]}}";
        int[] laterExitCodes={14,0,3,0,5,6,0,7,0};
        foreach(int code in laterExitCodes)work.RecordCheck(run,first,code);
        int[] expectedExitCodes=new[]{0}.Concat(laterExitCodes).ToArray();
        work.SaveCheckpoint(run,first,NextCheckpoint,2);
        Refused(() => work.SaveCheckpoint(run,first,Checkpoint,-1), "A negative reuse count overwrote the checkpoint.");
        run=work.Load("lead",run.Id);
        first=run.Jobs[0];
        reviewResult=work.Review(run,"","");
        ExpectCheckSummary(firstJob(reviewResult),10,2,expectedExitCodes);
        Expect(json.Serialize(reviewResult).Contains("\"status\":\"interrupted\",\"resumable\":true"),
            "A native process interruption hid a saved child checkpoint.");
        Expect(work.Resume(run,first,task,Running)==NextCheckpoint,"Resuming after an abrupt exit lost the latest checkpoint.");
        bool writing=false;
        Refused(() => work.FileOperation(run,first,"edit",new Map { { "path", "child.txt" }, { "before", "missing snippet" }, { "after", "bad edit" } },()=>writing=true),
            "An edit with an invalid before image was accepted.");
        Expect(!writing,"A preflight-rejected edit was incorrectly marked as dispatched.");
        work.FileOperation(run,first,"edit",new Map { { "path", "child.txt" }, { "before", "saved draft" }, { "after", "continued draft" } },()=>writing=true);
        Expect(writing,"A resumed write failed to mark its dispatch boundary.");
        ExpectCheckSummary(jsonObject(work.Finish(run,first,"done","finished after resuming")),10,2,expectedExitCodes);
        Refused(() => work.Resume(run,first,task,Running),"A completed child was restarted.");
        other=run.Jobs[1];
        other.CompleteCheckHistory=false;
        other.Checks=expectedExitCodes.Take(8).ToArray();
        work.SaveCheckpoint(run,other,Checkpoint);
        ExpectCheckSummary(jsonObject(work.Finish(run,other,"failed","legacy incomplete history")),null,null,other.Checks);
        work.Publish(run,work.Select(run,first.Id,"",false),false);
        Expect(File.ReadAllText(Path.Combine(task,"child.txt"))=="continued draft\n"&&MainState(root)==initial,
            "The resumed result was not applied specifically to the task worktree.");

        var another = work.Create("lead",task,head,CodingWork.Parse("[{\"label\":\"new batch\",\"prompt\":\"verify baseline\",\"paths\":[\"parent.txt\"]}]"),Running);
        var next = another.Jobs[0];
        string nextTree=work.CommandFolder(another,next);
        work.SaveCheckpoint(another,next,Checkpoint);
        work.Finish(another,next,"paused","step window used");
        Git(nextTree,"switch -q -c unrelated-child-branch");
        Refused(() => work.Resume(another,next,task,Running),"A child branch switch was ignored.");
        Git(nextTree,"switch -q --detach "+head);
        Git(task,"add -- child.txt");
        Git(task,"commit -qm advance-task");
        Refused(() => work.Resume(another,next,task,Running),"A checkpoint from a stale task commit was resumed.");
        Expect(next.Status=="paused"&&MainState(root)==initial,"Failed resume changed the child state or main.");
        Console.WriteLine("PASS saved coding child progress, immutable paused drafts, safe reopen and resume, stale job and branch rejection");
    }

    static void PreparationApprovalSnapshot(string directory)
    {
        string root=Repository(directory);
        var review=CodingTaskGit.ReviewStart(root,Running);
        string initial=Git(root,"worktree list --porcelain");
        Write(root,"personal.txt","new main baseline\n");
        Git(root,"add -- personal.txt");
        Git(root,"commit -qm main-advanced");
        string advanced=Git(root,"worktree list --porcelain");
        Expect(advanced!=initial,"The initial approval fixture did not advance main.");
        Refused(()=>CodingTaskGit.Start(root,review),"Changing main reused a preparation approval.");
        Expect(Git(root,"worktree list --porcelain")==advanced&&Git(root,"branch --list qiyao/task-*")=="",
            "A stale preparation approval created a task.");

        review=CodingTaskGit.ReviewStart(root,Running);
        string task=CodingTaskGit.Start(root,review);
        Expect(Git(task,"rev-parse HEAD")==review.Head&&CodingTaskGit.IsTask(task),
            "An unchanged approved preparation did not create a registered task from the reviewed commit.");
        Console.WriteLine("PASS coding preparation approval rejects an advanced main and uses the reviewed baseline");
    }

    static void IsolatedPreparation(string directory)
    {
        string root=Repository(directory);
        Write(root,".gitattributes","child.txt filter=fixture\n");
        Write(root,".test-hooks/post-checkout","#!/bin/sh\nprintf hook > checkout-hook-ran.txt\n");
        Git(root,"add --all");
        Git(root,"commit -qm attributes");
        Git(root,"config filter.fixture.smudge \"sh -c 'printf filter > external-filter-ran.txt; cat'\"");
        var start=CodingTaskGit.ReviewStart(root,Running);
        string task=CodingTaskGit.Start(root,start);
        Expect(!File.Exists(Path.Combine(task,"checkout-hook-ran.txt"))&&!File.Exists(Path.Combine(task,"external-filter-ran.txt"))&&
            File.ReadAllText(Path.Combine(task,"child.txt"))=="base\n","Task preparation ran an executable checkout helper.");

        Git(root,"config filter.fixture.required true");
        string branches=Git(root,"branch --list qiyao/task-*");
        string registrations=Git(root,"worktree list --porcelain");
        Refused(()=>CodingTaskGit.Start(root,start),"Task preparation accepted a required external checkout filter.");
        Expect(Git(root,"branch --list qiyao/task-*")==branches&&Git(root,"worktree list --porcelain")==registrations,
            "Blocked task preparation left a branch or working tree behind.");
        Console.WriteLine("PASS automatic task preparation skips checkout helpers and cleans up blocked checkouts");
    }

    static void ProjectIdentityAcrossTasks(string directory)
    {
        string root=Repository(directory);
        var start=CodingTaskGit.ReviewStart(root,Running);
        string task=CodingTaskGit.Start(root,start);
        var registration=CodingTaskGit.Registration(task,root,Running);
        Expect(registration.ProjectIdentity==start.ProjectIdentity&&registration.RepositoryIdentity==start.RepositoryIdentity,
            "The initial checkout registration lost the selected project identity.");
        Write(task,"parent.txt","first delivered change\n");
        string commit=CodingTaskGit.Integrate(task,"exit 0",Running);
        Git(root,"switch -qc personal");
        string newMain=Path.Combine(directory,"different main checkout");
        Git(root,"worktree add -- "+CodingGit.Quote(newMain)+" main");
        var next=CodingTaskGit.ReviewStart(root,Running);
        Expect(next.Main==newMain&&next.Head==commit&&next.ProjectIdentity==start.ProjectIdentity&&
            next.RepositoryIdentity==start.RepositoryIdentity,"A delivered project did not retain trust across main checkouts and commits.");
        Expect(CodingTaskGit.HasDeliveryReceipt(task,root,commit,next,Running)&&
            !CodingTaskGit.HasDeliveryReceipt(task,root,start.Head,next,Running),"The legacy migration accepted a mismatched delivery receipt.");
        string second=CodingTaskGit.Start(root,next);
        Expect(Git(second,"rev-parse HEAD")==commit&&second!=task,"The next worktree did not use the new main baseline.");
        string moved=task+"-original";
        Directory.Move(task,moved);
        try
        {
            Directory.CreateDirectory(task);
            File.Copy(Path.Combine(moved,".git"),Path.Combine(task,".git"));
            Refused(()=>CodingTaskGit.InRegisteredTask(task,registration.Identity,Running,()=>true),
                "A substituted task directory gained permission to create child worktrees.");
        }
        finally
        {
            if (File.Exists(Path.Combine(task,".git"))) File.Delete(Path.Combine(task,".git"));
            if (Directory.Exists(task)) Directory.Delete(task);
            Directory.Move(moved,task);
        }
        Console.WriteLine("PASS same project identity across delivery, relocated main checkout, legacy receipt and task replacement");
    }

    static void DeliveryApprovalSnapshot(string directory)
    {
        string root=Repository(directory), task=CodingTaskGit.Start(root);
        Refused(()=>CodingTaskGit.ReviewDelivery(task,Running),"An empty task presented an approval.");
        Write(task,"parent.txt","staged draft\n");
        Git(task,"add -- parent.txt");
        Write(task,"new.txt","untracked draft\n");
        var review=CodingTaskGit.ReviewDelivery(task,Running);
        Expect(review.Files.SequenceEqual(new[]{"new.txt","parent.txt"}),"The delivery preview omitted staged or untracked work.");

        string initial=MainState(root);
        Write(task,"new.txt","changed while waiting\n");
        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,review),"Changing contents behind the same path reused approval.");
        Expect(MainState(root)==initial,"Stale task approval changed main.");

        review=CodingTaskGit.ReviewDelivery(task,Running);
        Write(root,"personal.txt","new main baseline\n");
        Git(root,"add -- personal.txt");
        Git(root,"commit -qm main-advanced");
        string advanced=MainState(root);
        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,review),"Changing main reused approval.");
        Expect(MainState(root)==advanced,"Stale main approval changed main.");

        review=CodingTaskGit.ReviewDelivery(task,Running);
        string commit=CodingTaskGit.Integrate(task,"exit 0",Running,review);
        Expect(commit==Git(root,"rev-parse HEAD")&&File.ReadAllText(Path.Combine(root,"new.txt")).Trim()=="changed while waiting",
            "An unchanged approved delivery did not publish its verified candidate.");
        Console.WriteLine("PASS coding delivery review and approval rejects content changes or an advanced main");
    }

    static void CustomTargetPublication(string directory)
    {
        string settings=Path.Combine(directory,"settings"), root=Repository(directory);
        string baseline=Git(root,"rev-parse main");
        Git(root,"switch -qc trunk");
        try {
            GitDefaults.Save(settings,new Map{{"branch","trunk"}});
            var preparation=CodingTaskGit.ReviewStart(root,Running);
            GitDefaults.Save(settings,new Map{{"branch","main"}});
            string task=CodingTaskGit.Start(root,preparation);
            Write(task,"parent.txt","change for trunk\n");
            var review=CodingTaskGit.ReviewDelivery(task,Running);
            Expect(CodingTaskGit.Registration(task,root,Running).TargetRef=="refs/heads/trunk"&&
                review.TargetRef=="refs/heads/trunk","A settings change retargeted a reviewed task.");
            GitDefaults.Save(settings,new Map{{"branch","different"}});
            string commit=CodingTaskGit.Integrate(task,"exit 0",Running,review);
            Expect(Git(root,"rev-parse trunk")==commit&&Git(root,"rev-parse main")==baseline&&
                Git(root,"status --short")==""&&File.ReadAllText(Path.Combine(root,"parent.txt")).Trim()=="change for trunk",
                "Custom target publication moved main or left the selected trunk checkout inconsistent.");

            GitDefaults.Save(settings,new Map{{"branch","trunk"}});
            string second=CodingTaskGit.Start(root);
            Write(second,"parent.txt","change without a trunk checkout\n");
            var secondReview=CodingTaskGit.ReviewDelivery(second,Running);
            Git(root,"switch -qc personal");
            Git(root,"branch -D main");
            string initial=MainState(root);
            string other=CodingTaskGit.Integrate(second,"exit 0",Running,secondReview);
            Expect(Git(root,"rev-parse trunk")==other&&Git(root,"branch --list main")==""&&MainState(root)==initial,
                "Delivery to an unchecked custom branch required main or touched the user's checkout.");
        } finally {
            GitDefaults.Configure(Path.GetDirectoryName(directory));
        }
        Console.WriteLine("PASS checked-out and unchecked custom branch publication with a shared or missing main");
    }

    static void LegacyDeliveryTarget(string directory)
    {
        string settings=Path.Combine(directory,"settings"), root=Repository(directory);
        string oldTask=CodingTaskGit.Start(root);
        UseLegacyMarker(oldTask);
        Git(root,"branch trunk");
        string trunk=Git(root,"rev-parse trunk");
        try {
            GitDefaults.Save(settings,new Map{{"branch","trunk"}});
            Write(oldTask,"child.txt","legacy change\n");
            var review=CodingTaskGit.ReviewDelivery(oldTask,Running);
            Expect(review.TargetRef=="refs/heads/main","The current default replaced the historical target.");
            string commit=CodingTaskGit.Integrate(oldTask,"exit 0",Running,review);
            Expect(Git(root,"rev-parse main")==commit&&Git(root,"rev-parse trunk")==trunk,
                "A migrated task published to a different branch.");

            Git(root,"switch -q trunk");
            Write(root,"personal.txt","trunk-only baseline\n");
            Git(root,"add -- personal.txt");
            Git(root,"commit -qm trunk-only");
            string ambiguous=CodingTaskGit.Start(root);
            UseLegacyMarker(ambiguous);
            Write(ambiguous,"child.txt","unpublished legacy work\n");
            Refused(()=>CodingTaskGit.ReviewDelivery(ambiguous,Running),"An unknown legacy target was guessed.");
            Expect(File.ReadAllText(Path.Combine(ambiguous,"child.txt")).Trim()=="unpublished legacy work"&&
                Git(root,"rev-parse main")==commit,"A refused legacy delivery changed existing work.");
        } finally {
            GitDefaults.Configure(Path.GetDirectoryName(directory));
        }
        Console.WriteLine("PASS legacy main tasks retain their target and divergent legacy worktrees are preserved");
    }

    static void UseLegacyMarker(string task)
    {
        string marker=Path.Combine(Git(task,"rev-parse --absolute-git-dir"),"qiyao-coding-task");
        File.WriteAllLines(marker,File.ReadAllLines(marker,Utf8).Take(2).ToArray(),Utf8);
    }

    static void ManagedStorage(string directory)
    {
        var root = Repository(directory);
        var accountData = Path.Combine(directory, "p");
        var workspace = Path.Combine(accountData, "a");
        Directory.CreateDirectory(workspace);
        GitDefaults.Configure(workspace, accountData);
        try
        {
            var managedRoot = Path.Combine(workspace, "worktrees");
            Expect((string)GitDefaults.Public()["defaultWorktreeRoot"] == managedRoot &&
                !Directory.Exists(managedRoot), "Inspecting settings should not create a worktree directory.");
            string task = CodingTaskGit.Start(root);
            Expect(LocalOperations.Inside(task, managedRoot) && !Directory.Exists(GitDefaults.LegacyGroup(root)),
                "Default task checkout should live in the account workspace.");
            string sibling = CodingTaskGit.Start(root);
            var local = new LocalOperations(workspace, Path.Combine(directory, "installed"), accountData, CodingTaskGit.IsTask);
            Refused(() => local.Folder("plain", task), "An ordinary folder grant admitted the managed checkout.");
            var anotherAccount = Path.Combine(accountData, "b");
            Directory.CreateDirectory(anotherAccount);
            var other = new LocalOperations(anotherAccount, Path.Combine(directory, "installed"), accountData, CodingTaskGit.IsTask);
            Refused(() => other.Folder("other", task, root, root), "A different account admitted the managed checkout.");
            var empty = Path.Combine(Path.GetDirectoryName(task), "task-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(empty);
            Expect(GitDefaults.IsEmptyWorktreeDirectory(empty) && !GitDefaults.IsEmptyWorktreeDirectory(task) &&
                ProjectGit.RegisteredWorktrees(root).Contains(task), "The cleanup can distinguish an empty orphan from a registered checkout.");
            Refused(() => local.Folder("fake", empty, root, root), "An unregistered directory received a trusted task grant.");
            string stored = Path.Combine(accountData, "account-only.txt");
            File.WriteAllText(stored, "private app data");
            local.Folder("trusted", task, root, root);
            local.Mode("trusted", "full");
            var json = new JavaScriptSerializer();
            string version = (string)json.Deserialize<Map>(json.Serialize(local.Status("trusted")))["version"];
            Expect(json.Serialize(local.Run("trusted", version, "list", new Map{{"path","."}}, (a,b)=>false)).Contains("parent.txt"),
                "A trusted task must see its own managed files.");
            Expect(json.Serialize(local.Run("trusted", version, "searchText", new Map{{"path","."},{"query","base"}}, (a,b)=>false)).Contains("parent.txt"),
                "Managed task source search skipped its own checkout.");
            local.Run("trusted", version, "edit", new Map{{"path","parent.txt"},{"before","base"},{"after","managed"}}, (a,b)=>true);
            Expect(File.ReadAllText(Path.Combine(task,"parent.txt"))=="managed\n" && File.ReadAllText(Path.Combine(root,"parent.txt"))=="base\n",
                "The managed checkout must support edits without changing the source project.");
            foreach (var protectedPath in new[]{stored, Path.Combine(sibling, "parent.txt"), Path.Combine(task, ".git")})
                Refused(() => local.Run("trusted", version, "read", new Map{{"path",protectedPath}}, (a,b)=>false),
                    "A task read outside its allowed file paths.");
            Refused(() => GitDefaults.Save(workspace,new Map{{"worktreeRoot",Path.Combine(accountData,"other-account")}}),
                "A custom path inside protected account data was accepted.");

            string custom = Path.Combine(directory, "custom");
            Directory.CreateDirectory(custom);
            GitDefaults.Save(workspace,new Map{{"worktreeRoot",custom}});
            string customTask = CodingTaskGit.Start(root);
            Expect(LocalOperations.Inside(customTask,custom)&&CodingTaskGit.IsTask(task),
                "Switching the setting must use the custom directory and retain existing task registrations.");
            GitDefaults.Save(workspace,new Map{{"worktreeRoot",""}});
            Expect(CodingTaskGit.IsTask(customTask), "A prior custom task path must remain registered after switching back.");

            var legacyGroup = GitDefaults.LegacyGroup(root);
            var id = Guid.NewGuid().ToString("N");
            var legacy = Path.Combine(legacyGroup, "task-" + id);
            Directory.CreateDirectory(legacyGroup);
            Git(root, "worktree add -b qiyao/task-" + id + " -- " + CodingGit.Quote(legacy) + " HEAD");
            var oldMarker = Path.Combine(Git(legacy,"rev-parse --absolute-git-dir"),"qiyao-coding-task");
            File.WriteAllLines(oldMarker,new[]{root,Git(root,"rev-parse HEAD"),"refs/heads/main"},Utf8);
            Expect(CodingTaskGit.IsTask(legacy) && CodingTaskGit.Registration(legacy,root,Running).TargetRef=="refs/heads/main",
                "An existing sibling worktree must keep its registration.");
            string workStore = Path.Combine(workspace,"subtasks");
            var work = new CodingWork(workStore,local);
            var jobs = CodingWork.Parse("[{\"label\":\"child\",\"prompt\":\"inspect\",\"paths\":[\"child.txt\"]}]");
            var run = work.Create("legacy",legacy,CodingGit.Head(legacy,Running),jobs,Running);
            string child = work.CommandFolder(run,jobs[0]);
            Expect(LocalOperations.Inside(child,managedRoot), "New child worktree should use managed storage even for a legacy parent.");
            Expect(json.Serialize(work.FileOperation(run,jobs[0],"read",new Map{{"path","child.txt"},{"offset","0"}})).Contains("base"),
                "The child must be able to read from its own managed checkout.");
            work.FileOperation(run,jobs[0],"write",new Map{{"path","child.txt"},{"text","managed child\n"}});
            Expect(File.ReadAllText(Path.Combine(child,"child.txt"))=="managed child\n" &&
                File.ReadAllText(Path.Combine(legacy,"child.txt"))=="base\n",
                "The child must write to its own managed checkout without changing the lead task.");
            foreach (var protectedPath in new[]{stored, Path.Combine(task,"parent.txt")})
                Refused(() => local.RunCodingWorktree(child,"read",new Map{{"path",protectedPath},{"offset","0"}}),
                    "A child read outside its scoped checkout.");
            GitDefaults.Save(workspace,new Map{{"worktreeRoot",custom}});
            Expect(work.CommandFolder(work.Load("legacy",run.Id),jobs[0])==child,
                "Persisted child worktree must retain its path when settings change.");
            GitDefaults.Save(workspace,new Map{{"worktreeRoot",""}});
            Write(legacy,"child.txt","legacy delivered\n");
            CodingTaskGit.Integrate(legacy,"exit 0",Running);
            Expect(File.ReadAllLines(GateFile(root,"seen-pre-merge-commit")).Any(path=>path.Replace('/','\\').StartsWith(managedRoot+"\\",StringComparison.OrdinalIgnoreCase)),
                "A legacy task must stage its new validation candidate under managed storage.");
        }
        finally { GitDefaults.Configure(Path.GetDirectoryName(directory)); }
        Console.WriteLine("PASS managed worktree storage, protected grants, explicit roots, and non-migrating legacy tasks");
    }

    static void ConfiguredHooksRequireHostAction(string directory)
    {
        string root=Repository(directory);
        Write(root,".test-hooks/configured-ref-fixture.sh","#!/bin/sh\n"+
            "common=$(git rev-parse --path-format=absolute --git-common-dir) || exit 3\n"+
            "printf ran > \"$common/config-hook-ran\"\n");
        Git(root,"-c core.hooksPath=NUL add -- .test-hooks/configured-ref-fixture.sh");
        Git(root,"-c core.hooksPath=NUL commit -qm configured-hook-fixture");
        Git(root,"config hook.qiyao-test.event reference-transaction");
        Git(root,"config hook.qiyao-test.command "+CodingGit.Quote("sh .test-hooks/configured-ref-fixture.sh"));
        string observed=GateFile(root,"config-hook-ran");
        Git(root,"hook run --ignore-missing reference-transaction -- prepared");
        if(!File.Exists(observed)){
            Console.WriteLine("SKIP config-defined hook fixture (Git does not support config-defined hooks)");
            return;
        }
        File.Delete(observed);

        string task=CodingTaskGit.Start(root);
        Expect(!File.Exists(observed),"Worktree preparation executed a Git-configured hook before host execution approval.");
        Write(task,"parent.txt","approved fixture change\n");
        var review=CodingTaskGit.ReviewDelivery(task,Running);
        Expect(!File.Exists(observed),"Reviewing delivery executed a Git-configured hook before approval.");
        string commit=CodingTaskGit.Integrate(task,"exit 0",Running,review);
        Expect(File.Exists(observed)&&Git(root,"rev-parse HEAD")==commit,
            "Approved generation and publication did not permit the configured repository hook.");
        Console.WriteLine("PASS configured Git hooks stay off during preparation and run during approved delivery");
    }

    static void NativeMergeHookLifecycle(string directory)
    {
        string root=Repository(directory);
        string common="common=$(git rev-parse --path-format=absolute --git-common-dir) || exit 3\n";
        Write(root,".test-hooks/pre-merge-commit","#!/bin/sh\n"+common+
            "echo pre-merge-commit >> \"$common/sequence\"\nexec sh .test-hooks/pre-commit\n");
        Write(root,".test-hooks/pre-commit","#!/bin/sh\n"+common+
            "echo pre-commit >> \"$common/sequence\"\ntest ! -f \"$common/veto-merge\"\n");
        Write(root,".test-hooks/commit-msg","#!/bin/sh\n"+common+"echo commit-msg >> \"$common/sequence\"\n");
        Write(root,".test-hooks/post-merge","#!/bin/sh\n"+common+"echo post-merge-$1 >> \"$common/sequence\"\n");
        Git(root,"-c core.hooksPath=NUL add -- .test-hooks");
        Git(root,"update-index --chmod=+x -- .test-hooks/post-merge");
        Git(root,"-c core.hooksPath=NUL commit -qm hook-lifecycle-fixture");
        string task=CodingTaskGit.Start(root), initial=MainState(root);
        Write(task,"parent.txt","native merge change\n");
        Git(task,"add -- parent.txt");
        Git(task,"-c core.hooksPath=NUL commit -qm precommitted-task");
        string sequence=GateFile(root,"sequence"), veto=GateFile(root,"veto-merge"), checkedFile=GateFile(root,"checked");
        string check="[IO.File]::WriteAllText("+PsLiteral(checkedFile)+", 'passed')";
        Write(Path.GetDirectoryName(veto),Path.GetFileName(veto),"present");
        Refused(()=>CodingTaskGit.Integrate(task,check,Running,CodingTaskGit.ReviewDelivery(task,Running)),
            "Native merge ignored a veto returned by its delegated pre-commit hook.");
        Expect(File.ReadAllLines(sequence).SequenceEqual(new[]{"pre-merge-commit","pre-commit"})&&
            !File.Exists(checkedFile)&&MainState(root)==initial,"A veto ran a later hook or changed the target.");
        File.Delete(veto);
        File.Delete(sequence);

        string result=CodingTaskGit.Integrate(task,check,Running,CodingTaskGit.ReviewDelivery(task,Running));
        Expect(File.ReadAllLines(sequence).SequenceEqual(new[]{"pre-merge-commit","pre-commit","commit-msg","post-merge-0"}),
            "The candidate must run the native merge lifecycle once and the delegated pre-commit hook once.");
        Expect(File.Exists(checkedFile)&&Git(root,"rev-parse HEAD")==result&&Git(root,"show HEAD:parent.txt")=="native merge change",
            "The checked native merge candidate did not reach the target.");
        Console.WriteLine("PASS native merge runs delegated pre-commit once, honors veto, and checks the resulting candidate");
    }

    static void HookChangedDeliveryRequiresApproval(string directory)
    {
        string root=Repository(directory);
        Write(root,"manifest.txt","original\n");
        Write(root,".test-hooks/pre-commit","#!/bin/sh\nprintf normalized > manifest.txt\ngit add -- manifest.txt\n");
        Git(root,"-c core.hooksPath=NUL add -- manifest.txt .test-hooks/pre-commit");
        Git(root,"-c core.hooksPath=NUL commit -qm generated-file-fixture");
        string task=CodingTaskGit.Start(root);
        Write(task,"parent.txt","reviewed change\n");
        var review=CodingTaskGit.ReviewDelivery(task,Running);
        Expect(review.Files.SequenceEqual(new[]{"parent.txt"}),"The fixture must start with only the reviewed file.");
        string initial=MainState(root);
        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,review),"A hook-generated file reached the target without candidate approval.");
        Expect(MainState(root)==initial,"The user's checkout or ref changed without the final candidate approval.");

        string next=CodingTaskGit.Start(root);
        Write(next,"parent.txt","reviewed change\n");
        string passed=Path.Combine(directory,"candidate-checked");
        string check="[IO.File]::WriteAllText("+PsLiteral(passed)+", 'passed')";
        string approvedCommit=null;
        int prompts=0;
        string published=CodingTaskGit.Integrate(next,check,Running,CodingTaskGit.ReviewDelivery(next,Running),candidate=>{
            prompts++;
            Expect(File.Exists(passed)&&Git(root,"rev-parse HEAD")==candidate.Baseline,
                "Publication or approval ran before candidate checks completed.");
            Expect(candidate.TargetRef=="refs/heads/main"&&candidate.Files.SequenceEqual(new[]{"manifest.txt","parent.txt"})&&
                candidate.Diff.Contains("diff --git a/manifest.txt b/manifest.txt")&&candidate.Diff.Contains("+normalized")&&
                candidate.Diff.Contains("+reviewed change"),"Approval did not expose the complete resulting patch.");
            approvedCommit=candidate.Commit;
            return true;
        });
        Expect(prompts==1&&published==approvedCommit&&Git(root,"rev-parse main")==approvedCommit&&
            File.ReadAllText(Path.Combine(root,"manifest.txt"))=="normalized",
            "Publication did not match the tested, approved candidate.");
        Console.WriteLine("PASS hook-generated paths require exact checked candidate approval");
    }

    static void HookChangedContentIsRechecked(string directory)
    {
        string root=Repository(directory);
        Write(root,".test-hooks/pre-merge-commit","#!/bin/sh\nprintf formatted > parent.txt\ngit add -- parent.txt\n");
        Git(root,"-c core.hooksPath=NUL add -- .test-hooks/pre-merge-commit");
        Git(root,"-c core.hooksPath=NUL commit -qm formatted-file-fixture");
        string task=CodingTaskGit.Start(root);
        Write(task,"parent.txt","reviewed text\n");
        string initial=MainState(root), target=Git(root,"rev-parse main");
        int prompts=0;
        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,CodingTaskGit.ReviewDelivery(task,Running),candidate=>{
            prompts++;
            Expect(candidate.Files.SequenceEqual(new[]{"parent.txt"})&&candidate.Diff.Contains("+formatted"),
                "Content changes behind the same path were not shown.");
            return false;
        }),"Declining candidate approval still published the change.");
        Expect(prompts==1&&MainState(root)==initial,"Declining the candidate changed the selected checkout.");
        Expect(File.ReadAllLines(GateFile(root,"seen-commit-msg")).Length==2,
            "Normalizing a staged hook change ran commit-msg again after the task commit and native merge.");

        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,CodingTaskGit.ReviewDelivery(task,Running),candidate=>{
            prompts++;
            Write(root,"personal.txt","external work while approval was pending\n");
            return true;
        }),"An approval was reused after the target checkout changed.");
        Expect(prompts==2&&Git(root,"rev-parse main")==target&&
            File.ReadAllText(Path.Combine(root,"personal.txt")).Trim()=="external work while approval was pending",
            "A stale candidate approval changed the ref or overwrote the user's work.");

        Write(root,"personal.txt","base\n");
        using(var stop=new CancellationTokenSource()) {
            Refused(()=>CodingTaskGit.Integrate(task,"exit 0",stop.Token,CodingTaskGit.ReviewDelivery(task,stop.Token),candidate=>{
                stop.Cancel();
                return true;
            }),"Cancellation during candidate approval still published the change.");
        }
        Expect(MainState(root)==initial,"Cancelling the candidate changed the selected checkout.");
        Console.WriteLine("PASS same-path hook changes, candidate denial, cancellation and concurrent edits");
    }

    static void HookChangedTaskPersistsAcrossAttempts(string directory)
    {
        string root=Repository(directory);
        Write(root,".test-hooks/pre-commit","#!/bin/sh\nprintf formatted > parent.txt\ngit add -- parent.txt\n");
        Git(root,"-c core.hooksPath=NUL add -- .test-hooks/pre-commit");
        Git(root,"-c core.hooksPath=NUL commit -qm formatted-task-fixture");
        string task=CodingTaskGit.Start(root), initial=MainState(root);
        Write(task,"parent.txt","reviewed change\n");

        int prompts=0;
        Func<CodingTaskGit.CandidateReview,bool> verifiesPatch=candidate=>{
            prompts++;
            Expect(candidate.Files.SequenceEqual(new[]{"parent.txt"})&&candidate.Diff.Contains("+formatted"),
                "The actual same-file hook edit was not in the candidate approval.");
            return true;
        };
        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,CodingTaskGit.ReviewDelivery(task,Running),candidate=>{
            verifiesPatch(candidate);
            return false;
        }),"Declining hook edits still published the candidate.");
        Expect(prompts==1&&MainState(root)==initial,"Declining hook edits changed the target or missed the actual patch.");
        Expect(File.ReadAllText(Path.Combine(task,"parent.txt"))=="formatted","Reviewable hook edits were discarded from the task.");

        using(var stop=new CancellationTokenSource()) {
            Refused(()=>CodingTaskGit.Integrate(task,"exit 0",stop.Token,CodingTaskGit.ReviewDelivery(task,stop.Token),candidate=>{
                verifiesPatch(candidate);
                stop.Cancel();
                return true;
            }),"The same task published previously declined hook edits without a candidate approval.");
        }
        Expect(prompts==2&&MainState(root)==initial,"Stopping the retried candidate modified the target or skipped the patch.");

        string reviewedCommit=null;
        string commit=CodingTaskGit.Integrate(task,"exit 0",Running,CodingTaskGit.ReviewDelivery(task,Running),candidate=>{
            verifiesPatch(candidate);
            reviewedCommit=candidate.Commit;
            return true;
        });
        Expect(prompts==3&&commit==reviewedCommit&&Git(root,"rev-parse main")==reviewedCommit,
            "Retry after stopping did not verify and publish the exact candidate.");
        Console.WriteLine("PASS same-file task-hook effects require review on retry after denial and stop");
    }

    static void EditedWhileStaging(string directory)
    {
        string root=Repository(directory);
        Write(root,".gitattributes","parent.txt filter=qiyao-stage-fixture\n");
        Write(root,"stage-fixture.sh","#!/bin/sh\nif test -n \"$GIT_INDEX_FILE\"; then printf concurrent > child.txt; fi\ncat\n");
        Git(root,"add -- .gitattributes stage-fixture.sh");
        Git(root,"commit -qm staging-fixture");
        string task=CodingTaskGit.Start(root);
        Git(root,"config filter.qiyao-stage-fixture.clean \"sh stage-fixture.sh\"");
        Write(task,"parent.txt","reviewed source\n");
        var review=CodingTaskGit.ReviewDelivery(task,Running);
        string before=MainState(root), index=Git(task,"ls-files --stage"), head=Git(task,"rev-parse HEAD");
        Refused(()=>CodingTaskGit.Integrate(task,"exit 0",Running,review),
            "A worktree edit during capture reused the initial approval.");
        Expect(Git(task,"ls-files --stage")==index&&Git(task,"rev-parse HEAD")==head&&MainState(root)==before&&
            File.ReadAllText(Path.Combine(task,"child.txt"))=="concurrent",
            "Stale staging was installed or changed the target even though a concurrent edit was observed.");
        Console.WriteLine("PASS a worktree edit during approved staging preserves the original index and target");
    }

    static void OversizedHookDiffIsRefused(string directory)
    {
        string root=Repository(directory);
        Write(root,".test-hooks/pre-merge-commit","#!/bin/sh\nprintf '%30000s\\n' generated > manifest.txt\ngit add -- manifest.txt\n");
        Git(root,"-c core.hooksPath=NUL add -- .test-hooks/pre-merge-commit");
        Git(root,"-c core.hooksPath=NUL commit -qm large-candidate-fixture");
        string task=CodingTaskGit.Start(root), initial=MainState(root);
        Write(task,"parent.txt","reviewed text\n");
        int prompts=0;
        try {
            CodingTaskGit.Integrate(task,"exit 0",Running,CodingTaskGit.ReviewDelivery(task,Running),candidate=>{
                prompts++;
                return true;
            });
            throw new Exception("An approval accepted an oversized patch.");
        } catch(IOException error) {
            Expect(error.Message.Contains("候选差异超出审批窗口可完整展示的范围"),"Incorrect reason for declining complete review.");
        }
        Expect(prompts==0&&MainState(root)==initial,"A partial candidate diff was offered or the target changed.");
        Console.WriteLine("PASS oversized hook-generated patches cannot be approved from clipped text");
    }

    static void BinaryHookDiffIsRefused(string directory)
    {
        string root=Repository(directory);
        Write(root,".test-hooks/pre-merge-commit","#!/bin/sh\nprintf '\\000\\001\\037' > icon.bin\ngit add -- icon.bin\n");
        Git(root,"-c core.hooksPath=NUL add -- .test-hooks/pre-merge-commit");
        Git(root,"-c core.hooksPath=NUL commit -qm binary-candidate-fixture");
        string task=CodingTaskGit.Start(root), initial=MainState(root);
        Write(task,"parent.txt","reviewed text\n");
        int prompts=0;
        try {
            CodingTaskGit.Integrate(task,"exit 0",Running,CodingTaskGit.ReviewDelivery(task,Running),candidate=>{
                prompts++;
                return true;
            });
            throw new Exception("An approval accepted a binary change without a complete preview.");
        } catch(IOException error) {
            Expect(error.Message.Contains("候选包含二进制差异"),"Incorrect reason for declining review of a binary candidate.");
        }
        Expect(prompts==0&&MainState(root)==initial,"A binary candidate was offered as text or published.");
        Console.WriteLine("PASS binary hook effects cannot be approved through a text diff");
    }


    static void ApprovedDocumentGate(string directory)
    {
        string root=Repository(directory);
        Write(root,"manual.md","# Baseline\n");
        Write(root,".test-hooks/pre-merge-commit","#!/bin/sh\n"+
            "common=$(git rev-parse --path-format=absolute --git-common-dir) || exit 3\n"+
            "test ! -f \"$common/drop-doc\" || { git show HEAD:manual.md > manual.md && git add -- manual.md; }\n");
        Git(root,"-c core.hooksPath=NUL add -- manual.md .test-hooks/pre-merge-commit");
        Git(root,"-c core.hooksPath=NUL commit -qm confirmed-docs");
        var acceptance=CodingTaskAcceptance.Read(new Map {
            {"documents",new[]{"manual.md"}},{"checks",new[]{"Verify the offline login scenario"}}
        });
        string initial=MainState(root),task=CodingTaskGit.Start(root);
        string originalTask=Git(task,"rev-parse HEAD");
        Write(task,"child.txt","new login implementation\n");
        try {
            CodingTaskGit.Integrate(task,"exit 0",Running,acceptance:acceptance);
            throw new Exception("Delivery skipped a missing reviewed document.");
        } catch(CodingTaskAcceptance.Missing error) {
            Expect(error.Documents.SequenceEqual(new[]{"manual.md"}),"Wrong missing acceptance path.");
        }
        Expect(MainState(root)==initial&&Git(task,"rev-parse HEAD")==originalTask,
            "Missing documentation started a task commit or changed the target.");

        Write(task,"manual.md","# New offline login behavior\n");
        File.WriteAllText(GateFile(root,"drop-doc"),"",Utf8);
        try {
            CodingTaskGit.Integrate(task,"exit 0",Running,acceptance:acceptance);
            throw new Exception("A hook bypassed the verified candidate document gate.");
        } catch(CodingTaskAcceptance.Missing error) {
            Expect(error.Documents.SequenceEqual(new[]{"manual.md"}),"Wrong missing candidate path.");
        }
        Expect(MainState(root)==initial,"A candidate without the required doc reached the target.");

        File.Delete(GateFile(root,"drop-doc"));
        int confirmations=0;
        try {
            CodingTaskGit.Integrate(task,"exit 0",Running,approveCandidate:candidate=>{
                confirmations++;
                Expect(candidate.Diff==null&&candidate.Commit.Length>=40,"Wrong ordinary acceptance candidate.");
                Expect(MainState(root)==initial,"Required manual review arrived after publication.");
                return false;
            },acceptance:acceptance);
            throw new Exception("A declined manual acceptance published the candidate.");
        } catch (CodingTaskGit.CandidateReviewDeclined) { }
        Expect(confirmations==1&&MainState(root)==initial,"Declining human verification changed the target.");
        string tip=CodingTaskGit.Integrate(task,"exit 0",Running,approveCandidate:candidate=>{
            confirmations++;
            return true;
        },acceptance:acceptance);
        Expect(confirmations==2,"Retry skipped human verification.");
        Expect(Git(root,"rev-parse HEAD")==tip&&File.ReadAllText(Path.Combine(root,"manual.md")).Contains("offline login behavior"),
            "A candidate with the reviewed documentation could not publish.");
        Console.WriteLine("PASS review and actual candidate enforce confirmed document changes");
    }

    internal static void Run(string directory)
    {
        if (GitExe == null) {
            Console.WriteLine("SKIP coding task checks (Git for Windows unavailable)");
            return;
        }
        ManagedStorage(Path.Combine(directory, "managed-storage"));
        ApprovedDocumentGate(Path.Combine(directory, "confirmed-docs"));
        ConfiguredHooksRequireHostAction(Path.Combine(directory, "hook-probe"));
        NativeMergeHookLifecycle(Path.Combine(directory, "native-hooks"));
        HookChangedDeliveryRequiresApproval(Path.Combine(directory, "hook-changed-delivery"));
        HookChangedContentIsRechecked(Path.Combine(directory, "hook-changed-content"));
        HookChangedTaskPersistsAcrossAttempts(Path.Combine(directory, "hook-changed-task-retry"));
        EditedWhileStaging(Path.Combine(directory, "staging-race"));
        OversizedHookDiffIsRefused(Path.Combine(directory, "oversized-hook-diff"));
        BinaryHookDiffIsRefused(Path.Combine(directory, "binary-hook-diff"));
        CustomTargetPublication(Path.Combine(directory, "custom-target"));
        LegacyDeliveryTarget(Path.Combine(directory, "legacy-target"));
        PreparationApprovalSnapshot(Path.Combine(directory, "approved-preparation"));
        IsolatedPreparation(Path.Combine(directory, "isolated-preparation"));
        ProjectIdentityAcrossTasks(Path.Combine(directory, "project-identity"));
        DeliveryApprovalSnapshot(Path.Combine(directory, "approved-delivery"));
        PanelCheckoutLineEndings(Path.Combine(directory, "panel-eol"));
        ChildStepResume(Path.Combine(directory, "child-resume"));
        ChildCheckoutConfigIncludes(Path.Combine(directory, "child-config"));
        ChildCheckoutLineEndings(Path.Combine(directory, "child-eol"));
        HappyPathAndRetries(Path.Combine(directory, "retries"));
        ConcurrentChanges(Path.Combine(directory, "concurrent"));
        UnavailableProjectHook(Path.Combine(directory, "local-hook"));
        MainWithoutCheckout(Path.Combine(directory, "feature"));
    }
}
