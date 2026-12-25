using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using AgenLink.Setup;
using static AgenLink.Chat.ChatUi;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// Everything the Memory tab needs from Unity and from the rest of the package, as functions that a test can
    /// replace. The defaults do nothing, so a view built with plain ports touches no setting, no dialog and no thread.
    /// <see cref="Real"/> is the one place that names the host, the settings and Unity's dialogs.
    /// </summary>
    internal sealed class MemoryPorts
    {
        /// <summary>Where the day of the last backup is kept. Tests give the settings a prefix of their own.</summary>
        internal static string LastBackupKey { get { return MemorySettings.KeyPrefix + "LastBackup"; } }

        /// <summary>The whole-memory switch in Settings. Main thread.</summary>
        public Func<bool> SwitchedOn = () => true;
        /// <summary>The store, or null while the memory cannot be used here. Any thread. Building it writes nothing.</summary>
        public Func<MemoryStore> Store = () => null;
        /// <summary>One plain sentence that says why there is no store. Any thread.</summary>
        public Func<string> Problem = () => null;
        /// <summary>What the open project does with the memory: learn, use or off. Main thread.</summary>
        public Func<string> Mode = () => "learn";
        public Action<string> SetMode = mode => { };
        /// <summary>The open project, or null before it is known. Main thread.</summary>
        public Func<MemoryProject> Project = () => null;
        public Func<string> AppData = () => "";
        public Func<DateTime> Now = () => DateTime.UtcNow;
        public Func<DateTime?> LastBackup = () => null;
        public Action<DateTime> SetLastBackup = when => { };
        /// <summary>Title, message, the word for yes, the word for no.</summary>
        public Func<string, string, string, string, bool> Confirm = (title, message, yes, no) => false;
        public Action<string, string> Tell = (title, message) => { };
        /// <summary>Title and the offered file name. Null when the user cancelled.</summary>
        public Func<string, string, string> SaveFile = (title, name) => null;
        public Func<string, string> OpenFile = title => null;
        public Func<string, string> PickFolder = title => null;
        /// <summary>True asks twice (a new backup). Null when the user cancelled.</summary>
        public Func<bool, MemoryLimits, PassphraseAnswer> AskPassphrase = (twice, limits) => null;
        /// <summary>The memory, the backup file, its passphrase, whether the user calls it their own backup, and who is told how far it is. Any thread.</summary>
        public Func<MemoryStore, string, string, bool, Action<int, int>, RestoredCounts> RestoreFile = RestoreFromFile;
        /// <summary>Notes down that a restore runs (true) or has ended or was reported (false). It outlives this Unity. UI thread.</summary>
        public Action<bool> MarkRestore = running => { };
        /// <summary>True when a restore was noted down and nothing is working on it any more. UI thread.</summary>
        public Func<bool> RestoreCutShort = () => false;
        /// <summary>Keeps Unity from reloading its scripts (true), and lets it again (false). UI thread, always in pairs.</summary>
        public Action<bool> HoldReloads = hold => { };
        /// <summary>The half-typed form that a script reload interrupted, or empty. In Unity's memory only.</summary>
        public Func<string> Draft = () => "";
        public Action<string> SetDraft = text => { };
        /// <summary>The user's Windows folder.</summary>
        public Func<string> Profile = () => "";
        /// <summary>Opens a backup without changing anything, and throws its plain sentence when it does not open. Any thread.</summary>
        public Action<string, string> TryBackup = MemoryBackup.TryOpen;
        public Action<string> Reveal = path => { };
        public Action<string> Copy = text => { };
        public Action OpenSettings = () => { };
        /// <summary>Runs work off the UI thread. Tests run it at once.</summary>
        public Action<Action> Background = work => work();
        /// <summary>Brings work back to the UI thread. Tests run it at once.</summary>
        public Action<Action> ToMain = work => work();

        public static MemoryPorts Real(Action openSettings)
        {
            var ports = new MemoryPorts();
            ports.SwitchedOn = () => MemorySettings.Enabled;
            ports.Store = () => UserMemoryHost.Store;
            ports.Problem = () => UserMemoryHost.Problem;
            ports.Mode = () => MemorySettings.ProjectMode;
            ports.SetMode = mode => MemorySettings.ProjectMode = mode;
            ports.Project = () =>
            {
                if (UserMemoryHost.Context == null) UserMemoryHost.Load();   // the host's first look at the project; it happens once
                MemoryContext context = UserMemoryHost.Context;
                if (context == null) return null;
                return new MemoryProject
                {
                    Folder = context.ProjectFolder ?? "", Key = context.ProjectKey ?? "", Label = context.ProjectLabel ?? "",
                    UnityVersion = context.UnityVersion ?? "", UnityMajor = context.UnityMajor ?? "",
                    Pipeline = context.Pipeline ?? "", Platform = context.Platform ?? "", Shared = context.Shared,
                };
            };
            ports.AppData = () => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            ports.LastBackup = () => Note.ParseStamp(EditorPrefs.GetString(LastBackupKey, ""));
            ports.SetLastBackup = when => EditorPrefs.SetString(LastBackupKey, Note.Stamp(when));
            ports.Confirm = (title, message, yes, no) => EditorUtility.DisplayDialog(title, message, yes, no);
            ports.Tell = (title, message) => EditorUtility.DisplayDialog(title, message, MemoryTexts.Ok);
            ports.SaveFile = (title, name) => Chosen(EditorUtility.SaveFilePanel(title, OtherDrive(), name, MemoryListModel.BackupExtension));
            ports.OpenFile = title => Chosen(EditorUtility.OpenFilePanelWithFilters(title, OtherDrive(),
                new[] { MemoryTexts.BackupFileKind, MemoryListModel.BackupExtension, "All files", "*" }));
            ports.PickFolder = title => Chosen(EditorUtility.OpenFolderPanel(title, Documents(), ""));
            ports.AskPassphrase = (twice, limits) => MemoryDialogs.AskPassphrase(twice, limits);
            ports.Reveal = path => EditorUtility.RevealInFinder(path);
            ports.Copy = text => EditorGUIUtility.systemCopyBuffer = text;
            if (openSettings != null) ports.OpenSettings = openSettings;
            ports.Profile = () => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            ports.MarkRestore = running =>
            {
                _restoring = running;
                if (running) EditorPrefs.SetInt(RestoreKey, System.Diagnostics.Process.GetCurrentProcess().Id);
                else EditorPrefs.DeleteKey(RestoreKey);
            };
            ports.RestoreCutShort = () =>
            {
                int by = EditorPrefs.GetInt(RestoreKey, 0);
                if (by == 0 || _restoring) return false;
                return by == System.Diagnostics.Process.GetCurrentProcess().Id || !Runs(by);   // another open Unity may still be at it
            };
            ports.HoldReloads = hold =>
            {
                if (hold) EditorApplication.LockReloadAssemblies();
                else EditorApplication.UnlockReloadAssemblies();
            };
            ports.Draft = () => SessionState.GetString(DraftKey, "");
            ports.SetDraft = text => SessionState.SetString(DraftKey, text ?? "");
            ports.Background = UserMemoryHost.RunCounted;   // so that a script reload waits a moment for a change that is being written
            ports.ToMain = work => MainThreadDispatcher.RunAsync(work);
            return ports;
        }

        /// <summary>The limits the wording depends on, read from the code that enforces them.</summary>
        internal static MemoryLimits Limits()
        {
            return new MemoryLimits { MaxPinned = MemoryService.MaxPinned, TrashDays = MemoryStore.TrashDays, MinPassphrase = MemoryBackup.MinPassphrase };
        }

        private static RestoredCounts RestoreFromFile(MemoryStore store, string path, string passphrase, bool ownBackup, Action<int, int> progress)
        {
            RestoreReport report = MemoryBackup.Restore(store, path, passphrase, ownBackup, progress);
            return new RestoredCounts
            {
                Added = report.Added, Updated = report.Updated, Skipped = report.Skipped, Refused = report.Refused,
                Unconfirmed = report.Unconfirmed, SetAside = report.SetAside, InTrash = report.InTrash,
            };
        }

        private const string RestoreKey = "AgenLink.UserMemory.Restoring", DraftKey = "AgenLink.UserMemory.Draft";
        /// <summary>A restore of this Unity is running. A script reload forgets it, and that is the point.</summary>
        private static bool _restoring;

        private static bool Runs(int process)
        {
            try
            {
                using (var found = System.Diagnostics.Process.GetProcessById(process)) return !found.HasExited;
            }
            catch (ArgumentException)
            {
                return false;   // no such program any more
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// Where a backup is safe from a new Windows: a USB stick or another drive. Empty when there is none, and then the
        /// dialog opens where it likes. Never Documents, which goes with the user's Windows folder.
        /// </summary>
        private static string OtherDrive()
        {
            try
            {
                string own = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                foreach (DriveType kind in new[] { DriveType.Removable, DriveType.Fixed })
                    foreach (DriveInfo drive in DriveInfo.GetDrives())
                        if (drive.DriveType == kind && drive.IsReady && !string.Equals(drive.Name, own, StringComparison.OrdinalIgnoreCase)) return drive.Name;
            }
            catch (Exception)
            {
                // Then the dialog chooses.
            }
            return "";
        }

        private static string Documents()
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private static string Chosen(string path)
        {
            return string.IsNullOrEmpty(path) ? null : path;
        }
    }

    /// <summary>What a restore did, as the tab reports it.</summary>
    internal sealed class RestoredCounts
    {
        public int Added, Updated, Skipped, Refused, Unconfirmed, SetAside, InTrash;
    }

    /// <summary>
    /// The Memory tab: the user's private notes, with search, the note pane, editing, the project switch and backup.
    /// UI Toolkit laid over the window like the Chat, in the chat's colours. Every read and every write of the store
    /// runs off the UI thread and comes back through the ports; a hidden view does no work; the tab never starts an AI.
    /// What to show is decided in <see cref="MemoryListModel"/>; this class only draws it and carries out the buttons.
    /// </summary>
    internal sealed class MemoryView : VisualElement
    {
        private static readonly string StylePath = PackageFiles.Asset("Editor/Chat/ChatView.uss");
        /// <summary>Who changed a note, for the store's activity list.</summary>
        internal const string Actor = "user";
        /// <summary>Below this width the list and the note share one column.</summary>
        internal const float NarrowBelow = 560f;
        /// <summary>Rows drawn at once. "Show more" adds the next page.</summary>
        internal const int PageSize = 200;

        private readonly MemoryPorts _ports;
        private readonly VisualElement _head, _chips, _body, _screen, _foot;
        private readonly ScrollView _list, _detail;
        private readonly TextField _search;
        private readonly Label _searchHint, _status;
        private readonly Button _newButton, _review;
        private readonly Dictionary<string, Button> _rowButtons = new Dictionary<string, Button>();

        private MemorySnapshot _snapshot;
        private List<MemoryRow> _rows = new List<MemoryRow>();
        private MemoryFilter _filter = MemoryFilter.All;
        private MemoryProject _project;
        private DateTime? _lastBackup;
        private string _query = "", _mode = "learn", _drawn;
        private string _cursorId, _openId;
        private bool _openInTrash, _reading;
        private string _readProblem;   // why the open note could not be read; it is tried again at the next look
        private string _trouble;       // what the status line says about a look at the memory that failed
        private VisualElement _notice;
        private Label _noticeText;
        private Button _noticeOk;
        private bool _lookedBack;
        private volatile bool _formSaved;
        private Note _note, _earlier, _editing;
        private IReadOnlyList<HistoryItem> _versions;
        private TextField _fTitle, _fWhen, _fBody, _fTags, _fTriggers, _fApplies;
        private VisualElement _typeRow;
        private Label _formProblem;
        private string _fType = NoteTypes.Plain;
        private bool _started, _loading, _again, _busy, _trashStale = true;
        private int _shown = PageSize, _listStamp, _readStamp, _ticks;

        public MemoryView(MemoryPorts ports)
        {
            _ports = ports ?? MemoryPorts.Real(null);
            AddToClassList("chat");
            AddToClassList("mem");
            var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (sheet != null) styleSheets.Add(sheet);

            _search = new TextField { name = "search" };
            _search.AddToClassList("input");
            _search.AddToClassList("mem-field");
            _search.RegisterValueChangedCallback(e => SetQuery(e.newValue));
            _searchHint = Text(MemoryTexts.SearchHint, "placeholder");
            _searchHint.pickingMode = PickingMode.Ignore;
            _newButton = ActionButton(MemoryActions.New);
            Add(_head = Box("head mem-head", Text(MemoryTexts.TabName, "mem-name"), Box("mem-search", _search, _searchHint), _newButton));
            Add(_chips = Box("mem-chips"));
            // Notes an AI saved wait for the user. The line says how many, whatever chip is chosen, and leads to them.
            _review = Button(null, "", "mem-review", () => SetFilter(MemoryFilter.Review), MemoryTexts.ReviewTip);
            _review.name = "to-review";
            Show(_review, false);
            Add(_review);
            _list = new ScrollView { name = "list", focusable = true };
            _list.AddToClassList("mem-list");
            _detail = new ScrollView { name = "detail" };
            _detail.AddToClassList("mem-detail");
            Add(_body = Box("mem-body", Box("mem-list-pane", _list), Box("mem-detail-pane", _detail)));
            Add(_screen = Box("mem-screen"));
            // How far a restore is, or that one was cut short. Apart from the status line, which any other message replaces.
            Add(_notice = Box("mem-notice", _noticeText = Text("", "notice mem-status wrap"),
                _noticeOk = Button(null, MemoryTexts.Ok, "mem-chip", () => { _ports.MarkRestore(false); Notice("", false); }, "")));
            _notice.name = "notice";
            _noticeText.name = "notice-text";
            _noticeOk.name = "notice-ok";
            Show(_notice, false);
            Add(_status = Text("", "notice mem-status wrap"));
            _status.name = "status";
            Add(_foot = Box("mem-foot"));

            RegisterCallback<GeometryChangedEvent>(e => EnableInClassList("mem-narrow", e.newRect.width < NarrowBelow));
            RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            schedule.Execute(ApplyTheme).Every(1000);   // Unity's theme can be switched while the tab is open
            schedule.Execute(Tick).Every(1000);
            ApplyTheme();
            Say("", false);
            Draw();
            AsWritten(this);
        }

        // ---- note text is shown as it was written -------------------------------------------------------------------

        // Not in every Unity version the package supports, so it is looked up by name and set where it exists.
        private static readonly Action<TextElement, bool> SetParseEscapes = FindParseEscapes();

        private static Action<TextElement, bool> FindParseEscapes()
        {
            try
            {
                const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                System.Reflection.PropertyInfo property = typeof(TextElement).GetProperty("parseEscapeSequences", any);
                System.Reflection.MethodInfo setter = property == null ? null : property.GetSetMethod(true);
                return setter == null ? null : (Action<TextElement, bool>)Delegate.CreateDelegate(typeof(Action<TextElement, bool>), setter);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Makes every text under <paramref name="root"/> show its characters exactly as they are stored: no rich text
        /// tags, no escape sequences, and no tooltip that repeats a text that was cut off. A note could otherwise hide
        /// words from the user who approves it (a colour, a size of zero) or show a link. Every method that draws a
        /// part of the tab ends with this, so no text of the tab can be left out, whoever adds one later.
        /// </summary>
        internal static void AsWritten(VisualElement root)
        {
            if (root == null) return;
            root.Query<TextElement>().ForEach(PlainText);
        }

        private static void PlainText(TextElement text)
        {
            text.enableRichText = false;
            text.displayTooltipWhenElided = false;
            if (SetParseEscapes != null) SetParseEscapes(text, false);
        }

        // ---- for the window and for tests ---------------------------------------------------------------------------

        internal MemorySnapshot Snapshot { get { return _snapshot; } }
        internal IReadOnlyList<MemoryRow> Rows { get { return _rows; } }
        internal string OpenId { get { return _openId; } }
        internal string CursorId { get { return _cursorId; } }
        internal bool Editing { get { return _editing != null; } }
        internal string StatusText { get { return _status.text; } }

        /// <summary>Called when the tab comes into view. The first call opens the memory; nothing is read before that.</summary>
        internal void Activate()
        {
            _started = true;
            Refresh();
            _list.Focus();   // so that Ctrl+F and the arrow keys work at once
        }

        /// <summary>Looks at the memory again and draws what changed. Reads run off the UI thread.</summary>
        internal void Refresh()
        {
            if (_loading)
            {
                _again = true;
                return;
            }
            bool on = true;
            string appData = "";
            DateTime now = DateTime.UtcNow;
            try
            {
                on = _ports.SwitchedOn();
                _mode = _ports.Mode() ?? "learn";
                _project = _ports.Project();
                _lastBackup = _ports.LastBackup();
                appData = _ports.AppData() ?? "";
                now = _ports.Now();
            }
            catch (Exception)
            {
                // A setting that cannot be read right now. The last known values stay.
            }
            if (!on)
            {
                Apply(new MemorySnapshot { SwitchedOn = false });
                return;
            }
            if (_project == null)
            {
                Apply(new MemorySnapshot());   // the project is not known yet: still opening
                return;
            }

            _loading = true;
            MemoryPorts ports = _ports;
            MemoryProject project = _project;
            MemorySnapshot before = _snapshot;
            bool readTrash = _trashStale || _filter == MemoryFilter.Trash;
            _trashStale = false;
            ports.Background(() =>
            {
                MemorySnapshot snapshot;
                string trouble = null;
                try
                {
                    snapshot = Load(ports, project, appData, now, before, readTrash);
                }
                catch (Exception e)
                {
                    trouble = StoreSentence(e);
                    if (trouble == MemoryTexts.Problem) trouble = MemoryTexts.ReadTrouble;
                    snapshot = new MemorySnapshot { State = "Unavailable", StateDetail = trouble };
                }
                ports.ToMain(() =>
                {
                    _loading = false;
                    if (trouble != null) _trashStale = true;
                    if (trouble != null && IsKnown(_snapshot))
                    {
                        // One look that failed says nothing about the memory: the list and a half-typed form stay.
                        _trouble = trouble;
                        Say(trouble, true);
                    }
                    else
                    {
                        if (_trouble != null && _status.text == _trouble) Say("", false);
                        _trouble = null;
                        Apply(snapshot);
                    }
                    if (!_again) return;
                    _again = false;
                    Refresh();
                });
            });
        }

        /// <summary>True for a state the store itself reported.</summary>
        private static bool IsKnown(MemorySnapshot snapshot)
        {
            return snapshot != null && snapshot.SwitchedOn && !string.IsNullOrEmpty(snapshot.State) && snapshot.State != "Unavailable";
        }

        /// <summary>Draws a given state of the memory, as a look at the store would. For tests of the screens.</summary>
        internal void ShowState(MemorySnapshot snapshot)
        {
            _started = true;
            _drawn = null;
            Apply(snapshot);
        }

        internal void SetFilter(MemoryFilter filter)
        {
            _filter = filter;
            _shown = PageSize;
            DrawChips();
            if (filter == MemoryFilter.Trash) Refresh();
            Relist();
        }

        internal void SetQuery(string text)
        {
            _query = text ?? "";
            _searchHint.style.display = _query.Length == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _shown = PageSize;
            Relist();
        }

        /// <summary>Shows a note in the right pane. Its content is read off the UI thread.</summary>
        internal void Open(string id, bool inTrash = false)
        {
            if (id == null || _editing != null) return;
            _openId = id;
            _cursorId = id;
            _openInTrash = inTrash;
            _note = null;
            _earlier = null;
            _versions = null;
            _readProblem = null;
            EnableInClassList("mem-open", true);
            Highlight();
            if (inTrash)
            {
                _reading = false;
                DrawDetail();
                return;
            }
            _reading = true;
            DrawDetail();
            ReadOpenNote();
        }

        private void ReadOpenNote()
        {
            string id = _openId;
            _reading = true;
            int stamp = ++_readStamp;
            MemoryPorts ports = _ports;
            ports.Background(() =>
            {
                Note note = null;
                IReadOnlyList<HistoryItem> versions = null;
                string problem = null;
                try
                {
                    MemoryStore store = ports.Store();
                    if (store != null)
                    {
                        note = store.Read(id);
                        if (note != null) versions = store.History(id);
                    }
                }
                catch (Exception e)
                {
                    note = null;
                    problem = StoreSentence(e);
                    if (problem == MemoryTexts.Problem) problem = MemoryTexts.ReadTrouble;
                }
                ports.ToMain(() =>
                {
                    if (stamp != _readStamp || _openId != id) return;
                    _reading = false;
                    _note = note;
                    _versions = versions;
                    _readProblem = problem;
                    if (_editing == null) DrawDetail();
                });
            });
        }

        /// <summary>Shows an earlier version of the open note.</summary>
        internal void OpenVersion(long rev)
        {
            string id = _openId;
            if (id == null || _note == null || _editing != null) return;
            MemoryPorts ports = _ports;
            ports.Background(() =>
            {
                Note old = null;
                try
                {
                    MemoryStore store = ports.Store();
                    if (store != null) old = store.ReadHistory(id, rev);
                }
                catch (Exception)
                {
                    old = null;
                }
                ports.ToMain(() =>
                {
                    if (_openId != id || _editing != null) return;
                    if (old == null)
                    {
                        Say(MemoryTexts.VersionNotOpened, true);
                        return;
                    }
                    _earlier = old;
                    DrawDetail();
                });
            });
        }

        /// <summary>Carries out a button. The ids are those of <see cref="MemoryActions"/>.</summary>
        internal void Do(string action)
        {
            switch (action)
            {
                case MemoryActions.New: StartEdit(MemoryListModel.NewNote(_project == null ? "" : _project.Key, _project == null ? "" : _project.Label, _project == null ? "" : _project.UnityVersion)); break;
                case MemoryActions.Edit: if (_note != null && _earlier == null && !_openInTrash) StartEdit(_note); break;
                case MemoryActions.Save: SaveEdit(); break;
                case MemoryActions.Cancel: CancelEdit(); break;
                case MemoryActions.Pin: SetPinned(true); break;
                case MemoryActions.Unpin: SetPinned(false); break;
                case MemoryActions.LooksRight: LooksRight(); break;
                case MemoryActions.Archive: Archive(); break;
                case MemoryActions.Restore: Restore(); break;
                case MemoryActions.Delete: Delete(_openId); break;
                case MemoryActions.RestoreFromTrash: RestoreFromTrash(); break;
                case MemoryActions.DeleteForever: DeleteForever(_openId); break;
                case MemoryActions.RestoreVersion: RestoreVersion(); break;
                case MemoryActions.Back: _earlier = null; DrawDetail(); break;
                case MemoryActions.Copy: CopyNote(); break;
                case MemoryActions.BackUp: BackUp(); break;
                case MemoryActions.RestoreBackup: RestoreBackup(); break;
                case MemoryActions.Export: Export(); break;
                case MemoryActions.StartNew: StartNew(); break;
                case MemoryActions.OpenSettings: _ports.OpenSettings(); break;
            }
        }

        /// <summary>Fills the edit form, as typing would. For tests.</summary>
        internal void FillForm(MemoryEdit edit)
        {
            if (_editing == null || edit == null) return;
            _fTitle.SetValueWithoutNotify(edit.Title ?? "");
            _fWhen.SetValueWithoutNotify(edit.When ?? "");
            _fBody.SetValueWithoutNotify(edit.Body ?? "");
            _fTags.SetValueWithoutNotify(edit.Tags ?? "");
            _fTriggers.SetValueWithoutNotify(edit.Triggers ?? "");
            _fApplies.SetValueWithoutNotify(edit.AppliesTo ?? "");
            SetType(edit.Type);
        }

        internal void SetMode(string mode)
        {
            try
            {
                string applies = MemoryListModel.ModeChange(_mode, mode);
                _ports.SetMode(mode);
                _mode = mode;
                Say(applies, false);
            }
            catch (Exception)
            {
                Say(MemoryTexts.Problem, true);
            }
            DrawFooter();
        }

        // ---- loading ------------------------------------------------------------------------------------------------

        /// <summary>Reads what the tab shows. Worker thread. It only reads: nothing is created on disk here.</summary>
        private static MemorySnapshot Load(MemoryPorts ports, MemoryProject project, string appData, DateTime now, MemorySnapshot before, bool readTrash)
        {
            var snapshot = new MemorySnapshot { AppData = appData ?? "", Shared = project != null && project.Shared, Limits = MemoryPorts.Limits() };
            MemoryStore store = ports.Store();
            if (store == null)
            {
                snapshot.State = "Unavailable";
                snapshot.StateDetail = ports.Problem() ?? "";
                return snapshot;
            }
            StoreState state = store.State;
            snapshot.State = state.ToString();
            snapshot.StateDetail = store.StateDetail ?? "";
            snapshot.KeyUnreadNow = store.KeyUnreadNow;
            snapshot.CanWrite = store.CanWrite;
            snapshot.Folder = store.Folder ?? "";
            if (state != StoreState.Ready) return snapshot;

            snapshot.Entries = new List<IndexEntry>(store.Entries());
            foreach (IndexEntry entry in snapshot.Entries)
            {
                if (entry == null || entry.Id == null) continue;
                NoteUsage usage = store.Usage(entry.Id);
                if (usage == null) continue;
                if (usage.Uses <= 0 && usage.Recurrences <= 0) continue;
                snapshot.Use[entry.Id] = new MemoryUse { Uses = usage.Uses, LastUsed = usage.LastUsed, CameBack = usage.Recurrences };
            }

            // Listing the trash opens every file in it, so it is read again only when it may have changed.
            bool same = before != null && before.State == snapshot.State && before.Trash != null && before.Entries != null && before.Entries.Count == snapshot.Entries.Count;
            if (readTrash || !same)
            {
                foreach (TrashItem item in store.Trash())
                    if (item != null) snapshot.Trash.Add(new MemoryTrashEntry { Id = item.Id, Title = item.Title, Type = item.Type, DeletedAt = item.DeletedAt });
                foreach (TrashItem item in store.Damaged())
                    snapshot.Trash.Add(new MemoryTrashEntry { Id = item.Id, Title = item.Title, Type = item.Type, DeletedAt = item.DeletedAt, Damaged = true });
            }
            else
            {
                snapshot.Trash = before.Trash;
            }

            snapshot.CharsThisWeek = store.CharsServedSince(now.AddDays(-7));
            snapshot.PinnedChars = MemoryService.PinnedChars(store, snapshot.Entries);
            snapshot.QuarantineFolder = Path.Combine(snapshot.Folder, "quarantine");
            snapshot.Quarantined = CountFiles(snapshot.QuarantineFolder);
            return snapshot;
        }

        private static int CountFiles(string folder)
        {
            try
            {
                return Directory.Exists(folder) ? Directory.GetFiles(folder).Length : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private void Apply(MemorySnapshot snapshot)
        {
            _snapshot = snapshot;
            string signature = MemoryListModel.Signature(snapshot) + "|" + _mode + "|" + (_lastBackup.HasValue ? _lastBackup.Value.Ticks : 0L) + "|" + SafeDay();
            if (signature != _drawn)
            {
                _drawn = signature;
                Draw();
            }
            RetryOpenNote();
            if (!_lookedBack && MemoryListModel.Writable(snapshot)) LookBack();
        }

        /// <summary>Once, when the memory can first be used: what a script reload or an end of Unity interrupted.</summary>
        private void LookBack()
        {
            _lookedBack = true;
            if (!_busy && _ports.RestoreCutShort()) Notice(MemoryTexts.RestoreInterrupted, true);
            Note note;
            MemoryEdit edit;
            if (_editing != null || !MemoryListModel.ReadDraft(_ports.Draft(), out note, out edit)) return;
            StartEdit(note);
            FillForm(edit);
            _fTitle.Blur();   // a new form selects its title: the next key of someone who was typing below would replace it
            Say(MemoryTexts.DraftBack, false);
        }

        /// <summary>The window goes away, for a script reload for example: a half-typed form is kept until the tab is back.</summary>
        internal void KeepDraft()
        {
            if (!_lookedBack) return;   // a kept form was not shown yet, so it stays kept
            _ports.SetDraft(_editing == null || _formSaved ? "" : MemoryListModel.DraftText(_editing, Typed()));
        }

        private void Notice(string text, bool canClose)
        {
            _noticeText.text = text;
            Show(_noticeOk, canClose);
            Show(_notice, text.Length > 0);
        }

        /// <summary>True while another change runs. Says so: a button that does nothing looks broken.</summary>
        private bool MustWait()
        {
            if (_busy) Say(MemoryTexts.PleaseWait, false);
            return _busy;
        }

        /// <summary>
        /// The open note could not be read, because its file was in use for example. While the note is still listed it is
        /// read again at every look, without a word and without moving the mark.
        /// </summary>
        private void RetryOpenNote()
        {
            if (_readProblem == null || _reading || _openInTrash || _openId == null || _editing != null || !IsKnown(_snapshot)) return;
            if (EntryOf(_openId) != null)
            {
                ReadOpenNote();
                return;
            }
            _readProblem = null;
            DrawDetail();
        }

        private IndexEntry EntryOf(string id)
        {
            if (_snapshot != null && _snapshot.Entries != null)
                foreach (IndexEntry entry in _snapshot.Entries)
                    if (entry != null && entry.Id == id) return entry;
            return null;
        }

        /// <summary>The user's day, so that "today" turns into "yesterday" after midnight.</summary>
        private string SafeDay()
        {
            try
            {
                return MemoryListModel.ToLocal(_ports.Now()).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return "";
            }
        }

        private void Tick()
        {
            if (!_started || !IsShown()) return;   // a hidden tab does no work
            _ticks++;
            bool waiting = MemoryListModel.ScreenOf(_snapshot) == MemoryScreen.Loading;
            if (waiting || _ticks % 3 == 0) Refresh();
        }

        private bool IsShown()
        {
            if (panel == null) return false;
            for (VisualElement e = this; e != null; e = e.parent)
                if (e.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        private void ApplyTheme()
        {
            EnableInClassList("light", !EditorGUIUtility.isProSkin);
        }

        // ---- drawing ------------------------------------------------------------------------------------------------

        private static void Show(VisualElement e, bool on)
        {
            e.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private MemoryLimits Limits
        {
            get { return _snapshot == null || _snapshot.Limits == null ? new MemoryLimits() : _snapshot.Limits; }
        }

        private void Draw()
        {
            MemoryScreen screen = MemoryListModel.ScreenOf(_snapshot);
            bool notes = screen == MemoryScreen.Notes;
            bool open = notes || screen == MemoryScreen.Empty;
            if (!open && screen != MemoryScreen.Loading && _editing != null)
            {
                _editing = null;                        // the memory went away under the form
                Say(MemoryTexts.FormClosed, true);
            }
            bool form = _editing != null;

            Show(_head, notes);
            Show(_chips, notes);
            if (!notes) Show(_review, false);
            Show(_body, notes || form);
            Show(_screen, !notes && !form);
            Show(_foot, open);
            EnableInClassList("mem-solo", !notes);      // nothing to list: the form takes the whole width
            _newButton.SetEnabled(MemoryListModel.Writable(_snapshot));

            if (!notes && !form) DrawScreen(screen);
            if (notes)
            {
                DrawChips();
                Relist();
            }
            if (!form)
            {
                FollowOpenNote();
                DrawDetail();
            }
            if (open) DrawFooter();
        }

        private void DrawScreen(MemoryScreen screen)
        {
            _screen.Clear();
            MemoryScreenText text = MemoryListModel.ScreenText(_snapshot);
            VisualElement column = Box("mem-screen-col");
            if (text.Title.Length > 0)
            {
                Label title = Text(text.Title, "empty-title wrap");
                title.name = "screen-title";
                column.Add(title);
            }
            foreach (string line in text.Lines) column.Add(Text(line, "empty-sub mem-screen-line wrap"));
            if (text.Buttons.Count > 0)
            {
                VisualElement buttons = Box("buttons");
                for (int i = 0; i < text.Buttons.Count; i++)
                {
                    Button button = ActionButton(text.Buttons[i]);
                    if (i == 0) button.AddToClassList("primary");
                    buttons.Add(button);
                }
                column.Add(buttons);
            }
            if ((screen == MemoryScreen.Locked || screen == MemoryScreen.Newer) && _snapshot != null && !string.IsNullOrEmpty(_snapshot.Folder))
                column.Add(Text(MemoryTexts.StoredIn + MemoryListModel.FolderText(_snapshot.Folder, _snapshot.AppData), "hint mem-screen-folder wrap"));
            _screen.Add(column);
            AsWritten(_screen);
        }

        private void DrawChips()
        {
            _chips.Clear();
            MemoryCounts counts = MemoryListModel.Counts(_snapshot);
            foreach (MemoryChip chip in MemoryListModel.Chips(counts, Limits))
            {
                MemoryFilter filter = chip.Filter;
                Button button = Button(null, chip.Label, "mem-chip" + (filter == _filter ? " on" : ""), () => SetFilter(filter), chip.Tooltip);
                button.name = "chip-" + filter;
                _chips.Add(button);
            }
            AsWritten(_chips);

            string waiting = MemoryListModel.ReviewText(counts);
            _review.Q<Label>().text = waiting;
            Show(_review, waiting.Length > 0);
        }

        /// <summary>Works out the rows off the UI thread (the search runs there too) and draws them when they are still wanted.</summary>
        private void Relist()
        {
            MemorySnapshot snapshot = _snapshot;
            if (snapshot == null) return;
            MemoryFilter filter = _filter;
            string query = _query;
            MemoryProject project = _project;
            DateTime now = _ports.Now();
            int stamp = ++_listStamp;
            MemoryPorts ports = _ports;
            ports.Background(() =>
            {
                List<MemoryRow> rows;
                try
                {
                    var context = new SearchContext { Now = now };
                    if (project != null)
                    {
                        context.UnityMajor = project.UnityMajor;
                        context.Pipeline = project.Pipeline;
                        context.Platform = project.Platform;
                        context.ProjectKey = project.Key;
                    }
                    context.Usage = id =>
                    {
                        MemoryUse use = MemoryListModel.UseOf(snapshot, id);
                        return use == null ? null : new NoteUsage { Uses = use.Uses, LastUsed = use.LastUsed };
                    };
                    rows = MemoryListModel.Rows(snapshot, filter, query, context, now);
                }
                catch (Exception)
                {
                    rows = new List<MemoryRow>();
                }
                ports.ToMain(() =>
                {
                    if (stamp != _listStamp) return;
                    _rows = rows;
                    DrawList();
                });
            });
        }

        private void DrawList()
        {
            FillList();
            AsWritten(_list);
        }

        private void FillList()
        {
            _list.Clear();
            _rowButtons.Clear();
            if (_rows.Count == 0)
            {
                Label none = Text(MemoryListModel.EmptyListText(_filter, _query), "hint mem-none wrap");
                none.name = "list-empty";
                _list.Add(none);
                return;
            }
            bool trash = _filter == MemoryFilter.Trash;
            int count = Math.Min(_rows.Count, _shown);
            for (int i = 0; i < count; i++)
            {
                MemoryRow row = _rows[i];
                string id = row.Id;
                var button = new Button(() => Open(id, trash)) { name = "row-" + id };
                button.ClearClassList();
                button.AddToClassList("b");
                button.AddToClassList("mem-row");
                VisualElement mark = Box(row.Unconfirmed ? "mem-mark new" : row.Pinned ? "mem-mark pin" : "mem-mark");
                button.Add(mark);
                button.Add(Box("mem-row-text", Text(row.Title, "mem-row-title"), Text(row.Detail, "hint mem-row-detail")));
                _rowButtons[id] = button;
                _list.Add(button);
            }
            if (_rows.Count > count)
            {
                Button more = Button(null, "Show " + MemoryListModel.Number(Math.Min(PageSize, _rows.Count - count)) + " more", "btn quiet mem-more", () => { _shown += PageSize; DrawList(); });
                more.name = "more";
                _list.Add(more);
            }
            Highlight();
        }

        private void Highlight()
        {
            foreach (KeyValuePair<string, Button> row in _rowButtons)
            {
                row.Value.EnableInClassList("on", row.Key == _openId);
                row.Value.EnableInClassList("at", row.Key == _cursorId);
            }
        }

        /// <summary>The open note may have changed or gone while the tab looked away.</summary>
        private void FollowOpenNote()
        {
            if (_openId == null || _openInTrash || _note == null || _snapshot == null || _snapshot.Entries == null) return;
            IndexEntry found = EntryOf(_openId);
            if (found == null)
            {
                _note = null;
                _earlier = null;
                _reading = false;
            }
            else if (found.Rev != _note.Rev && !_reading)
            {
                Open(_openId);
            }
        }

        private void DrawDetail()
        {
            if (_editing != null) return;   // the form is drawn once, when editing starts
            FillDetail();
            AsWritten(_detail);
        }

        private void FillDetail()
        {
            _detail.Clear();
            if (_openId == null)
            {
                _detail.Add(Text(MemoryTexts.PickANote, "hint mem-none wrap"));
                return;
            }

            DateTime now = _ports.Now();
            MemoryDetail detail = null;
            if (_openInTrash)
            {
                MemoryTrashEntry item = MemoryListModel.TrashEntry(_snapshot, _openId);
                if (item != null) detail = MemoryListModel.TrashDetail(item, _snapshot, now);
            }
            else if (_note != null)
            {
                detail = _earlier != null ? MemoryListModel.EarlierDetail(_earlier, _snapshot, now) : MemoryListModel.Detail(_note, _snapshot, now);
            }

            Button back = Button(null, "\u2190 " + MemoryTexts.AllNotes, "btn quiet mem-back", CloseNote);
            back.name = "to-list";
            _detail.Add(back);
            if (detail == null)
            {
                Label gone = Text(_readProblem ?? (_reading ? MemoryTexts.Loading : MemoryTexts.NoteGone), "hint mem-none wrap");
                gone.name = "note-gone";
                _detail.Add(gone);
                return;
            }

            Label title = Selectable(detail.Title, "mem-title wrap");
            title.name = "note-title";
            _detail.Add(title);
            Label meta = Text(detail.Meta, "hint mem-meta wrap");
            meta.name = "note-meta";
            _detail.Add(meta);
            foreach (string notice in detail.Notices) _detail.Add(Text(notice, "mem-flag wrap"));
            if (detail.When.Length > 0)
            {
                Label when = Selectable(detail.When, "mem-when wrap");
                when.name = "note-when";
                _detail.Add(when);
            }
            if (detail.Body.Length > 0)
            {
                Label body = Selectable(detail.Body, "mem-text wrap");
                body.name = "note-body";
                _detail.Add(body);
            }
            foreach (MemoryField field in detail.Fields)
                _detail.Add(Box("mem-pair", Text(field.Label, "hint mem-pair-name"), Selectable(field.Text, "mem-pair-text wrap")));
            if (detail.Counts.Length > 0)
            {
                Label counts = Text(detail.Counts, "hint mem-counts wrap");
                counts.name = "note-counts";
                _detail.Add(counts);
            }
            if (!string.IsNullOrEmpty(_openId))
            {
                Label id = Selectable(MemoryTexts.IdPrefix + _openId, "hint mem-id");   // an approval card in the Chat names notes by id
                id.name = "note-id";
                _detail.Add(id);
            }

            VisualElement buttons = Box("buttons");
            foreach (string action in detail.Actions)
            {
                Button button = ActionButton(action);
                string why;
                if (detail.Disabled.TryGetValue(action, out why))
                {
                    button.SetEnabled(false);   // shown, so the user sees it exists, with the reason it cannot be pressed yet
                    button.tooltip = why;
                }
                buttons.Add(button);
            }
            _detail.Add(buttons);

            if (detail.Related.Count > 0)
            {
                _detail.Add(Text(MemoryTexts.LabelRelated, "mem-sub"));
                foreach (MemoryLink link in detail.Related)
                {
                    string id = link.Id;
                    Button to = Button(null, link.Title, "mem-link", () => Open(id));
                    to.name = "link-" + id;
                    _detail.Add(to);
                }
            }
            if (_earlier == null && !_openInTrash && _versions != null && _versions.Count > 0)
            {
                _detail.Add(Text(MemoryTexts.LabelVersions, "mem-sub"));
                foreach (HistoryItem version in _versions)
                {
                    if (version == null) continue;
                    long rev = version.Rev;
                    Button to = Button(null, MemoryListModel.VersionText(rev, version.Updated, now), "mem-link", () => OpenVersion(rev));
                    to.name = "version-" + rev;
                    _detail.Add(to);
                }
            }
        }

        private void DrawFooter()
        {
            _foot.Clear();
            MemoryFooter footer = MemoryListModel.Footer(_snapshot, _mode, _lastBackup, _ports.Now());
            bool ready = _snapshot != null && _snapshot.State == "Ready";
            bool hasNotes = ready && _snapshot.Entries != null && _snapshot.Entries.Count > 0;

            VisualElement modes = Box("mem-modes", Text(MemoryTexts.ThisProject, "mem-foot-name"));
            foreach (MemoryModeChoice choice in MemoryListModel.Modes())
            {
                string id = choice.Id;
                Button button = Button(null, choice.Name, "mem-chip" + (choice.Name == footer.ModeName ? " on" : ""), () => SetMode(id), choice.Hint + (id == _mode ? "" : " " + MemoryListModel.ModeChange(_mode, id)));
                button.name = "mode-" + id;
                modes.Add(button);
            }
            _foot.Add(modes);
            FootLine(footer.ModeHint, "mode-hint", "hint");
            FootLine(footer.Shared, "foot-shared", "hint");
            FootLine(footer.Tokens, "foot-tokens", "hint");
            FootLine(footer.Pinned, "foot-pinned", "hint");

            Label folder = Text(footer.Folder, "hint mem-folder wrap");
            folder.name = "foot-folder";
            Button backUp = ActionButton(MemoryActions.BackUp);
            backUp.SetEnabled(hasNotes);
            Button restore = ActionButton(MemoryActions.RestoreBackup);
            restore.Q<Label>().text = MemoryTexts.RestoreShort;
            restore.SetEnabled(MemoryListModel.Writable(_snapshot));
            Button export = ActionButton(MemoryActions.Export);
            export.SetEnabled(hasNotes);
            _foot.Add(Box("mem-foot-row", folder, Box("buttons mem-foot-buttons", backUp, restore, export)));

            FootLine(footer.ReadOnly, "foot-read-only", "notice mem-warn");
            FootLine(footer.Quarantine, "foot-set-aside", "notice mem-warn");
            FootLine(footer.Reminder, "foot-reminder", "notice mem-warn");
            AsWritten(_foot);
        }

        private void FootLine(string text, string name, string classes)
        {
            if (string.IsNullOrEmpty(text)) return;
            Label line = Text(text, classes + " wrap");
            line.name = name;
            _foot.Add(line);
        }

        private Button ActionButton(string action)
        {
            string icon = action == MemoryActions.New ? "plus" : action == MemoryActions.Edit ? "pen" : action == MemoryActions.Copy ? "copy" : action == MemoryActions.LooksRight ? "check" : null;
            Button button = Button(icon, MemoryActions.Label(action), "btn", () => Do(action), MemoryActions.Tooltip(action, Limits));
            button.name = "do-" + action;
            return button;
        }

        private void Say(string text, bool bad)
        {
            _status.text = text ?? "";
            _status.EnableInClassList("bad", bad);
            Show(_status, !string.IsNullOrEmpty(text));
        }

        // ---- the edit form ------------------------------------------------------------------------------------------

        private void StartEdit(Note note)
        {
            if (note == null || !MemoryListModel.Writable(_snapshot) || MustWait()) return;
            _editing = note;
            _formSaved = false;
            _earlier = null;
            EnableInClassList("mem-open", true);
            Show(_body, true);
            Show(_screen, false);
            Say("", false);

            MemoryEdit edit = MemoryEdit.From(note);
            _detail.Clear();
            Label heading = Text(note.Id == null ? MemoryTexts.NewNoteTitle : MemoryTexts.EditNoteTitle, "mem-title");
            heading.name = "form-title";
            _detail.Add(heading);
            _fTitle = Field("f-title", MemoryTexts.FieldTitle, null, edit.Title, false);
            _fWhen = Field("f-when", MemoryTexts.FieldWhen, MemoryTexts.HintWhen, edit.When, false);
            _fBody = Field("f-body", MemoryTexts.FieldBody, null, edit.Body, true);
            _detail.Add(Text(MemoryTexts.FieldType, "hint mem-label"));
            _typeRow = Box("mem-types");
            foreach (MemoryTypeChoice type in MemoryListModel.Types())
            {
                string id = type.Id;
                Button button = Button(null, type.Name, "mem-chip", () => SetType(id), type.Hint);
                button.name = "type-" + id;
                _typeRow.Add(button);
            }
            _detail.Add(_typeRow);
            SetType(edit.Type);
            _fTags = Field("f-tags", MemoryTexts.LabelTags, MemoryTexts.HintTags, edit.Tags, false);
            _fTriggers = Field("f-triggers", MemoryTexts.LabelTriggers, MemoryTexts.HintTriggers, edit.Triggers, true);
            _fTriggers.AddToClassList("mem-lines");
            _fApplies = Field("f-applies", MemoryTexts.LabelAppliesTo, MemoryTexts.HintAppliesTo, edit.AppliesTo, false);
            _formProblem = Text("", "notice bad wrap");
            _formProblem.name = "form-problem";
            _detail.Add(_formProblem);
            Button save = ActionButton(MemoryActions.Save);
            save.AddToClassList("primary");
            _detail.Add(Box("buttons", save, ActionButton(MemoryActions.Cancel)));
            AsWritten(_detail);   // the form shows the note's own characters too, so that what is saved is what was seen
            _fTitle.Focus();
        }

        private TextField Field(string name, string label, string hint, string value, bool area)
        {
            _detail.Add(Text(label, "hint mem-label"));
            var field = new TextField { multiline = area, name = name };
            field.AddToClassList("input");
            field.AddToClassList("mem-field");
            if (area) field.AddToClassList("mem-area");
            field.SetValueWithoutNotify(value ?? "");
            _detail.Add(field);
            if (hint != null) _detail.Add(Text(hint, "hint mem-hint wrap"));
            return field;
        }

        private void SetType(string type)
        {
            _fType = NoteTypes.IsValid(type) ? type : NoteTypes.Plain;
            if (_typeRow == null) return;
            foreach (VisualElement child in _typeRow.Children())
                child.EnableInClassList("on", child.name == "type-" + _fType);
        }

        private void CancelEdit()
        {
            if (_editing == null) return;
            _editing = null;
            _ports.SetDraft("");
            if (_openId == null) EnableInClassList("mem-open", false);
            Say("", false);
            _drawn = null;
            Draw();
        }

        /// <summary>What stands in the form now.</summary>
        private MemoryEdit Typed()
        {
            return new MemoryEdit
            {
                Title = _fTitle.value, When = _fWhen.value, Body = _fBody.value, Type = _fType,
                Tags = _fTags.value, Triggers = _fTriggers.value, AppliesTo = _fApplies.value,
            };
        }

        private void SaveEdit()
        {
            Note original = _editing;
            if (original == null) return;
            MemoryEdit edit = Typed();
            MemoryPorts ports = _ports;
            DateTime now = ports.Now();
            Run(store =>
            {
                // The rules and the search for keys and passwords run here, off the UI thread. What the user saves in
                // the form is the user's own text, so the note counts as approved from this moment.
                MemoryEditResult ready = MemoryListModel.Prepare(original, edit, now);
                if (!ready.Ok) return new Outcome { Said = ready.Problem, Bad = true, Then = () => FormProblem(ready.Problem) };
                try
                {
                    Note saved = store.Save(ready.Note, Actor, original.Id == null ? -1 : original.Rev);
                    _formSaved = true;   // a script reload from here on has nothing to keep
                    string id = saved == null ? ready.Note.Id : saved.Id;
                    return new Outcome
                    {
                        Said = ready.Notice.Length > 0 ? ready.Notice : MemoryTexts.Saved,
                        Then = () =>
                        {
                            _editing = null;
                            ports.SetDraft("");
                            if (id == null) CloseNote();
                            else Open(id);
                        },
                    };
                }
                catch (MemoryConflictException)
                {
                    // Someone changed the note meanwhile. The typed text stays; saving again puts it on top of the
                    // other change, which the store keeps as an earlier version. A note that was deleted meanwhile
                    // cannot be saved any more, so the form goes on as a new note.
                    Note fresh = store.Read(original.Id);
                    bool deleted = fresh == null;
                    if (deleted) fresh = MemoryListModel.AsNewNote(original);
                    string said = !deleted ? MemoryTexts.Conflict : original.Pinned ? MemoryTexts.DeletedMeanwhile + " " + MemoryTexts.NewNoteNotPinned : MemoryTexts.DeletedMeanwhile;
                    return new Outcome
                    {
                        Said = said, Bad = true,
                        Then = () =>
                        {
                            if (_editing != original) return;
                            _editing = fresh;
                            if (deleted) _detail.Q<Label>("form-title").text = MemoryTexts.NewNoteTitle;
                            FormProblem(said);
                        },
                    };
                }
            });
        }

        private void FormProblem(string problem)
        {
            if (_formProblem != null && _editing != null) _formProblem.text = problem ?? "";
        }

        // ---- the buttons --------------------------------------------------------------------------------------------

        private sealed class Outcome
        {
            public string Said = "";
            public bool Bad;
            /// <summary>Runs on the UI thread before the tab looks at the memory again.</summary>
            public Action Then;
        }

        /// <summary>
        /// One change to the memory: off the UI thread, one at a time. Whatever happens, the tab says one plain sentence
        /// and looks at the memory again.
        /// </summary>
        /// <param name="ended">Runs on the UI thread when the work is over, however it ended.</param>
        private void Run(Func<MemoryStore, Outcome> work, Action ended = null)
        {
            if (MustWait()) return;
            _busy = true;
            Say(MemoryTexts.Working, false);
            MemoryPorts ports = _ports;
            ports.Background(() =>
            {
                Outcome outcome;
                try
                {
                    MemoryStore store = ports.Store();
                    outcome = store == null ? new Outcome { Said = ports.Problem() ?? MemoryTexts.Problem, Bad = true } : work(store);
                }
                catch (Exception e)
                {
                    outcome = new Outcome { Said = StoreSentence(e), Bad = true };
                }
                if (outcome == null) outcome = new Outcome();
                ports.ToMain(() =>
                {
                    _busy = false;
                    if (ended != null) ended();
                    _trashStale = true;
                    Say(outcome.Said, outcome.Bad);
                    try
                    {
                        if (outcome.Then != null) outcome.Then();
                    }
                    catch (Exception)
                    {
                        Say(MemoryTexts.Problem, true);
                    }
                    _drawn = null;
                    Refresh();
                });
            });
        }

        /// <summary>
        /// One plain sentence for an error. The memory's own errors carry such a sentence; anything else gets a fixed
        /// one, because an unknown error's text could hold a path or a piece of a note.
        /// </summary>
        internal static string Sentence(Exception e)
        {
            if (e is MemoryConflictException || e is MemoryStateException || e is MemoryBusyException || e is MemoryBackupException)
            {
                string said = MemoryListModel.Plain(e.Message);
                if (said.Length > 0) return said;
            }
            return MemoryTexts.Problem;
        }

        private static Outcome Gone()
        {
            return new Outcome { Said = MemoryTexts.NoteGone, Bad = true };
        }

        private void CloseNote()
        {
            _openId = null;
            _openInTrash = false;
            _note = null;
            _earlier = null;
            _versions = null;
            _reading = false;
            _readProblem = null;
            EnableInClassList("mem-open", false);
            Highlight();
            if (_editing == null) DrawDetail();
        }

        /// <summary>
        /// The note in the memory is no longer the one on screen. Nothing was saved; the tab says so and opens the note
        /// again, so that the user approves or pins only words they have read.
        /// </summary>
        private Outcome Changed(string id)
        {
            return new Outcome { Said = MemoryTexts.ChangedWhileReading, Bad = true, Then = () => Open(id) };
        }

        private Outcome Refused(MemoryEditResult result, string id)
        {
            return result.Changed ? Changed(id) : new Outcome { Said = result.Problem, Bad = true };
        }

        private void SetPinned(bool pin)
        {
            string id = _openId;
            Note shown = _note;   // a pin belongs to the words on screen, like an approval
            if (id == null || shown == null || _openInTrash || _earlier != null) return;
            if (pin)
            {
                string problem = MemoryListModel.PinProblem(_snapshot, id);
                if (problem != null)
                {
                    Say(problem, true);
                    return;
                }
            }
            Run(store =>
            {
                MemoryEditResult ready = MemoryListModel.Pin(shown, store.Read(id), pin);
                if (!ready.Ok) return Refused(ready, id);
                try
                {
                    // A pin is not a new wording: no earlier version is made. The revision that was read must still be there.
                    store.Save(ready.Note, Actor, ready.Note.Rev, false);
                }
                catch (MemoryConflictException)
                {
                    return Changed(id);
                }
                return new Outcome { Said = pin ? MemoryTexts.PinnedNote : MemoryTexts.UnpinnedDone, Then = () => Open(id) };
            });
        }

        private void LooksRight()
        {
            string id = _openId;
            Note shown = _note;   // the approval belongs to the words on screen, not to whatever the memory holds by now
            if (id == null || shown == null || _openInTrash || _earlier != null) return;
            DateTime now = _ports.Now();
            Run(store =>
            {
                MemoryEditResult ready = MemoryListModel.Approve(shown, store.Read(id), now);
                if (!ready.Ok) return Refused(ready, id);
                try
                {
                    store.Save(ready.Note, Actor, shown.Rev, false);
                }
                catch (MemoryConflictException)
                {
                    return Changed(id);
                }
                return new Outcome { Said = MemoryTexts.ConfirmedDone, Then = () => Open(id) };
            });
        }

        private void Archive()
        {
            string id = _openId;
            if (id == null || _openInTrash) return;
            Run(store => store.SetStatus(id, NoteStatus.Archived, Actor) ? new Outcome { Said = MemoryTexts.ArchivedDone, Then = () => Open(id) } : Gone());
        }

        /// <summary>Brings an archived note back in the state it had. Putting a note away and back never approves it.</summary>
        private void Restore()
        {
            string id = _openId;
            if (id == null || _openInTrash) return;
            MemoryLimits limits = Limits;
            Run(store =>
            {
                Note note = store.Read(id);
                if (note == null) return Gone();
                if (note.Status != NoteStatus.Archived) return new Outcome { Then = () => Open(id) };   // already back
                MemoryEditResult back = MemoryListModel.BringBack(note);
                if (!back.Ok) return new Outcome { Said = back.Problem, Bad = true };
                string said = MemoryListModel.RestoredText(note);
                if (note.Pinned && MemoryListModel.NoRoomForPin(store.Entries(), id, limits))
                {
                    note.Status = MemoryListModel.RestoredStatus(note);
                    note.Pinned = false;
                    store.Save(note, Actor, note.Rev, false);
                    return new Outcome { Said = said + " " + MemoryListModel.CameBackUnpinned(limits), Then = () => Open(id) };
                }
                return store.SetStatus(id, MemoryListModel.RestoredStatus(note), Actor) ? new Outcome { Said = said, Then = () => Open(id) } : Gone();
            });
        }

        private string TitleOf(string id)
        {
            IndexEntry entry = EntryOf(id);
            if (entry != null) return entry.Title;
            MemoryTrashEntry item = MemoryListModel.TrashEntry(_snapshot, id);
            return item == null ? "" : item.Title;
        }

        private void Delete(string id)
        {
            if (id == null || !MemoryListModel.Writable(_snapshot)) return;
            if (!_ports.Confirm(MemoryTexts.DeleteTitle, MemoryListModel.DeleteQuestion(Limits, TitleOf(id)), MemoryActions.Label(MemoryActions.Delete), MemoryActions.Label(MemoryActions.Cancel))) return;
            Run(store => store.Delete(id, Actor) ? new Outcome { Said = MemoryTexts.DeletedDone, Then = () => { if (_openId == id) CloseNote(); } } : Gone());
        }

        private void RestoreFromTrash()
        {
            string id = _openId;
            if (id == null || !_openInTrash) return;
            MemoryTrashEntry item = MemoryListModel.TrashEntry(_snapshot, id);
            bool damaged = item != null && item.Damaged;
            MemoryLimits limits = Limits;
            Run(store =>
            {
                if (damaged ? !store.RestoreDamaged(id, Actor) : !store.RestoreFromTrash(id, Actor)) return Gone();
                string about = AfterTrash(store, id, limits);
                return new Outcome { Said = MemoryTexts.TrashRestoredDone + (about.Length > 0 ? " " + about : ""), Then = CloseNote };
            });
        }

        /// <summary>
        /// The trash does not say which notes are pinned, so this looks at the note once it is back and takes the pin
        /// away when there is no room for it. Gives what the tab has to add. Whatever fails here, the note is back.
        /// </summary>
        private static string AfterTrash(MemoryStore store, string id, MemoryLimits limits)
        {
            bool tooMany = false;
            try
            {
                foreach (IndexEntry entry in store.Entries())
                    if (entry.Id == id) tooMany = entry.Pinned && entry.Status != NoteStatus.Archived && MemoryListModel.NoRoomForPin(store.Entries(), id, limits);
                if (!tooMany) return "";
                Note note = store.Read(id);
                if (note == null || !note.Pinned) return "";
                note.Pinned = false;
                store.Save(note, Actor, note.Rev, false);
                return MemoryListModel.CameBackUnpinned(limits);
            }
            catch (Exception)
            {
                return tooMany ? MemoryListModel.TooManyPinned(limits) : "";
            }
        }

        private void DeleteForever(string id)
        {
            if (id == null || !MemoryListModel.Writable(_snapshot)) return;
            if (!_ports.Confirm(MemoryTexts.DeleteForeverTitle, MemoryListModel.DeleteForeverQuestion(TitleOf(id)), MemoryActions.Label(MemoryActions.DeleteForever), MemoryActions.Label(MemoryActions.Cancel))) return;
            Run(store =>
            {
                try
                {
                    return store.DeleteForever(id) ? new Outcome { Said = MemoryTexts.DeletedForeverDone, Then = () => { if (_openId == id) CloseNote(); } } : Gone();
                }
                catch (IOException e)
                {
                    return new Outcome { Said = StoreSentence(e), Bad = true };   // a file in use: nothing is lost, the user can try again
                }
            });
        }

        /// <summary>
        /// The store's own sentence when a file could not be deleted. It comes as a plain IOException; an error of the
        /// system has the same type but names a path or something in quotes, and gets the general sentence instead.
        /// </summary>
        internal static string StoreSentence(Exception e)
        {
            if (e == null || e.GetType() != typeof(IOException)) return e == null ? MemoryTexts.Problem : Sentence(e);
            string said = MemoryListModel.Plain(e.Message);
            bool plain = said.Length > 0 && said.Length <= 200 && said.EndsWith(".", StringComparison.Ordinal) && said.IndexOfAny(new[] { '\\', '/', ':', '"' }) < 0;
            return plain ? said : MemoryTexts.Problem;
        }

        private void RestoreVersion()
        {
            Note current = _note, old = _earlier;
            if (current == null || old == null) return;
            Run(store =>
            {
                MemoryEditResult ready = MemoryListModel.RestoreVersion(current, old);
                if (!ready.Ok) return new Outcome { Said = ready.Problem, Bad = true };
                store.Save(ready.Note, Actor, current.Rev);
                return new Outcome { Said = MemoryTexts.VersionRestoredDone, Then = () => Open(current.Id) };
            });
        }

        private void CopyNote()
        {
            Note note = _earlier ?? _note;
            if (note == null) return;
            _ports.Copy(MemoryListModel.CopyText(note));
            Say(MemoryTexts.CopiedDone, false);
        }

        private void BackUp()
        {
            if (MustWait()) return;
            string path = _ports.SaveFile(MemoryTexts.BackupTitle, MemoryListModel.BackupFileName(_ports.Now()));
            if (string.IsNullOrEmpty(path)) return;
            string projectFolder = _project == null ? null : _project.Folder;
            MemoryLimits limits = Limits;
            MemoryPorts ports = _ports;
            _busy = true;
            Say(MemoryTexts.Working, false);
            ports.Background(() =>
            {
                // The place is checked before the passphrase is asked for.
                string problem = null;
                try
                {
                    RuleResult place = MemoryBackup.CheckDestination(path, projectFolder);
                    if (place != null && !place.Ok) problem = string.IsNullOrEmpty(place.Problem) ? MemoryTexts.Problem : place.Problem;
                }
                catch (Exception e)
                {
                    problem = Sentence(e);
                }
                ports.ToMain(() =>
                {
                    _busy = false;
                    Say(problem, problem != null);
                    if (problem != null) return;
                    PassphraseAnswer answer = ports.AskPassphrase(true, limits);
                    if (answer == null || string.IsNullOrEmpty(answer.Passphrase)) return;
                    string passphrase = answer.Passphrase;
                    DateTime now = ports.Now();
                    string lost = MemoryListModel.BackupPlace(path, ports.Profile());
                    Run(store =>
                    {
                        int notes = MemoryBackup.Write(store, path, passphrase);
                        long bytes = 0;
                        try { bytes = new FileInfo(path).Length; }
                        catch (Exception) { bytes = 0; }
                        return new Outcome { Said = MemoryListModel.BackupDone(notes, bytes) + lost, Then = () => ports.SetLastBackup(now) };
                    });
                });
            });
        }

        private void RestoreBackup()
        {
            if (MustWait()) return;
            bool locked = _snapshot != null && _snapshot.State == "Locked";
            string cancel = MemoryActions.Label(MemoryActions.Cancel);
            if (locked && !_ports.Confirm(MemoryTexts.RestoreTitle, MemoryTexts.RestoreIntoNewQuestion, MemoryActions.Label(MemoryActions.StartNew), cancel)) return;
            string path = _ports.OpenFile(MemoryTexts.RestoreTitle);
            if (string.IsNullOrEmpty(path)) return;
            PassphraseAnswer answer = _ports.AskPassphrase(false, Limits);
            if (answer == null || string.IsNullOrEmpty(answer.Passphrase)) return;
            MemoryPorts ports = _ports;
            if (MustWait()) return;   // the two questions took a while
            // A script reload would cut the restore short, so Unity waits with it. Should Unity end all the same, the mark says so later.
            ports.MarkRestore(true);
            ports.HoldReloads(true);
            Notice("", false);
            Action<int, int> progress = (count, all) =>
            {
                if (count % 20 == 0 || count == all) ports.ToMain(() => { if (_busy) Notice(MemoryListModel.RestoreProgress(count, all), false); });
            };
            Run(store =>
            {
                bool started = locked && store.State == StoreState.Locked;
                if (started)
                {
                    ports.TryBackup(path, answer.Passphrase);   // a wrong file or passphrase ends here, with nothing changed
                    store.StartNew();
                }
                RestoredCounts done;
                try
                {
                    done = ports.RestoreFile(store, path, answer.Passphrase, answer.OwnBackup, progress);
                }
                catch (Exception e) when (started)
                {
                    string why = Sentence(e);
                    return new Outcome { Said = MemoryTexts.StartedNew + " " + (why == MemoryTexts.Problem ? MemoryTexts.BackupNotRestored : why), Bad = true };
                }
                string said = MemoryListModel.RestoreDone(done.Added, done.Updated, done.Skipped, done.Refused, done.Unconfirmed, done.SetAside, done.InTrash);
                return new Outcome { Said = said, Then = () => ports.Tell(MemoryTexts.RestoreTitle, said) };
            }, () =>
            {
                ports.HoldReloads(false);
                ports.MarkRestore(false);
                Notice("", false);
            });
        }

        private void Export()
        {
            if (MustWait()) return;
            string folder = _ports.PickFolder(MemoryTexts.ExportPick);
            if (string.IsNullOrEmpty(folder)) return;
            string cancel = MemoryActions.Label(MemoryActions.Cancel);
            if (!_ports.Confirm(MemoryTexts.ExportTitle, MemoryTexts.ExportWarning, MemoryTexts.ExportGo, cancel)) return;
            string projectFolder = _project == null ? null : _project.Folder;
            MemoryPorts ports = _ports;
            Run(store =>
            {
                ExportReport report = MemoryBackup.ExportReadable(store, folder, projectFolder);
                string said = MemoryListModel.ExportDone(report.Written);
                string where = string.IsNullOrEmpty(report.Folder) ? folder : report.Folder;
                return new Outcome
                {
                    Said = said,
                    Then = () =>
                    {
                        if (report.Written > 0 && ports.Confirm(MemoryTexts.ExportTitle, said, MemoryActions.Label(MemoryActions.ShowFolder), MemoryTexts.Ok)) ports.Reveal(where);
                    },
                };
            });
        }

        private void StartNew()
        {
            if (!_ports.Confirm(MemoryTexts.StartNewTitle, MemoryTexts.StartNewQuestion, MemoryActions.Label(MemoryActions.StartNew), MemoryActions.Label(MemoryActions.Cancel))) return;
            Run(store =>
            {
                store.StartNew();
                return new Outcome { Said = MemoryTexts.StartedNew };
            });
        }

        // ---- the keyboard -------------------------------------------------------------------------------------------

        internal void OnKey(KeyDownEvent e)
        {
            if (MemoryListModel.ScreenOf(_snapshot) != MemoryScreen.Notes) return;
            if (e.actionKey && e.keyCode == KeyCode.F)
            {
                _search.Focus();
                Swallow(e);
                return;
            }
            var target = e.target as VisualElement;
            bool inSearch = Inside(target, _search);
            if (_editing != null || (!inSearch && InTextField(target))) return;   // typing belongs to the field
            bool inList = inSearch || target == this || Inside(target, _list);
            switch (e.keyCode)
            {
                case KeyCode.DownArrow:
                    MoveCursor(1, !inSearch);
                    Swallow(e);
                    break;
                case KeyCode.UpArrow:
                    MoveCursor(-1, !inSearch);
                    Swallow(e);
                    break;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (!inList || _cursorId == null) break;   // Enter on another button presses that button
                    Open(_cursorId, _filter == MemoryFilter.Trash);
                    Swallow(e);
                    break;
                case KeyCode.Delete:
                    if (inSearch) break;
                    // The marked note only while it is listed; otherwise the open one, which is on screen too.
                    MemoryRow marked = _rows.Find(row => row.Id == _cursorId);
                    string id = marked == null ? _openId : marked.Id;
                    if (id == null) break;
                    if (marked == null ? _openInTrash : marked.InTrash) DeleteForever(id);
                    else Delete(id);
                    Swallow(e);
                    break;
            }
        }

        /// <summary>Up and Down move a mark through the list; Enter opens the marked note.</summary>
        internal void MoveCursor(int delta, bool takeFocus = false)
        {
            string id = MemoryListModel.Move(_rows, _cursorId, delta);
            if (id == null) return;
            _cursorId = id;
            Button row;
            if (!_rowButtons.TryGetValue(id, out row))
            {
                _shown = _rows.Count;   // the mark went past the rows drawn so far
                DrawList();
                _rowButtons.TryGetValue(id, out row);
            }
            Highlight();
            if (row == null) return;
            // Only a list that is in a window can scroll: Unity 6 reads the panel inside ScrollTo and fails without one.
            if (_list.panel != null) _list.ScrollTo(row);
            if (takeFocus) row.Focus();
        }

        private static bool Inside(VisualElement e, VisualElement container)
        {
            for (; e != null; e = e.parent)
                if (e == container) return true;
            return false;
        }

        private static bool InTextField(VisualElement e)
        {
            for (; e != null; e = e.parent)
                if (e is TextField) return true;
            return false;
        }

        private void Swallow(KeyDownEvent e)
        {
            e.StopImmediatePropagation();
#if UNITY_2023_2_OR_NEWER
            focusController?.IgnoreEvent(e);
#else
            e.PreventDefault();
#endif
        }
    }
}
