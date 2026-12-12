using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using AgenLink.Cli;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.Chat
{
    /// <summary>The Chat tab. Shows the conversation, or what is needed before there can be one.</summary>
    internal sealed class ChatView : VisualElement
    {
        private const string StylePath = "Packages/com.hardikbasera.agenlink/Editor/Chat/ChatView.uss";

        private readonly ChatModel _model = new ChatModel();
        private readonly ChatThread _thread;
        private readonly ChatComposer _composer;
        private readonly VisualElement _head, _setup, _pop, _drop;
        private readonly Label _title, _unity;
        private readonly Button _account;
        private ChatClient _client;
        private bool _started;
        private string _setupShown;

        public ChatView()
        {
            AddToClassList("chat");
            EnableInClassList("light", !EditorGUIUtility.isProSkin);
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (sheet != null) styleSheets.Add(sheet);

            _title = Text("", "title");
            _unity = Text("", "hint conn");
            _account = Button("person", null, "btn icon-only", null, "Account");
            _account.clicked += () => Open(_account, true, m => ChatMenus.FillAccount(m, _model, Send, Close));
            Add(_head = Box("head", _title, _unity, _account, Button("pen", "New chat", "btn", () => Send(new JObject { ["t"] = "newChat" }))));
            Add(_setup = Box("setup"));
            Add(_thread = new ChatThread(_model, Send, text => _composer.SetDraft(text)));
            Add(_composer = new ChatComposer(_model, Send,
                at => Open(at, false, m => ChatMenus.FillAdd(m, _composer.Attach, Close)),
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

            _model.Reset = () => { if (_model.Items.Count == 0) ChatUndo.Clear(); else if (!_model.Busy) ChatUndo.End(); _thread.Rebuild(); Refresh(); };
            _model.ItemChanged = (item, isNew) =>
            {
                if (isNew && item.Kind == "user") ChatUndo.Begin(item.Id);
                if (isNew && item.Kind == "turn") ChatUndo.End();
                _thread.Changed(item, isNew);
            };
            ChatUndo.Changed = _thread.RefreshChanges;
            _model.SessionChanged = Refresh;
            _model.Rejected = (why, command) => _composer.Restore(why, command);
            _thread.Rebuild();
            Refresh();
        }

        /// <summary>Called whenever the tab is visible. Connects once, and not again after a failure until asked.</summary>
        public void EnsureStarted()
        {
            if (_started) return;
            _started = true;
            if (!ChatHostLauncher.Alive() || BridgeSettings.ChatHostPort == 0)
            {
                _model.Phase = "starting";
                Refresh();
                if (!ChatHostLauncher.Start(CliRegistry.Find("claude"), out string error)) { Fail(error); return; }
            }
            _client = new ChatClient { OnEvent = _model.Apply, OnDisconnected = () => Fail("The chat helper stopped.") };
            if (!_client.Connect(BridgeSettings.ChatHostPort, BridgeSettings.ChatHostToken, out string why)) { ChatHostLauncher.Stop(); Fail(why); }
        }

        /// <summary>Lets go of the helper but leaves it running, so a recompile doesn't interrupt the conversation.</summary>
        public void Detach() => _client?.Disconnect();

        private void Fail(string error)
        {
            _model.Phase = "offline";
            _model.Error = error;
            Refresh();
        }

        private void Send(JObject command) => _client?.Send(command.ToString(Newtonsoft.Json.Formatting.None));

        private void Retry()
        {
            if (_model.Phase != "offline") { Send(new JObject { ["t"] = "restart" }); return; }
            _client?.Disconnect();
            ChatHostLauncher.Stop();
            _started = false;
            EnsureStarted();
        }

        private void Refresh()
        {
            string phase = _model.Phase;
            if (_model.Email.Length > 0 && BridgeSettings.ChatLastEmail != _model.Email) BridgeSettings.ChatLastEmail = _model.Email;
            bool talking = phase == "ready" || _model.Busy, hasChat = _model.Items.Count > 0;
            // A problem in the middle of a conversation sits above the message box and leaves the conversation readable.
            bool setup = !talking && !(hasChat && (phase == "error" || phase == "offline" || phase == "starting"));
            Show(_setup, setup || !talking);
            _setup.EnableInClassList("inline", !setup);
            Show(_thread, !setup);
            Show(_composer, talking);
            Show(_head, !setup);
            _title.text = _model.Title.Length > 0 ? _model.Title : "New chat";
            _unity.text = _model.Unity == "missing" ? "Not connected to Unity" : _model.Unity == "ok" ? "Connected to Unity" : "";
            _unity.EnableInClassList("bad", _model.Unity == "missing");
            _account.tooltip = _model.Email.Length > 0 ? "Signed in as " + _model.Email : "Account";
            _composer.Refresh();
            if (!talking) DrawSetup();
            else _setupShown = null;
        }

        private static void Show(VisualElement e, bool on) => e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;

        private void DrawSetup()
        {
            string state = _model.Phase + "|" + _model.Error + "|" + _model.LoginUrl;
            if (_setupShown == state) return; // redrawing would wipe a half-typed code
            _setupShown = state;
            _setup.Clear();
            if (_setup.ClassListContains("inline") || _model.Phase == "offline" || _model.Phase == "error" || _model.Phase == "starting")
            {
                if (_model.Phase == "starting") { _setup.Add(Text("Connecting to Claude", "card-detail")); return; }
                _setup.Add(Text(_model.Error.Length > 0 ? _model.Error : "The chat isn't running.", "card-detail wrap"));
                _setup.Add(Box("buttons", Button(null, "Restart", "btn primary", Retry)));
                return;
            }
            VisualElement col = Box("setup-col");
            _setup.Add(col);
            if (_model.Phase == "signingIn")
            {
                col.Add(Text("Finish signing in", "empty-title wrap"));
                col.Add(Text("Your browser should be open. Sign in there, then come back. If it picks the wrong account, sign out at claude.ai first.", "empty-sub wrap"));
                string url = _model.LoginUrl;
                if (url.Length > 0)
                {
                    col.Add(Text("Browser didn't open, or it gave you a code?", "card-detail wrap"));
                    var code = new TextField { isPasswordField = true, tooltip = "Code from the browser" };
                    code.AddToClassList("code-field");
                    col.Add(Box("buttons", Button(null, "Open the page", "btn", () => Application.OpenURL(url)), Button("copy", "Copy link", "btn", () => EditorGUIUtility.systemCopyBuffer = url)));
                    col.Add(Box("buttons", code, Button(null, "Use code", "btn", () => { if (code.value.Trim().Length > 0) Send(new JObject { ["t"] = "signInCode", ["code"] = code.value.Trim() }); })));
                }
                col.Add(Box("buttons", Button(null, "Cancel", "btn quiet", () => Send(new JObject { ["t"] = "cancelSignIn" }))));
                return;
            }
            void SignIn(string email, bool api) => Send(new JObject { ["t"] = "signIn", ["email"] = email, ["console"] = api });
            string last = BridgeSettings.ChatLastEmail;
            col.Add(Text("Sign in to Claude", "empty-title wrap"));
            col.Add(Text("Your browser will open. Agen-Link never sees your password.", "empty-sub wrap"));
            if (_model.Error.Length > 0) col.Add(Text(_model.Error, "bad wrap setup-error"));
            if (last.Length > 0)
            {
                col.Add(Box("buttons", Button(null, "Sign in as " + last, "btn primary", () => SignIn(last, false))));
                col.Add(Box("buttons", Button(null, "Use a different account", "btn", () => SignIn("", false))));
            }
            else col.Add(Box("buttons", Button(null, "Sign in", "btn primary", () => SignIn("", false))));
            col.Add(Box("buttons", Button(null, "Use an API account instead", "btn quiet", () => SignIn("", true))));
        }

        /// <summary>Assets arrive as both an object and a path, so paths are only used when there are no objects.</summary>
        internal void Dropped(UnityEngine.Object[] objects, string[] paths)
        {
            if (objects != null && objects.Length > 0) _composer.Attach(objects.Where(o => o != null).Select(o => (Func<JObject>)(() => ChatAttachments.FromObject(o))));
            else if (paths != null) _composer.Attach(paths.Select(p => (Func<JObject>)(() => ChatAttachments.FromFile(p))));
        }

        // ---- menus ----
        private void FillModel(VisualElement menu) => ChatMenus.FillModel(menu, _model, Send, Close);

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
