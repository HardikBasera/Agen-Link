using UnityEditor;

namespace AgenLink
{
    /// <summary>Editor-persisted settings for the bridge + embedded terminal (stored in EditorPrefs).</summary>
    internal static class BridgeSettings
    {
        public const int DefaultPort = 6577;

        private const string PortKey = "AgenLink.Port";
        // Set by versions before 0.5, when the MCP server could be chosen by hand. Now only a sign of earlier use.
        private const string McpPathKey = "AgenLink.McpServerPath";
        private const string GitHubOwnerKey = "AgenLink.GitHubOwner";
        private const string GitHubRepoKey = "AgenLink.GitHubRepo";
        private const string GitHubBranchKey = "AgenLink.GitHubBranch";

        public static int Port
        {
            get => EditorPrefs.GetInt(PortKey, DefaultPort);
            set => EditorPrefs.SetInt(PortKey, value);
        }

        private const string SessionPortKey = "AgenLink.Bridge.SessionPort";

        /// <summary>
        /// The port this Editor's bridge uses, chosen once per Editor session (see BridgeServer.ChoosePort) and kept
        /// through recompiles. <see cref="Port"/> until it is chosen. Every AI config must get this one, not the setting.
        /// </summary>
        public static int SessionPort
        {
            get { int port = SessionState.GetInt(SessionPortKey, 0); return port > 0 ? port : Port; }
            set => SessionState.SetInt(SessionPortKey, value);
        }

        /// <summary>Whether this Editor session has chosen its port yet.</summary>
        public static bool SessionPortChosen => SessionState.GetInt(SessionPortKey, 0) > 0;

        /// <summary>Forget the session's port, so the next bridge start chooses again from the setting.</summary>
        public static void ForgetSessionPort() => SessionState.EraseInt(SessionPortKey);

        // ----- GitHub backup (per-machine; repo identity is shown back to the user before every push) -----
        public static string GitHubOwner
        {
            get => EditorPrefs.GetString(GitHubOwnerKey, "");
            set => EditorPrefs.SetString(GitHubOwnerKey, value);
        }

        public static string GitHubRepo
        {
            get => EditorPrefs.GetString(GitHubRepoKey, "");
            set => EditorPrefs.SetString(GitHubRepoKey, value);
        }

        public static string GitHubBranch
        {
            get => EditorPrefs.GetString(GitHubBranchKey, "main");
            set => EditorPrefs.SetString(GitHubBranchKey, value);
        }

        // ----- Embedded terminal -----
        // Host pid/port/token are transient but must survive a domain reload so the panel can
        // reconnect to the still-running pty-host; SessionState persists across reloads, clears on quit.
        public static int TerminalHostPid
        {
            get => SessionState.GetInt("AgenLink.Term.Pid", 0);
            set => SessionState.SetInt("AgenLink.Term.Pid", value);
        }

        public static int TerminalHostPort
        {
            get => SessionState.GetInt("AgenLink.Term.Port", 0);
            set => SessionState.SetInt("AgenLink.Term.Port", value);
        }

        public static string TerminalHostToken
        {
            get => SessionState.GetString("AgenLink.Term.Token", "");
            set => SessionState.SetString("AgenLink.Term.Token", value);
        }

        /// <summary>HelperStore.Id of the running terminal helper. Another value after an update means it is outdated.</summary>
        public static string TerminalHostHelpers
        {
            get => SessionState.GetString("AgenLink.Term.Helpers", "");
            set => SessionState.SetString("AgenLink.Term.Helpers", value);
        }

        public static int TerminalFontSize
        {
            get => EditorPrefs.GetInt("AgenLink.Term.Font", 13);
            set => EditorPrefs.SetInt("AgenLink.Term.Font", value);
        }

        // ----- Chat view -----
        /// <summary>Which AI the chat talks to. Kept for this Editor session, so another open project can't switch it.</summary>
        public static string ChatCli
        {
            get
            {
                string id = SessionState.GetString("AgenLink.Chat.Cli", "");
                if (id.Length == 0) SessionState.SetString("AgenLink.Chat.Cli", id = EditorPrefs.GetString("AgenLink.Chat.Cli", "claude"));
                return Cli.CliRegistry.Find(id) != null ? id : "claude";
            }
            set { SessionState.SetString("AgenLink.Chat.Cli", value); EditorPrefs.SetString("AgenLink.Chat.Cli", value); }
        }
        public static int ChatHostPid { get => SessionState.GetInt("AgenLink.Chat.Pid", 0); set => SessionState.SetInt("AgenLink.Chat.Pid", value); }
        /// <summary>When the chat helper started (UTC ticks): Windows gives the number of an ended program out again.</summary>
        public static long ChatHostStarted { get => long.TryParse(SessionState.GetString("AgenLink.Chat.Started", ""), out long at) ? at : 0; set => SessionState.SetString("AgenLink.Chat.Started", value.ToString()); }
        public static int ChatHostPort { get => SessionState.GetInt("AgenLink.Chat.Port", 0); set => SessionState.SetInt("AgenLink.Chat.Port", value); }
        public static string ChatHostToken { get => SessionState.GetString("AgenLink.Chat.Token", ""); set => SessionState.SetString("AgenLink.Chat.Token", value); }
        /// <summary>HelperStore.Id of the running chat helper, as for the terminal.</summary>
        public static string ChatHostHelpers { get => SessionState.GetString("AgenLink.Chat.Helpers", ""); set => SessionState.SetString("AgenLink.Chat.Helpers", value); }
        public static string ChatModel { get => EditorPrefs.GetString("AgenLink.Chat.Model." + ChatCli, "default"); set => EditorPrefs.SetString("AgenLink.Chat.Model." + ChatCli, value); }
        public static string ChatEffort { get => EditorPrefs.GetString("AgenLink.Chat.Effort." + ChatCli, ""); set => EditorPrefs.SetString("AgenLink.Chat.Effort." + ChatCli, value); }

        /// <summary>"ask" or "auto". Full access is deliberately never remembered.</summary>
        public static string ChatMode { get => EditorPrefs.GetString("AgenLink.Chat.Mode", "ask"); set => EditorPrefs.SetString("AgenLink.Chat.Mode", value == "auto" ? "auto" : "ask"); }

        /// <summary>The account last signed in, so signing back in can offer it. Stays on this PC.</summary>
        public static string ChatLastEmail { get => EditorPrefs.GetString("AgenLink.Chat.LastEmail", ""); set => EditorPrefs.SetString("AgenLink.Chat.LastEmail", value); }

        /// <summary>"chat" or "terminal". Decided once, then saved, so it never changes by itself.</summary>
        public static string MainView
        {
            get
            {
                string saved = EditorPrefs.GetString("AgenLink.MainView", "");
                if (saved.Length > 0) return saved;
                bool usedBefore = EditorPrefs.HasKey("AgenLink.Term.Cli") || EditorPrefs.HasKey("AgenLink.Term.Font") || EditorPrefs.HasKey(PortKey)
                                  || EditorPrefs.HasKey(McpPathKey) || System.IO.File.Exists(History.SessionLog.PathFor(ConfigBuilder.ProjectRoot()));
                return MainView = ChooseView(saved, usedBefore);
            }
            set => EditorPrefs.SetString("AgenLink.MainView", value);
        }

        /// <summary>New users start in Chat. Anyone who already uses the terminal keeps it until they switch.</summary>
        internal static string ChooseView(string saved, bool usedBefore) =>
            saved == "chat" || saved == "terminal" ? saved : usedBefore ? "terminal" : "chat";

        /// <summary>Which CLI the terminal launches: "claude" (default), "antigravity" or "codex".
        /// Validated through CliRegistry.Current. Applied on restart.</summary>
        public static string TerminalCli
        {
            get => EditorPrefs.GetString("AgenLink.Term.Cli", "claude");
            set => EditorPrefs.SetString("AgenLink.Term.Cli", value);
        }

        /// <summary>Absolute path to claude.exe. Empty = auto-detect (npm global / PATH).</summary>
        public static string ClaudePath
        {
            get => EditorPrefs.GetString("AgenLink.ClaudePath", "");
            set => EditorPrefs.SetString("AgenLink.ClaudePath", value);
        }

        /// <summary>Absolute path to the Antigravity CLI (agy.exe). Empty = auto-detect.</summary>
        public static string AntigravityPath
        {
            get => EditorPrefs.GetString("AgenLink.AntigravityPath", "");
            set => EditorPrefs.SetString("AgenLink.AntigravityPath", value);
        }

        /// <summary>Absolute path to the Codex CLI (codex.exe). Empty = auto-detect.</summary>
        public static string CodexPath
        {
            get => EditorPrefs.GetString("AgenLink.CodexPath", "");
            set => EditorPrefs.SetString("AgenLink.CodexPath", value);
        }

        /// <summary>Whether the agen_execute_code tool may compile and run arbitrary C# in the Editor.
        /// OFF by default — it is a real capability surface. Per-machine (EditorPrefs), not per-project.</summary>
        public static bool AllowCodeExecution
        {
            get => EditorPrefs.GetBool("AgenLink.AllowCodeExec", false);
            set => EditorPrefs.SetBool("AgenLink.AllowCodeExec", value);
        }
    }
}
