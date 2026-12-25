using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using AgenLink.Handover;
using AgenLink.Setup;

namespace AgenLink.Terminal
{
    /// <summary>Launches the detached terminal helper from HelperStore's copy, and tracks it across domain reloads.</summary>
    internal static class PtyHostLauncher
    {
        internal static Func<int> WindowsBuild = () => Environment.OSVersion.Version.Build;
        /// <summary>How long the helper has to report its port, in total.</summary>
        internal static int StartLimitMs = 8000;
        /// <summary>ConPTY, which the terminal is built on, arrived in Windows 10 version 1903.</summary>
        private const int MinimumWindowsBuild = 18309;

        public static bool HostAlive()
        {
            int pid = BridgeSettings.TerminalHostPid;
            if (pid == 0) return false;
            try { var p = Process.GetProcessById(pid); return !p.HasExited; }
            catch { return false; }
        }

        /// <summary>
        /// <see cref="Start"/>, once Node's version is known. Right after Unity starts that check may still be running, and
        /// starting at once would fail for no real reason. <paramref name="done"/> gets null on success, or the reason.
        /// </summary>
        public static void StartWhenReady(int cols, int rows, Action<string> done, bool withoutHandover = false)
        {
            HelperStore.WhenNodeKnown(() => done(Start(cols, rows, out string error, withoutHandover) ? null : error));
        }

        /// <summary>Start a new host. On success, port/token are stored in BridgeSettings (SessionState).</summary>
        /// <param name="withoutHandover">"Restart without it": the AI is not told what the user did with other AIs.</param>
        public static bool Start(int cols, int rows, out string error, bool withoutHandover = false)
        {
            error = null;
            if (WindowsBuild() < MinimumWindowsBuild) { error = "The terminal needs Windows 10 version 1903 or newer."; return false; }
            string entry = HelperStore.TerminalHost;
            string node = entry == null ? null : HelperStore.Node;
            if (node == null) { error = HelperStore.Problem; return false; }
            string helpers = HelperStore.Id;

            // Shared project memory files for whichever CLI runs (AGENTS.md + CLAUDE.md/GEMINI.md + .gitignore).
            try { ConfigBuilder.EnsureProjectMemoryFiles(); } catch { /* non-fatal: launch anyway */ }

            // Pick the CLI and let it wire its own Unity bridge: Claude passes a --mcp-config temp
            // file, Antigravity writes ~/.gemini/config/mcp_config.json, Codex injects -c overrides.
            string cmd;
            var args = new System.Collections.Generic.List<string>();
            AgenLink.Cli.CliProvider cli = AgenLink.Cli.CliRegistry.Current;
            try
            {
                cmd = cli.ResolveExe();
                args.AddRange(cli.BuildArgs(Work.Terminal, TerminalHandover.Begin(cli.Id, withoutHandover)));
            }
            catch (Exception e) { error = e.Message; return false; }

            string token = Guid.NewGuid().ToString("N");

            var psi = new ProcessStartInfo
            {
                FileName = node,
                Arguments = "-e \"" + Quiet + "\" \"" + entry + "\"",
                WorkingDirectory = ConfigBuilder.ProjectRoot(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            psi.EnvironmentVariables["PATH"] = ProgramFinder.FreshPath();   // sees AI programs installed after Unity started
            psi.EnvironmentVariables["UBPTY_TOKEN"] = token;
            psi.EnvironmentVariables["UBPTY_CMD"] = cmd;
            psi.EnvironmentVariables["UBPTY_ARGS"] = SerializeArgs(args);
            psi.EnvironmentVariables["UBPTY_CWD"] = ConfigBuilder.ProjectRoot();
            psi.EnvironmentVariables["UBPTY_PARENT_PID"] = Process.GetCurrentProcess().Id.ToString();
            psi.EnvironmentVariables["UBPTY_COLS"] = cols.ToString();
            psi.EnvironmentVariables["UBPTY_ROWS"] = rows.ToString();
            // The helper keeps the time of this file current while the file is there, so Unity knows later until when this terminal ran.
            psi.EnvironmentVariables["AGEN_LINK_LIVE"] = HandoverHost.LiveFile(HandoverHost.Current(Work.Terminal));

            Process proc;
            try { proc = Process.Start(psi); }
            catch (Exception e) { error = "Node.js couldn't be started: " + e.Message; return false; }

            int port = WaitForPort(proc, out string why);
            if (port == 0)
            {
                error = "The terminal helper didn't start. " + why.Replace(token, "…");
                return false;
            }

            BridgeSettings.TerminalHostPid = proc.Id;
            BridgeSettings.TerminalHostPort = port;
            BridgeSettings.TerminalHostToken = token;
            BridgeSettings.TerminalHostHelpers = helpers;
            // Session log feeds the History tab (some CLIs keep their content in their own store,
            // but the session itself is always recorded).
            History.SessionLog.Append(ConfigBuilder.ProjectRoot(), cli.Id);
            return true;
        }

        public static void Stop()
        {
            int pid = BridgeSettings.TerminalHostPid;
            if (pid != 0)
            {
                try { var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(); } catch { }
            }
            BridgeSettings.TerminalHostPid = 0;
            BridgeSettings.TerminalHostPort = 0;
            BridgeSettings.TerminalHostToken = "";
            BridgeSettings.TerminalHostHelpers = "";
            HandoverHost.End(Work.Terminal);
        }

        /// <summary>True when the running helper is from before an Agen-Link update; a restart picks up the new one.</summary>
        public static bool HostOutdated() => HostAlive() && HelperStore.Id.Length > 0 && BridgeSettings.TerminalHostHelpers != HelperStore.Id;

        /// <summary>
        /// Runs before the helper's own script. Only the script domain that started the helper reads its output, and only
        /// while it starts: after a recompile nobody does, and then a full pipe would stop the helper, or a closed one end
        /// it, and the terminal with it. So from its port line on, the helper's output goes nowhere. What it said before
        /// that is still shown when starting fails. Single quotes only: it is passed in double quotes.
        /// </summary>
        private const string Quiet =
            "for (const s of [process.stdout, process.stderr]) s.on('error', () => {});" +
            "const write = process.stdout.write;" +
            "process.stdout.write = function (text) {" +
            " const result = write.apply(this, arguments);" +
            " if (String(text).includes('_PORT=')) process.stdout.write = process.stderr.write = (data, encoding, done) => {" +
            "  done = typeof encoding === 'function' ? encoding : done; if (done) process.nextTick(done); return true; };" +
            " return result; };" +
            "require(process.argv[1]);";

        /// <summary>Reads the helper's error output while it starts. Tests replace it to play a reader that has gone.</summary>
        internal static Func<StreamReader, Task<string>> ReadErrors = errors => errors.ReadToEndAsync();

        /// <summary>
        /// The port the helper reports on its first lines, or 0 after <see cref="StartLimitMs"/> in total or when it exits.
        /// On 0 the helper is stopped and <paramref name="why"/> holds the last lines of its error output.
        /// </summary>
        private static int WaitForPort(Process proc, out string why)
        {
            const string key = "UBPTY_PORT=";
            // Read on its own, so a helper that writes many errors while starting can't block on a full pipe.
            Task<string> errors = ReadErrors(proc.StandardError);
            var deadline = DateTime.UtcNow.AddMilliseconds(StartLimitMs);
            while (true)
            {
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) break;
                Task<string> line = proc.StandardOutput.ReadLineAsync();
                if (!line.Wait(left) || line.Result == null) break;   // silent for too long, or exited
                int idx = line.Result.IndexOf(key, StringComparison.Ordinal);
                if (idx >= 0 && int.TryParse(line.Result.Substring(idx + key.Length).Trim(), out int port)) { why = null; return port; }
            }

            try { proc.Kill(); } catch { /* already gone */ }
            string tail = errors.Wait(1000) ? LastLines(errors.Result, 5) : "";
            why = tail.Length > 0 ? "It said: " + tail : "It gave no reason.";
            return 0;
        }

        /// <summary>The last non-blank lines, joined, with control characters removed (Unity's log stops at a NUL).</summary>
        private static string LastLines(string text, int count)
        {
            var lines = new System.Collections.Generic.List<string>();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                var sb = new StringBuilder();
                foreach (char c in raw) sb.Append(char.IsControl(c) ? ' ' : c);
                string clean = sb.ToString().Trim();
                if (clean.Length > 0) lines.Add(clean);
            }
            if (lines.Count > count) lines.RemoveRange(0, lines.Count - count);
            return string.Join(" / ", lines);
        }

        // JSON array of strings (matches JSON.parse on the node side).
        private static string SerializeArgs(System.Collections.Generic.List<string> args)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < args.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append('"').Append(args[i].Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"');
            }
            return sb.Append(']').ToString();
        }
    }
}
