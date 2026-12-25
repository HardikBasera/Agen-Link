using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using UnityEditor;
using UnityEngine;
using AgenLink.Terminal;
using AgenLink.History;

namespace AgenLink
{
    /// <summary>
    /// The Agen-Link editor window: runs the real `claude` CLI in an embedded Terminal next to your
    /// project, with a Unity MCP bridge giving Claude a live view of the Editor.
    /// Tabs: Terminal | History | Analysis | GitHub | Neuron | Memory | Settings.
    /// </summary>
    public class AgenLinkWindow : EditorWindow
    {
        private static readonly string[] Tabs = { "Terminal", "History", "Analysis", "GitHub", "Neuron", "Memory", "Settings" };
        private const int MemoryTab = 5, SettingsTab = 6;
        private double _nextCount;   // when to count the notes that wait for the user again

        // ----- persisted across domain reloads -----
        [SerializeField] private int _tab;
        // 1 since the Memory tab took the place before Settings. A window saved earlier counts its tabs the old way.
        [SerializeField] private int _tabsVersion;

        // ----- transient -----
        private Vector2 _tabScroll;

        // chat tab (takes the place of the terminal tab when chosen in Settings)
        private Chat.ChatView _chat;

        // memory tab (UI Toolkit laid over the window, like the chat)
        private UserMemory.MemoryView _memory;
        private bool _memoryShown;

        // what to install, laid over the Terminal tab while something required is missing
        private UnityEngine.UIElements.VisualElement _termSetup;
        private static bool ChatChosen => BridgeSettings.MainView == "chat";

        // terminal tab
        private TerminalClient _termClient;
        private ScreenBuffer _termBuffer;
        private VtParser _termParser;
        private TerminalView _termView;
        private string _termStatus = "idle";
        private bool _termExited;

        // the line over the terminal: what its AI is told about work with other AIs. Made when something changed, not while drawing
        private Handover.TerminalLine _handover;
        private bool _handoverChanged = true, _handoverShown, _handoverOpen, _handoverSure;
        private Vector2 _handoverScroll;

        // history tab
        private ConversationHistoryView _historyView;

        // analysis tab
        private Analysis.AnalysisView _analysisView;

        // neuron tab
        private AgenLink.Neuron.NeuronGraphView _neuronView;

        // github tab (all cached — never call git/gh from OnGUI)
        private bool _gitBusy;
        private string _gitStatus = "";
        private string _ghActiveAccount = "";
        private string[] _ghAccounts = new string[0];
        private int _ghAccountIndex;
        private bool _gitChecked;
        private bool _ghInstalled;
        private bool _gitIsRepo;
        private string _gitBranch = "";
        private string _gitRemote = "";
        private string[] _gitCommits = new string[0];

        // github sign-in + repo flow
        private AgenLink.GitHub.GitHubAuthFlow _ghAuth;
        private string _ghCodePopup = "";
        private bool _ghSigningIn;
        private int _repoMode; // 0 = link existing, 1 = create new
        private List<AgenLink.GitHub.GitHubRepo> _repoList;
        private int _repoPick;
        private string _newRepoName = "", _newRepoDesc = "";
        private bool _newRepoPrivate = true, _newRepoPush = true;
        private bool _showAdvanced;

        [MenuItem("Window/Agen-Link")]
        public static void ShowWindow()
        {
            var w = GetWindow<AgenLinkWindow>("Agen-Link");
            w.minSize = new Vector2(420, 360);
            w.Show();
        }

        /// <summary>
        /// The Memory tab was put before Settings, so Settings moved one place to the right. A window that was saved
        /// before that keeps the tab it showed: its number is moved once, and <paramref name="version"/> remembers it.
        /// </summary>
        internal static int MigrateTab(int tab, ref int version)
        {
            if (version >= 1) return tab;
            version = 1;
            return tab >= MemoryTab ? tab + 1 : tab;
        }

        /// <summary>
        /// What the GitHub tab says when a step did not go through. A step the user stopped (the commit guard asked and
        /// the answer was no) is not a failure, so its own sentence is shown without "failed" in front of it.
        /// </summary>
        internal static string Failed(string step, GitIntegration.Result r)
        {
            return r.cancelled ? r.Message : step + " failed: " + r.Message;
        }

        private void OnEnable()
        {
            _tab = MigrateTab(_tab, ref _tabsVersion);
            Setup.HelperStore.CheckNodeSoon();   // so starting a session doesn't wait for it
            Handover.HandoverHost.Changed += OnHandoverChanged;
            TryReconnectTerminal();
            SyncChat();
            SyncMemory();
        }

        private void OnDisable()
        {
            Handover.HandoverHost.Changed -= OnHandoverChanged;
            _memory?.KeepDraft(); // a half-typed note survives a recompile
            _chat?.Detach(); // its helper keeps running too, so a recompile can't interrupt a reply
            // Drop the terminal socket but DO NOT stop the host — it must survive reloads/closes.
            _termClient?.Disconnect();
        }

        private void OnInspectorUpdate()
        {
            // The bridge marshals every request onto the main thread via MainThreadDispatcher, normally
            // drained from EditorApplication.update. That pump parks when the editor is unfocused or just
            // after a successful-compile domain reload, stranding bridge requests until you click into Unity.
            // OnInspectorUpdate fires ~10x/sec regardless of focus, so draining here keeps the bridge alive.
            MainThreadDispatcher.Pump();
            SyncChat();
            SyncTerminalSetup();
            SyncMemory();

            // OnOutput already calls Repaint(), but that paint also waits for a tick the parked editor isn't
            // giving it — so nudge a repaint here too while a session is live, to un-stall terminal output.
            if (PtyHostLauncher.HostAlive() && _termClient != null && _termClient.Connected)
                Repaint();

            // Drive the Analysis tab's recording progress bar; checked from SessionState every tick, so
            // it keeps working after the play-mode domain reload with no subscriptions to leak.
            if (Analysis.PerfRecorder.Armed)
                Repaint();
        }

        /// <summary>The chat is UI Toolkit laid over the IMGUI tabs; show it only on its own tab.</summary>
        private void SyncChat()
        {
            bool show = _tab == 0 && ChatChosen;
            if (_chat == null)
            {
                if (!show) return;
                rootVisualElement.Add(_chat = new Chat.ChatView());
            }
            _chat.style.display = show ? UnityEngine.UIElements.DisplayStyle.Flex : UnityEngine.UIElements.DisplayStyle.None;
            if (show) _chat.EnsureStarted();
        }

        /// <summary>
        /// The Memory tab is UI Toolkit laid over the IMGUI tabs, like the chat. It is built when the tab is first
        /// opened and reads nothing before that; while another tab shows, it does no work.
        /// </summary>
        private void SyncMemory()
        {
            UserMemory.UserMemoryHost.LookAtPipeline();
            CountWaitingNotes();
            bool show = _tab == MemoryTab;
            if (_memory == null)
            {
                if (!show) return;
                rootVisualElement.Add(_memory = new UserMemory.MemoryView(UserMemory.MemoryPorts.Real(OpenSettingsTab)));
                _memoryShown = false;
            }
            if (show == _memoryShown) return;
            _memoryShown = show;
            _memory.style.display = show ? UnityEngine.UIElements.DisplayStyle.Flex : UnityEngine.UIElements.DisplayStyle.None;
            if (show) _memory.Activate();
            Repaint();
        }

        /// <summary>Writes "Memory (3)" on the tab while notes an AI saved wait for the user's approval.</summary>
        private void CountWaitingNotes()
        {
            if (EditorApplication.timeSinceStartup < _nextCount) return;
            _nextCount = EditorApplication.timeSinceStartup + 1;
            int waiting = UserMemory.MemorySettings.Enabled ? UserMemory.UserMemoryHost.WaitingForReview : 0;
            if (waiting < 0) return;   // busy: the next look tells
            string title = UserMemory.MemoryTexts.TabTitle(waiting);
            if (Tabs[MemoryTab] == title) return;
            Tabs[MemoryTab] = title;
            Repaint();
        }

        private void OpenSettingsTab()
        {
            _tab = SettingsTab;
            SyncChat();
            SyncTerminalSetup();
            SyncMemory();
            Repaint();
        }

        /// <summary>The terminal needs Node, the helpers and an AI. Until they are there, its tab shows what to install.</summary>
        private static bool TerminalNeedsSetup => !Setup.SetupState.Ready && !PtyHostLauncher.HostAlive();

        private void SyncTerminalSetup()
        {
            bool show = _tab == 0 && !ChatChosen && TerminalNeedsSetup;
            if (show) Setup.SetupState.KeepLooking();
            if (_termSetup == null)
            {
                if (!show) return;
                rootVisualElement.Add(_termSetup = Setup.SetupView.Framed(new Setup.SetupView(null), null));
            }
            var display = show ? UnityEngine.UIElements.DisplayStyle.Flex : UnityEngine.UIElements.DisplayStyle.None;
            if (_termSetup.style.display != display) { _termSetup.style.display = display; Repaint(); }
        }

        private void OnGUI()
        {
            Tabs[0] = ChatChosen ? "Chat" : "Terminal";
            int tab = GUILayout.Toolbar(_tab, Tabs);
            if (tab != _tab) { _tab = tab; EditorApplication.delayCall += () => { if (this != null) { SyncChat(); SyncTerminalSetup(); SyncMemory(); } }; }
            EditorGUILayout.Space(2);
            switch (_tab)
            {
                case 0: if (!ChatChosen) DrawTerminal(); break;
                case 1: DrawHistory(); break;
                case 2: DrawAnalysis(); break;
                case 3: DrawGitHub(); break;
                case 4: DrawNeuron(); break;
                case MemoryTab: break;   // drawn by the MemoryView that lies over the window
                case SettingsTab: DrawSettings(); break;
            }
        }

        // ===================== Analysis =====================

        private void DrawAnalysis()
        {
            if (_analysisView == null)
                _analysisView = new Analysis.AnalysisView(Repaint);
            _analysisView.OnGUI();
        }

        // ===================== Terminal =====================

        private void DrawTerminal()
        {
            // The setup list covers the tab. It is built and shown from OnInspectorUpdate, never while drawing.
            if (TerminalNeedsSetup) return;

            // Terminal owns the keyboard while its tab is focused: tell Unity's ShortcutManager a
            // text field is being edited, so editor shortcuts (F = frame selected, W/E/R = gizmos,
            // Shift+Space = maximize) don't fire from keystrokes meant for the CLI. IMGUI resets this
            // flag every frame, so it stays scoped to just this tab while the window is focused.
            if (focusedWindow == this)
                EditorGUIUtility.editingTextField = true;

            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            bool alive = PtyHostLauncher.HostAlive() && _termClient != null && _termClient.Connected;
            using (new EditorGUI.DisabledScope(alive))
                if (GUILayout.Button(alive ? "Running" : "▶ Start session", EditorStyles.toolbarButton, GUILayout.Width(110)))
                    StartTerminal();
            if (GUILayout.Button("⟳ Restart", EditorStyles.toolbarButton, GUILayout.Width(80))) RestartTerminal();
            using (new EditorGUI.DisabledScope(!PtyHostLauncher.HostAlive()))
                if (GUILayout.Button("■ Stop", EditorStyles.toolbarButton, GUILayout.Width(70))) StopTerminal();
            GUILayout.FlexibleSpace();
            AgenLink.Setup.Program? termProgram = Chat.ChatUpdate.ProgramOf(BridgeSettings.TerminalCli);
            string termNewer = termProgram == null ? null : AgenLink.Setup.UpdateCard.Label(AgenLink.Setup.VersionCheck.For(termProgram.Value, out _, out _));
            if (termNewer != null) GUILayout.Label(new GUIContent(termNewer, "A newer " + Cli.CliRegistry.Current.DisplayName + " is out. Open the chat to update it."), EditorStyles.miniLabel);
            if (PtyHostLauncher.HostOutdated()) GUILayout.Label("Restart to finish updating", EditorStyles.miniBoldLabel);
            EditorGUILayout.LabelField("status: " + _termStatus, EditorStyles.miniLabel, GUILayout.Width(180));
            EditorGUILayout.EndHorizontal();

            // Loud warning when the CLI has (or will have) no agen_* tools. Without them the CLI can't see or
            // edit the Editor and quietly falls back to asking the user / writing scripts — so make it visible.
            string mcpIssue = LaunchDiagnostics.McpFailure;
            if (string.IsNullOrEmpty(mcpIssue) && Setup.HelperStore.McpServer == null)
                mcpIssue = Setup.HelperStore.Problem;
            if (!string.IsNullOrEmpty(mcpIssue))
            {
                EditorGUILayout.HelpBox(
                    "Unity tools NOT loaded — the CLI is running without the agen_* tools, so it cannot see or " +
                    "edit the Editor and will fall back to asking you / writing scripts. (" + mcpIssue + ") " +
                    "Open Agen-Link Setup to fix it, then Restart the session.",
                    MessageType.Error);
                if (GUILayout.Button("Open Agen-Link Setup", GUILayout.Width(170))) Setup.SetupWindow.Open();
            }

            if (DrawHandover(alive)) return;

            if (Setup.HelperStore.TerminalHost == null)
            {
                EditorGUILayout.HelpBox(Setup.HelperStore.Problem, MessageType.Warning);
                return;
            }

            if (_termView == null && !PtyHostLauncher.HostAlive())
            {
                EditorGUILayout.HelpBox("Press ▶ Start session to launch the real " +
                                        Cli.CliRegistry.Current.DisplayName + " CLI here. Your login, skills, " +
                                        "plugins and commands all apply; the Agen-Link bridge is added automatically.",
                                        MessageType.Info);
                return;
            }

            EnsureTerminalObjects();
            var rect = GUILayoutUtility.GetRect(100, 4000, 100, 4000, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            _termView.OnGUI(rect);

            // Draw the focus sink AFTER the terminal: _termView.OnGUI already consumed (e.Use) every
            // key it handles, so this off-screen text field never receives them — it exists only to
            // hold keyboard focus so Unity's ShortcutManager treats us as "editing a text field" and
            // suppresses editor shortcuts (F=frame, W/E/R=gizmos, Shift+Space=maximize).
            KeepKeyboardCaptured();
        }

        private void OnHandoverChanged() { _handoverChanged = true; Repaint(); }

        /// <summary>
        /// The line about the handover. True while "See it" is open: the text then takes the terminal's place, because the terminal keeps the
        /// keyboard to itself and nothing could be selected beside it.
        /// </summary>
        private bool DrawHandover(bool alive)
        {
            // Decided at the start of a round of drawing: every later step of it expects the same controls.
            if (Event.current.type == EventType.Layout)
            {
                if (_handoverChanged) _handover = Handover.TerminalHandover.Line();
                _handoverChanged = false;
                _handoverShown = alive && _handover != null;
                if (!_handoverShown || _handover.Given.Length == 0) _handoverOpen = _handoverSure = false;
            }
            if (!_handoverShown) return false;

            bool open = _handoverOpen, given = _handover.Given.Length > 0, delete = false;
            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
            GUILayout.Label(_handover.Text, EditorStyles.wordWrappedLabel);
            bool act = GUILayout.Button(!given ? "Restart without it" : open ? Handover.HandoverSays.Hide : Handover.HandoverSays.SeeIt, GUILayout.ExpandWidth(false));
            bool close = GUILayout.Button(new GUIContent("×", "Close this line"), GUILayout.ExpandWidth(false));
            EditorGUILayout.EndHorizontal();
            if (open)
            {
                GUILayout.Label(_handover.Details, EditorStyles.wordWrappedLabel);
                _handoverScroll = EditorGUILayout.BeginScrollView(_handoverScroll);
                float height = EditorStyles.wordWrappedLabel.CalcHeight(new GUIContent(_handover.Given), position.width - 30);
                EditorGUILayout.SelectableLabel(_handover.Given, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(height));
                EditorGUILayout.EndScrollView();
                delete = GUILayout.Button(_handoverSure ? Handover.HandoverSays.DeleteSure : Handover.HandoverSays.Delete, GUILayout.ExpandWidth(false));
            }

            if (close) { Handover.TerminalHandover.Close(); OnHandoverChanged(); }
            else if (act && given) { _handoverOpen = !open; _handoverSure = false; }
            else if (act) RestartTerminal(withoutHandover: true);
            else if (delete && _handoverSure) { if (!Handover.HandoverHost.DeleteRecord()) ShowNotification(new GUIContent(Handover.HandoverSays.NotDeleted)); }
            else if (delete) _handoverSure = true;   // the first click asks, the second one deletes
            return open;
        }

        // The Terminal tab owns the keyboard. Unity only yields its editor shortcuts to a window when
        // a real text field owns focus and is being edited (EditorGUIUtility.editingTextField alone
        // does not gate the modern ShortcutManager), so we park a 1x1 text field off-screen and keep
        // it focused while this window is the focused one. Zero visual/layout footprint.
        private const string TermFocusSink = "AgenLinkTerminalFocusSink";
        private void KeepKeyboardCaptured()
        {
            if (focusedWindow != this) return;
            GUI.SetNextControlName(TermFocusSink);
            GUI.TextField(new Rect(-100, -100, 1, 1), "");
            if (GUI.GetNameOfFocusedControl() != TermFocusSink)
                GUI.FocusControl(TermFocusSink);
        }

        private bool _termWaitingForNode; // right after Unity starts, Node's version may still be being checked

        private void StartTerminal(bool withoutHandover = false)
        {
            EnsureTerminalObjects();
            _termExited = false; _termStatus = "starting…"; Repaint();
            if (_termWaitingForNode) return;   // a second click while waiting
            _termWaitingForNode = true;
            PtyHostLauncher.StartWhenReady(_termBuffer.Cols, _termBuffer.Rows, error =>
            {
                _termWaitingForNode = false;
                if (this != null) TerminalStarted(error);
            }, withoutHandover);
        }

        private void TerminalStarted(string err)
        {
            OnHandoverChanged();
            if (err != null)
            {
                _termStatus = "failed";
                EditorUtility.DisplayDialog("Terminal", "Could not start session:\n" + err, "OK");
                return;
            }
            if (!_termClient.Connect(BridgeSettings.TerminalHostPort, BridgeSettings.TerminalHostToken, out err))
            {
                _termStatus = "failed";
                EditorUtility.DisplayDialog("Terminal", "Started host but failed to connect:\n" + err, "OK");
            }
        }

        private void RestartTerminal(bool withoutHandover = false) { StopTerminal(); StartTerminal(withoutHandover); }

        private void StopTerminal()
        {
            _termClient?.Disconnect();
            PtyHostLauncher.Stop();
            _termStatus = "idle"; _termExited = false;
            Repaint();
        }

        private void TryReconnectTerminal()
        {
            if (!PtyHostLauncher.HostAlive()) return;
            EnsureTerminalObjects();
            string err;
            _termStatus = _termClient.Connect(BridgeSettings.TerminalHostPort, BridgeSettings.TerminalHostToken, out err)
                ? "reconnecting…" : "disconnected";
        }

        private void EnsureTerminalObjects()
        {
            if (_termBuffer == null) _termBuffer = new ScreenBuffer(100, 30);
            if (_termParser == null) _termParser = new VtParser(_termBuffer);
            if (_termClient == null)
            {
                _termClient = new TerminalClient();
                _termClient.OnOutput = b => { _termParser.Feed(b); Repaint(); };
                _termClient.OnExit = code => { _termStatus = "exited (" + code + ")"; _termExited = true; Repaint(); };
                _termClient.OnConnected = () => { _termStatus = "connected"; Repaint(); };
                _termClient.OnDisconnected = () => { if (!_termExited) _termStatus = "disconnected"; Repaint(); };
            }
            if (_termView == null)
            {
                _termView = new TerminalView(_termBuffer, _termClient);
                _termView.OnResizeRequest = (c, r) => _termClient.Resize(c, r);
                _termView.OnRepaintRequest = Repaint; // selection drag / scroll need immediate repaints
            }
        }

        // ===================== History =====================

        private void DrawHistory()
        {
            if (_historyView == null)
                _historyView = new ConversationHistoryView(ConfigBuilder.ProjectRoot(), Repaint);
            _historyView.OnGUI();
        }

        // ===================== Neuron =====================

        private void DrawNeuron()
        {
            wantsMouseMove = true; // the graph's hover-highlight needs MouseMove events
            if (_neuronView == null)
                _neuronView = new AgenLink.Neuron.NeuronGraphView(ConfigBuilder.ProjectRoot(), Repaint);
            _neuronView.OnGUI();
        }

        // ===================== GitHub =====================

        private void DrawGitHub()
        {
            if (!_gitChecked) { RefreshGitStatus(); _gitChecked = true; }

            _tabScroll = EditorGUILayout.BeginScrollView(_tabScroll);

            // ----- Account -----
            EditorGUILayout.LabelField("Account", EditorStyles.boldLabel);
            if (!_ghInstalled)
            {
                EditorGUILayout.HelpBox("The GitHub CLI isn't installed yet. Open Window ▸ Agen-Link Setup to install it, then click Re-check.", MessageType.Warning);
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Open Agen-Link Setup", GUILayout.Width(170))) Setup.SetupWindow.Open();
                if (GUILayout.Button("Re-check", GUILayout.Width(80))) RefreshGitStatus();
                EditorGUILayout.EndHorizontal();
            }
            else if (string.IsNullOrEmpty(_ghActiveAccount))
            {
                EditorGUILayout.HelpBox("Not signed in. Click below to sign in through your browser — no password is typed into Unity.", MessageType.Info);
                using (new EditorGUI.DisabledScope(_ghSigningIn))
                    if (GUILayout.Button(_ghSigningIn ? "Waiting for browser…" : "Sign in to GitHub", GUILayout.Height(26)))
                        BeginGitHubSignIn();
                if (!string.IsNullOrEmpty(_ghCodePopup))
                    EditorGUILayout.HelpBox("Your one-time code: " + _ghCodePopup + "\nEnter it in the browser window that opened.", MessageType.None);
            }
            else
            {
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("Signed in as:", _ghActiveAccount);
                if (_ghAccounts.Length > 1)
                {
                    _ghAccountIndex = EditorGUILayout.Popup(_ghAccountIndex, _ghAccounts, GUILayout.Width(140));
                    using (new EditorGUI.DisabledScope(_gitBusy))
                        if (GUILayout.Button("Switch", GUILayout.Width(60))) SwitchAccount();
                }
                if (GUILayout.Button("Sign out", GUILayout.Width(70))) SignOutGitHub();
                EditorGUILayout.EndHorizontal();
            }

            // ----- Repository -----
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Repository", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Local git repo:", _gitIsRepo ? $"yes (branch {_gitBranch})" : "no");
            if (!string.IsNullOrEmpty(_gitRemote)) EditorGUILayout.LabelField("Remote:", _gitRemote, EditorStyles.miniLabel);

            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(_ghActiveAccount)))
            {
                _repoMode = GUILayout.Toolbar(_repoMode, new[] { "Link existing", "Create new" });

                if (_repoMode == 0)
                {
                    if (GUILayout.Button("Load my repositories", GUILayout.Width(160)))
                    {
                        _gitStatus = "Loading repositories…"; _gitBusy = true; Repaint();
                        GitIntegration.GhListReposAsync(200, list =>
                        {
                            _repoList = list; _gitBusy = false;
                            _gitStatus = $"Loaded {list.Count} repositories."; Repaint();
                        });
                    }

                    if (_repoList != null && _repoList.Count > 0)
                    {
                        var names = new string[_repoList.Count];
                        for (int i = 0; i < _repoList.Count; i++)
                            names[i] = $"{_repoList[i].nameWithOwner}  ({_repoList[i].visibility.ToLower()})";
                        _repoPick = EditorGUILayout.Popup("Repository", _repoPick, names);
                        using (new EditorGUI.DisabledScope(_gitBusy))
                            if (GUILayout.Button("Link this repository", GUILayout.Height(24)))
                                LinkSelectedRepo();
                    }
                    else if (_repoList != null)
                        EditorGUILayout.LabelField("No repositories found for this account.", EditorStyles.miniLabel);
                }
                else
                {
                    if (string.IsNullOrEmpty(_newRepoName))
                        _newRepoName = SanitizeRepoName(System.IO.Path.GetFileName(ConfigBuilder.ProjectRoot().TrimEnd('\\', '/')));
                    _newRepoName = EditorGUILayout.TextField("Name", _newRepoName);
                    _newRepoDesc = EditorGUILayout.TextField("Description", _newRepoDesc);
                    _newRepoPrivate = EditorGUILayout.ToggleLeft("Private", _newRepoPrivate);
                    _newRepoPush = EditorGUILayout.ToggleLeft("Push current project after creating", _newRepoPush);
                    using (new EditorGUI.DisabledScope(_gitBusy || string.IsNullOrWhiteSpace(_newRepoName)))
                        if (GUILayout.Button("Create repository", GUILayout.Height(24)))
                            CreateNewRepo();
                }
            }

            EditorGUILayout.Space(4);
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(_gitBusy || !_gitIsRepo))
                if (GUILayout.Button("Commit now")) CommitNow();
            using (new EditorGUI.DisabledScope(_gitBusy || !_gitIsRepo || string.IsNullOrEmpty(_gitRemote)))
                if (GUILayout.Button("Push")) PushCurrent();
            EditorGUILayout.EndHorizontal();

            _showAdvanced = EditorGUILayout.Foldout(_showAdvanced, "Advanced (manual owner/repo/branch)");
            if (_showAdvanced)
            {
                BridgeSettings.GitHubOwner = EditorGUILayout.TextField("Owner", BridgeSettings.GitHubOwner);
                BridgeSettings.GitHubRepo = EditorGUILayout.TextField("Repository", BridgeSettings.GitHubRepo);
                BridgeSettings.GitHubBranch = EditorGUILayout.TextField("Branch", BridgeSettings.GitHubBranch);
                using (new EditorGUI.DisabledScope(_gitBusy || _gitIsRepo))
                    if (GUILayout.Button("Initialize repo + .gitignore")) InitRepo();
            }

            if (!string.IsNullOrEmpty(_gitStatus))
                EditorGUILayout.HelpBox(_gitStatus, MessageType.None);

            EditorGUILayout.Space(6);
            EditorGUILayout.HelpBox("Whole-project backup. Files larger than 100 MB need Git LFS (`git lfs track \"*.ext\"`); " +
                                    "GitHub rejects large binaries otherwise.", MessageType.Info);

            if (_gitIsRepo && _gitCommits.Length > 0)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("Recent commits", EditorStyles.boldLabel);
                foreach (var c in _gitCommits)
                    EditorGUILayout.LabelField(c, EditorStyles.miniLabel);
            }

            EditorGUILayout.EndScrollView();
        }

        /// <summary>Runs git/gh once and caches everything the GitHub tab needs (never call these from OnGUI).</summary>
        private void RefreshGitStatus()
        {
            _ghInstalled = GitIntegration.GhInstalled();
            if (_ghInstalled)
            {
                _ghActiveAccount = GitIntegration.GhActiveAccount() ?? "";
                var accounts = GitIntegration.GhAccounts();
                _ghAccounts = accounts.ToArray();
                int idx = accounts.IndexOf(_ghActiveAccount);
                _ghAccountIndex = idx >= 0 ? idx : 0;
            }
            _gitIsRepo = GitIntegration.IsGitRepo();
            if (_gitIsRepo)
            {
                _gitBranch = GitIntegration.CurrentBranch();
                _gitRemote = GitIntegration.RemoteUrl();
                _gitCommits = GitIntegration.RecentCommits(8).ToArray();
            }
            else { _gitBranch = ""; _gitRemote = ""; _gitCommits = new string[0]; }
            Repaint();
        }

        private void SwitchAccount()
        {
            if (_ghAccountIndex < 0 || _ghAccountIndex >= _ghAccounts.Length) return;
            string user = _ghAccounts[_ghAccountIndex];
            _gitBusy = true; _gitStatus = $"Switching to {user}…";
            var r = GitIntegration.GhSwitch(user);
            GitIntegration.GhSetupGit();
            _gitBusy = false;
            _gitStatus = r.ok ? $"Now using GitHub account: {user}" : "Switch failed: " + r.Message;
            RefreshGitStatus();
        }

        private void InitRepo()
        {
            _gitBusy = true;
            var r = GitIntegration.InitRepo(BridgeSettings.GitHubBranch);
            _gitBusy = false;
            _gitStatus = r.ok ? r.Message : Failed("Init", r);
            RefreshGitStatus();
        }

        private void CommitNow()
        {
            _gitBusy = true;
            var r = GitIntegration.AutoCommit("Manual checkpoint (Agen-Link)");
            _gitBusy = false;
            _gitStatus = r.ok ? r.Message : Failed("Commit", r);
            RefreshGitStatus();
        }

        private void BeginGitHubSignIn()
        {
            _ghSigningIn = true; _ghCodePopup = ""; _gitStatus = "Starting GitHub sign-in…";
            _ghAuth = new AgenLink.GitHub.GitHubAuthFlow();
            _ghAuth.Begin(
                code => MainThreadDispatcher.RunAsync(() =>
                {
                    _ghCodePopup = code;
                    EditorGUIUtility.systemCopyBuffer = code;
                    EditorUtility.DisplayDialog("GitHub sign-in",
                        "A browser window is opening.\n\nEnter this one-time code (already copied to your clipboard):\n\n    " + code,
                        "OK");
                    Repaint();
                }),
                (ok, err) => MainThreadDispatcher.RunAsync(() =>
                {
                    _ghSigningIn = false; _ghCodePopup = "";
                    _gitStatus = ok ? "Signed in to GitHub." : "Sign-in failed: " + err;
                    RefreshGitStatus();
                }));
        }

        private void SignOutGitHub()
        {
            if (!EditorUtility.DisplayDialog("Sign out", "Sign out of GitHub on this machine (gh auth logout)?", "Sign out", "Cancel")) return;
            GitIntegration.GhSignOut();
            _gitStatus = "Signed out.";
            RefreshGitStatus();
        }

        private void LinkSelectedRepo()
        {
            if (_repoList == null || _repoPick < 0 || _repoPick >= _repoList.Count) return;
            string nwo = _repoList[_repoPick].nameWithOwner;
            string branch = string.IsNullOrEmpty(BridgeSettings.GitHubBranch) ? "main" : BridgeSettings.GitHubBranch;
            _gitBusy = true; _gitStatus = "Linking " + nwo + "…"; Repaint();
            GitIntegration.LinkExistingAsync(nwo, branch, res =>
            {
                _gitBusy = false; _gitStatus = res.message;
                int slash = nwo.IndexOf('/');
                if (slash > 0) { BridgeSettings.GitHubOwner = nwo.Substring(0, slash); BridgeSettings.GitHubRepo = nwo.Substring(slash + 1); }
                if (res.outcome == GitIntegration.LinkOutcome.LinkedDiverged)
                    EditorUtility.DisplayDialog("Histories diverged", res.message, "OK");
                RefreshGitStatus();
            });
        }

        private void CreateNewRepo()
        {
            string owner = string.IsNullOrEmpty(_ghActiveAccount) ? "" : _ghActiveAccount;
            string repo = SanitizeRepoName(_newRepoName);
            if (!EditorUtility.DisplayDialog("Create GitHub repo",
                    $"Create {(_newRepoPrivate ? "PRIVATE" : "PUBLIC")} repo github.com/{owner}/{repo} as '{_ghActiveAccount}'" +
                    (_newRepoPush ? " and push this project?" : "?"), "Create", "Cancel")) return;
            _gitBusy = true; _gitStatus = "Creating repo…"; Repaint();
            GitIntegration.CreateRepoAsync(owner, repo, _newRepoPrivate, _newRepoDesc, _newRepoPush, r =>
            {
                _gitBusy = false;
                _gitStatus = r.ok ? $"Created github.com/{owner}/{repo}." : Failed("Create", r);
                if (r.ok) { BridgeSettings.GitHubOwner = owner; BridgeSettings.GitHubRepo = repo; }
                RefreshGitStatus();
            });
        }

        private void PushCurrent()
        {
            string owner = BridgeSettings.GitHubOwner.Trim();
            string repo = BridgeSettings.GitHubRepo.Trim();
            string branch = string.IsNullOrEmpty(BridgeSettings.GitHubBranch) ? "main" : BridgeSettings.GitHubBranch;
            if (owner.Length == 0 || repo.Length == 0) { _gitStatus = "Link or create a repository first."; return; }
            if (!EditorUtility.DisplayDialog("Confirm push",
                    $"Push to github.com/{owner}/{repo} (branch {branch}) as account '{_ghActiveAccount}'?", "Push", "Cancel")) return;
            _gitBusy = true; _gitStatus = "Pushing…"; Repaint();
            GitIntegration.PushAsync(owner, repo, branch, r =>
            {
                _gitBusy = false;
                _gitStatus = r.ok ? $"Pushed to github.com/{owner}/{repo} ({branch})." : Failed("Push", r);
                RefreshGitStatus();
            });
        }

        private static string SanitizeRepoName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "my-unity-project";
            var sb = new System.Text.StringBuilder();
            foreach (char ch in s) sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.' ? ch : '-');
            return sb.ToString();
        }

        // ===================== Settings =====================

        private void DrawSettings()
        {
            _tabScroll = EditorGUILayout.BeginScrollView(_tabScroll);

            EditorGUILayout.LabelField("View", EditorStyles.boldLabel);
            int view = GUILayout.SelectionGrid(ChatChosen ? 0 : 1, new[] { "Chat: simple, best if you're new to AI tools", "Terminal: the full command line, with every feature" }, 1, EditorStyles.radioButton);
            if (view != (ChatChosen ? 0 : 1)) BridgeSettings.MainView = view == 0 ? "chat" : "terminal";
            EditorGUILayout.LabelField("You can switch back at any time. Pick Claude, ChatGPT or Gemini in the chat's model menu.", EditorStyles.miniLabel);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Setup", EditorStyles.boldLabel);
            if (GUILayout.Button("Open Agen-Link Setup", GUILayout.Width(170))) Setup.SetupWindow.Open();
            EditorGUILayout.LabelField("Install or check Node.js, Claude, ChatGPT, Gemini and the GitHub CLI.", EditorStyles.miniLabel);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField(UserMemory.MemoryTexts.SettingsHeading, EditorStyles.boldLabel);
            bool memoryOn = UserMemory.MemorySettings.Enabled;
            bool memoryNext = EditorGUILayout.ToggleLeft(new GUIContent(UserMemory.MemoryTexts.SettingsToggle, UserMemory.MemorySettings.SwitchTooltip), memoryOn);
            if (memoryNext != memoryOn) UserMemory.MemorySettings.Enabled = memoryNext;
            EditorGUILayout.LabelField(UserMemory.MemoryTexts.SettingsHint, EditorStyles.miniLabel);

            if (Handover.HandoverHost.Usable())
            {
                EditorGUILayout.Space(8);
                bool tellOn = Handover.HandoverHost.On;
                bool tellNext = EditorGUILayout.ToggleLeft(Handover.HandoverSays.SettingsToggle, tellOn);
                if (tellNext != tellOn) Handover.HandoverHost.On = tellNext;
                EditorGUILayout.LabelField(Handover.HandoverSays.SettingsHint, EditorStyles.wordWrappedMiniLabel);
            }

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Terminal", EditorStyles.boldLabel);

            string[] cliLabels = Cli.CliRegistry.DisplayNames;
            int cliSel = Mathf.Max(0, Cli.CliRegistry.IndexOf(BridgeSettings.TerminalCli));
            int cliNext = EditorGUILayout.Popup("CLI", cliSel, cliLabels);
            if (cliNext != cliSel) BridgeSettings.TerminalCli = Cli.CliRegistry.All[cliNext].Id;
            AgenLink.Setup.Program? cliProgram = Chat.ChatUpdate.ProgramOf(BridgeSettings.TerminalCli);
            string cliNewer = cliProgram == null ? null : AgenLink.Setup.UpdateCard.Label(AgenLink.Setup.VersionCheck.For(cliProgram.Value, out _, out _));
            if (cliNewer != null) EditorGUILayout.LabelField(" ", cliNewer + ". Open the chat to update it.", EditorStyles.miniLabel);
            EditorGUILayout.LabelField("Restart the terminal session to apply a new CLI.", EditorStyles.miniLabel);

            int font = EditorGUILayout.IntSlider("Font size", BridgeSettings.TerminalFontSize, 8, 28);
            if (font != BridgeSettings.TerminalFontSize) BridgeSettings.TerminalFontSize = font;
            EditorGUILayout.LabelField("Restart the terminal session to apply a new font size.", EditorStyles.miniLabel);

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Bridge server", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Status:", BridgeServer.IsRunning ? $"listening on 127.0.0.1:{BridgeServer.ActivePort}" : "stopped");
            int port = EditorGUILayout.IntField("Port", BridgeSettings.Port);
            if (port != BridgeSettings.Port && port > 0 && port < 65536) BridgeSettings.Port = port;
            EditorGUILayout.LabelField("Click Restart bridge to use a new port.", EditorStyles.miniLabel);
            if (GUILayout.Button("Restart bridge", GUILayout.Width(120))) BridgeServer.Restart();

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("MCP server", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Resolved path:", Setup.HelperStore.McpServer ?? Setup.HelperStore.Problem, EditorStyles.wordWrappedMiniLabel);

            foreach (var provider in Cli.CliRegistry.All)
            {
                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField(provider.SettingsHeading, EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Resolved:", provider.ResolveDisplay(), EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.BeginHorizontal();
                string edited = EditorGUILayout.TextField("Override", provider.PathOverride);
                if (edited != provider.PathOverride) { provider.PathOverride = edited; provider.InvalidateResolveCache(); }
                if (GUILayout.Button("Browse", GUILayout.Width(70)))
                {
                    string picked = EditorUtility.OpenFilePanel("Select " + provider.ExeFileName, "", "exe");
                    if (!string.IsNullOrEmpty(picked)) { provider.PathOverride = picked; provider.InvalidateResolveCache(); }
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField(provider.AutoDetectHint, EditorStyles.miniLabel);
            }

            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField("Code execution", EditorStyles.boldLabel);
            BridgeSettings.AllowCodeExecution = EditorGUILayout.ToggleLeft(
                "Allow code execution (agen_execute_code)", BridgeSettings.AllowCodeExecution);
            if (BridgeSettings.AllowCodeExecution)
                EditorGUILayout.HelpBox("The CLI can compile and run arbitrary C# inside this Editor. Only enable this for " +
                                        "sessions you trust. Turn it off when you're done.", MessageType.Warning);
            else
                EditorGUILayout.LabelField("Off: agen_execute_code returns a 'disabled' error. Enable only when you need it.",
                                           EditorStyles.miniLabel);

            EditorGUILayout.Space(8);
            EditorGUILayout.HelpBox("The Terminal tab runs your selected CLI (Claude, Antigravity or Codex) with your " +
                                    "own config, skills and plugins. The bridge + MCP server above let it read live " +
                                    "editor state (console, compile errors, scene), edit the scene/objects/assets, edit " +
                                    "files, and share project memory across all three CLIs (agen_memory_* tools + a " +
                                    "local AGENTS.md).", MessageType.Info);

            EditorGUILayout.EndScrollView();
        }

    }
}
