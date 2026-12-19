using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using AgenLink.Cli;

namespace AgenLink.Setup
{
    /// <summary>
    /// Once a day, in the background, finds out which installed AI programs and which Agen-Link version are out
    /// of date. Every answer is kept in EditorPrefs, so <see cref="For"/> and <see cref="AgenLinkUpdate"/> read a
    /// cache and never wait. Failures are silent: offline, or a web page instead of data, keeps the last answer.
    /// The requests are plain GETs of public files; nothing about the user or the project is sent.
    /// EditorPrefs and the program lookup run on the main thread; fetching and "--version" run off it. The attempt is
    /// remembered when a check starts, so a script recompile in the middle loses that check's answers but still
    /// counts as the day's check.
    /// </summary>
    internal static class VersionCheck
    {
        internal const string ClaudeLatestUrl = "https://downloads.claude.ai/claude-code-releases/latest";
        internal const string ClaudeStableUrl = "https://downloads.claude.ai/claude-code-releases/stable";
        internal const string CodexLatestUrl = "https://registry.npmjs.org/@openai/codex/latest";
        internal const string CodexModelsUrl =
            "https://raw.githubusercontent.com/openai/codex/main/codex-rs/models-manager/models.json";
        internal static readonly string AntigravityLatestUrl =
            "https://antigravity-cli-auto-updater-974169037036.us-central1.run.app/manifests/windows_" +
            (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64") + ".json";
        internal const string AgenLinkPackageUrl =
            "https://raw.githubusercontent.com/HardikBasera/Agen-Link/main/package.json";
        internal const string AgenLinkChangelogUrl =
            "https://raw.githubusercontent.com/HardikBasera/Agen-Link/main/CHANGELOG.md";

        private static readonly TimeSpan Interval = TimeSpan.FromHours(24);
        private const int VersionCommandMs = 10000;
        private static readonly Program[] Checked = { Program.Claude, Program.Codex, Program.Antigravity };

        // A version on its own, as the makers' files hold it. Anything else (a web page) is not an answer.
        private static readonly Regex ExactVersion = new Regex(@"^\d+\.\d+\.\d+(?:[-+][0-9A-Za-z.+-]+)?$");
        private static readonly Regex ReleasedHeading = new Regex(@"^## \[\d+\.\d+\.\d+");
        private static readonly Regex BoldStart = new Regex(@"^- \*\*(.+?)\*\*");

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10),
            MaxResponseContentBufferSize = 4 * 1024 * 1024,   // OpenAI's model list is about 0.7 MB
        };

        /// <summary>Raised on the main thread when a check or a re-read of an installed version finishes.</summary>
        public static event Action Changed;

        /// <summary>Downloads one address as text. Replaced in tests, which never touch the network.</summary>
        internal static Func<string, Task<string>> Fetch = url => Http.GetStringAsync(url);

        /// <summary>Runs "&lt;exe&gt; --version" and returns what it printed, or null. Replaced in tests.</summary>
        internal static Func<string, string> ReadVersion = RunVersionCommand;

        /// <summary>Where a program is installed, or null. Main thread. Replaced in tests.</summary>
        internal static Func<Program, string> Locate = FindWithProviders;

        /// <summary>Start of every EditorPrefs key. Tests use their own, so the user's cache is left alone.</summary>
        internal static string KeyPrefix = "AgenLink.VersionCheck.";

        /// <summary>How often <see cref="For"/> looks at a program's file to see if it changed. Tests use zero.</summary>
        internal static TimeSpan FileCheckInterval = TimeSpan.FromSeconds(5);

        /// <summary>True where nothing may run in the background: batch mode and asset import workers. Replaced in tests.</summary>
        internal static Func<bool> NoBackgroundWork = () => Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess();

        private static bool _running;
        private static readonly HashSet<Program> Rereading = new HashSet<Program>();
        private static string _agenLinkInstalled;

        /// <summary>One program's answer for <see cref="For"/>, worked out once from the stored answers.</summary>
        private sealed class Known
        {
            public string Prefix;             // the KeyPrefix it was read with
            public string Path, Stamp;        // the program's file, and its stamp when its version was read
            public string Installed;
            public Latest Latest;
            public Age Age;
            public DateTime FileCheckedUtc;   // when the file was last looked at
            public bool FileChanged;          // its version is being read again
            public string Raw;                // the stored answers it was worked out from
            public DateTime StoredCheckedUtc; // when the stored answers were last compared
        }

        private static readonly Dictionary<Program, Known> Answers = new Dictionary<Program, Known>();

        /// <summary>
        /// How far behind an AI program is. Called while drawing, so it reads a copy kept in memory: no parsing, and
        /// the program's file is looked at only every <see cref="FileCheckInterval"/>. When the file changed since its
        /// version was read, this says Unknown and reads it again in the background; <see cref="Changed"/> follows.
        /// Never blocks and never asks the network.
        /// </summary>
        public static Age For(Program p, out string installed, out Latest latest)
        {
            Known k = Remember(p);
            if (DateTime.UtcNow - k.StoredCheckedUtc >= FileCheckInterval)
            {
                k.StoredCheckedUtc = DateTime.UtcNow;
                // Another open Editor may have stored a newer answer, say after it updated the program.
                if (k.Raw != Raw(p))
                {
                    Answers.Remove(p);
                    k = Remember(p);
                }
            }
            if (!k.FileChanged && k.Path != null && DateTime.UtcNow - k.FileCheckedUtc >= FileCheckInterval)
            {
                k.FileCheckedUtc = DateTime.UtcNow;
                if (k.Stamp != Stamp(k.Path))
                {
                    k.FileChanged = true;
                    Reread(p, k.Path);
                }
            }
            if (k.FileChanged)
            {
                installed = null;
                latest = null;
                return Age.Unknown;
            }
            installed = k.Installed;
            latest = k.Latest;
            return k.Age;
        }

        /// <summary>Where the program's file was when its version was read; null when it isn't known. Main thread.</summary>
        internal static string PathOf(Program p) => Remember(p).Path;

        /// <summary>Main thread. The in-memory answer for one program, read from EditorPrefs when there is none yet.</summary>
        private static Known Remember(Program p)
        {
            if (Answers.TryGetValue(p, out Known k) && k.Prefix == KeyPrefix) return k;

            JObject have = ReadJson(Get(KeyPrefix, p + ".Installed"));
            string path = Str(have, "path"), version = Str(have, "version");
            k = new Known
            {
                Prefix = KeyPrefix,
                Path = string.IsNullOrEmpty(path) ? null : path,
                Stamp = Str(have, "stamp"),
                Installed = string.IsNullOrEmpty(version) ? null : version,
            };

            JObject cached = ReadJson(Get(KeyPrefix, p + ".Latest"));
            if (cached != null && (Str(cached, "version") != null || Str(cached, "stable") != null))
            {
                k.Latest = new Latest { Version = Str(cached, "version"), Stable = Str(cached, "stable") };
                if (p == Program.Codex)
                {
                    var models = cached["models"] as JArray;
                    k.Latest.ModelsKnown = models != null;
                    NameMissingModel(k.Latest, Versions.Parse(k.Installed), models);
                }
            }
            k.Age = Versions.Judge(p, k.Installed, k.Latest);
            k.Raw = Raw(p);
            k.StoredCheckedUtc = DateTime.UtcNow;
            Answers[p] = k;
            return k;
        }

        /// <summary>The stored answers for one program, exactly as they are in EditorPrefs, to see when they change.</summary>
        private static string Raw(Program p) => Get(KeyPrefix, p + ".Installed") + "\n" + Get(KeyPrefix, p + ".Latest");

        /// <summary>Whether a newer Agen-Link is on GitHub, from the cache, with up to three "what's new" lines.</summary>
        public static bool AgenLinkUpdate(out string version, out string[] news)
        {
            version = null;
            news = new string[0];

            JObject cached = ReadJson(Get(KeyPrefix, "AgenLink"));
            int[] remote = Versions.Parse(Str(cached, "version"));
            int[] have = Versions.Parse(InstalledAgenLink());
            if (remote == null || have == null || Versions.Compare(remote, have) <= 0) return false;

            version = Str(cached, "version");
            var lines = new List<string>();
            if (cached["news"] is JArray list)
                foreach (JToken line in list)
                    if (line.Type == JTokenType.String) lines.Add((string)line);
            news = lines.ToArray();
            return true;
        }

        /// <summary>Starts a check in the background when the last one was 24 hours ago or more. Main thread.</summary>
        public static void RunIfDue()
        {
            if (NoBackgroundWork()) return;
            StartIfDue(DateTime.UtcNow);
        }

        /// <summary>
        /// Starts a check at once, however recent the last one was: for use after an update. Never in batch mode.
        /// Does nothing while a check is already running. Main thread.
        /// </summary>
        internal static void CheckNow()
        {
            if (NoBackgroundWork()) return;
            Start(DateTime.UtcNow, true);
        }

        /// <summary>
        /// The check itself, without the batch-mode guard, so tests can run it. Main thread. The returned task
        /// ends once the answers are stored; it is already complete when no check was due.
        /// </summary>
        internal static Task StartIfDue(DateTime nowUtc) => Start(nowUtc, false);

        private static Task Start(DateTime nowUtc, bool evenIfNotDue)
        {
            if (_running || (!evenIfNotDue && !IsDue(nowUtc))) return Task.CompletedTask;

            var snapshot = new Snapshot { Prefix = KeyPrefix, AgenLinkInstalled = InstalledAgenLink() };
            snapshot.AgenLink = Get(snapshot.Prefix, "AgenLink");
            foreach (Program p in Checked)
            {
                snapshot.Programs.Add(new Entry
                {
                    Program = p,
                    Exe = Locate(p),
                    Installed = Get(snapshot.Prefix, p + ".Installed"),
                    Latest = Get(snapshot.Prefix, p + ".Latest"),
                });
            }

            // Remembered now, so a check that a script recompile stops still counts for today.
            Set(snapshot.Prefix, "LastAttempt", nowUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            _running = true;
            return Task.Run(() => Gather(snapshot))
                .ContinueWith(t => MainThreadDispatcher.RunAsync(
                    () => Finish(snapshot, t.Status == TaskStatus.RanToCompletion)), TaskScheduler.Default)
                .Unwrap();
        }

        /// <summary>One program's cache entries, carried to the background as text and brought back updated.</summary>
        private sealed class Entry
        {
            public Program Program;
            public string Exe;        // where it is installed, or null
            public string Installed;  // JSON: path, stamp, version
            public string Latest;     // JSON: version, stable, models
        }

        private sealed class Snapshot
        {
            public string Prefix;             // fixed at the start, so a late finish writes where it started
            public readonly List<Entry> Programs = new List<Entry>();
            public string AgenLinkInstalled;
            public string AgenLink;           // JSON: version, news
        }

        private static bool IsDue(DateTime nowUtc)
        {
            if (!long.TryParse(Get(KeyPrefix, "LastAttempt"), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out long ticks))
                return true;
            var last = new DateTime(ticks, DateTimeKind.Utc);
            return nowUtc - last >= Interval || last > nowUtc;   // a clock set back must not stop the checks
        }

        private static async Task Gather(Snapshot s)
        {
            var work = new List<Task>();
            foreach (Entry e in s.Programs) work.Add(CheckProgram(e));
            work.Add(CheckAgenLink(s));
            await Task.WhenAll(work).ConfigureAwait(false);
        }

        private static void Finish(Snapshot s, bool gathered)
        {
            _running = false;
            if (gathered)
            {
                foreach (Entry e in s.Programs)
                {
                    Set(s.Prefix, e.Program + ".Installed", e.Installed);
                    Set(s.Prefix, e.Program + ".Latest", e.Latest);
                }
                Set(s.Prefix, "AgenLink", s.AgenLink);
                Answers.Clear();
            }
            Changed?.Invoke();
        }

        /// <summary>Background. Reads the installed version if the file changed, then asks the maker.</summary>
        private static async Task CheckProgram(Entry e)
        {
            try
            {
                if (e.Exe == null)
                {
                    // Not installed: nothing to compare, so nothing is asked.
                    e.Installed = "";
                    return;
                }

                JObject old = ReadJson(e.Installed);
                string stamp = Stamp(e.Exe);
                string version = Str(old, "path") == e.Exe && Str(old, "stamp") == stamp
                    ? Str(old, "version") ?? ""
                    : ReadInstalled(e.Exe);
                string installed = Json(new JObject { ["path"] = e.Exe, ["stamp"] = stamp, ["version"] = version });

                JObject latest = ReadJson(e.Latest) ?? new JObject();
                switch (e.Program)
                {
                    case Program.Claude:
                        Keep(latest, "version", ExactOrNull(await Ask(ClaudeLatestUrl)));
                        Keep(latest, "stable", ExactOrNull(await Ask(ClaudeStableUrl)));
                        break;
                    case Program.Codex:
                        Keep(latest, "version", VersionField(await Ask(CodexLatestUrl)));
                        int[] have = Versions.Parse(version), newest = Versions.Parse(Str(latest, "version"));
                        if (have != null && newest != null && Versions.Compare(have, newest) < 0)
                        {
                            List<Model> models = ReadModels(await Ask(CodexModelsUrl));
                            if (models != null)
                            {
                                var list = new JArray();
                                foreach (Model m in models) list.Add(new JObject { ["name"] = m.Name, ["needs"] = m.Needs });
                                latest["models"] = list;
                            }
                        }
                        break;
                    case Program.Antigravity:
                        Keep(latest, "version", VersionField(await Ask(AntigravityLatestUrl)));
                        break;
                }

                e.Installed = installed;
                e.Latest = Json(latest);
            }
            catch
            {
                // Silent by design; the entry keeps what it had.
            }
        }

        /// <summary>Background. The version on GitHub's main branch, and its news only when it is newer.</summary>
        private static async Task CheckAgenLink(Snapshot s)
        {
            try
            {
                string remote = VersionField(await Ask(AgenLinkPackageUrl));
                if (remote == null) return;

                string[] news = new string[0];
                int[] have = Versions.Parse(s.AgenLinkInstalled);
                if (have != null && Versions.Compare(Versions.Parse(remote), have) > 0)
                    news = ReadNews(await Ask(AgenLinkChangelogUrl));
                s.AgenLink = Json(new JObject { ["version"] = remote, ["news"] = new JArray(news) });
            }
            catch
            {
                // Silent by design; the last answer stays.
            }
        }

        /// <summary>The body of an address, or null on any failure.</summary>
        private static async Task<string> Ask(string url)
        {
            try { return await Fetch(url).ConfigureAwait(false); }
            catch { return null; }
        }

        /// <summary>A plain-text version file such as Claude's: the whole body must be the version.</summary>
        private static string ExactOrNull(string body)
        {
            string text = body?.Trim();
            return text != null && ExactVersion.IsMatch(text) ? text : null;
        }

        /// <summary>The "version" field of a JSON object, or null when the body is not that.</summary>
        private static string VersionField(string body) => ExactOrNull(Str(ReadJson(body), "version"));

        /// <summary>A model in OpenAI's public list that the Codex model picker shows.</summary>
        internal sealed class Model
        {
            public string Name, Needs;
        }

        /// <summary>
        /// Listed models from OpenAI's models.json with the Codex version each needs; the display name, else the
        /// slug. Null when the text is not that file.
        /// </summary>
        internal static List<Model> ReadModels(string json)
        {
            if (!(ReadJson(json)?["models"] is JArray all)) return null;
            var models = new List<Model>();
            foreach (JToken token in all)
            {
                if (!(token is JObject m) || Str(m, "visibility") != "list") continue;
                string needs = Str(m, "minimal_client_version");
                if (needs == null || !ExactVersion.IsMatch(needs)) continue;
                string name = Str(m, "display_name");
                if (string.IsNullOrWhiteSpace(name)) name = Str(m, "slug");
                if (string.IsNullOrWhiteSpace(name)) continue;
                models.Add(new Model { Name = name, Needs = needs });
            }
            return models;
        }

        /// <summary>
        /// Fills in the newest model this Codex is missing: the one needing the highest version above the
        /// installed one, among those the newest Codex release can already use.
        /// </summary>
        private static void NameMissingModel(Latest latest, int[] have, JArray models)
        {
            if (have == null || models == null) return;
            int[] newest = Versions.Parse(latest.Version);
            int[] best = null;
            foreach (JToken token in models)
            {
                int[] needs = Versions.Parse(Str(token as JObject, "needs"));
                if (needs == null || Versions.Compare(needs, have) <= 0) continue;
                if (newest != null && Versions.Compare(needs, newest) > 0) continue;
                if (best != null && Versions.Compare(needs, best) <= 0) continue;
                best = needs;
                latest.NeededFor = Str(token as JObject, "name");
                latest.NeededVersion = Str(token as JObject, "needs");
            }
        }

        /// <summary>The bold start of each of the first three bullets in the top released section.</summary>
        private static string[] ReadNews(string changelog)
        {
            var news = new List<string>();
            if (changelog == null) return news.ToArray();
            bool inRelease = false;
            int bullets = 0;
            foreach (string raw in changelog.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("## ", StringComparison.Ordinal))
                {
                    if (inRelease) break;
                    inRelease = ReleasedHeading.IsMatch(line);   // skips "## [Unreleased]"
                    continue;
                }
                if (!inRelease || !line.StartsWith("- ", StringComparison.Ordinal)) continue;
                Match bold = BoldStart.Match(line);
                if (bold.Success) news.Add(bold.Groups[1].Value.Trim());
                if (++bullets == 3) break;
            }
            return news.ToArray();
        }

        /// <summary>Main thread. Reads one program's version again after its file changed.</summary>
        private static void Reread(Program p, string path)
        {
            if (NoBackgroundWork() || !Rereading.Add(p)) return;
            string prefix = KeyPrefix;
            Task.Run(() =>
                {
                    string stamp = Stamp(path);   // before reading, so a change during the read is noticed later
                    return Json(new JObject { ["path"] = path, ["stamp"] = stamp, ["version"] = ReadInstalled(path) });
                })
                .ContinueWith(t => MainThreadDispatcher.RunAsync(() =>
                {
                    Rereading.Remove(p);
                    if (t.Status == TaskStatus.RanToCompletion && Str(ReadJson(Get(prefix, p + ".Installed")), "path") == path)
                        Set(prefix, p + ".Installed", t.Result);
                    Answers.Clear();
                    Changed?.Invoke();
                }), TaskScheduler.Default);
        }

        /// <summary>Background. The installed version as "a.b.c", or "" when it can't be read.</summary>
        private static string ReadInstalled(string exe)
        {
            string text;
            try { text = ReadVersion(exe); }
            catch { text = null; }
            int[] v = Versions.Parse(text);
            return v == null ? "" : v[0] + "." + v[1] + "." + v[2];
        }

        /// <summary>
        /// Background. No window, no shell, no input, and a time limit of its own. The output is only parsed,
        /// never logged.
        /// </summary>
        private static string RunVersionCommand(string exe)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = exe,
                Arguments = "--version",
                WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (System.Diagnostics.Process proc = System.Diagnostics.Process.Start(psi))
            {
                if (proc == null) return null;
                proc.StandardInput.Close();   // a program that waits for input gets none
                Task<string> output = proc.StandardOutput.ReadToEndAsync();
                Task<string> errors = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(VersionCommandMs))
                {
                    try { proc.Kill(); } catch { /* it exited meanwhile */ }
                    return null;
                }
                // A child that inherited the pipes can keep them open after the program itself exits.
                if (!Task.WaitAll(new Task[] { output, errors }, 1000)) return null;
                return output.Result + "\n" + errors.Result;
            }
        }

        /// <summary>Main thread. Through the CLI providers, as the launchers find them.</summary>
        private static string FindWithProviders(Program p)
        {
            string id = p == Program.Claude ? "claude" : p == Program.Codex ? "codex" : p == Program.Antigravity ? "antigravity" : null;
            CliProvider provider = CliRegistry.Find(id);
            if (provider == null) return null;
            try { return provider.ResolveExe(); }
            catch { return null; }   // not installed
        }

        /// <summary>Main thread. The installed Agen-Link version; it can't change without a domain reload.</summary>
        private static string InstalledAgenLink()
        {
            if (_agenLinkInstalled == null)
            {
                UnityEditor.PackageManager.PackageInfo info =
                    UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(VersionCheck).Assembly);
                _agenLinkInstalled = info?.version ?? "";
            }
            return _agenLinkInstalled;
        }

        /// <summary>Changes whenever the file is replaced: its time and size, or "" when it is gone.</summary>
        private static string Stamp(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists
                    ? file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) + ":" + file.Length
                    : "";
            }
            catch { return ""; }
        }

        /// <summary>Removes every cached answer and the time of the last attempt.</summary>
        internal static void ForgetAll()
        {
            Answers.Clear();
            EditorPrefs.DeleteKey(KeyPrefix + "LastAttempt");
            EditorPrefs.DeleteKey(KeyPrefix + "AgenLink");
            foreach (Program p in Checked)
            {
                EditorPrefs.DeleteKey(KeyPrefix + p + ".Installed");
                EditorPrefs.DeleteKey(KeyPrefix + p + ".Latest");
            }
        }

        private static string Get(string prefix, string key) => EditorPrefs.GetString(prefix + key, "");

        private static void Set(string prefix, string key, string value) => EditorPrefs.SetString(prefix + key, value ?? "");

        private static void Keep(JObject o, string key, string fresh)
        {
            if (fresh != null) o[key] = fresh;
        }

        private static string Json(JObject o) => o.ToString(Formatting.None);

        private static JObject ReadJson(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            try { return JObject.Parse(text); }
            catch { return null; }
        }

        private static string Str(JObject o, string key) =>
            o != null && o.TryGetValue(key, out JToken t) && t.Type == JTokenType.String ? (string)t : null;
    }
}
