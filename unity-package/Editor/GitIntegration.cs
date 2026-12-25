using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEditor.PackageManager;
using AgenLink.Setup;

namespace AgenLink
{
    /// <summary>
    /// Thin wrapper over the <c>git</c> and <c>gh</c> CLIs for whole-project GitHub backup with safe,
    /// account-aware pushing. Quick/local operations run synchronously; network operations (push, repo
    /// create) run on a background thread and report back on the main thread.
    /// </summary>
    internal static class GitIntegration
    {
        public struct Result
        {
            public bool ok;
            public int code;
            public string stdout;
            public string stderr;
            /// <summary>True when the user said no to a commit or push that holds text from the private memory.</summary>
            public bool cancelled;
            public string Message => string.IsNullOrWhiteSpace(stderr) ? (stdout ?? "") : stderr.Trim();
        }

        // ----- executable resolution (Unity may have a stale PATH; check common install dirs too) -----

        private static string GitExe => ResolveExe("git.exe",
            @"C:\Program Files\Git\cmd",
            @"C:\Program Files\Git\bin");

        private static string GhExe => ResolveExe("gh.exe",
            @"C:\Program Files\GitHub CLI",
            @"C:\Program Files (x86)\GitHub CLI",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links"));

        private static string ResolveExe(string exe, params string[] folders)
        {
            return ProgramFinder.Find(exe, folders)
                ?? exe; // let Process try; it will fail with a clear message if missing
        }

        // ----- low-level process runner -----

        private static Result RunSync(string file, string workdir, params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                WorkingDirectory = workdir ?? ConfigBuilder.ProjectRoot(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            try
            {
                using (var p = Process.Start(psi))
                {
                    // Read both streams concurrently to avoid pipe-buffer deadlocks.
                    var soTask = p.StandardOutput.ReadToEndAsync();
                    var seTask = p.StandardError.ReadToEndAsync();
                    p.WaitForExit();
                    string so = soTask.GetAwaiter().GetResult();
                    string se = seTask.GetAwaiter().GetResult();
                    return new Result { ok = p.ExitCode == 0, code = p.ExitCode, stdout = so, stderr = se };
                }
            }
            catch (Exception e)
            {
                return new Result { ok = false, code = -1, stderr = $"{e.Message} (is '{file}' installed and on PATH?)" };
            }
        }

        internal static Result RunGit(string workdir, params string[] args) => RunSync(GitExe, workdir, args);
        private static Result RunGh(string workdir, params string[] args) => RunSync(GhExe, workdir, args);

        /// <summary>
        /// Runs git and hands its output to <paramref name="read"/> while git is still writing it, so an output of any
        /// size is never held in memory as a whole. False when git could not be run or reported a failure.
        /// </summary>
        private static bool StreamGit(string workdir, Action<TextReader> read, params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = GitExe,
                WorkingDirectory = workdir ?? ConfigBuilder.ProjectRoot(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            try
            {
                using (var p = Process.Start(psi))
                {
                    // The error stream is read at the same time, so git never waits on a full pipe.
                    var seTask = p.StandardError.ReadToEndAsync();
                    try
                    {
                        read(p.StandardOutput);
                        var rest = new char[8192];
                        while (p.StandardOutput.Read(rest, 0, rest.Length) > 0) { } // whatever the reader left
                    }
                    catch (Exception)
                    {
                        try { if (!p.HasExited) p.Kill(); } catch (Exception) { /* it ended by itself */ }
                        return false;
                    }
                    p.WaitForExit();
                    seTask.GetAwaiter().GetResult();
                    return p.ExitCode == 0;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ----- the private memory check (UserMemory/CommitGuard.cs) -----
        // It covers the commits and pushes made here, by the GitHub tab. A commit or push the AI makes by itself in its
        // terminal does not come through this class and is not checked.

        /// <summary>
        /// After "git add": compares what the commit would add with the notes an AI was given from the private memory.
        /// Null when the commit may go on, else the sentence to show. Costs nothing when no note was recalled.
        /// </summary>
        internal static string CheckStaged(string root, bool forPush)
        {
            return AgenLink.UserMemory.CommitGuard.Check(forPush, read => StreamGit(root, read,
                "-c", "core.quotepath=false", "diff", "--cached", "-U0",
                "--no-color", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/"));
        }

        /// <summary>
        /// Before a push: the same for every commit the push would send, which are the ones no branch of origin has
        /// yet. This is where a commit that the AI made by itself is looked at for the first time.
        /// </summary>
        /// <param name="toAnotherRepository">
        /// True when the push goes to a repository that is not the one origin points at now. What git knows of origin's
        /// branches says nothing about that one, so every commit of <paramref name="what"/> is looked at.
        /// </param>
        internal static string CheckOutgoing(string root, string what, bool toAnotherRepository)
        {
            var args = new List<string>
            {
                "-c", "core.quotepath=false", "-c", "log.showRoot=true", "log", "-p", "-U0", "--format=",
                "--no-color", "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/", what,
            };
            if (!toAnotherRepository) { args.Add("--not"); args.Add("--remotes=origin"); }
            return AgenLink.UserMemory.CommitGuard.Check(true, read => StreamGit(root, read, args.ToArray()));
        }

        private static Result Cancelled(string sentence)
        {
            return new Result { ok = false, code = -1, stderr = sentence, cancelled = true };
        }

        private static void RunBg(Func<Result> work, Action<Result> done)
        {
            var th = new Thread(() =>
            {
                Result r;
                try { r = work(); }
                catch (Exception e) { r = new Result { ok = false, code = -1, stderr = e.Message }; }
                MainThreadDispatcher.RunAsync(() => done(r));
            }) { IsBackground = true, Name = "AgenLink.Git" };
            th.Start();
        }

        // ----- repo state -----

        public static bool IsGitRepo()
        {
            return Directory.Exists(Path.Combine(ConfigBuilder.ProjectRoot(), ".git"));
        }

        public static string CurrentBranch()
        {
            var r = RunGit(null, "rev-parse", "--abbrev-ref", "HEAD");
            return r.ok ? r.stdout.Trim() : "";
        }

        public static int PendingChangeCount()
        {
            var r = RunGit(null, "status", "--porcelain");
            if (!r.ok || string.IsNullOrWhiteSpace(r.stdout)) return 0;
            int count = 0;
            foreach (var line in r.stdout.Split('\n'))
                if (!string.IsNullOrWhiteSpace(line)) count++;
            return count;
        }

        public static string RemoteUrl()
        {
            var r = RunGit(null, "remote", "get-url", "origin");
            return r.ok ? r.stdout.Trim() : "";
        }

        public static List<string> RecentCommits(int n)
        {
            var list = new List<string>();
            var r = RunGit(null, "log", $"-{n}", "--pretty=format:%h  %ad  %s", "--date=short");
            if (r.ok)
                foreach (var line in r.stdout.Split('\n'))
                    if (!string.IsNullOrWhiteSpace(line)) list.Add(line.Trim());
            return list;
        }

        // ----- init / commit -----

        public static Result InitRepo(string branch)
        {
            return InitRepo(branch, false);
        }

        /// <param name="forPush">The first commit is pushed right away, so the private memory check asks about a push.</param>
        private static Result InitRepo(string branch, bool forPush)
        {
            string root = ConfigBuilder.ProjectRoot();
            var init = RunGit(root, "init", "-b", string.IsNullOrEmpty(branch) ? "main" : branch);
            if (!init.ok)
            {
                // Older git without -b: init then rename the branch.
                init = RunGit(root, "init");
                if (!init.ok) return init;
                RunGit(root, "symbolic-ref", "HEAD", $"refs/heads/{(string.IsNullOrEmpty(branch) ? "main" : branch)}");
            }

            EnsureGitignore(root);
            RunGit(root, "add", "-A");
            string stopped = CheckStaged(root, forPush);
            if (stopped != null) return Cancelled(stopped);
            var commit = RunGit(root, "commit", "-m", "Initial commit (Agen-Link)");
            if (!commit.ok && !LooksLikeNothingToCommit(commit)) return commit;
            return new Result { ok = true, stdout = "Initialized git repository with a Unity .gitignore." };
        }

        public static Result AutoCommit(string message)
        {
            if (!IsGitRepo()) return new Result { ok = false, stderr = "Not a git repository yet (use the GitHub tab to set it up)." };
            string root = ConfigBuilder.ProjectRoot();
            RunGit(root, "add", "-A");
            string stopped = CheckStaged(root, false);
            if (stopped != null) return Cancelled(stopped);
            string msg = string.IsNullOrWhiteSpace(message) ? "Agen-Link change" : Trim(message, 200);
            var commit = RunGit(root, "commit", "-m", msg);
            if (!commit.ok && LooksLikeNothingToCommit(commit))
                return new Result { ok = true, stdout = "No changes to commit." };
            return commit;
        }

        public static Result SetIdentity(string name, string email)
        {
            string root = ConfigBuilder.ProjectRoot();
            if (!string.IsNullOrWhiteSpace(name)) RunGit(root, "config", "user.name", name);
            if (!string.IsNullOrWhiteSpace(email)) RunGit(root, "config", "user.email", email);
            return new Result { ok = true, stdout = "Identity set for this repository." };
        }

        // ----- network (background) -----

        public static void PushAsync(string owner, string repo, string branch, Action<Result> done)
        {
            RunBg(() =>
            {
                string name = string.IsNullOrEmpty(branch) ? "main" : branch;
                return Push(ConfigBuilder.ProjectRoot(), GitHubUrl(owner, repo), name);
            }, done);
        }

        /// <summary>Checks what would go out, points origin at <paramref name="url"/> and pushes the branch there.</summary>
        internal static Result Push(string root, string url, string branch)
        {
            // Looked at first, while origin still has the address of the last push. A stopped push changes nothing.
            string stopped = CheckOutgoing(root, "refs/heads/" + branch, !OriginIs(root, url));
            if (stopped != null) return Cancelled(stopped);
            var pointed = EnsureRemote(root, url);
            return pointed.ok ? RunGit(root, "push", "-u", "origin", branch) : pointed;
        }

        /// <summary>Create a repo with a description and optional immediate push.</summary>
        public static void CreateRepoAsync(string owner, string repo, bool isPrivate, string description, bool push, Action<Result> done)
        {
            RunBg(() =>
            {
                string root = ConfigBuilder.ProjectRoot();
                if (!IsGitRepo())
                {
                    // The first commit is checked against the private memory in there; with "push" it asks about a push.
                    var init = InitRepo("main", push);
                    if (init.cancelled) return Cancelled(init.stderr + " No repository was created.");
                }
                else if (push)
                {
                    string stopped = CheckOutgoing(root, "HEAD", true);   // a new repository has nothing yet
                    if (stopped != null) return Cancelled(stopped + " No repository was created.");
                }
                string target = string.IsNullOrWhiteSpace(owner) ? repo : $"{owner}/{repo}";
                var args = new List<string>
                { "repo", "create", target, "--source", ".", "--remote", "origin", isPrivate ? "--private" : "--public" };
                if (!string.IsNullOrWhiteSpace(description)) { args.Add("--description"); args.Add(description); }
                if (push) args.Add("--push");
                return RunGh(root, args.ToArray());
            }, done);
        }

        public enum LinkOutcome { LinkedClean, LinkedRemoteAhead, LinkedLocalAhead, LinkedDiverged, Failed }

        public struct LinkResult { public LinkOutcome outcome; public string message; }

        /// <summary>Point origin at github.com/&lt;nameWithOwner&gt;, fetch, and classify the history relationship.</summary>
        public static void LinkExistingAsync(string nameWithOwner, string branch, Action<LinkResult> done)
        {
            RunBg(() =>
            {
                string root = ConfigBuilder.ProjectRoot();
                // The user may stop the first commit (the private memory check asked). Linking uploads nothing, so it
                // goes on, and the message says that the commit was not made.
                string stopped = null;
                if (!IsGitRepo())
                {
                    var init = InitRepo(branch);
                    if (init.cancelled) stopped = init.stderr;
                }
                int slash = nameWithOwner.IndexOf('/');
                string owner = slash > 0 ? nameWithOwner.Substring(0, slash) : "";
                string repo = slash > 0 ? nameWithOwner.Substring(slash + 1) : nameWithOwner;
                LinkOutcome o = Link(root, GitHubUrl(owner, repo), string.IsNullOrEmpty(branch) ? CurrentBranch() : branch);
                return new Result { ok = true, stdout = o.ToString(), stderr = stopped };
            }, r =>
            {
                LinkOutcome oc; Enum.TryParse(r.stdout, out oc);
                done(new LinkResult { outcome = oc, message = LinkMessage(oc, r.ok ? r.stderr : null) });
            });
        }

        /// <summary>Points origin at <paramref name="url"/>, fetches it and says how its history relates to the one here.</summary>
        internal static LinkOutcome Link(string root, string url, string branch)
        {
            if (!EnsureRemote(root, url).ok) return LinkOutcome.Failed;
            RunGit(root, "fetch", "origin");

            bool localHas = RunGit(root, "rev-parse", "--verify", "HEAD").ok;
            bool remoteHas = RunGit(root, "rev-parse", "--verify", "origin/" + branch).ok;
            if (!remoteHas || !localHas) return LinkOutcome.LinkedClean;

            bool remoteIsAncestor = RunGit(root, "merge-base", "--is-ancestor", "origin/" + branch, "HEAD").ok;
            bool localIsAncestor = RunGit(root, "merge-base", "--is-ancestor", "HEAD", "origin/" + branch).ok;
            if (localIsAncestor && !remoteIsAncestor) return LinkOutcome.LinkedRemoteAhead;
            if (remoteIsAncestor && !localIsAncestor) return LinkOutcome.LinkedLocalAhead;
            return remoteIsAncestor ? LinkOutcome.LinkedClean : LinkOutcome.LinkedDiverged;
        }

        /// <param name="stopped">What to say about a first commit the user stopped, or null.</param>
        internal static string LinkMessage(LinkOutcome outcome, string stopped)
        {
            string msg = outcome switch
            {
                LinkOutcome.LinkedClean => "Linked. origin set; histories compatible.",
                LinkOutcome.LinkedRemoteAhead => "Linked. Remote has commits you don't — pull before pushing.",
                LinkOutcome.LinkedLocalAhead => "Linked. You have local commits to push.",
                LinkOutcome.LinkedDiverged => "Linked, but local and remote have DIVERGED. Reconcile manually (pull/rebase) before pushing — no auto-merge performed.",
                _ => "Link failed.",
            };
            return string.IsNullOrEmpty(stopped) ? msg : msg + " " + stopped;
        }

        // ----- gh accounts -----

        public static bool GhInstalled() => RunGh(null, "--version").ok;

        public static string GhActiveAccount()
        {
            var r = RunGh(null, "api", "user", "--jq", ".login");
            return r.ok ? r.stdout.Trim() : null;
        }

        public static List<string> GhAccounts()
        {
            var r = RunGh(null, "auth", "status");
            string combined = (r.stdout ?? "") + "\n" + (r.stderr ?? "");
            var accounts = new List<string>();
            foreach (Match m in Regex.Matches(combined, @"account\s+(\S+)"))
            {
                string name = m.Groups[1].Value.Trim();
                if (name.Length > 0 && !accounts.Contains(name)) accounts.Add(name);
            }
            return accounts;
        }

        public static Result GhSwitch(string user) => RunGh(null, "auth", "switch", "--hostname", "github.com", "--user", user);

        public static Result GhSetupGit() => RunGh(null, "auth", "setup-git");

        /// <summary>Repos for the active account (and orgs gh has access to), newest first.</summary>
        public static List<AgenLink.GitHub.GitHubRepo> GhListRepos(int limit = 200)
        {
            var r = RunGh(null, "repo", "list", "--limit", limit.ToString(),
                          "--json", "nameWithOwner,visibility,updatedAt");
            return r.ok ? AgenLink.GitHub.GitHubRepo.ParseList(r.stdout) : new List<AgenLink.GitHub.GitHubRepo>();
        }

        public static void GhListReposAsync(int limit, Action<List<AgenLink.GitHub.GitHubRepo>> done)
        {
            List<AgenLink.GitHub.GitHubRepo> captured = null;
            RunBg(() => { captured = GhListRepos(limit); return new Result { ok = true }; },
                  _ => done(captured ?? new List<AgenLink.GitHub.GitHubRepo>()));
        }

        public static Result GhSignOut() => RunGh(null, "auth", "logout", "--hostname", "github.com");

        /// <summary>Resolved gh path, for the browser sign-in flow's own Process.</summary>
        public static string GhExePath() => GhExe;

        /// <summary>Project root, for the sign-in flow's working directory.</summary>
        public static string ProjectRootPath() => ConfigBuilder.ProjectRoot();

        // ----- helpers -----

        private static string GitHubUrl(string owner, string repo) => $"https://github.com/{owner}/{repo}.git";

        /// <summary>
        /// True when origin already points at <paramref name="url"/>. Reads the address as it was written down, because
        /// "remote get-url" may show it changed by the user's own git settings (url.insteadOf).
        /// </summary>
        private static bool OriginIs(string root, string url)
        {
            var written = RunGit(root, "config", "--get", "remote.origin.url");
            return written.ok && SameAddress(written.stdout, url);
        }

        /// <summary>
        /// The same address, whatever its capitals and with or without ".git". Anything else counts as another
        /// repository: that only costs one check of the whole branch.
        /// </summary>
        internal static bool SameAddress(string a, string b)
        {
            string left = PlainAddress(a);
            return left.Length > 0 && string.Equals(left, PlainAddress(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string PlainAddress(string url)
        {
            string plain = (url ?? "").Trim().TrimEnd('/');
            return plain.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? plain.Substring(0, plain.Length - 4) : plain;
        }

        /// <summary>
        /// Points origin at <paramref name="url"/>. When that is another repository than before, git still remembers the
        /// branches of the old one under refs/remotes/origin. They are forgotten first, so that nobody takes a commit
        /// the old repository has for one the new repository has: see <see cref="CheckOutgoing"/>.
        /// </summary>
        private static Result EnsureRemote(string root, string url)
        {
            if (!OriginIs(root, url) && !ForgetOriginBranches(root))
                return new Result { ok = false, code = -1, stderr = "Git could not forget the branches of the repository this project was linked to before. Close other git programs and try again." };
            return RunGit(root, "remote", "get-url", "origin").ok
                ? RunGit(root, "remote", "set-url", "origin", url)
                : RunGit(root, "remote", "add", "origin", url);
        }

        /// <summary>Only what git remembers of origin's branches; no branch of the user and no commit is touched.</summary>
        private static bool ForgetOriginBranches(string root)
        {
            // --no-deref: origin/HEAD only names another branch, and it is the name that has to go.
            foreach (string line in OriginBranches(root).stdout.Split('\n'))
                if (line.Trim().Length > 0) RunGit(root, "update-ref", "--no-deref", "-d", line.Trim());
            var left = OriginBranches(root);
            return left.ok && left.stdout.Trim().Length == 0;
        }

        private static Result OriginBranches(string root)
        {
            var r = RunGit(root, "for-each-ref", "--format=%(refname)", "refs/remotes/origin/");
            r.stdout = r.stdout ?? "";
            return r;
        }

        private static void EnsureGitignore(string root)
        {
            string gi = Path.Combine(root, ".gitignore");
            if (!File.Exists(gi))
            {
                string tpl = GetTemplatePath();
                if (tpl != null && File.Exists(tpl)) File.Copy(tpl, gi);
                else File.WriteAllText(gi,
                    "[Ll]ibrary/\n[Tt]emp/\n[Oo]bj/\n[Bb]uild/\n[Bb]uilds/\n[Ll]ogs/\n[Uu]ser[Ss]ettings/\n" +
                    "*.csproj\n*.sln\n.vs/\n.idea/\n.vscode/\nAgenLink~/\n", new UTF8Encoding(false));
            }
            else
            {
                string text = File.ReadAllText(gi);
                if (!text.Contains("AgenLink~"))
                    File.AppendAllText(gi, "\n# Agen-Link local history\nAgenLink~/\n");
            }
        }

        private static string GetTemplatePath()
        {
            try
            {
                var pi = PackageInfo.FindForAssembly(typeof(BridgeSettings).Assembly);
                if (pi != null && !string.IsNullOrEmpty(pi.resolvedPath))
                {
                    string p = Path.Combine(pi.resolvedPath, AgenLink.Setup.PackageFiles.SubFolder(pi.resolvedPath), "templates", "unity.gitignore");
                    if (File.Exists(p)) return p;
                }
            }
            catch { /* not a package */ }
            return null;
        }

        private static bool LooksLikeNothingToCommit(Result r)
        {
            string s = ((r.stdout ?? "") + (r.stderr ?? "")).ToLowerInvariant();
            return s.Contains("nothing to commit") || s.Contains("nothing added to commit");
        }

        private static string Trim(string s, int max)
        {
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
