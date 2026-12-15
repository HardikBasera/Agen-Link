using System;
using System.Diagnostics;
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
        public static void StartWhenReady(CliProvider cli, string resume, Action<string> done, Func<bool> wanted = null)
        {
            HelperStore.WhenNodeKnown(() =>
            {
                if (wanted != null && !wanted()) return;
                done(Start(cli, out string error, resume) ? null : error);
            });
        }

        /// <param name="resume">The conversation to continue, or null for a new one.</param>
        public static bool Start(CliProvider cli, out string error, string resume = null)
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
            psi.EnvironmentVariables["UBCHAT_CONFIG"] = config.ToString(Newtonsoft.Json.Formatting.None);
            psi.EnvironmentVariables["UBCHAT_PARENT_PID"] = Process.GetCurrentProcess().Id.ToString();

            Process proc;
            try { proc = Process.Start(psi); }
            catch (Exception e) { error = "Node.js couldn't be started: " + e.Message; return false; }

            // One line is all it prints, so waiting on a single read can't stall on a chatty process.
            Task<string> line = proc.StandardOutput.ReadLineAsync();
            const string key = "UBCHAT_PORT=";
            if (!line.Wait(8000) || line.Result == null || !line.Result.StartsWith(key) || !int.TryParse(line.Result.Substring(key.Length), out int port))
            {
                try { proc.Kill(); } catch { /* already gone */ }
                error = "The chat helper didn't start. Restart to try again.";
                return false;
            }
            BridgeSettings.ChatHostPid = proc.Id;
            BridgeSettings.ChatHostPort = port;
            BridgeSettings.ChatHostToken = token;
            BridgeSettings.ChatHostHelpers = helpers;
            return true;
        }

        public static void Stop()
        {
            int pid = BridgeSettings.ChatHostPid;
            if (pid != 0) try { using (Process p = Process.GetProcessById(pid)) if (IsHelper(p)) p.Kill(); } catch { /* already gone */ }
            BridgeSettings.ChatHostPid = 0;
            BridgeSettings.ChatHostPort = 0;
            BridgeSettings.ChatHostToken = "";
            BridgeSettings.ChatHostHelpers = "";
        }
    }
}
