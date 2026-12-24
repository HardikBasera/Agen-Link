using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;
using AgenLink.History;
using AgenLink.Setup;
using AgenLink.Terminal;

namespace AgenLink.Cli
{
    /// <summary>
    /// OpenAI's Codex CLI. Its Unity bridge is injected as -c/--config TOML overrides at launch rather
    /// than by editing ~/.codex/config.toml: CLI overrides sit at the TOP of Codex's precedence chain
    /// (flags > project .codex/ > profile > user config > system > defaults), so nothing can shadow
    /// them, the port and project root are current by construction, and we never touch a file the user
    /// owns. Project-local .codex/config.toml was rejected because Codex loads project layers only for
    /// TRUSTED projects — on first run it would silently do nothing.
    /// Codex reads AGENTS.md natively, so no import file is needed (unlike CLAUDE.md / GEMINI.md).
    /// </summary>
    internal sealed class CodexProvider : CliProvider
    {
        /// <summary>The MCP server id Codex will show these tools under.</summary>
        private const string ServerId = "agenlink";

        public override string Id => "codex";
        public override string DisplayName => "Codex";
        public override string ChatName => "ChatGPT";
        public override string SignOutNote => "Also signs out Codex in the terminal and the Codex app";
        public override JObject BuildChatConfig()
        {
            JObject config = base.BuildChatConfig();
            config["prompt"] = ChatPromptNow();
            return config;
        }
        public override string SettingsHeading => "Codex CLI";
        public override string ExeFileName => "codex.exe";
        public override string AutoDetectHint =>
            "Auto-detected from OpenAI's installer folder (%LOCALAPPDATA%\\Programs\\OpenAI\\Codex\\bin) / npm global / PATH. Set only if Codex isn't found.";
        public override string ResumeHint =>
            "Reopen it with \u201ccodex resume\u201d in the Terminal.";
        public override Color AccentColor => new Color(0x6E / 255f, 0xC1 / 255f, 0x7C / 255f); // green

        public override string PathOverride
        {
            get => BridgeSettings.CodexPath;
            set => BridgeSettings.CodexPath = value;
        }

        public override string ResolveExe()
        {
            string custom = PathOverride;
            if (!string.IsNullOrEmpty(custom) && File.Exists(custom)) return custom;

            // The official Windows installer's folder comes first, so with both installed the native one wins.
            var folders = new List<string>
            {
                Path.Combine(SpecialFolder(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin"),
            };

            string npmRoot = Path.Combine(SpecialFolder(Environment.SpecialFolder.ApplicationData), "npm", "node_modules");

            // The npm package's own bin/ holds only a JS shim (bin/codex.js) — VERIFIED against
            // @openai/codex 0.151.0, where no codex.exe exists there. Kept in case a future release
            // ships a real exe there.
            folders.Add(Path.Combine(npmRoot, "@openai", "codex", "bin"));

            // The native binary ships in a per-platform package, @openai/codex-win32-<arch>, under
            // vendor/<target triple>/bin. npm 11 nests that inside the codex package; other npm
            // versions hoist it to the global root, and the triple differs on arm64 — so enumerate
            // both parents rather than hardcoding one layout.
            AddVendoredFolders(folders, Path.Combine(npmRoot, "@openai", "codex", "node_modules", "@openai"));
            AddVendoredFolders(folders, Path.Combine(npmRoot, "@openai"));

            string found = ProgramFinder.Find(ExeFileName, folders.ToArray());
            if (found != null) return found;

            // npm puts codex.cmd/codex (shell shims) on PATH, never codex.exe. pty-host spawns an argv
            // array through CreateProcess, which cannot execute a .cmd, so a shim is not a usable
            // answer — say so, or "codex runs in my terminal but Agen-Link cannot find it" is baffling.
            if (ProgramFinder.Find("codex.cmd") != null)
            {
                throw new Exception(
                    "ChatGPT (Codex) was installed with npm, and Agen-Link can't start that copy. Open Window ▸ " +
                    "Agen-Link Setup and install ChatGPT (Codex) there. Your npm copy keeps working in other terminals.");
            }

            throw new Exception(NotInstalledMessage);
        }

        /// <summary>
        /// Add every &lt;parent&gt;/codex-win32-*/vendor/&lt;triple&gt;/bin — the layout the npm package uses
        /// to ship its native binary.
        /// </summary>
        private static void AddVendoredFolders(List<string> folders, string parent)
        {
            try
            {
                if (!Directory.Exists(parent)) return;
                foreach (string platformPkg in Directory.GetDirectories(parent, "codex-win32-*"))
                {
                    string vendor = Path.Combine(platformPkg, "vendor");
                    if (!Directory.Exists(vendor)) continue;
                    foreach (string triple in Directory.GetDirectories(vendor))
                        folders.Add(Path.Combine(triple, "bin"));
                }
            }
            catch { /* unreadable node_modules */ }
        }

        /// <summary>
        /// Build the -c overrides that register the Unity MCP server for this session.
        /// default_tools_approval_mode="auto" auto-approves OUR tools only — Codex's own sandbox and
        /// --ask-for-approval defaults are deliberately left untouched.
        /// </summary>
        public override List<string> BuildArgs()
        {
            var args = new List<string>();
            try
            {
                // -c/--config is core, documented Codex CLI surface, so it is used unconditionally.
                // Deliberately NOT sniffed via --help: that would spawn a process on every launch and
                // make this method require an installed Codex, which no unit test should need.
                if (!ConfigBuilder.FindMcpServer(out string node, out string mcpPath))
                {
                    TerminalConfigBuilder.ReportMcpFailure(HelperStore.Problem);
                    return args;
                }

                // AGENTS.md already carries the hard rules; this is the extra steering Claude gets via
                // --append-system-prompt. It also carries the personal-memory sentence while the memory is on.
                string instructions = SystemPromptNow(out bool memory);

                string prefix = "mcp_servers." + ServerId + ".";
                Add(args, prefix + "command", Toml.Str(node));
                Add(args, prefix + "args", Toml.StrArray(mcpPath.Replace("\\", "/")));
                var env = new List<KeyValuePair<string, string>>
                {
                    // AGEN_LINK_PROJECT_ROOT + AGEN_LINK_CLI let the MCP server's memory tools locate
                    // the shared store and tag who wrote each note.
                    new KeyValuePair<string, string>("AGEN_LINK_PORT", BridgeSettings.SessionPort.ToString()),
                    new KeyValuePair<string, string>("AGEN_LINK_PROJECT_ROOT", ConfigBuilder.ProjectRoot().Replace("\\", "/")),
                    new KeyValuePair<string, string>("AGEN_LINK_CLI", Id),
                };
                // The sentence is in developer_instructions, so the tool server must not send it a second time.
                if (memory) env.Add(new KeyValuePair<string, string>(MemoryPromptEnv, "1"));
                Add(args, prefix + "env", Toml.InlineTable(env.ToArray()));
                Add(args, prefix + "default_tools_approval_mode", Toml.Str("auto"));
                Add(args, prefix + "startup_timeout_sec", "30");

                Add(args, "developer_instructions", Toml.Str(instructions));

                LaunchDiagnostics.McpFailure = null;
            }
            catch (Exception e)
            {
                TerminalConfigBuilder.ReportMcpFailure(e.Message);
                args.Clear();
            }
            return args;
        }

        /// <summary>One override = two argv entries. pty-host spawns an argv array, so no shell
        /// quoting is involved and the value never gets split on spaces.</summary>
        private static void Add(List<string> args, string key, string tomlValue)
        {
            args.Add("-c");
            args.Add(key + "=" + tomlValue);
        }

        /// <summary>
        /// Metadata-only stubs from our own sessions.jsonl. Codex's ~/.codex/history.jsonl was
        /// examined live (v0.151.0) and cannot do better: a record is {session_id, ts, text} — three
        /// fields, confirmed against both a real file and the serde metadata in codex.exe. It carries
        /// no cwd/workspace/project field of any name, and it is one GLOBAL file shared by every
        /// project, so there is no way to tell which of a user's projects a prompt belongs to. An
        /// earlier revision parsed it and lenient-probed for a project key; every record was
        /// necessarily skipped, so it was dead code that read as a working feature. Codex does keep
        /// per-project threads, but in SQLite (state_*.sqlite) — reviving richer history means taking
        /// a SQLite dependency, not restoring the JSONL reader.
        /// </summary>
        public override List<Conversation> LoadHistory(string projectRoot)
        {
            return SessionLog.LoadStubs(projectRoot, Id, "Codex session");
        }
    }
}
