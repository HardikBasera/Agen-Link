using System;
using System.Collections.Generic;
using System.Diagnostics;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using AgenLink.Handover;
using AgenLink.History;

namespace AgenLink.Cli
{
    /// <summary>
    /// One AI CLI the embedded terminal can launch. Everything that used to be a
    /// claude-or-antigravity conditional — exe resolution, argv, Settings copy, History colours —
    /// lives behind this type, so adding a CLI is (almost) one new file.
    /// </summary>
    internal abstract class CliProvider
    {
        /// <summary>Stable id. Persisted in EditorPrefs and written into sessions.jsonl — never rename.</summary>
        public abstract string Id { get; }

        /// <summary>Name shown in the Settings dropdown and the History badge.</summary>
        public abstract string DisplayName { get; }

        /// <summary>Settings section heading, e.g. "Antigravity CLI (agy)".</summary>
        public abstract string SettingsHeading { get; }

        /// <summary>Executable file name — used for the Browse dialog title and the search for it.</summary>
        public abstract string ExeFileName { get; }

        /// <summary>Manual path override from Settings (empty = auto-detect).</summary>
        public abstract string PathOverride { get; set; }

        /// <summary>Settings mini-label describing where auto-detection looks.</summary>
        public abstract string AutoDetectHint { get; }

        /// <summary>History: how to reopen a session whose content this CLI keeps in its own store.</summary>
        public abstract string ResumeHint { get; }

        /// <summary>History badge / card accent.</summary>
        public abstract Color AccentColor { get; }

        /// <summary>Resolve the executable. Throws with an install hint when it cannot be found.</summary>
        public abstract string ResolveExe();

        /// <summary>Wire this CLI's Unity bridge and return its argv. Never throws.</summary>
        /// <param name="view">Where it runs: <see cref="Work.Chat"/> or <see cref="Work.Terminal"/>.</param>
        /// <param name="handover">The AIs whose work waits for this start of the Terminal ("Claude and Gemini"), or empty.</param>
        public abstract List<string> BuildArgs(string view, string handover);

        /// <summary>The same for a Terminal with nothing waiting.</summary>
        public List<string> BuildArgs() => BuildArgs(Work.Terminal, "");

        /// <summary>What the Chat tab calls it: the name people know, which is not always the CLI's.</summary>
        public virtual string ChatName => DisplayName;

        /// <summary>Where else signing out takes effect, because the sign-in is shared.</summary>
        public virtual string SignOutNote => "Also signs out " + DisplayName + " in the terminal";

        /// <summary>For Codex and Antigravity in the Chat tab, where every command or piece of code stops to ask.</summary>
        public const string ChatPrompt = SystemPrompt +
            " The user is in a simple chat window and may be new to Unity. Every use of agen_execute_code, agen_execute_menu_item or a shell " +
            "command interrupts them with a question, so use those only when no other tool can do the job, and do not run code or " +
            "take screenshots just to double-check a simple edit. Keep replies short and in plain words.";

        /// <summary>
        /// What tells an AI about the user's personal memory. Exactly the sentence the tool server sends as its own
        /// instructions (MEMORY_INSTRUCTIONS in mcp-server/src/userMemory.ts): change both or neither.
        /// </summary>
        public const string MemoryPrompt =
            "This user has a private game-dev memory. Before a new kind of task, but not for simple editor operations, " +
            "and when an error repeats, call agen_recall with a few words. When the user corrects you or states a lasting preference, save it with agen_remember. " +
            "Never copy memory notes into project files.";

        /// <summary>The same for a project that reads the memory without adding to it (MEMORY_INSTRUCTIONS_USE).</summary>
        public const string MemoryPromptUseOnly =
            "This user has a private game-dev memory. Before a new kind of task, but not for simple editor operations, " +
            "and when an error repeats, call agen_recall with a few words. Never copy memory notes into project files.";

        /// <summary>
        /// What a newly started AI is told while the user's work with other AIs waits for it. Exactly the sentence of the
        /// tool server (handoverSentence in mcp-server/src/says.ts): change both or neither.
        /// </summary>
        /// <param name="from">The AIs as people know them: "Claude", "Claude and Gemini". Never a word of what was said.</param>
        public static string HandoverPrompt(string from) =>
            "The user worked on this project with " + from + " and has now switched to you. " +
            "Before your first answer, call the tool agen_handover once: it returns a short record of that work.";

        /// <summary>
        /// <see cref="SystemPrompt"/> for a session that starts now: with the memory sentence while the personal memory
        /// is on for this project, without it otherwise. Also tells the memory which AI is starting.
        /// </summary>
        public string SystemPromptNow() => WithMemory(SystemPrompt, out _);

        /// <summary>
        /// As above. <paramref name="memory"/> says whether the memory sentence was added: the launcher then sets
        /// <see cref="MemoryPromptEnv"/> for this AI's tool server, so the sentence reaches the AI once and not twice.
        /// </summary>
        public string SystemPromptNow(out bool memory) => WithMemory(SystemPrompt, out memory);

        /// <summary>As above, and before everything else the sentence about the work that waits for this start.</summary>
        public string SystemPromptNow(string handover, out bool memory) =>
            (handover.Length > 0 ? HandoverPrompt(handover) + " " : "") + SystemPromptNow(out memory);

        /// <summary><see cref="ChatPrompt"/> for a session that starts now. See <see cref="SystemPromptNow()"/>.</summary>
        public string ChatPromptNow() => WithMemory(ChatPrompt, out _);

        /// <summary><see cref="ChatPrompt"/> for a session that starts now, and whether it carries the memory sentence.</summary>
        public string ChatPromptNow(out bool memory) => WithMemory(ChatPrompt, out memory);

        /// <summary>
        /// Set to "1" in the environment of an AI's tool server when that AI's start prompt already carries the memory
        /// sentence. The server then leaves out its own copy. Never set where the launcher has no way to add to the
        /// prompt (Gemini in the Terminal): there the server's copy is the only one.
        /// </summary>
        public const string MemoryPromptEnv = "AGEN_LINK_MEMORY_PROMPT";

        private string WithMemory(string prompt, out bool memory)
        {
            memory = false;
            try
            {
                AgenLink.UserMemory.UserMemoryHost.NoteAiStarting(ChatName);
                string sentence = AgenLink.UserMemory.MemorySettings.Instructions;
                if (string.IsNullOrEmpty(sentence)) return prompt;
                memory = true;
                return string.IsNullOrEmpty(prompt) ? sentence : prompt + " " + sentence;
            }
            catch (Exception)
            {
                memory = false;
                return prompt;   // the memory must never keep an AI from starting
            }
        }

        /// <summary>What the chat helper needs to start this CLI, besides the path, folder, model and mode.</summary>
        public virtual JObject BuildChatConfig() => new JObject { ["args"] = new JArray(BuildArgs(Work.Chat, "").ToArray()) };

        /// <summary>Conversations for the History tab. Never throws; returns empty on failure.</summary>
        public abstract List<Conversation> LoadHistory(string projectRoot);

        private string _displayCache;
        private double _displayCacheAt;

        /// <summary>
        /// Non-throwing description for the Settings label. Cached for a second: this walks PATH, and
        /// the Settings tab repaints continuously while focused.
        /// </summary>
        public string ResolveDisplay()
        {
            double now = EditorApplication.timeSinceStartup;
            if (_displayCache != null && now - _displayCacheAt < 1.0) return _displayCache;
            try { _displayCache = ResolveExe(); }
            catch (Exception e) { _displayCache = "(not found) " + e.Message; }
            _displayCacheAt = now;
            return _displayCache;
        }

        /// <summary>Drop the cached resolution — call after the user edits the path override.</summary>
        public void InvalidateResolveCache() { _displayCache = null; }

        /// <summary>Where Windows keeps a user's folders. Replaceable in tests, so they never see this PC's installs.</summary>
        internal static Func<Environment.SpecialFolder, string> SpecialFolder = Environment.GetFolderPath;

        /// <summary>The message <see cref="ResolveExe"/> throws when the program is nowhere to be found.</summary>
        protected string NotInstalledMessage =>
            ChatName + " isn't installed yet. Open Window ▸ Agen-Link Setup to install it.";

        /// <summary>
        /// Whether <c>&lt;exe&gt; --help</c> mentions <paramref name="needle"/>. Old CLIs abort on an
        /// unknown flag, so capabilities are sniffed once and cached in SessionState for the session.
        /// </summary>
        protected static bool HelpMentions(string exePath, string needle, string sessionKey)
        {
            string cached = SessionState.GetString(sessionKey, "");
            if (cached == "1") return true;
            if (cached == "0") return false;

            bool supported = false;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--help",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using (var proc = Process.Start(psi))
                {
                    string help = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(4000)) { try { proc.Kill(); } catch { /* ignore */ } }
                    supported = help.Contains(needle);
                }
            }
            catch { supported = false; }

            SessionState.SetString(sessionKey, supported ? "1" : "0");
            return supported;
        }

        /// <summary>
        /// Shared steering that outranks a model's default "ask the user / write a script" habits.
        /// Delivered per-CLI: Claude takes it via --append-system-prompt, Codex via
        /// -c developer_instructions. Antigravity relies on AGENTS.md alone.
        /// </summary>
        public const string SystemPrompt =
            "You are connected to a LIVE Unity Editor via agen_* MCP tools that read AND modify it. Rules: query " +
            "editor state with tools (agen_get_scene_hierarchy, agen_find_gameobjects, agen_get_gameobject, " +
            "agen_read_console) instead of asking the user; perform editor operations with tools " +
            "(agen_create_gameobject, agen_set_component_properties, agen_manage_scene, agen_playmode) instead of " +
            "writing editor scripts; call agen_get_gameobject before setting properties; after editing .cs run " +
            "agen_refresh_assets then poll agen_get_compile_errors; after play-mode changes the bridge reconnects " +
            "within seconds — retry, don't abandon tools; scene edits are unsaved — ask before saving.";
    }
}
