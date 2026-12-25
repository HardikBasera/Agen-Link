using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using AgenLink.Cli;
using AgenLink.Handover;
using AgenLink.Setup;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Chat
{
    /// <summary>The Chat tab. Shows the conversation, or what is needed before there can be one.</summary>
    internal sealed class ChatView : VisualElement
    {
        private static readonly string StylePath = PackageFiles.Asset("Editor/Chat/ChatView.uss");

        private readonly ChatModel _model = new ChatModel();
        private readonly ChatThread _thread;
        private readonly ChatComposer _composer;
        private readonly ChatRecord _record; // what this chat is told of the work with another AI, and its own record
        private readonly HandoverLine _line;
        private readonly ChatUpdate _upd; // "your AI is out of date", and an update while it runs
        private readonly VisualElement _head, _setup, _update, _pop, _drop;
        private readonly Label _title, _unity, _newer;
        private readonly Button _account;
        private ChatClient _client;
        private bool _started, _updateWaiting;
        private int _attempt; // a start still waiting for Node is dropped when a newer one begins
        private string _setupShown, _theme;
        private readonly SetupView _needs; // what to install, while something required is missing
        private bool _wanted;              // the tab asked to start while something was missing
        private HelperStart _move;         // what a new helper starts with (after an update, or back to an AI), until it is ready
        private bool _here;                // the chat is in the window the user is working in

        public ChatView()
        {
            AddToClassList("chat");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (sheet != null) styleSheets.Add(sheet);

            _record = new ChatRecord(_model);
            _title = Text("", "title");
            _unity = Text("", "hint conn");
            _account = Button("person", null, "btn icon-only", null, "Account");
            _account.clicked += () => Open(_account, true, m => ChatMenus.FillAccount(m, _model, Send, Close));
            Add(_head = Box("head", _title, _newer = Text("", "hint conn"), _unity, _account, Button("pen", "New chat", "btn", () => { _record.NewChat(); Send(new JObject { ["t"] = "newChat" }); }, HandoverSays.NewChat)));
            Add(_setup = Box("setup"));
            Add(_needs = new SetupView(null));
            Add(_thread = new ChatThread(_model, Send, text => _composer.SetDraft(text), () => _record.Message, SwitchAi));
            Add(_update = Box("setup inline", Text(UpdatedNotice, "card-detail wrap"), Box("buttons", Button(null, "Restart chat", "btn primary", RestartForUpdate))));
            Add(_upd = new ChatUpdate(_model, Send));
            Add(_line = new HandoverLine(_model, _record));
            Add(_composer = new ChatComposer(_model, SendMessage,
                at => Open(at, false, m => ChatMenus.FillAdd(m, _model.Ai, _composer.Attach, Close)),
                at => Open(at, false, m => ChatMenus.FillMode(m, _model, Send, Close)),
                at => Open(at, false, FillModel)));
            Add(_drop = Box("drop", Text("Drop to add to your message", "drop-text")));
            _drop.pickingMode = PickingMode.Ignore;
            Show(_drop, false);
            RegisterCallback<DragUpdatedEvent>(_ => { bool ok = _model.Phase == "ready" || _model.Busy; DragAndDrop.visualMode = ok ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected; Show(_drop, ok); });
            RegisterCallback<DragLeaveEvent>(e => { if (e.target == this) Show(_drop, false); });
            RegisterCallback<DragExitedEvent>(_ => Show(_drop, false));
            RegisterCallback<DragPerformEvent>(_ => { Show(_drop, false); if (_model.Phase != "ready" && !_model.Busy) return; DragAndDrop.AcceptDrag(); Dropped(DragAndDrop.objectReferences, DragAndDrop.paths); });
            ChatAttachments.DeleteOld();
            Add(_pop = Box("pop-back"));
            _pop.style.display = DisplayStyle.None;
            _pop.RegisterCallback<PointerDownEvent>(e => { if (e.target == _pop) Close(); });
            RegisterCallback<KeyDownEvent>(e => { if (e.keyCode == KeyCode.Escape && _pop.style.display == DisplayStyle.Flex) { Close(); e.StopPropagation(); } }, TrickleDown.TrickleDown);

            _record.Redraw = () => { _line.Draw(); _thread.RefreshEmpty(); };
            _model.Reset = () => { KeepOrClearUndo(_model); _record.Opened(); _thread.Rebuild(); Refresh(); };
            _model.ItemChanged = (item, isNew) =>
            {
                if (isNew && item.Kind == "user") ChatUndo.Begin(item.Id);
                // Claude keeps transcripts that History reads; for the others, History gets a line of our own.
                if (isNew && item.Kind == "user" && _model.Items.Count == 1 && _model.CliId != "claude") History.SessionLog.Append(ConfigBuilder.ProjectRoot(), _model.CliId);
                if (isNew && item.Kind == "turn") ChatUndo.End();
                if (isNew) _record.Item(item);
                _thread.Changed(item, isNew);
            };
            ChatUndo.Changed = () => { _thread.RefreshChanges(); _record.UndoChanged(); };
            RegisterCallback<AttachToPanelEvent>(_ => HandoverHost.Changed += _record.Changed);
            RegisterCallback<DetachFromPanelEvent>(_ => HandoverHost.Changed -= _record.Changed);
            schedule.Execute(LookWhenBack).Every(500);
            schedule.Execute(ApplyTheme).Every(1000); // Unity's theme can be switched while the chat is open
            _model.SessionChanged = () => { _move = MoveStillPending(_move, _model.Phase); Refresh(); MoveToUpdatedHelper(); };
            schedule.Execute(CheckSetup).Every(500);
            schedule.Execute(() => { bool was = _upd.Busy; _upd.Refresh(_needs.style.display.value == DisplayStyle.None); ShowNewer(); if (was != _upd.Busy) Refresh(); }).Every(1000);
            _model.Rejected = (why, command) => { _record.Rejected(); _composer.Restore(why, command); };
            _thread.Rebuild();
            Refresh();
        }

        /// <summary>
        /// A new snapshot: an empty one is a new conversation, which forgets the last reply's undo. A helper that took
        /// over after an update brings the old items, so the undo card stays.
        /// </summary>
        internal static void KeepOrClearUndo(ChatModel model)
        {
            if (model.Items.Count == 0) ChatUndo.Clear();
            else if (!model.Busy) ChatUndo.End();
        }

        internal const string UpdatedNotice = "Agen-Link was updated. Restart the chat to finish. This starts a new conversation.";

        internal enum UpdateStep { Restart, Continue, AskFirst }

        /// <summary>What a new helper starts with: a conversation to continue and the items to show again.</summary>
        internal sealed class HelperStart
        {
            public string Conversation;
            public JArray Items;
        }

        /// <summary>
        /// What Restart starts once the chat stopped. When a move to an updated helper never got going, the same
        /// conversation and items again, so nothing on screen is lost; otherwise null, a new chat. While a helper still
        /// runs, Restart asks it instead, so this is null too.
        /// </summary>
        internal static HelperStart RetryStart(HelperStart move, string phase) => phase == "offline" ? move : null;

        /// <summary>A move to an updated helper is over once the new helper is ready.</summary>
        internal static HelperStart MoveStillPending(HelperStart move, string phase) => phase == "ready" ? null : move;

        /// <summary>
        /// Whether the tab shows the setup list: only once every lookup answered and something required is missing. After
        /// a script recompile nothing is known for a moment, and a helper that still runs means setup was done.
        /// </summary>
        internal static bool ShowSetup(bool known, bool ready, bool helperAlive) => known && !ready && !helperAlive;

        /// <summary>Whether the chat may start: everything is there, or a helper still runs from before a recompile.</summary>
        internal static bool StartNow(bool ready, bool helperAlive) => ready || helperAlive;

        /// <summary>A helper from before a script recompile that the chat can connect to again.</summary>
        private static bool HelperRunning => BridgeSettings.ChatHostPort != 0 && ChatHostLauncher.Alive();

        /// <summary>
        /// How the chat moves to an updated helper. Nothing sent yet: just restart. Otherwise the new helper continues the
        /// conversation, which needs its id; a helper from v0.4.5 never gives one, so the user decides when to start anew.
        /// </summary>
        internal static UpdateStep NextUpdateStep(ChatModel model)
        {
            if (!model.Items.Any(i => i.Kind == "user")) return UpdateStep.Restart;
            return model.Conversation.Length > 0 ? UpdateStep.Continue : UpdateStep.AskFirst;
        }

        /// <summary>Its tab was chosen, or another one.</summary>
        public void Show(bool show)
        {
            bool hidden = style.display == DisplayStyle.None;
            if (!show && !hidden) _thread.KeepPlace();
            style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (show && hidden) _thread.BackToPlace();
        }

        /// <summary>Called whenever the tab is visible. Connects once, and not again after a failure until asked.</summary>
        public void EnsureStarted()
        {
            if (_started) return;
            bool running = HelperRunning;
            if (!StartNow(SetupState.Ready, running))
            {
                // Starts as soon as everything is there. Until the lookups answer, the tab says it is connecting;
                // then, if something is missing, it shows what to install.
                _wanted = true;
                if (_model.Phase == "offline" && _model.Error.Length == 0) _model.Phase = "starting";
                SetupState.KeepLooking();
                Refresh();
                return;
            }
            _started = true;
            if (!running) StartHelper(_move?.Conversation, _move?.Items);
            else Connect();
        }

        /// <summary>
        /// Work may have been done elsewhere, in the Terminal for example, while the user was in another window or tab. Looked up
        /// when they come back to the chat, not all the time.
        /// </summary>
        private void LookWhenBack()
        {
            VisualElement root = EditorWindow.focusedWindow == null ? null : EditorWindow.focusedWindow.rootVisualElement;
            bool here = false;
            if (root != null && style.display.value != DisplayStyle.None)
                for (VisualElement e = this; e != null && !here; e = e.parent) here = e == root;
            if (here && !_here && _started) _record.Look();
            _here = here;
        }

        /// <summary>
        /// Starts a helper and connects to it. Right after Unity starts, Node's version may still be being checked; the chat
        /// then stays on "Connecting" until the answer is in, instead of giving up.
        /// </summary>
        private void StartHelper(string resume, JArray restore = null)
        {
            int attempt = ++_attempt;
            _updateWaiting = false;
            _model.Phase = "starting";
            Refresh();
            ChatHostLauncher.StartWhenReady(CliRegistry.Find(BridgeSettings.ChatCli), resume,
                error => { if (error != null) Fail(error); else Connect(); },
                () => attempt == _attempt, restore);
        }

        private void Connect()
        {
            _client = new ChatClient { OnEvent = _model.Apply, OnDisconnected = () => Fail("The chat helper stopped.") };
            if (!_client.Connect(BridgeSettings.ChatHostPort, BridgeSettings.ChatHostToken, out string why)) { ChatHostLauncher.Stop(); Fail(why); }
        }

        /// <summary>
        /// After an Agen-Link update the running helper is the old one. Once no reply is running, a new helper takes over
        /// and continues the same conversation, showing the same items. See <see cref="NextUpdateStep"/>.
        /// </summary>
        private void MoveToUpdatedHelper()
        {
            string phase = _model.Phase;
            if (_client == null || _model.Busy || phase == "starting" || phase == "signingIn" || phase == "offline") return;
            if (!ChatHostLauncher.Outdated()) return;
            UpdateStep step = NextUpdateStep(_model);
            if (step == UpdateStep.AskFirst)
            {
                if (!_updateWaiting) { _updateWaiting = true; Refresh(); }   // the old helper keeps working until then
                return;
            }
            _move = step == UpdateStep.Continue
                ? new HelperStart { Conversation = _model.Conversation, Items = new JArray(_model.Items.Select(i => i.Data)) }
                : null;
            _client.Disconnect();
            ChatHostLauncher.Stop();
            StartHelper(_move?.Conversation, _move?.Items);
        }

        /// <summary>Shows what to install while something required is missing, and starts the chat once it is all there.</summary>
        private void CheckSetup()
        {
            if (_started || style.display == DisplayStyle.None) return;
            SetupState.KeepLooking();
            bool shown = _needs.style.display == DisplayStyle.Flex;
            if (shown != NeedsSetup) Refresh();
            if (_wanted && SetupState.Ready) { _wanted = false; EnsureStarted(); }
        }

        // Only asked while the chat hasn't started.
        private bool NeedsSetup => ShowSetup(SetupState.Known, SetupState.Ready, HelperRunning) && !(_model.Phase == "ready" || _model.Busy);

        /// <summary>The user's go-ahead to leave a helper from v0.4.5 behind. The new helper starts a new conversation.</summary>
        private void RestartForUpdate()
        {
            _move = null;
            _client?.Disconnect();
            ChatHostLauncher.Stop();
            StartHelper(null);
        }

        /// <summary>Lets go of the helper but leaves it running, so a recompile doesn't interrupt the conversation.</summary>
        public void Detach() => _client?.Disconnect();

        private void Fail(string error)
        {
            _model.Phase = "offline";
            _model.Error = error;
            _record.Disconnected(ChatHostLauncher.Alive());
            Refresh();
        }

        /// <summary>The composer's commands; a message carries what waits for this AI.</summary>
        private void SendMessage(JObject command)
        {
            if ((string)command["t"] == "send") _record.Sending(command);
            Send(command);
        }

        private void Send(JObject command) => _client?.Send(command.ToString(Newtonsoft.Json.Formatting.None));

        private void Retry()
        {
            if (_model.Phase != "offline") { Send(new JObject { ["t"] = "restart" }); return; }
            HelperStart again = RetryStart(_move, _model.Phase);
            _client?.Disconnect();
            ChatHostLauncher.Stop();
            _started = true;
            StartHelper(again?.Conversation, again?.Items);
        }

        /// <summary>
        /// Another AI: the chat with it from earlier in this Editor session, else a new one. The helper runs one at a time, so the
        /// old one is let go, with whatever it had started.
        /// </summary>
        internal void SwitchAi(string id)
        {
            Close();
            if (id == _model.CliId) return;
            _record.Leave();
            _move = null;
            _client?.Disconnect();
            ChatHostLauncher.Stop();
            BridgeSettings.ChatCli = id;
            _model.Phase = "starting";
            _model.Clear();
            _move = _record.Back(id);
            Refresh();
            _started = false;
            EnsureStarted();
        }

        /// <summary>Colours follow the AI in use and Unity's own light or dark theme.</summary>
        private void ApplyTheme()
        {
            bool dark = EditorGUIUtility.isProSkin;
            string id = _model.CliId;
            if (_theme == id + dark) return;
            _theme = id + dark;
            EnableInClassList("light", !dark);
            foreach (CliProvider p in CliRegistry.All) EnableInClassList("ai-" + p.Id, p.Id == id);
            ChatMarkdown.CodeColor = id == "codex" ? (dark ? "#7FD8B4" : "#0A6E54") : id == "antigravity" ? (dark ? "#A8C7FA" : "#2A5BC4") : dark ? "#E9B872" : "#8A4B12";
            _thread.Rebuild(); // replies already on screen have the old colour written into their text
        }

        private Button OtherAi()
        {
            Button b = null;
            return b = Button(null, "Use a different AI", "btn quiet", () => Open(b, true, m => ChatMenus.FillAi(m, _model, SwitchAi)));
        }

        private void Refresh()
        {
            ApplyTheme();
            string phase = _model.Phase;
            if (_model.CliId == "claude" && _model.Email.Length > 0 && BridgeSettings.ChatLastEmail != _model.Email) BridgeSettings.ChatLastEmail = _model.Email;
            bool talking = phase == "ready" || _model.Busy, hasChat = _model.Items.Count > 0;
            bool needs = !_started && NeedsSetup;
            Show(_needs, needs);
            if (needs)
            {
                foreach (VisualElement e in new VisualElement[] { _setup, _thread, _composer, _update, _head, _line }) Show(e, false);
                _upd.Refresh(false);
                _setupShown = null;
                return;
            }
            // A problem in the middle of a conversation sits above the message box and leaves the conversation readable.
            bool setup = !talking && !(hasChat && InlineProblem(phase));
            Show(_setup, setup || !talking);
            _setup.EnableInClassList("inline", !setup);
            Show(_thread, !setup);
            Show(_composer, talking);
            Show(_update, _updateWaiting && talking && !_model.Busy);
            _upd.Refresh();
            ShowNewer();
            Show(_head, !setup);
            _title.text = _model.Title.Length > 0 ? _model.Title : "New chat";
            _unity.text = _model.Unity == "missing" ? "Not connected to Unity" : _model.Unity == "ok" ? "Connected to Unity" : "";
            _unity.EnableInClassList("bad", _model.Unity == "missing");
            _account.tooltip = _model.Email.Length > 0 ? "Signed in as " + _model.Email : "Account";
            _composer.Refresh();
            _line.Draw();
            if (!talking) DrawSetup();
            else _setupShown = null;
        }

        /// <summary>The small "Update available" beside the chat's title.</summary>
        private void ShowNewer()
        {
            _newer.text = _upd.Label ?? "";
            _newer.tooltip = _upd.Label == null ? "" : "A newer " + _model.Ai + " is out.";
            Show(_newer, _upd.Label != null);
        }

        /// <summary>Phases that sit above the message box and leave the conversation readable.</summary>
        internal static bool InlineProblem(string phase) => phase == "error" || phase == "offline" || phase == "starting" || phase == "paused";

        private static void Show(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;

        private void DrawSetup()
        {
            string state = _model.CliId + "|" + _model.Phase + "|" + _model.Error + "|" + _model.LoginUrl + "|" + _upd.Busy;
            if (_setupShown == state) return; // redrawing would wipe a half-typed code
            _setupShown = state;
            _setup.Clear();
            if (_model.Phase == "paused")
            {
                // Paused for an update. With no update running here (Unity was restarted in the middle), offer the way back.
                _setup.Add(Text(_model.Ai + " is paused for an update.", "card-detail wrap"));
                if (!_upd.Busy) _setup.Add(Box("buttons", Button(null, "Start the chat again", "btn primary", () => Send(new JObject { ["t"] = "restart" }))));
                return;
            }
            if (_setup.ClassListContains("inline") || _model.Phase == "offline" || _model.Phase == "error" || _model.Phase == "starting")
            {
                if (_model.Phase == "starting") { _setup.Add(Text("Connecting to " + _model.Ai, "card-detail")); return; }
                _setup.Add(Text(_model.Error.Length > 0 ? _model.Error : "The chat isn't running.", "card-detail wrap"));
                _setup.Add(Box("buttons", Button(null, "Restart", "btn primary", Retry), OtherAi()));
                return;
            }
            VisualElement col = Box("setup-col");
            _setup.Add(col);
            if (_model.Phase == "signingIn")
            {
                col.Add(Text("Finish signing in", "empty-title wrap"));
                col.Add(Text("Your browser should be open. Sign in there, then come back." + (_model.CliId == "claude" ? " If it picks the wrong account, sign out at claude.ai first." : ""), "empty-sub wrap"));
                string url = _model.LoginUrl;
                bool claude = _model.CliId == "claude";
                if (url.Length > 0)
                {
                    col.Add(Text(claude ? "Browser didn't open, or it gave you a code?" : "Browser didn't open?", "card-detail wrap"));
                    var code = new TextField { isPasswordField = true, tooltip = "Code from the browser" };
                    code.AddToClassList("code-field");
                    col.Add(Box("buttons", Button(null, "Open the page", "btn", () => Application.OpenURL(url)), Button("copy", "Copy link", "btn", () => EditorGUIUtility.systemCopyBuffer = url)));
                    if (claude) col.Add(Box("buttons", code, Button(null, "Use code", "btn", () => { if (code.value.Trim().Length > 0) Send(new JObject { ["t"] = "signInCode", ["code"] = code.value.Trim() }); })));
                }
                col.Add(Box("buttons", Button(null, "Cancel", "btn quiet", () => Send(new JObject { ["t"] = "cancelSignIn" }))));
                return;
            }
            void SignIn(string email, bool api) => Send(new JObject { ["t"] = "signIn", ["email"] = email, ["console"] = api });
            string last = _model.CliId == "claude" ? BridgeSettings.ChatLastEmail : ""; // only Claude's sign-in can be told which account
            col.Add(Text("Sign in to " + _model.Ai, "empty-title wrap"));
            col.Add(Text("Your browser will open. Agen-Link never sees your password.", "empty-sub wrap"));
            if (_model.Error.Length > 0) col.Add(Text(_model.Error, "bad wrap setup-error"));
            if (last.Length > 0)
            {
                col.Add(Box("buttons", Button(null, "Sign in as " + last, "btn primary", () => SignIn(last, false))));
                col.Add(Box("buttons", Button(null, "Use a different account", "btn", () => SignIn("", false))));
            }
            else col.Add(Box("buttons", Button(null, "Sign in", "btn primary", () => SignIn("", false))));
            if (_model.CliId == "claude") col.Add(Box("buttons", Button(null, "Use an API account instead", "btn quiet", () => SignIn("", true))));
            col.Add(Box("buttons", OtherAi()));
        }

        /// <summary>Assets arrive as both an object and a path, so paths are only used when there are no objects.</summary>
        internal void Dropped(UnityEngine.Object[] objects, string[] paths)
        {
            if (objects != null && objects.Length > 0) _composer.Attach(objects.Where(o => o != null).Select(o => (Func<JObject>)(() => ChatAttachments.FromObject(o))));
            else if (paths != null) _composer.Attach(paths.Select(p => (Func<JObject>)(() => ChatAttachments.FromFile(p))));
        }

        // ---- menus ----
        private void FillModel(VisualElement menu)
        {
            ChatMenus.FillAi(menu, _model, SwitchAi);
            ChatMenus.FillModel(menu, _model, Send, Close);
        }

        private void Open(VisualElement at, bool below, Action<VisualElement> fill)
        {
            _pop.Clear();
            var menu = new ScrollView(ScrollViewMode.Vertical);
            menu.AddToClassList("pop");
            Rect r = this.WorldToLocal(at.worldBound);
            float width = Mathf.Min(310, layout.width - 16);
            menu.style.width = width;
            menu.style.left = Mathf.Clamp(r.center.x > layout.width / 2 ? r.xMax - width : r.xMin, 8, Mathf.Max(8, layout.width - width - 8));
            if (below) menu.style.top = r.yMax + 6; else menu.style.bottom = layout.height - r.yMin + 6;
            menu.style.maxHeight = layout.height * 0.66f;
            fill(menu);
            _pop.Add(menu);
            Show(_pop, true);
        }

        private void Close()
        {
            Show(_pop, false);
            _pop.Clear();
            _composer.FocusInput();
        }
    }
}
