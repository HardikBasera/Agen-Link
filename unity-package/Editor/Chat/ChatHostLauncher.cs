using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using AgenLink.Cli;
using AgenLink.Setup;

namespace AgenLink.Chat
{
    /// <summary>Starts the chat helper from HelperStore's copy and remembers it across script recompiles.</summary>
    internal static class ChatHostLauncher
    {
        /// <summary>Windows reuses process numbers, so a remembered one may belong to something else by now.</summary>
        private static bool IsHelper(Process p) => !p.HasExited && p.ProcessName.Equals("node", StringComparison.OrdinalIgnoreCase);

        public static bool Alive()
        {
            int pid = BridgeSettings.ChatHostPid;
            if (pid == 0) return false;
            try { using (Process p = Process.GetProcessById(pid)) return IsHelper(p); }
            catch { return false; }
        }

        /// <summary>True when the running helper is from before an Agen-Link update.</summary>
        public static bool Outdated() => Alive() && HelperStore.Id.Length > 0 && BridgeSettings.ChatHostHelpers != HelperStore.Id;

        /// <summary>
        /// <see cref="Start"/>, once Node's version is known. Right after Unity starts that check may still be running, and
        /// starting at once would fail for no real reason. <paramref name="done"/> gets null on success, or the reason.
        /// When <paramref name="wanted"/> says no by then, nothing is started and <paramref name="done"/> isn't called.
        /// </summary>
        public static void StartWhenReady(CliProvider cli, string resume, Action<string> done, Func<bool> wanted = null, JArray restore = null)
        {
            HelperStore.WhenNodeKnown(() =>
            {
                if (wanted != null && !wanted()) return;
                done(Start(cli, out string error, resume, restore) ? null : error);
            });
        }

        /// <summary>Where the items for a new helper are handed over. Inside the user's own profile, so only they can read them.</summary>
        internal static Func<string> RestoreRoot = () => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgenLink", "chat");

        /// <param name="resume">The conversation to continue, or null for a new one.</param>
        /// <param name="restore">The items the chat shows, for a helper that takes over after an update; or null.</param>
        public static bool Start(CliProvider cli, out string error, string resume = null, JArray restore = null)
        {
            error = null;
            string entry = HelperStore.ChatHost;
            string node = entry == null ? null : HelperStore.Node;
            if (node == null) { error = HelperStore.Problem; return false; }
            string helpers = HelperStore.Id;
            string root = ConfigBuilder.ProjectRoot();
            try { ConfigBuilder.EnsureProjectMemoryFiles(); } catch { /* not essential */ }

            JObject config;
            try
            {
                string exe = cli.ResolveExe(); // first: it explains what to install
                config = cli.BuildChatConfig();
                config["cli"] = cli.Id;
                config["name"] = cli.ChatName;
                config["exe"] = exe;
                config["cwd"] = root;
                config["model"] = BridgeSettings.ChatModel;
                config["effort"] = BridgeSettings.ChatEffort;
                config["mode"] = BridgeSettings.ChatMode;
                if (!string.IsNullOrEmpty(resume)) config["resume"] = resume;
            }
            catch (Exception e) { error = e.Message; return false; }

            string token = Guid.NewGuid().ToString("N");
            var psi = new ProcessStartInfo
            {
                FileName = node,
                Arguments = "\"" + entry + "\"",
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            psi.EnvironmentVariables["PATH"] = ProgramFinder.FreshPath();   // sees AI programs installed after Unity started
            psi.EnvironmentVariables["UBCHAT_TOKEN"] = token;
            psi.EnvironmentVariables["UBCHAT_PARENT_PID"] = Process.GetCurrentProcess().Id.ToString();

            DeleteOldRestores();
            string restoreFile = restore == null ? null : WriteRestore(restore);
            if (restoreFile != null) config["restore"] = restoreFile;
            psi.EnvironmentVariables["UBCHAT_CONFIG"] = config.ToString(Newtonsoft.Json.Formatting.None);

            Process proc;
            try { proc = Process.Start(psi); }
            catch (Exception e) { DeleteRestore(restoreFile); error = "Node.js couldn't be started: " + e.Message; return false; }

            // One line is all it prints, so waiting on a single read can't stall on a chatty process.
            Task<string> line = proc.StandardOutput.ReadLineAsync();
            const string key = "UBCHAT_PORT=";
            if (!line.Wait(8000) || line.Result == null || !line.Result.StartsWith(key) || !int.TryParse(line.Result.Substring(key.Length), out int port))
            {
                try { proc.Kill(); } catch { /* already gone */ }
                DeleteRestore(restoreFile);
                error = "The chat helper didn't start. Restart to try again.";
                return false;
            }
            BridgeSettings.ChatHostPid = proc.Id;
            BridgeSettings.ChatHostStarted = StartedAt(proc);
            BridgeSettings.ChatHostPort = port;
            BridgeSettings.ChatHostToken = token;
            BridgeSettings.ChatHostHelpers = helpers;
            return true;
        }

        /// <summary>
        /// Writes the items to a file in a new folder, which the helper reads once and deletes. When the file can't be
        /// written its name is still given: the helper then carries on without the old items and says so.
        /// </summary>
        private static string WriteRestore(JArray items)
        {
            string file = Path.Combine(RestoreRoot(), Guid.NewGuid().ToString("N"), "items.json");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, items.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
            }
            catch { /* the helper says the earlier messages couldn't be shown */ }
            return file;
        }

        /// <summary>When a program started (UTC ticks), or 0 when it can't be asked.</summary>
        internal static long StartedAt(Process p) { try { return p.StartTime.ToUniversalTime().Ticks; } catch { return 0; } }

        /// <summary>Whether the program with the remembered number is still the one that was started. 0: not known, from before an update.</summary>
        internal static bool SameProgram(Process p, long started) { long now = StartedAt(p); return started == 0 || (now != 0 && Math.Abs(now - started) < TimeSpan.TicksPerSecond); }

        /// <summary>
        /// The helper deletes the file that it has read. One that stayed, because another program had it open too, goes at the next start and
        /// together with the record. A file of the last minute may still be on its way to a helper.
        /// </summary>
        internal static void DeleteOldRestores()
        {
            try
            {
                foreach (string folder in Directory.GetDirectories(RestoreRoot()))
                    if (DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > TimeSpan.FromMinutes(1)) DeleteRestore(Path.Combine(folder, "items.json"));
            }
            catch { /* there was none yet */ }
        }

        /// <summary>A helper that never started can't delete its file, so Unity does.</summary>
        private static void DeleteRestore(string file)
        {
            if (file == null) return;
            try { Directory.Delete(Path.GetDirectoryName(file), true); } catch { /* already gone */ }
        }

        /// <summary>
        /// Ends the helper with everything it started: the AI and a command that the AI is still running, which would otherwise go on
        /// changing files after a switch. At most 3 seconds.
        /// </summary>
        public static void Stop()
        {
            int pid = BridgeSettings.ChatHostPid;
            long started = BridgeSettings.ChatHostStarted;
            if (pid != 0) try { using (Process p = Process.GetProcessById(pid)) if (IsHelper(p) && SameProgram(p, started)) ProcessTree.End(p); } catch { /* already gone */ }
            BridgeSettings.ChatHostPid = 0;
            BridgeSettings.ChatHostStarted = 0;
            BridgeSettings.ChatHostPort = 0;
            BridgeSettings.ChatHostToken = "";
            BridgeSettings.ChatHostHelpers = "";
        }
    }
}
