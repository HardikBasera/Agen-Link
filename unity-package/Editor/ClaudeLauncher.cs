using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using AgenLink.Handover;
using AgenLink.Setup;

namespace AgenLink
{
    /// <summary>
    /// Builds the MCP config for each CLI (Claude: %TEMP% file passed via --mcp-config; Antigravity: the
    /// HOME-level config agy reads) and generates the shared project-memory files. Node and the MCP
    /// server come from HelperStore.
    /// </summary>
    internal static class ConfigBuilder
    {
        /// <summary>Absolute path to the open project's root (the folder that contains Assets/).</summary>
        public static string ProjectRoot()
        {
            return Directory.GetParent(Application.dataPath).FullName;
        }

        /// <summary>
        /// Node and the MCP server, both full paths, for an AI's config. False when either is missing; then
        /// <see cref="HelperStore.Problem"/> says why. AIs get the full Node path, as a plain `node` may be an old one or none.
        /// </summary>
        public static bool FindMcpServer(out string node, out string server)
        {
            server = HelperStore.McpServer;
            node = server == null ? null : HelperStore.Node;
            return node != null;
        }

        /// <summary>
        /// What an AI's tool server is told at its start, for the config of every AI. AGEN_LINK_PROJECT_ROOT + AGEN_LINK_CLI let its
        /// memory tools locate the shared store and tag who wrote each note.
        /// </summary>
        /// <param name="view">Where the AI runs, <see cref="Work.Chat"/> or <see cref="Work.Terminal"/>. A server that is told nothing takes itself for the Terminal's.</param>
        /// <param name="handover">The AIs whose work waits for this start, or empty. Only names: other programs can read a config.</param>
        /// <param name="memoryPrompt">
        /// True when the AI's start prompt already carries the personal-memory sentence: the tool server is then told
        /// (<see cref="Cli.CliProvider.MemoryPromptEnv"/>) not to send the sentence a second time.
        /// </param>
        internal static List<KeyValuePair<string, string>> ServerEnv(string cli, string view, string handover, bool memoryPrompt)
        {
            var env = new List<KeyValuePair<string, string>>();
            void Add(string name, string value) => env.Add(new KeyValuePair<string, string>(name, value));
            Add("AGEN_LINK_PORT", BridgeSettings.SessionPort.ToString());
            Add("AGEN_LINK_PROJECT_ROOT", ProjectRoot().Replace("\\", "/"));
            Add("AGEN_LINK_CLI", cli);
            if (memoryPrompt) Add(Cli.CliProvider.MemoryPromptEnv, "1");
            if (view == Work.Chat || handover.Length > 0) Add("AGEN_LINK_VIEW", view);
            if (handover.Length > 0) Add("AGEN_LINK_HANDOVER", handover);
            return env;
        }

        /// <summary>The tool server as an entry of a JSON config.</summary>
        internal static JObject ServerEntry(string node, string server, List<KeyValuePair<string, string>> env) => new JObject
        {
            ["command"] = node,
            ["args"] = new JArray(server.Replace("\\", "/")),
            ["env"] = new JObject(env.Select(e => new JProperty(e.Key, e.Value))),
        };

        /// <summary>Claude's config file. See <see cref="ServerEnv"/> for the parameters.</summary>
        public static string WriteMcpConfigTemp(bool memoryPrompt = false, string view = Work.Terminal, string handover = "")
        {
            if (!FindMcpServer(out string node, out string mcpPath)) throw new Exception(HelperStore.Problem);

            var config = new JObject
            {
                ["mcpServers"] = new JObject { ["agenlink"] = ServerEntry(node, mcpPath, ServerEnv("claude", view, handover, memoryPrompt)) },
            };

            // A name per project and view: two Editors open on different projects, or the Chat and the Terminal, must not
            // overwrite each other's config between write and claude launch.
            string file = Path.Combine(Path.GetTempPath(), "agenlink-mcp-" + ProjectHash() + (view == Work.Chat ? "-chat" : "") + ".json");
            File.WriteAllText(file, config.ToString(Newtonsoft.Json.Formatting.None), new UTF8Encoding(false));
            return file;
        }

        /// <summary>Short stable hash of the open project's root, for per-project temp file names.</summary>
        private static string ProjectHash()
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(ProjectRoot().ToLowerInvariant()));
                var sb = new StringBuilder(8);
                for (int i = 0; i < 4; i++) sb.Append(bytes[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary>
        /// Configure the Unity MCP bridge for the Antigravity CLI (agy). agy reads MCP servers from the
        /// HOME-level <c>~/.gemini/config/mcp_config.json</c> (project-local config is unreliable). We merge
        /// our `agenlink` server in, preserving any other servers, and rewrite it on each Start so the port /
        /// project root stay current. agy auto-loads the project's AGENTS.md natively, so no context wiring is
        /// needed here. Returns false (without wiring anything) if the MCP server isn't built or the file can't
        /// be read — agy still launches, just without Unity awareness — so the caller can surface that loudly;
        /// true on success.
        /// </summary>
        public static bool WriteAntigravityMcpConfig() => WriteAntigravityMcpConfig(out _);

        /// <summary>As above; <paramref name="problem"/> says in plain words why nothing was wired when it returns false.</summary>
        /// <param name="handover">The AIs whose work waits for this start of the Terminal, or empty.</param>
        public static bool WriteAntigravityMcpConfig(out string problem, string handover = "")
        {
            string home = Cli.CliProvider.SpecialFolder(Environment.SpecialFolder.UserProfile);
            // agy kept its Gemini-CLI predecessor's ".gemini" directory — this path is correct, don't "fix" it.
            string dir = Path.Combine(home, ".gemini", "config");
            Directory.CreateDirectory(dir);
            string cfgPath = Path.Combine(dir, "mcp_config.json");

            // The file is shared with the user's own Gemini setup and lists their other MCP servers. If it can't be
            // read, writing ours would wipe theirs, so leave it exactly as it is and say which file it is.
            string unreadable = "Gemini's settings file " + cfgPath + " could not be read, so it was left unchanged. " +
                                "Fix or delete that file, then restart the session.";
            JObject cfg;
            try
            {
                cfg = File.Exists(cfgPath) && new FileInfo(cfgPath).Length > 0
                    ? JObject.Parse(File.ReadAllText(cfgPath))
                    : new JObject();
            }
            catch { problem = unreadable; return false; }

            JObject servers;
            if (cfg["mcpServers"] == null || cfg["mcpServers"].Type == JTokenType.Null) cfg["mcpServers"] = servers = new JObject();
            else if ((servers = cfg["mcpServers"] as JObject) == null) { problem = unreadable; return false; }

            if (!FindMcpServer(out string node, out string mcpPath)) { problem = HelperStore.Problem; return false; }
            servers["agenlink"] = ServerEntry(node, mcpPath, ServerEnv("antigravity", Work.Terminal, handover, false));

            File.WriteAllText(cfgPath, cfg.ToString(Newtonsoft.Json.Formatting.Indented), new UTF8Encoding(false));
            problem = null;
            return true;
        }

        /// <summary>
        /// Create the shared, model-agnostic project memory files in the OPEN project root (local/gitignored):
        /// AGENTS.md (always-in-context; Claude imports it via CLAUDE.md, agy reads it natively and also honors
        /// GEMINI.md), plus thin CLAUDE.md/GEMINI.md that import it, and a .gitignore block. Non-destructive:
        /// never overwrites an existing AGENTS.md, and only appends the import line to an existing
        /// CLAUDE.md/GEMINI.md.
        /// </summary>
        public static void EnsureProjectMemoryFiles()
        {
            string root = ProjectRoot();
            var enc = new UTF8Encoding(false);

            string agents = Path.Combine(root, "AGENTS.md");
            if (!File.Exists(agents)) File.WriteAllText(agents, BuildAgentsSeed(), enc);
            else if (!File.ReadAllText(agents).Contains(RulesMarker))
                File.AppendAllText(agents, "\n" + BuildRulesBlock(), enc); // non-destructive upgrade for existing projects

            EnsureImports(Path.Combine(root, "CLAUDE.md"), enc);
            EnsureImports(Path.Combine(root, "GEMINI.md"), enc);
            EnsureGitignore(root, enc);
        }

        private static void EnsureImports(string path, UTF8Encoding enc)
        {
            const string import = "@AGENTS.md";
            if (!File.Exists(path))
            {
                File.WriteAllText(path,
                    "# Project memory\n\nShared, always-in-context project memory lives in AGENTS.md (read by the " +
                    "Claude, Antigravity and Codex CLIs):\n\n" + import + "\n", enc);
                return;
            }
            if (!File.ReadAllText(path).Contains("AGENTS.md"))
                File.AppendAllText(path, "\n" + import + "\n", enc);
        }

        private static void EnsureGitignore(string root, UTF8Encoding enc)
        {
            string path = Path.Combine(root, ".gitignore");
            string existing = File.Exists(path) ? File.ReadAllText(path) : "";
            const string header = "# ----- Agen-Link (local, do not commit) -----";
            string[] entries = { "AgenLink~/", ".gemini/", ".codex/", "AGENTS.md", "CLAUDE.md", "GEMINI.md" };

            var add = new StringBuilder();
            if (!existing.Contains(header)) add.Append('\n').Append(header).Append('\n');
            foreach (var e in entries)
            {
                string pat = "(?m)^" + System.Text.RegularExpressions.Regex.Escape(e) + @"\s*$";
                if (!System.Text.RegularExpressions.Regex.IsMatch(existing, pat)) add.Append(e).Append('\n');
            }
            if (add.Length > 0) File.AppendAllText(path, add.ToString(), enc);
        }

        private const string RulesMarker = "<!-- agen-link:rules:v2 -->";

        private static string BuildAgentsSeed()
        {
            var rp = GraphicsSettings.currentRenderPipeline;
            string rpName = rp != null ? rp.GetType().Name : "Built-in Render Pipeline";
            var sb = new StringBuilder();
            sb.Append("# Project memory (Agen-Link, shared)\n\n");
            sb.Append("> Local & gitignored. Read by the Claude, Antigravity and Codex CLIs launched from the\n");
            sb.Append("> Unity \"Agen-Link\" terminal. Record durable knowledge here so the other CLIs do not have\n");
            sb.Append("> to re-scan the project from scratch.\n\n");
            sb.Append("## This project\n\n");
            sb.Append("- Unity ").Append(Application.unityVersion).Append('\n');
            sb.Append("- Product: ").Append(Application.productName).Append('\n');
            sb.Append("- Render pipeline: ").Append(rpName).Append("\n\n");
            sb.Append(BuildRulesBlock());
            sb.Append("\n## Memory & optimization\n\n");
            sb.Append("- When you need to know where something lives or why this project is built the way it is, call\n");
            sb.Append("  `agen_memory_search` before re-reading many files.\n");
            sb.Append("- When you learn something durable (an architecture decision, a gotcha, where a system lives),\n");
            sb.Append("  record it with `agen_memory_append` so the other CLIs inherit it.\n");
            sb.Append("- Personal lessons about how this user works (their style, habits and corrections) go to\n");
            sb.Append("  `agen_remember` when that tool is listed, never into this file.\n");
            sb.Append("- Scene optimization loop: `agen_audit_scene` + `agen_audit_assets` (structured findings), then\n");
            sb.Append("  `agen_perf_start` -> poll `agen_perf_status` -> `agen_perf_report` for play-mode numbers. Report\n");
            sb.Append("  findings to the user, apply agreed fixes via `agen_apply_fixes` (scene fixes are Undo-able and\n");
            sb.Append("  unsaved — the user reviews and saves), then RE-RUN audit+profile and show before/after numbers.\n\n");
            sb.Append("## Notes\n\n(Durable project notes accumulate here and in the shared memory store.)\n");
            return sb.ToString();
        }

        /// <summary>The hard tool-use rules, marked so an existing AGENTS.md can be upgraded in place once.</summary>
        private static string BuildRulesBlock()
        {
            var sb = new StringBuilder();
            sb.Append(RulesMarker).Append('\n');
            sb.Append("## HARD RULES — you control a LIVE Unity Editor\n\n");
            sb.Append("The agen_* MCP tools read AND change the running Unity Editor directly. Follow these rules:\n\n");
            sb.Append("1. NEVER ask the user about editor state a tool can answer. Scene contents ->\n");
            sb.Append("   agen_get_scene_hierarchy / agen_find_gameobjects. One object's details -> agen_get_gameobject.\n");
            sb.Append("   Errors -> agen_read_console + agen_get_compile_errors. Project/scenes/play state -> agen_get_project_info.\n");
            sb.Append("2. NEVER write a C# editor script (or a one-off MenuItem) for an operation a tool covers:\n");
            sb.Append("   creating/modifying/deleting GameObjects, components and their properties, scenes, prefabs,\n");
            sb.Append("   materials, asset moves, menu items, play mode, selection, tests, screenshots.\n");
            sb.Append("   Write .cs files ONLY for gameplay/runtime code the project actually needs.\n");
            sb.Append("3. Discovery before mutation: call agen_get_gameobject first and echo back the exact property\n");
            sb.Append("   paths it returns to agen_set_component_properties.\n");
            sb.Append("4. After creating/editing .cs files: agen_refresh_assets -> poll agen_get_compile_errors until\n");
            sb.Append("   isCompiling=false and errorCount=0. Fix errors before continuing.\n");
            sb.Append("5. agen_playmode play/stop (and anything causing a domain reload) drops the bridge for a few\n");
            sb.Append("   seconds. Poll agen_playmode {action:\"status\"} until it responds. Retry tools — do not fall\n");
            sb.Append("   back to scripts or questions because one call failed.\n");
            sb.Append("6. Tool edits to scenes are Undo-able and NOT saved. Say what changed; call\n");
            sb.Append("   agen_manage_scene {action:\"save\"} only when the user agrees. Asset operations are permanent.\n");
            sb.Append("7. Target objects by instanceID (every read tool returns them); hierarchy path \"Parent/Child\"\n");
            sb.Append("   is the fallback. Verify visual results with agen_capture_screenshot and read the PNG yourself.\n\n");
            sb.Append("## Tool cheat sheet\n\n");
            sb.Append("READ  : get_project_info · read_console · get_compile_errors · get_scene_hierarchy ·\n");
            sb.Append("        find_gameobjects · get_gameobject · get_selection · find_assets · graph_* · audit_* · perf_*\n");
            sb.Append("WRITE : create_gameobject · modify_gameobject · delete_gameobjects · manage_component ·\n");
            sb.Append("        set_component_properties · manage_scene · manage_asset · execute_menu_item · playmode ·\n");
            sb.Append("        set_selection · run_tests · capture_screenshot · apply_fixes · refresh_assets ·\n");
            sb.Append("        execute_code (only if enabled in Settings)\n");
            return sb.ToString();
        }
    }
}
