using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace AgenLink.Setup
{
    /// <summary>
    /// Where Node and Agen-Link's helpers are. The helpers ship in the package's Helpers~ folder and run from one copy per
    /// PC in %LOCALAPPDATA%\AgenLink\helpers\&lt;id&gt;, so they never keep the package folder locked and Unity can update
    /// the package while they run. A version folder is never changed once it is in place.
    /// </summary>
    internal static class HelperStore
    {
        // Replaceable in tests, so no test touches this PC's real folders or programs.
        internal static Func<string> Source = PackageHelpers;
        internal static Func<string> Root = () => Path.Combine(LocalAppData(), "AgenLink", "helpers");
        internal static Func<string> NodeRoot = () => Path.Combine(LocalAppData(), "AgenLink", "node");
        internal static Func<List<string>> FindNodes = FindInstalledNodes;
        internal static Func<string, string> ReadVersion = exe => VersionCheck.ReadVersion(exe);
        /// <summary>Called just before the finished copy is moved into place. Tests use it to play a second Editor.</summary>
        internal static Action<string> BeforeMove;
        /// <summary>The longest the main thread waits for Node's version.</summary>
        internal static int NodeWaitMs = 500;
        /// <summary>How long a version check that timed out or failed counts, before Node is asked again.</summary>
        internal static int AskAgainAfterMs = 30000;

        private const int MinimumNode = 20;
        private const int RetryAfterFailureSeconds = 10;
        private const string MissingHelpers = "Agen-Link's helper files are missing. Remove Agen-Link in Package Manager and add it again.";

        private static string _folder, _id, _helperProblem, _nodeProblem;
        private static DateTime _failedAt = DateTime.MinValue;
        private static readonly Dictionary<string, Task<int>> NodeChecks = new Dictionary<string, Task<int>>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> UnknownSince = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public static string McpServer => HelperFile("mcp-server", "index.cjs");
        public static string TerminalHost => HelperFile("pty-host", "index.js");
        public static string ChatHost => HelperFile("pty-host", "chat.js");

        /// <summary>Hash of the shipped helper files, 16 hex characters. Changes with every Agen-Link update that changes them.</summary>
        public static string Id
        {
            get
            {
                if (_id == null)
                {
                    string source = Source();
                    try { _id = source != null && Directory.Exists(source) ? HashFiles(source, ListFiles(source)) : ""; }
                    catch { _id = ""; }
                }
                return _id;
            }
        }

        /// <summary>Full path to node.exe 20 or newer, or null. Waits at most <see cref="NodeWaitMs"/> for a version check.</summary>
        public static string Node
        {
            get
            {
                bool stillChecking = false;
                string node = PrivateNode() ?? FoundNode(NodeWaitMs, out stillChecking);
                if (node != null) _nodeProblem = null;
                else
                    _nodeProblem = stillChecking
                        ? "Agen-Link is still checking Node.js. Try again in a moment."
                        : "Node.js 20 or newer isn't installed yet. Open Window ▸ Agen-Link Setup to install it.";
                return node;
            }
        }

        /// <summary>Why the last property that returned null did so, in plain English. Null when nothing is wrong.</summary>
        public static string Problem => _helperProblem ?? _nodeProblem;

        /// <summary>Starts Node's version checks in the background, so starting a helper later doesn't wait for them.</summary>
        public static void CheckNodeSoon()
        {
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;
            if (PrivateNode() == null) FoundNode(0, out _);
        }

        /// <summary>True while Node's version is still being asked in the background. Never waits.</summary>
        public static bool CheckingNode
        {
            get
            {
                if (PrivateNode() != null) return false;
                FoundNode(0, out bool stillChecking);
                return stillChecking;
            }
        }

        /// <summary>
        /// Runs <paramref name="then"/> on the main thread as soon as Node's version is known: straight away in the usual
        /// case, a moment later right after Unity starts, when the check may still be running. Never blocks.
        /// </summary>
        public static void WhenNodeKnown(Action then)
        {
            if (!CheckingNode) { then(); return; }
            WaitingForNode.Add(then);
            if (WaitingForNode.Count == 1) EditorApplication.update += PollNode;
        }

        // Callers waiting for Node's version. Lost on a script recompile, which also rebuilds every caller.
        private static readonly List<Action> WaitingForNode = new List<Action>();
        private static double _nextPoll;

        /// <summary>Each version check has its own time limit, so this always ends.</summary>
        private static void PollNode()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < _nextPoll) return;
            _nextPoll = now + 0.25;
            if (CheckingNode) return;
            EditorApplication.update -= PollNode;
            Action[] ready = WaitingForNode.ToArray();
            WaitingForNode.Clear();
            foreach (Action then in ready)
            {
                try { then(); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        /// <summary>Forgets every cached answer. For tests.</summary>
        internal static void Forget()
        {
            _folder = _id = _helperProblem = _nodeProblem = null;
            _failedAt = DateTime.MinValue;
            lock (NodeChecks) { NodeChecks.Clear(); UnknownSince.Clear(); }
            EditorApplication.update -= PollNode;
            WaitingForNode.Clear();
            // Answers kept in SessionState are filed under a generation, so a new one hides them all.
            SessionState.SetString(GenerationKey, Guid.NewGuid().ToString("N"));
        }

        private const string GenerationKey = "AgenLink.HelperStore.Generation";

        /// <summary>
        /// Copies <paramref name="source"/> into &lt;root&gt;\&lt;id&gt; unless a complete copy is already there, and returns
        /// that folder. The copy is made in a temporary folder and then renamed, so no one ever sees half a copy. A damaged
        /// folder is left alone and &lt;id&gt;-2 (and so on) is used instead. If another Editor finishes first, its copy is used.
        /// </summary>
        internal static string Install(string source, string root)
        {
            source = Path.GetFullPath(source).TrimEnd('\\', '/');
            List<KeyValuePair<string, long>> files = ListFiles(source);
            string id = HashFiles(source, files);
            Directory.CreateDirectory(root);
            string pid = System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture);
            RemoveAbandonedCopies(root);

            for (int n = 1; n <= 100; n++)
            {
                string target = Path.Combine(root, n == 1 ? id : id + "-" + n);
                if (Directory.Exists(target))
                {
                    if (IsComplete(target, files)) return target;
                    continue;   // damaged: never repaired in place, a helper may be running from it
                }

                string temp = target + ".tmp-" + pid;
                try
                {
                    // Only this process uses this name; one left over is from an earlier process with the same number.
                    if (Directory.Exists(temp)) DeleteFolder(temp);
                    Copy(source, temp, files);
                    BeforeMove?.Invoke(target);
                    try
                    {
                        Directory.Move(temp, target);
                        return target;
                    }
                    catch (IOException) when (Directory.Exists(target))
                    {
                        if (IsComplete(target, files)) return target;   // another Editor finished first
                    }
                }
                finally
                {
                    if (Directory.Exists(temp)) { try { DeleteFolder(temp); } catch { /* removed next time */ } }
                }
            }
            throw new IOException("Too many damaged copies in " + root + ".");
        }

        /// <summary>
        /// Removes &lt;id&gt;.tmp-&lt;pid&gt; folders whose process has ended, such as an Editor that crashed while copying.
        /// One whose process still runs may still be being copied, so it is left alone.
        /// </summary>
        private static void RemoveAbandonedCopies(string root)
        {
            string[] temps;
            try { temps = Directory.GetDirectories(root, "*.tmp-*"); }
            catch { return; }
            foreach (string temp in temps)
            {
                string name = Path.GetFileName(temp);
                if (!int.TryParse(name.Substring(name.LastIndexOf(".tmp-", StringComparison.Ordinal) + 5), NumberStyles.None, CultureInfo.InvariantCulture, out int owner)) continue;
                if (ProcessRuns(owner)) continue;
                try { DeleteFolder(temp); } catch { /* tried again next time */ }
            }
        }

        private static bool ProcessRuns(int pid)
        {
            try { using (System.Diagnostics.Process.GetProcessById(pid)) return true; }
            catch { return false; }
        }

        /// <summary>Directory.Delete refuses read-only files, so those are made writable first.</summary>
        private static void DeleteFolder(string folder)
        {
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }

        private static string HelperFile(string folder, string file)
        {
            string installed = InstalledFolder();
            if (installed == null) return null;
            string path = Path.Combine(installed, folder, file);
            if (!File.Exists(path))
            {
                // Something removed a file from the copy, such as a cleaner. A new copy goes beside it (-2 and so on).
                _folder = null;
                installed = InstalledFolder();   // waits after a failure, so a repaint doesn't copy again and again
                if (installed == null) return null;
                path = Path.Combine(installed, folder, file);
                if (!File.Exists(path)) { _helperProblem = MissingHelpers; _failedAt = DateTime.UtcNow; return null; }
            }
            _helperProblem = null;
            return path;
        }

        /// <summary>The installed copy for this session, made on first need.</summary>
        private static string InstalledFolder()
        {
            if (_folder != null && Directory.Exists(_folder)) return _folder;
            _folder = null;
            if ((DateTime.UtcNow - _failedAt).TotalSeconds < RetryAfterFailureSeconds) return null;   // not on every repaint

            string source = Source();
            if (source == null || !Directory.Exists(source))
            {
                _helperProblem = MissingHelpers;
                _failedAt = DateTime.UtcNow;
                return null;
            }
            string root = Root();
            try
            {
                _folder = Install(source, root);
                _helperProblem = null;
            }
            catch (Exception e)
            {
                _helperProblem = "Agen-Link couldn't copy its helper files to " + root + ". " + OneLine(e.Message);
                _failedAt = DateTime.UtcNow;
            }
            return _folder;
        }

        /// <summary>Every file under <paramref name="folder"/> as (path with / separators, size), in a fixed order.</summary>
        private static List<KeyValuePair<string, long>> ListFiles(string folder)
        {
            folder = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var files = new List<KeyValuePair<string, long>>();
            foreach (string path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                files.Add(new KeyValuePair<string, long>(path.Substring(folder.Length + 1).Replace('\\', '/'), new FileInfo(path).Length));
            files.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return files;
        }

        private static string HashFiles(string folder, List<KeyValuePair<string, long>> files)
        {
            using (SHA256 sha = SHA256.Create())
            {
                foreach (KeyValuePair<string, long> file in files)
                {
                    byte[] name = Encoding.UTF8.GetBytes(file.Key + "\0");
                    sha.TransformBlock(name, 0, name.Length, null, 0);
                    byte[] content = File.ReadAllBytes(Path.Combine(folder, file.Key));
                    sha.TransformBlock(content, 0, content.Length, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                var hex = new StringBuilder(16);
                for (int i = 0; i < 8; i++) hex.Append(sha.Hash[i].ToString("x2"));
                return hex.ToString();
            }
        }

        /// <summary>Complete means every expected file is there at its expected size.</summary>
        private static bool IsComplete(string folder, List<KeyValuePair<string, long>> files)
        {
            foreach (KeyValuePair<string, long> file in files)
            {
                var info = new FileInfo(Path.Combine(folder, file.Key));
                if (!info.Exists || info.Length != file.Value) return false;
            }
            return true;
        }

        private static void Copy(string source, string target, List<KeyValuePair<string, long>> files)
        {
            foreach (KeyValuePair<string, long> file in files)
            {
                string to = Path.Combine(target, file.Key);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(Path.Combine(source, file.Key), to);
            }
        }

        /// <summary>Agen-Link's own Node, %LOCALAPPDATA%\AgenLink\node\&lt;version&gt;\node.exe, newest first.</summary>
        private static string PrivateNode()
        {
            string root = NodeRoot();
            var found = new List<KeyValuePair<int[], string>>();
            try
            {
                if (!Directory.Exists(root)) return null;
                foreach (string folder in Directory.GetDirectories(root))
                {
                    int[] version = Versions.Parse(Path.GetFileName(folder));
                    string exe = Path.Combine(folder, "node.exe");
                    if (version != null && version[0] >= MinimumNode && File.Exists(exe)) found.Add(new KeyValuePair<int[], string>(version, exe));
                }
            }
            catch { return null; }   // an unreadable folder counts as no private Node
            found.Sort((a, b) => Versions.Compare(b.Key, a.Key));
            return found.Count > 0 ? found[0].Value : null;
        }

        /// <summary>
        /// The first installed Node that is 20 or newer, so an old one in Program Files can't hide a newer one on PATH. Each
        /// version is asked once in the background and remembered by path and file time.
        /// </summary>
        private static string FoundNode(int waitMs, out bool stillChecking)
        {
            stillChecking = false;
            List<string> candidates;
            try { candidates = FindNodes() ?? new List<string>(); }
            catch { candidates = new List<string>(); }

            var checks = new List<KeyValuePair<string, Task<int>>>();
            foreach (string exe in candidates) checks.Add(new KeyValuePair<string, Task<int>>(exe, Check(exe)));

            DateTime deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
            foreach (KeyValuePair<string, Task<int>> check in checks)
            {
                int left = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                if (!check.Value.IsCompleted && !check.Value.Wait(left)) { stillChecking = true; return null; }
                if (check.Value.Result >= MinimumNode) return check.Key;
            }
            return null;
        }

        /// <summary>
        /// Main thread. Node's major version, 0 when its answer isn't a version; remembered for the whole Editor session.
        /// -1 when there was no answer (a time-out or an error): that is asked again after <see cref="AskAgainAfterMs"/>.
        /// </summary>
        private static Task<int> Check(string exe)
        {
            string stamp = Stamp(exe), key = "AgenLink.HelperStore.Node." + SessionState.GetString(GenerationKey, "") + "." + exe;
            string saved = SessionState.GetString(key, "");
            int bar = saved.LastIndexOf('|');
            if (bar > 0 && saved.Substring(0, bar) == stamp && int.TryParse(saved.Substring(bar + 1), out int known))
                return Task.FromResult(known);

            lock (NodeChecks)
            {
                string id = exe + "|" + stamp;
                if (NodeChecks.TryGetValue(id, out Task<int> running))
                {
                    if (running.Status != TaskStatus.RanToCompletion) return running;
                    if (running.Result >= 0) { SessionState.SetString(key, stamp + "|" + running.Result); return running; }
                    if (!UnknownSince.TryGetValue(id, out DateTime since)) UnknownSince[id] = since = DateTime.UtcNow;
                    if ((DateTime.UtcNow - since).TotalMilliseconds < AskAgainAfterMs) return running;
                    UnknownSince.Remove(id);
                }
                Func<string, string> read = ReadVersion;
                Task<int> task = Task.Run(() =>
                {
                    string text;
                    try { text = read(exe); }
                    catch { return -1; }
                    if (text == null) return -1;   // timed out
                    int[] version = Versions.Parse(text);
                    return version == null ? 0 : version[0];
                });
                NodeChecks[id] = task;
                return task;
            }
        }

        private static string Stamp(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists ? file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + file.Length : "";
            }
            catch { return ""; }
        }

        private static List<string> FindInstalledNodes()
        {
            return ProgramFinder.FindAll("node.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs"),
                Path.Combine(LocalAppData(), "Microsoft", "WinGet", "Links"));
        }

        private static string PackageHelpers()
        {
            try
            {
                UnityEditor.PackageManager.PackageInfo info =
                    UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(HelperStore).Assembly);
                return info == null || string.IsNullOrEmpty(info.resolvedPath) ? null : Path.Combine(info.resolvedPath, PackageFiles.SubFolder(info.resolvedPath), "Helpers~");
            }
            catch { return null; }   // not installed as a package
        }

        private static string LocalAppData() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        /// <summary>Unity's log stops at a NUL, and Windows pads some error texts with them.</summary>
        private static string OneLine(string text)
        {
            var sb = new StringBuilder();
            foreach (char c in text ?? "") sb.Append(char.IsControl(c) ? ' ' : c);
            return sb.ToString().Trim();
        }
    }
}
