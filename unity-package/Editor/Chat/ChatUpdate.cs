using System;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using AgenLink.Setup;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Chat
{
    /// <summary>
    /// The quiet line above the message box that says the chat's AI program is out of date, with Update and Not now,
    /// and that shows an update while it runs and how it ended. The rules are in <see cref="UpdateCard"/> and the
    /// steps in <see cref="UpdateFlow"/>; this only draws them and connects them to the chat.
    /// </summary>
    internal sealed class ChatUpdate : VisualElement
    {
        /// <summary>What is known about one AI program, for the card.</summary>
        public sealed class Facts
        {
            public Age Age;
            public string Installed, Command;
            public Latest Latest;
            public bool CanUpdate;
        }

        // An update in progress is remembered for this Editor session, so it goes on after a script recompile.
        private const string FlowKey = "AgenLink.Update.Flow", ProgramKey = "AgenLink.Update.Program";

        private readonly ChatModel _model;
        private readonly Action<JObject> _send;
        private readonly Func<Program, Facts> _facts;
        private readonly Func<Program, UpdateFlow.Ports> _ports;
        private UpdateFlow _flow;
        private Program _program;
        private UpdateCard.Card _card;

        internal readonly Label Line;
        internal readonly Button UpdateButton, NotNowButton, CopyButton, OkButton;

        public ChatUpdate(ChatModel model, Action<JObject> send, Func<Program, Facts> facts = null, Func<Program, UpdateFlow.Ports> ports = null)
        {
            _model = model;
            _send = send;
            _facts = facts ?? RealFacts;
            _ports = ports ?? RealPorts;

            AddToClassList("setup");
            AddToClassList("inline");
            Add(Line = Text("", "card-detail wrap"));
            Add(Box("buttons",
                UpdateButton = Button(null, "Update", "btn primary", ClickUpdate),
                CopyButton = Button(null, "Copy", "btn primary", () => { if (_card?.Command != null) EditorGUIUtility.systemCopyBuffer = _card.Command; }),
                NotNowButton = Button(null, "Not now", "btn", ClickNotNow),
                OkButton = Button(null, "OK", "btn", ClickOk)));
            Show(this, false);

            // An update that was running before a recompile goes on here.
            string kept = SessionState.GetString(FlowKey, "");
            if (kept.Length == 0) return;
            _program = (Program)SessionState.GetInt(ProgramKey, 0);
            _flow = new UpdateFlow(Ports(_program), JsonUtility.FromJson<UpdateFlow.Memory>(kept));
            if (!_flow.Busy) Drop();
        }

        /// <summary>Whether an update is running.</summary>
        public bool Busy => _flow != null && _flow.Busy;

        /// <summary>"Update available" for beside the AI's name, when a newer version is out and no card says so.</summary>
        public string Label { get; private set; }

        internal bool Showing => Shown(this);

        internal static bool Shown(VisualElement e)
        {
            for (VisualElement x = e; x != null; x = x.parent)
                if (x.style.display.value == DisplayStyle.None) return false;
            return true;
        }

        internal static Program? ProgramOf(string cli) =>
            cli == "claude" ? Program.Claude : cli == "codex" ? Program.Codex : cli == "antigravity" ? Program.Antigravity : (Program?)null;

        private static string NotNowKey(Program p) => VersionCheck.KeyPrefix + p + ".NotNow";

        /// <summary>Tests: forgets a running update and every "Not now".</summary>
        internal static void Forget()
        {
            SessionState.EraseString(FlowKey);
            SessionState.EraseInt(ProgramKey);
            foreach (Program p in SetupState.Ais) EditorPrefs.DeleteKey(NotNowKey(p));
        }

        /// <summary>
        /// Moves a running update one step on, then draws. With <paramref name="allowed"/> false nothing is shown,
        /// but a running update still goes on.
        /// </summary>
        public void Refresh(bool allowed = true)
        {
            if (Busy)
            {
                _flow.Tick();
                Keep();
            }
            Label = null;
            if (!allowed) { Show(this, false); return; }

            if (Busy)
            {
                Draw(_flow.M.Step == UpdateFlow.Step.WaitingForReply
                    ? "Updating " + _flow.M.Name + " as soon as this reply is finished."
                    : _flow.M.Step == UpdateFlow.Step.Checking ? "Updated " + _flow.M.Name + ". Reading its new version…"
                    : "Updating " + _flow.M.Name + "… The chat is paused until it's done.");
                return;
            }
            if (_flow != null && _flow.Message != null)
            {
                Draw(_flow.Message, OkButton);
                return;
            }

            Program? p = ProgramOf(_model.CliId);
            bool talking = _model.Phase == "ready" || _model.Busy;
            Facts f = p == null || !talking ? null : _facts(p.Value);
            _card = f == null ? null : UpdateCard.Build(p.Value, f.Age, f.Installed, f.Latest, f.CanUpdate, f.Command,
                EditorPrefs.GetString(NotNowKey(p.Value), ""), _model.Phase == "waiting");
            if (_card == null)
            {
                Label = f == null ? null : UpdateCard.Label(f.Age);
                Show(this, false);
                return;
            }
            if (_card.Command == null) Draw(_card.Text, UpdateButton, NotNowButton);
            else Draw(_card.Text + " To update it, run this in a terminal: " + _card.Command, CopyButton, NotNowButton);
        }

        private void Draw(string text, params Button[] buttons)
        {
            Line.text = text;
            foreach (Button b in new[] { UpdateButton, CopyButton, NotNowButton, OkButton }) Show(b, Array.IndexOf(buttons, b) >= 0);
            Show(this, true);
        }

        internal void ClickUpdate()
        {
            Program? p = ProgramOf(_model.CliId);
            if (p == null || Busy) return;
            _program = p.Value;
            _flow = new UpdateFlow(Ports(_program));
            _flow.Begin(Recipes.NameOf(_program), _facts(_program)?.Installed);
            Keep();
            Refresh();
        }

        internal void ClickNotNow()
        {
            Program? p = ProgramOf(_model.CliId);
            if (p != null && _card != null) EditorPrefs.SetString(NotNowKey(p.Value), _card.Version);
            Refresh();
        }

        internal void ClickOk()
        {
            _flow = null;
            Drop();
            Refresh();
        }

        private void Keep()
        {
            if (!Busy) { Drop(); return; }
            SessionState.SetString(FlowKey, JsonUtility.ToJson(_flow.M));
            SessionState.SetInt(ProgramKey, (int)_program);
        }

        private static void Drop()
        {
            SessionState.EraseString(FlowKey);
            SessionState.EraseInt(ProgramKey);
        }

        /// <summary>The chat's side of an update, added to what <see cref="_ports"/> gives for the program.</summary>
        private UpdateFlow.Ports Ports(Program p)
        {
            UpdateFlow.Ports ports = _ports(p);
            ports.ReplyRunning = () => _model.Busy;
            ports.ChatUsesIt = () => ProgramOf(_model.CliId) == p && _model.Phase != "offline";
            ports.Pause = () => _send(new JObject { ["t"] = "pause" });
            ports.Restart = () => _send(new JObject { ["t"] = "restart" });
            return ports;
        }

        private static Facts RealFacts(Program p)
        {
            Age age = VersionCheck.For(p, out string installed, out Latest latest);
            var facts = new Facts { Age = age, Installed = installed, Latest = latest };
            if (age != Age.Clearly) return facts;   // nothing else is asked for
            string exe = VersionCheck.PathOf(p);
            Recipe recipe = Recipes.Update(p, exe);
            facts.CanUpdate = recipe != null && recipe.Script != null;
            facts.Command = Recipes.ManualCommand(p, exe);
            return facts;
        }

        private static UpdateFlow.Ports RealPorts(Program p) => new UpdateFlow.Ports
        {
            // The Terminal tab's session is the user's: it is never closed for them.
            TerminalRunsIt = () => Terminal.PtyHostLauncher.HostAlive() && ProgramOf(BridgeSettings.TerminalCli) == p,
            Install = () => Installer.Start(p, Recipes.Update(p, VersionCheck.PathOf(p))),
            RunState = () => Installer.RunState(p),
            CheckNow = VersionCheck.CheckNow,
            Installed = () => { VersionCheck.For(p, out string version, out _); return version; },
            Reason = () => SetupView.Reason(Installer.Log(p)),
        };

        private static void Show(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
    }
}
