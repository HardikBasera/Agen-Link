using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Setup
{
    /// <summary>
    /// What is installed, for the setup list. Looked up from the editor loop, one item at a time, never while drawing;
    /// Node's version check runs in the background. Nothing is known until the first look.
    /// </summary>
    internal static class SetupState
    {
        internal static readonly Program[] Programs = { Program.Node, Program.Claude, Program.Codex, Program.Antigravity, Program.GitHub };
        internal static readonly Program[] Ais = { Program.Claude, Program.Codex, Program.Antigravity };

        /// <summary>Whether a program is installed; null while that is still being found out. Replaced in tests.</summary>
        internal static Func<Program, bool?> Look = LookUp;

        /// <summary>Whether Agen-Link's own helper files are in place. Replaced in tests.</summary>
        internal static Func<bool> LookHelpers = () =>
            HelperStore.McpServer != null && HelperStore.TerminalHost != null && HelperStore.ChatHost != null;

        /// <summary>One look at the helpers, then one per program.</summary>
        internal const int Steps = 6;

        private static readonly Dictionary<Program, bool> Found = new Dictionary<Program, bool>();
        private static readonly Dictionary<Program, int> Answers = new Dictionary<Program, int>();
        private static bool? _helpers;
        private static int _next;
        private static double _nextAt, _wantedUntil;
        private static bool _hooked;

        /// <summary>True once every item has had its first answer.</summary>
        public static bool Known => _helpers.HasValue && Found.Count == Programs.Length;

        /// <summary>The helpers, Node and at least one AI are there. GitHub is optional.</summary>
        public static bool Ready => Known && _helpers.Value && Found[Program.Node] && Ais.Any(p => Found[p]);

        /// <summary>Whether the helper files are in place; null before the first look.</summary>
        public static bool? Helpers => _helpers;

        /// <summary>Whether <paramref name="p"/> is installed; null before its first answer.</summary>
        public static bool? Has(Program p) => Found.TryGetValue(p, out bool found) ? found : (bool?)null;

        /// <summary>How many answers <paramref name="p"/> has had, so a list can tell an answer from before an install.</summary>
        public static int Answered(Program p) => Answers.TryGetValue(p, out int n) ? n : 0;

        /// <summary>Keeps looking for the next few seconds. Called while something shows the list. Never in batch mode.</summary>
        public static void KeepLooking()
        {
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;
            _wantedUntil = EditorApplication.timeSinceStartup + 3;
            if (_hooked) return;
            _hooked = true;
            EditorApplication.update += Tick;
        }

        /// <summary>Starts the next round of looks at once, say after an install ended.</summary>
        public static void LookAgain() => _nextAt = 0;

        private static void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now > _wantedUntil && Known)
            {
                EditorApplication.update -= Tick;
                _hooked = false;
                return;
            }
            if (now < _nextAt) return;
            Step();
            // After a whole round, a pause, so an open list costs almost nothing.
            _nextAt = now + (_next == 0 && Known ? 2.0 : 0.1);
        }

        /// <summary>Looks at one item. An answer that is still being found out keeps the one before.</summary>
        internal static void Step()
        {
            if (_next == 0)
            {
                try { _helpers = LookHelpers(); }
                catch { _helpers = false; }
            }
            else
            {
                Program p = Programs[_next - 1];
                bool? found;
                try { found = Look(p); }
                catch { found = false; }
                if (found.HasValue)
                {
                    Found[p] = found.Value;
                    Answers[p] = Answered(p) + 1;
                }
            }
            _next = (_next + 1) % Steps;
        }

        /// <summary>Forgets every answer. For tests.</summary>
        internal static void Forget()
        {
            Found.Clear();
            Answers.Clear();
            _helpers = null;
            _next = 0;
            _nextAt = 0;
        }

        private static bool? LookUp(Program p)
        {
            if (p == Program.Node && HelperStore.CheckingNode) return null;
            return Installer.IsFound(p);
        }
    }

    /// <summary>
    /// The list of what Agen-Link needs, with an Install button for each missing program. Shown in the setup window, and
    /// in the Chat and Terminal tabs while something required is missing. Uses the chat's colours.
    /// </summary>
    internal sealed class SetupView : VisualElement
    {
        private const string StylePath = "Packages/com.hardikbasera.agenlink/Editor/Chat/ChatView.uss";
        private const int LogLines = 30;

        /// <summary>What an Install button runs. Replaced in tests and picture runs, which must never install anything real.</summary>
        internal static Func<Program, Recipe> RecipeFor = Recipes.Install;

        /// <summary>Opens a download page. Replaced in picture runs.</summary>
        internal static Action<string> OpenPage = Application.OpenURL;

        /// <summary>How far behind an installed AI program is, for its "Update available" label. Tests replace it.</summary>
        internal static Func<Program, Age> AgeOf = p => VersionCheck.For(p, out _, out _);

        private readonly Action _start;
        private readonly VisualElement _list;
        private readonly Button _startButton;
        private readonly HashSet<Program> _details = new HashSet<Program>();
        private readonly Dictionary<Program, string> _errors = new Dictionary<Program, string>();
        private Dictionary<Program, Installer.State> _states = new Dictionary<Program, Installer.State>();
        // Runs that ended while the list was open, with SetupState's answer count then: older answers are from before.
        private readonly Dictionary<Program, int> _endedAt = new Dictionary<Program, int>();
        private string _drawn;

        /// <param name="start">What Start chatting does once everything required is there. Null: no such button.</param>
        public SetupView(Action start)
        {
            _start = start;
            AddToClassList("setup-view");
            var scroll = new ScrollView();
            scroll.AddToClassList("setup-scroll");
            Add(scroll);
            scroll.Add(Text("Set up Agen-Link", "setup-head"));
            scroll.Add(Text("Agen-Link needs a few free programs. Each one installs with one click and works in all your Unity projects.", "setup-intro wrap"));
            scroll.Add(_list = Box("setup-list"));
            if (start != null)
            {
                _startButton = Button(null, "Start chatting", "btn primary", StartChatting, "Opens the Agen-Link window with an AI you installed.");
                _startButton.name = "start";
                scroll.Add(Box("setup-foot", _startButton));
            }
            schedule.Execute(() =>
            {
                if (!IsShown()) return;   // the chat keeps a hidden list; it looks for nothing
                SetupState.KeepLooking();
                Refresh();
            }).Every(500);
            Refresh();
        }

        private bool IsShown()
        {
            if (panel == null) return false;
            for (VisualElement e = this; e != null; e = e.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        /// <summary>The list inside the chat's colours, for places outside the chat. Follows Unity's light or dark theme.</summary>
        internal static VisualElement Framed(SetupView view, string extraClass)
        {
            var frame = new VisualElement();
            frame.AddToClassList("chat");
            if (extraClass != null) frame.AddToClassList(extraClass);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (sheet != null) frame.styleSheets.Add(sheet);
            frame.Add(view);
            void Theme() => frame.EnableInClassList("light", !EditorGUIUtility.isProSkin);
            Theme();
            frame.schedule.Execute(Theme).Every(1000);   // Unity's theme can be switched while it is open
            return frame;
        }

        /// <summary>
        /// The AI to start with: the chosen one if it is installed, else the first installed one in the order Claude,
        /// ChatGPT, Gemini.
        /// </summary>
        internal static string PickAi(string current, Func<Program, bool> has)
        {
            foreach (Program p in SetupState.Ais)
                if (IdOf(p) == current && has(p)) return current;
            foreach (Program p in SetupState.Ais)
                if (has(p)) return IdOf(p);
            return current;
        }

        /// <summary>What an Install button's tooltip says: what, from whom, how big, and whether Windows asks.</summary>
        internal static string Tooltip(Program p, Recipe r)
        {
            string text = "Installs " + r.Name + " from " + r.Publisher + ". About " + r.Size + " to download. " +
                          (r.AsksWindows ? "Windows will ask for your permission." : "Windows won't ask for permission.");
            if (p == Program.Claude) text += " Agen-Link also adds Claude's folder to your PATH, so terminals can find it.";
            if (p == Program.Node) text += " Agen-Link keeps its own copy, shared by all your Unity projects.";
            if (p == Program.GitHub) text += " Uses the Windows Package Manager (winget).";
            return text;
        }

        /// <summary>
        /// Redraws the list when anything on it changed. Reads the run folders only and looks for no program: that is
        /// SetupState's job, one item per editor tick. Not called while drawing.
        /// </summary>
        internal void Refresh()
        {
            var states = new Dictionary<Program, Installer.State>();
            foreach (Program p in SetupState.Programs)
            {
                states[p] = Installer.RunState(p);
                // An install that just ended: look again at once, so the list doesn't wait to show the program.
                bool seen = _states.TryGetValue(p, out Installer.State was);
                bool justEnded = seen && was == Installer.State.Running && states[p] != Installer.State.Running;
                // A list opened right after an install: "not found" may be the answer from before it.
                bool oldAnswer = !seen && states[p] == Installer.State.Done && SetupState.Has(p) == false;
                if (justEnded || oldAnswer)
                {
                    _endedAt[p] = SetupState.Answered(p);
                    SetupState.LookAgain();
                }
                if (_endedAt.TryGetValue(p, out int at) && SetupState.Answered(p) > at) _endedAt.Remove(p);
            }
            _states = states;

            var rows = new List<VisualElement>();
            var said = new StringBuilder();
            rows.Add(HelpersRow(said));
            rows.Add(ProgramRow(Program.Node, "Node.js", "Needed to run Agen-Link", Mark(Has(Program.Node), "Needed"), said));
            rows.Add(AiGroup(said));
            foreach (Program p in SetupState.Ais) rows.Add(ProgramRow(p, Recipes.NameOf(p), null, null, said));
            rows.Add(ProgramRow(Program.GitHub, "GitHub CLI", "Optional, for the GitHub tab", Mark(Has(Program.GitHub), "Optional"), said));
            _startButton?.SetEnabled(SetupState.Ready);

            if (said.ToString() == _drawn) return;   // redrawing would undo a hover and move the focus
            _drawn = said.ToString();
            _list.Clear();
            foreach (VisualElement row in rows) _list.Add(row);
        }

        /// <summary>Whether <paramref name="p"/> is installed; null while looking, also right after its install ended.</summary>
        private bool? Has(Program p) => _endedAt.ContainsKey(p) ? null : SetupState.Has(p);

        private static string Mark(bool? found, string missing) => found == null ? "" : found.Value ? "Ready" : missing;

        private VisualElement HelpersRow(StringBuilder said)
        {
            bool? ok = SetupState.Helpers;
            string note = ok == null ? "Looking…" : ok.Value ? "Included with Agen-Link" : HelperStore.Problem ?? "Agen-Link's helper files are missing.";
            said.Append("helpers ").Append(note).Append('\n');
            VisualElement row = Row("Helpers", ok == null ? "" : ok.Value ? "Ready" : "Problem", "Agen-Link helpers", note);
            return Item("Helpers", row);
        }

        private VisualElement AiGroup(StringBuilder said)
        {
            bool known = SetupState.Ais.All(p => Has(p) != null);
            bool any = SetupState.Ais.Any(p => Has(p) == true);
            string mark = any ? "Ready" : known ? "Needed" : "";
            said.Append("ai ").Append(mark).Append('\n');
            return Item("Ai", Row("Ai", mark, "An AI, pick one", "You need at least one. You can add the others later."));
        }

        private VisualElement ProgramRow(Program p, string name, string purpose, string mark, StringBuilder said)
        {
            Recipe r = Recipes.Install(p);
            string note = (purpose != null ? purpose + " · " : "") + "by " + r.Publisher + " · " + r.Size;
            VisualElement row = Row(p.ToString(), mark, name, note);
            if (mark == null) row.AddToClassList("setup-sub");
            VisualElement side = Box("setup-side");
            row.Add(side);
            VisualElement item = Item(p.ToString(), row);

            Installer.State state = _states[p];
            bool? found = Has(p);
            said.Append(p).Append(' ').Append(state).Append(' ').Append(found).Append(' ').Append(mark);

            if (state == Installer.State.Running && Installer.Stopping(p))
            {
                // Told to end, and not gone yet. Nearly always over in a moment.
                side.Add(Text("Stopping…", "setup-status"));
                side.Add(DetailsButton(p));
                string problem = Installer.StopProblem(p);
                if (problem != null) item.Add(Text(problem, "setup-reason bad wrap"));
                said.Append(" stopping ").Append(problem);
            }
            else if (state == Installer.State.Running)
            {
                DateTime? started = Installer.StartedAt(p);
                TimeSpan took = started.HasValue ? DateTime.UtcNow - started.Value : TimeSpan.Zero;
                if (took < TimeSpan.Zero) took = TimeSpan.Zero;
                string time = ((int)took.TotalMinutes).ToString(CultureInfo.InvariantCulture) + ":" + took.Seconds.ToString("00", CultureInfo.InvariantCulture);
                side.Add(Text("Installing… " + time, "setup-status"));
                side.Add(DetailsButton(p));
                side.Add(Named(Button(null, "Stop", "btn", () => { Installer.Stop(p); Redraw(); }, "Stops the install and everything it started."), "stop-" + p));
                said.Append(' ').Append(time);
            }
            // A run that ended with 0 but whose program the last look didn't find failed as well.
            else if ((state == Installer.State.Failed && found != true) || (state == Installer.State.Done && found == false))
            {
                side.Add(Text("Didn't install", "setup-status bad"));
                side.Add(InstallButton(p, "Try again"));
                side.Add(DetailsButton(p));
                side.Add(Named(Button(null, "Download page", "btn quiet", () => OpenPage(r.Page), "Opens " + r.Page + " in your browser."), "page-" + p));
                string reason = Reason(Installer.Log(p, found == true));
                if (reason.Length > 0) item.Add(Text(reason, "setup-reason bad wrap"));
                said.Append(' ').Append(reason);
            }
            else if (found == null)
            {
                side.Add(Text("Looking…", "setup-status hint"));
            }
            else if (found.Value)
            {
                side.Add(Text("Installed", "setup-status ok"));
                string newer = SetupState.Ais.Contains(p) ? UpdateCard.Label(AgeOf(p)) : null;
                if (newer != null)
                {
                    side.Add(Text(newer, "setup-status hint"));
                    said.Append(' ').Append(newer);
                }
            }
            else
            {
                side.Add(InstallButton(p, "Install"));
            }

            if (_errors.TryGetValue(p, out string error))
            {
                item.Add(Text(error, "setup-reason bad wrap"));
                said.Append(' ').Append(error);
            }
            if (_details.Contains(p))
            {
                string log = Tail(Installer.Log(p, found != false));
                item.Add(Box("setup-log", Text(log.Length > 0 ? log : "Nothing written yet.", "code-text wrap")));
                said.Append(' ').Append(log);
            }
            said.Append('\n');
            return item;
        }

        private static VisualElement Item(string id, VisualElement row)
        {
            VisualElement item = Box("setup-item", row);
            item.name = "row-" + id;
            return item;
        }

        private static VisualElement Row(string id, string mark, string name, string note)
        {
            VisualElement main = Box("setup-main", Text(name, "setup-name"), Text(note, "setup-note wrap"));
            VisualElement row = Box("setup-row");
            if (mark != null)
            {
                Label m = Text(mark, "setup-mark");
                m.EnableInClassList("ok", mark == "Ready");
                m.EnableInClassList("bad", mark == "Needed" || mark == "Problem");
                row.Add(m);
            }
            row.Add(main);
            return row;
        }

        private Button InstallButton(Program p, string label)
        {
            Recipe r = RecipeFor(p);
            Button b = Button(null, label, p == Program.Node ? "btn primary" : "btn", () => Install(p), Tooltip(p, Recipes.Install(p)));
            b.SetEnabled(r != null && r.Script != null);
            return Named(b, "install-" + p);
        }

        private Button DetailsButton(Program p)
        {
            string label = _details.Contains(p) ? "Hide details" : "Details";
            return Named(Button(null, label, "btn quiet", () =>
            {
                if (!_details.Remove(p)) _details.Add(p);
                Redraw();
            }, "Shows what the install printed."), "details-" + p);
        }

        private static Button Named(Button b, string name)
        {
            b.name = name;
            return b;
        }

        private void Install(Program p)
        {
            _errors.Remove(p);
            try { Installer.Start(p, RecipeFor(p)); }
            catch (Exception e) { _errors[p] = "The install couldn't start: " + e.Message; }
            Redraw();
        }

        private void Redraw()
        {
            _drawn = null;
            Refresh();
        }

        private void StartChatting()
        {
            if (!SetupState.Ready) return;
            string id = PickAi(BridgeSettings.ChatCli, p => SetupState.Has(p) == true);
            BridgeSettings.ChatCli = id;
            if (!SetupState.Ais.Any(p => IdOf(p) == BridgeSettings.TerminalCli && SetupState.Has(p) == true))
                BridgeSettings.TerminalCli = id;
            _start?.Invoke();
        }

        private static string IdOf(Program p) =>
            p == Program.Claude ? "claude" : p == Program.Codex ? "codex" : p == Program.Antigravity ? "antigravity" : null;

        /// <summary>Why a run failed, in its own words: its "Failed:" line, else its last line.</summary>
        internal static string Reason(string log)
        {
            string[] lines = log.Replace("\r", "").Split('\n').Where(l => l.Trim().Length > 0).ToArray();
            for (int i = lines.Length - 1; i >= 0; i--)
                if (lines[i].StartsWith("Failed: ", StringComparison.Ordinal)) return lines[i].Substring("Failed: ".Length).Trim();
            return lines.Length > 0 ? lines[lines.Length - 1].Trim() : "";
        }

        private static string Tail(string log)
        {
            string[] lines = log.Replace("\r", "").TrimEnd('\n').Split('\n');
            if (lines.Length == 1 && lines[0].Length == 0) return "";
            return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - LogLines)));
        }
    }
}
