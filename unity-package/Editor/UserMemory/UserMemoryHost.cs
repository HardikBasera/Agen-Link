using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace AgenLink.UserMemory
{
    /// <summary>
    /// The Unity side of the personal memory. It owns the one store and service of this Editor, the snapshot of
    /// what the open project looks like, and the token that a memory request must carry.
    ///
    /// Memory commands are answered on the bridge's socket thread (like "ping"), never on Unity's main thread:
    /// the core uses no Unity API, so a busy or parked Editor does not block the memory. Everything a socket
    /// thread needs is therefore copied into plain fields on the main thread first: the project snapshot and the
    /// token. Nothing here runs on a timer and nothing happens while no request arrives.
    ///
    /// Statics die at every script reload. The store and the service are built again on first use. The token is
    /// made anew every time the bridge starts listening and lives only in memory and in its one file; the AI's
    /// tool server reads that file for every request, so a running AI session goes on working after a reload.
    /// Two small things are kept in SessionState across reloads: the ids of the notes an AI was given in full
    /// (ids only; Agen-Link's own Commit button needs them) and whether the trash was emptied in this session.
    /// </summary>
    [InitializeOnLoad]
    internal static class UserMemoryHost
    {
        /// <summary>The answer while Unity reloads scripts or quits, and before the project snapshot exists.</summary>
        internal const string BusySentence = "The memory is busy because Unity is reloading scripts. Try again in a moment.";
        /// <summary>The answer to a request without the right token. The same words the core uses.</summary>
        internal const string RefusedSentence = "This request may not use the memory.";
        internal const string UnreadableSentence = "The memory request could not be read.";
        internal const string ProblemSentence = "The memory had a problem. Nothing was saved.";
        internal const string InsideProjectSentence =
            "The memory folder is inside this Unity project. It must stay outside every project, so the memory is off here.";
        internal const string NoFolderSentence = "The memory folder could not be found in your Windows profile.";
        internal const string SelfTestSentence =
            "The memory could not start. Its encryption check failed on this version of Unity.";
        internal const string NeedsWindowsSentence = "The memory needs Windows.";

        /// <summary>How long a script reload or a quit waits for running memory requests.</summary>
        internal const int CloseWaitMs = 500;

        /// <summary>How long it then waits for another Editor that holds the store, to write the use counters.</summary>
        internal const int CloseLockMs = 200;

        /// <summary>
        /// The most note ids kept for the commit guard; the newest are kept. Every line of a list counts, not only notes
        /// given in full, so a long session names a few hundred.
        /// </summary>
        internal const int MostRecalledIds = 1000;

        /// <summary>
        /// Work of the Memory tab off the UI thread, counted like a request, so that a script reload waits a moment for a
        /// change that is being written.
        /// </summary>
        internal static void RunCounted(Action work)
        {
            Interlocked.Increment(ref _running);
            try
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    try { work(); }
                    finally { Interlocked.Decrement(ref _running); }
                });
            }
            catch (Exception)
            {
                Interlocked.Decrement(ref _running);
                throw;
            }
        }

        /// <summary>Unity says nothing when the render pipeline is switched, so the open window compares. UI thread.</summary>
        internal static void LookAtPipeline()
        {
            MemoryContext context = Context;
            if (context != null && context.Pipeline != PipelineWord(PipelineTypeName())) RefreshContext();
        }

        /// <summary>Whether the open project is a shared git project is looked up at most this often.</summary>
        internal const int SharedRefreshSeconds = 60;

        // ---- Seams. Tests replace them and put them back; nothing in a test touches the real folders. ----

        /// <summary>
        /// Where the memory lives: %APPDATA%\AgenLink\memory. Taken from the Windows profile only, never from the
        /// project. The tool server reads its switch files from the same folder.
        /// </summary>
        internal static Func<string> Root = () =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgenLink", "memory");

        /// <summary>Where the token file goes: %LOCALAPPDATA%\AgenLink\bridge. The tool server reads it from there.</summary>
        internal static Func<string> BridgeFolder = () =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgenLink", "bridge");

        /// <summary>The open project's folder. Main thread only.</summary>
        internal static Func<string> ProjectFolder = () => ConfigBuilder.ProjectRoot();

        /// <summary>True in batch mode and in import workers: no AI is served there, so the memory does nothing.</summary>
        internal static Func<bool> NoBackgroundWork = () =>
            UnityEngine.Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess();

        internal static Func<string> UnityVersion = () => UnityEngine.Application.unityVersion;

        /// <summary>The type name of the render pipeline asset in use, or "" for the built-in pipeline.</summary>
        internal static Func<string> PipelineTypeName = () =>
        {
            // Written out in full: this file also imports System namespaces, and a short name that two of them
            // share only shows up when Unity compiles.
            UnityEngine.Rendering.RenderPipelineAsset asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            return asset == null ? "" : asset.GetType().Name;
        };

        internal static Func<string> BuildTargetName = () => EditorUserBuildSettings.activeBuildTarget.ToString();

        /// <summary>The time in UTC, for the store, the service and the once-a-minute rule. Any thread.</summary>
        internal static Func<DateTime> Clock = () => DateTime.UtcNow;

        /// <summary>Looks at the project's git folder. It reads a few small files and starts no program. Any thread.</summary>
        internal static Func<string, SharedInfo> DetectShared = SharedProject.Detect;

        /// <summary>Hands work to a background thread. Tests run it at once.</summary>
        internal static Action<Action> RunInBackground = work => ThreadPool.QueueUserWorkItem(unused => work());

        // ---- State. Written under Gate or on the main thread; the volatile ones are read by socket threads. ----

        private static readonly object Gate = new object();
        private static MemoryStore _store;
        private static volatile MemoryService _service;
        private static volatile MemoryContext _context;
        private static volatile string _token;
        private static volatile string _problem;
        /// <summary>The folder the store was opened in. The switch files are read from the same one.</summary>
        private static volatile string _root;
        private static volatile bool _closing;
        private static volatile bool _trashEmptied;
        private static string _tokenFile;
        private static bool _loaded;
        private static bool _warnedTokenFile;
        private static int _running;

        /// <summary>Guarded by IdsGate. The recalled ids from before the last script reload, oldest first.</summary>
        private static readonly List<string> KeptIds = new List<string>();
        private static readonly object IdsGate = new object();

        /// <summary>Guarded by SharedGate. The last answer to "is this project shared?", and when it was found.</summary>
        private static readonly object SharedGate = new object();
        private static string _sharedFolder;
        private static bool _sharedAnswer, _sharedKnown;
        private static DateTime _sharedAt;

        /// <summary>What the service is told about the request this thread is answering.</summary>
        [ThreadStatic] private static MemoryContext _requestContext;

        private static string LastAiKey { get { return MemorySettings.KeyPrefix + "LastAi"; } }
        private static string RecalledKey { get { return MemorySettings.KeyPrefix + "RecalledIds"; } }
        private static string TrashKey { get { return MemorySettings.KeyPrefix + "TrashEmptied"; } }

        static UserMemoryHost()
        {
            // Nothing in here may stop this class from loading: the bridge calls into it while it starts, and a class
            // that failed to load would look to the bridge like a port it cannot open.
            try
            {
                // A changed switch must reach the snapshot the socket threads read, also in a test run.
                MemorySettings.Changed += RefreshContext;

                if (NoBackgroundWork()) return;

                // delayCall needs an editor tick, which a parked Editor does not give; afterAssemblyReload fires as
                // part of the reload itself. Load runs once, whichever comes first (the bridge calls it as well).
                EditorApplication.delayCall += Load;
                AssemblyReloadEvents.afterAssemblyReload += Load;
                AssemblyReloadEvents.beforeAssemblyReload += Close;
                EditorApplication.quitting += Quit;
            }
            catch (Exception)
            {
                // The memory then works without its reload hooks; the bridge is not affected.
            }
        }

        // ---- What the other parts of the package use ----

        /// <summary>The last snapshot of the open project, or null before the first one. Any thread.</summary>
        internal static MemoryContext Context { get { return _context; } }

        /// <summary>The store, built on first use. Null while the memory cannot be used here: see <see cref="Problem"/>.</summary>
        internal static MemoryStore Store { get { return EnsureStarted() ? _store : null; } }

        /// <summary>The service the AI's requests go through, built on first use. Null while the memory cannot be used here.</summary>
        internal static MemoryService Service { get { return EnsureStarted() ? _service : null; } }

        /// <summary>The service if a request or the Memory tab already built it, else null. Never builds anything.</summary>
        internal static MemoryService ServiceIfStarted { get { return _service; } }

        /// <summary>The store's state, or Unavailable while the memory cannot be used here.</summary>
        internal static StoreState State
        {
            get
            {
                MemoryStore store = Store;
                return store == null ? StoreState.Unavailable : store.State;
            }
        }

        /// <summary>How many notes wait for the user's approval, or -1 when that cannot be told at this moment. Builds and reads nothing: until the memory was opened (<see cref="CountWaitingNotes"/>) it is 0.</summary>
        internal static int WaitingForReview
        {
            get
            {
                MemoryStore store = _store;
                return store == null ? 0 : store.WaitingForReview();
            }
        }

        /// <summary>One plain sentence saying why the memory cannot be used here, or null when it can.</summary>
        internal static string Problem
        {
            get
            {
                if (EnsureStarted()) return null;
                return _problem ?? BusySentence;
            }
        }

        /// <summary>
        /// The ids of the notes an AI was given in full during this Editor session: those from before the last script
        /// reload and those of the running service, oldest first, at most <see cref="MostRecalledIds"/> (the newest).
        /// Ids only, never text. Builds nothing and uses no Unity API, so any thread may ask.
        /// </summary>
        internal static IReadOnlyCollection<string> RecalledIds { get { return AllRecalled(); } }

        /// <summary>
        /// Notes whose words an AI has again without looking them up, because an earlier conversation was handed over to it. They count
        /// like looked-up ones from now on. Main thread.
        /// </summary>
        internal static void AddRecalledIds(IEnumerable<string> ids)
        {
            lock (IdsGate)
                foreach (string id in ids)
                    if (Note.IsValidId(id) && !KeptIds.Contains(id)) KeptIds.Add(id);
            MemoryService service = _service;
            if (service != null) service.RestoreRecalledIds(ids);
            SessionState.SetString(RecalledKey, string.Join("\n", AllRecalled().ToArray()));
        }

        // ---- Main thread: loading, the snapshot, the token ----

        /// <summary>Take the first snapshot and bring the switch files in line. Runs once per script load. Main thread.</summary>
        internal static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            RestoreSession();
            // The files first: they may tell that another Editor switched the memory on, and the snapshot must know that.
            MemorySettings.WriteMirrorFiles();
            RefreshContext();
            CountWaitingNotes();
        }

        /// <summary>
        /// The tab's name says how many notes wait for the user, also after a script reload and a start of Unity. So a memory that is there
        /// is opened once in the background. Where there is none, none is made.
        /// </summary>
        private static void CountWaitingNotes()
        {
            if (!MemorySettings.Enabled || NoBackgroundWork()) return;
            string index = Path.Combine(Root(), "index.alm");
            InBackground(() =>
            {
                MemoryStore store = File.Exists(index) ? Store : null;
                if (store != null) store.Entries();
            });
        }

        /// <summary>
        /// Copy what a memory request needs to know about the open project into a snapshot that any thread may read.
        /// Main thread only. Called at load, when a switch or the build target changes, and when an AI is started.
        /// </summary>
        internal static void RefreshContext()
        {
            string mode = MemorySettings.Off;
            bool modeKnown = false;
            try
            {
                // The switch first: it must hold even when something further down fails.
                mode = MemorySettings.OwnMode;
                modeKnown = true;

                string folder = ProjectFolder();
                var context = new MemoryContext();
                context.Mode = mode;
                context.ProjectFolder = folder;
                context.ProjectKey = ProjectKey.Of(folder);
                context.ProjectLabel = LabelOf(folder);
                context.UnityVersion = UnityVersion() ?? "";
                context.UnityMajor = MajorOf(context.UnityVersion);
                context.Pipeline = PipelineWord(PipelineTypeName());
                context.Platform = PlatformWord(BuildTargetName());
                string ai = SessionState.GetString(LastAiKey, "");
                context.Ai = string.IsNullOrEmpty(ai) ? null : ai;
                context.Shared = SharedNow(folder);
                _context = context;
            }
            catch (Exception)
            {
                // What was known about the project stays, but never the old switch: the mode read just now counts,
                // and when not even that could be read the memory is off. Without any snapshot the memory answers
                // "busy" until the next try.
                MemoryContext last = _context;
                if (last == null) return;
                MemoryContext copy = Copy(last);
                copy.Mode = modeKnown ? mode : MemorySettings.Off;
                _context = copy;
            }
        }

        /// <summary>
        /// Remember which AI is being started ("Claude", "ChatGPT", "Gemini"), so a note can say who saved it.
        /// Kept in SessionState because the AI outlives script reloads. Main thread.
        /// </summary>
        internal static void NoteAiStarting(string name)
        {
            if (string.IsNullOrEmpty(name) || NoBackgroundWork()) return;
            SessionState.SetString(LastAiKey, name);
            RefreshContext();
        }

        /// <summary>
        /// Called by the bridge on the main thread each time it starts listening. Makes a new token (32 random bytes
        /// as base64url) and writes it where the tool server looks for it: line 1 the token, line 2 this Editor's
        /// process id in digits, nothing else. The token is kept nowhere else, so the one of the bind before opens
        /// nothing from here on. Never throws: a memory problem must not stop the bridge.
        /// </summary>
        internal static void OnBridgeListening(int port)
        {
            _token = null;
            try
            {
                Load();
                string folder = BridgeFolder();
                // Never a relative path: that would put the token into the working folder, which is the project.
                if (!MemoryFiles.IsFullPath(folder)) throw new InvalidOperationException("no folder");
                string file = Path.Combine(folder, "port-" + port.ToString(CultureInfo.InvariantCulture) + ".token");
                string old = _tokenFile;
                if (old != null && !string.Equals(old, file, StringComparison.OrdinalIgnoreCase)) TryDelete(old);

                string token = Base64Url(MemoryCrypto.RandomBytes(32));
                string processId;
                using (System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess())
                    processId = me.Id.ToString(CultureInfo.InvariantCulture);

                _tokenFile = file;   // ours from here on, so it is removed again even when the write stops half way
                MemoryFiles.WriteAtomic(file, Encoding.ASCII.GetBytes(token + "\n" + processId));
                _token = token;      // only now: a token nobody can read would only refuse everybody
            }
            catch (Exception)
            {
                if (_warnedTokenFile) return;
                _warnedTokenFile = true;
                // No detail on purpose: neither the token nor a path belongs in the log.
                UnityEngine.Debug.LogWarning("[Agen-Link] The personal memory could not write its token file. " +
                                             "The AI's memory tools will not work until the bridge is restarted.");
            }
        }

        /// <summary>
        /// Called by the bridge on the main thread whenever it stops listening: before a script reload, when a bind
        /// fails, on "Restart bridge" and on quit. The token is forgotten and its file removed. Only a file this
        /// Editor wrote is touched: another Editor's file for a port that we failed to bind stays. (A file left by a
        /// crashed Editor is the tool server's business: it checks that the process id in it is running.) Never throws.
        /// </summary>
        internal static void OnBridgeStopped()
        {
            _token = null;
            string file = _tokenFile;
            _tokenFile = null;
            if (file != null) TryDelete(file);
        }

        internal static bool LooksLikeToken(string token)
        {
            if (token == null || token.Length != 43) return false;
            foreach (char c in token)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
            }
            return true;
        }

        internal static string Base64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>What SessionState kept through the last script reload: the recalled ids and the trash mark. Main thread.</summary>
        private static void RestoreSession()
        {
            try
            {
                _trashEmptied = SessionState.GetBool(TrashKey, false);

                string saved = SessionState.GetString(RecalledKey, "");
                string[] parts = saved.Length == 0 ? new string[0] : saved.Split('\n');
                string cleaned;
                lock (IdsGate)
                {
                    KeptIds.Clear();
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (string id in parts)
                        if (Note.IsValidId(id) && seen.Add(id)) KeptIds.Add(id);
                    if (KeptIds.Count > MostRecalledIds) KeptIds.RemoveRange(0, KeptIds.Count - MostRecalledIds);
                    cleaned = string.Join("\n", KeptIds.ToArray());
                }
                if (cleaned != saved) SessionState.SetString(RecalledKey, cleaned);
            }
            catch (Exception)
            {
                // Then the commit guard knows only the notes recalled from now on.
            }
        }

        /// <summary>
        /// Before the service goes: write down the ids it gave out in full, so they are known right after the reload
        /// (an AI that read a note usually changes a script next). Ids only, as one string. Main thread.
        /// </summary>
        private static void KeepSession()
        {
            try
            {
                List<string> all = AllRecalled();
                string joined = string.Join("\n", all.ToArray());
                bool changed;
                lock (IdsGate)
                {
                    changed = joined != string.Join("\n", KeptIds.ToArray());
                    KeptIds.Clear();
                    KeptIds.AddRange(all);
                }
                if (changed) SessionState.SetString(RecalledKey, joined);
                if (_trashEmptied) SessionState.SetBool(TrashKey, true);
            }
            catch (Exception)
            {
                // A reload must go on. The cost is that notes recalled before it are not compared with a commit.
            }
        }

        /// <summary>The ids from before the last reload, then those of the running service; the newest when there are too many. Any thread.</summary>
        private static List<string> AllRecalled()
        {
            IEnumerable<string> live = null;
            try
            {
                MemoryService service = _service;
                if (service != null) live = service.RecalledIds;
            }
            catch (Exception)
            {
                live = null;
            }

            var all = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            lock (IdsGate)
            {
                foreach (string id in KeptIds)
                    if (seen.Add(id)) all.Add(id);
            }
            if (live != null)
            {
                foreach (string id in live)
                    if (Note.IsValidId(id) && seen.Add(id)) all.Add(id);
            }
            if (all.Count > MostRecalledIds) all.RemoveRange(0, all.Count - MostRecalledIds);
            return all;
        }

        // ---- Any thread: answering a request. No Unity API below this line until Close. ----

        /// <summary>
        /// Answer one bridge request if it is a memory command. Called on the bridge's socket thread, so it uses no
        /// Unity API. Returns false for every other command. Never throws.
        /// </summary>
        internal static bool TryHandle(string command, string line, out string response)
        {
            response = null;
            if (string.IsNullOrEmpty(command) || !MemoryCommands.IsMemoryCommand(command)) return false;

            // Counted before the closing flag is read, so a reload either sees this request or this request sees the flag.
            Interlocked.Increment(ref _running);
            try
            {
                if (_closing)
                {
                    response = Refuse(line, BusySentence);
                    return true;
                }
                // Read once: a script reload that starts now may take the service away at any moment.
                MemoryService service = EnsureStarted() ? _service : null;
                if (service == null)
                {
                    response = Refuse(line, _problem ?? BusySentence);
                    return true;
                }

                MemoryContext context = _context;
                string project = CommandHandlers.ProjectFolder ?? (context == null ? null : context.ProjectFolder);
                string cli;
                string ai = Json.TryReadStringField(line, "cli", out cli) ? AiName(cli) : null;
                // The switches are checked afresh for every request: see ContextNow.
                _requestContext = ContextNow(ai);
                try
                {
                    response = MemoryCommands.Handle(line, service, _token, project);
                }
                finally
                {
                    _requestContext = null;
                }
                return true;
            }
            catch (Exception)
            {
                // Never the exception's own text: it could carry a path or a piece of a note.
                response = Refuse(line, ProblemSentence);
                return true;
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        /// <summary>
        /// Build the store and the service once per script load. False while that is not possible; the reason is in
        /// <see cref="_problem"/>, or there is none yet because the project snapshot has not been taken.
        /// </summary>
        private static bool EnsureStarted()
        {
            if (_service != null) return true;
            lock (Gate)
            {
                if (_service != null) return true;
                if (_closing || _problem != null) return false;
                MemoryContext context = _context;
                if (context == null) return false;

                string root = Root();
                // A path that is not a full one would be taken from the working folder, which is the project.
                if (!MemoryFiles.IsFullPath(root))
                {
                    _problem = NoFolderSentence;
                    return false;
                }
                if (MemoryFiles.IsInside(root, context.ProjectFolder))
                {
                    _problem = InsideProjectSentence;
                    return false;
                }

                IKeyProtector protector = KeyProtector.ForThisSystem();
                string failure = SelfTest(protector);
                if (failure != null)
                {
                    _problem = failure;
                    return false;
                }

                var store = new MemoryStore(root, protector, Now);
                _store = store;
                _root = root;
                var service = new MemoryService(store, CurrentContext, Now);
                // It is a new service, but not a new Editor session: it gets back the ids handed out before the reload.
                string[] before;
                lock (IdsGate) before = KeptIds.ToArray();
                service.RestoreRecalledIds(before);
                service.NewlyHanded = () => MainThreadDispatcher.RunAsync(Handover.HandoverHost.KeepNotes);
                _service = service;   // only now, so no request meets a service that does not know them
                EmptyTrashOnce(store);
                return true;
            }
        }

        private static DateTime Now()
        {
            return Clock();
        }

        /// <summary>
        /// Once per Editor session, when the store first opens: remove what has been in the trash for more than
        /// <see cref="MemoryStore.TrashDays"/> days. On a background thread, counted like a request so that a script
        /// reload waits for it. Call with Gate held.
        /// </summary>
        private static void EmptyTrashOnce(MemoryStore store)
        {
            if (_trashEmptied) return;
            _trashEmptied = true;
            InBackground(() => store.PurgeTrash());
        }

        /// <summary>Work on a background thread, counted like a request, so that a script reload waits for it. When it fails, the next Editor session or the next use of the memory tries again.</summary>
        private static void InBackground(Action work)
        {
            Interlocked.Increment(ref _running);
            try
            {
                RunInBackground(() =>
                {
                    try { work(); }
                    catch (Exception) { /* see above */ }
                    finally { Interlocked.Decrement(ref _running); }
                });
            }
            catch (Exception)
            {
                Interlocked.Decrement(ref _running);
            }
        }

        /// <summary>
        /// Prove once, before the first use, that the encryption works in this Unity: wrap and unwrap a key with the
        /// system protector, then seal and open a tiny record. Null when all is well, else one plain sentence.
        /// This is what catches a Unity version nobody tested.
        /// </summary>
        internal static string SelfTest(IKeyProtector protector)
        {
            try
            {
                if (protector == null || !protector.Available) return NeedsWindowsSentence;

                byte[] master = MemoryCrypto.RandomBytes(32);
                byte[] storeId = MemoryCrypto.RandomBytes(16);
                byte[] unwrapped = protector.Unprotect(protector.Protect(master));
                if (unwrapped == null || !MemoryCrypto.FixedTimeEquals(master, unwrapped)) return SelfTestSentence;

                using (MemoryKeys keys = MemoryCrypto.DeriveKeys(master, storeId, 1))
                {
                    byte[] plain = Encoding.UTF8.GetBytes("agen-link memory check");
                    byte[] file = MemoryCrypto.Seal(keys, RecordType.Usage, "check", 1, plain);
                    SealedHeader header;
                    byte[] opened = MemoryCrypto.Open(keys, file, RecordType.Usage, "check", out header);
                    if (opened == null || !MemoryCrypto.FixedTimeEquals(plain, opened)) return SelfTestSentence;
                }
                Array.Clear(master, 0, master.Length);
                Array.Clear(unwrapped, 0, unwrapped.Length);
                return null;
            }
            catch (Exception)
            {
                return SelfTestSentence;
            }
        }

        /// <summary>What the service works with: the context of the request in hand, or the one that counts right now.</summary>
        private static MemoryContext CurrentContext()
        {
            return _requestContext ?? ContextNow(null);
        }

        /// <summary>
        /// The snapshot as it counts for a request answered right now. Two things are checked afresh every time,
        /// because the snapshot may be minutes old and another open Editor may have changed them:
        /// - the switch files in the memory folder. The user may have switched the memory off in another Editor; this
        ///   one never hears of that, so its own snapshot still says "on". The stricter of the two counts.
        /// - whether the project is a shared git project, looked up at most once a minute.
        /// Uses no Unity API. Null before the first snapshot.
        /// </summary>
        internal static MemoryContext ContextNow()
        {
            return ContextNow(null);
        }

        /// <param name="ai">The AI the request names, or null for the one most recently started.</param>
        private static MemoryContext ContextNow(string ai)
        {
            MemoryContext snapshot = _context;
            if (snapshot == null) return null;

            string mode = MemorySettings.Stricter(snapshot.Mode, MemorySettings.ModeFromFiles(RootInUse(), snapshot.ProjectKey));
            bool shared = SharedNow(snapshot.ProjectFolder);
            if (string.IsNullOrEmpty(ai)) ai = snapshot.Ai;
            if (mode == snapshot.Mode && shared == snapshot.Shared && ai == snapshot.Ai) return snapshot;

            MemoryContext copy = Copy(snapshot);
            copy.Mode = mode;
            copy.Shared = shared;
            copy.Ai = ai;
            return copy;
        }

        private static string RootInUse()
        {
            try { return _root ?? Root(); }
            catch (Exception) { return null; }   // no folder to look in counts as "off"
        }

        private static MemoryContext Copy(MemoryContext from)
        {
            var copy = new MemoryContext();
            copy.ProjectFolder = from.ProjectFolder;
            copy.ProjectKey = from.ProjectKey;
            copy.ProjectLabel = from.ProjectLabel;
            copy.UnityVersion = from.UnityVersion;
            copy.UnityMajor = from.UnityMajor;
            copy.Pipeline = from.Pipeline;
            copy.Platform = from.Platform;
            copy.Ai = from.Ai;
            copy.Mode = from.Mode;
            copy.Shared = from.Shared;
            return copy;
        }

        /// <summary>
        /// Whether the open project is a git repository with a remote: then a new note is saved without the project's
        /// name. The answer is kept for a minute, so a request never waits for the disk twice in a row, and no git
        /// program is ever started for it. When it cannot be found out, the careful answer is: shared. Any thread.
        /// </summary>
        private static bool SharedNow(string folder)
        {
            DateTime now = Clock();
            lock (SharedGate)
            {
                if (_sharedKnown && string.Equals(_sharedFolder, folder, StringComparison.Ordinal))
                {
                    double age = (now - _sharedAt).TotalSeconds;
                    if (age >= 0 && age < SharedRefreshSeconds) return _sharedAnswer;
                }
            }

            bool shared;
            try
            {
                SharedInfo info = DetectShared(folder);
                shared = info == null || (info.IsGitRepo && info.HasRemote);
            }
            catch (Exception)
            {
                shared = true;
            }
            lock (SharedGate)
            {
                _sharedFolder = folder;
                _sharedAnswer = shared;
                _sharedAt = now;
                _sharedKnown = true;
            }
            return shared;
        }

        /// <summary>
        /// A refusal made here, before the core is asked. It still wants the token first, so a program without it
        /// learns nothing, not even whether the memory is busy. The sentence ends like the service's own refusals: the
        /// tool server hands it to the AI word for word, so it must say that a lesson does not go anywhere else.
        /// </summary>
        private static string Refuse(string line, string sentence)
        {
            JToken id;
            bool allowed;
            try
            {
                JObject request = JObject.Parse(line);
                id = request["id"];
                allowed = TokenMatches(request["token"]);
                sentence += IsSave(request) ? MemoryService.NotElsewhere : MemoryService.GoOn;
            }
            catch (Exception)
            {
                return Answer(null, UnreadableSentence);
            }
            return Answer(id, allowed ? sentence : RefusedSentence);
        }

        /// <summary>A request that brings a lesson: a new note or a changed one. The same rule as in the service.</summary>
        private static bool IsSave(JObject request)
        {
            if ((request["command"] as JValue)?.Value as string != MemoryCommands.Remember) return false;
            string action = ((request["params"] as JObject)?["action"] as JValue)?.Value as string;
            action = (action ?? "").Trim().ToLowerInvariant();
            return action.Length == 0 || action == "save" || action == "update";
        }

        /// <summary>Whether a request carries this Editor session's token. Also for the other command that hands out the user's own words.</summary>
        internal static bool TokenMatches(JToken sent) => MemoryCommands.TokenFits(sent, _token);

        /// <summary>One response line in the bridge's error shape, with the request's id as it was sent.</summary>
        private static string Answer(JToken id, string sentence)
        {
            bool echo = id != null && (id.Type == JTokenType.String || id.Type == JTokenType.Integer);
            var answer = new JObject();
            answer["id"] = echo ? id.DeepClone() : JValue.CreateNull();
            answer["ok"] = false;
            answer["error"] = sentence;
            return answer.ToString(Formatting.None);
        }

        // ---- Pure helpers ----

        /// <summary>The project folder's own name, shown only in the Memory tab.</summary>
        internal static string LabelOf(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return "";
            string trimmed = folder.Replace('\\', '/').TrimEnd('/');
            int slash = trimmed.LastIndexOf('/');
            return slash < 0 ? trimmed : trimmed.Substring(slash + 1);
        }

        /// <summary>"6000.3.25f1" gives "6000", "2022.3.16f1" gives "2022".</summary>
        internal static string MajorOf(string unityVersion)
        {
            if (string.IsNullOrEmpty(unityVersion)) return "";
            int dot = unityVersion.IndexOf('.');
            return dot < 0 ? unityVersion : unityVersion.Substring(0, dot);
        }

        /// <summary>"urp", "hdrp" or "builtin" from the render pipeline asset's type name; "" for a pipeline we do not know.</summary>
        internal static string PipelineWord(string assetTypeName)
        {
            if (string.IsNullOrEmpty(assetTypeName)) return "builtin";
            if (assetTypeName.IndexOf("Universal", StringComparison.OrdinalIgnoreCase) >= 0) return "urp";
            if (assetTypeName.IndexOf("Lightweight", StringComparison.OrdinalIgnoreCase) >= 0) return "urp";
            if (assetTypeName.IndexOf("HDRenderPipeline", StringComparison.OrdinalIgnoreCase) >= 0) return "hdrp";
            if (assetTypeName.IndexOf("HighDefinition", StringComparison.OrdinalIgnoreCase) >= 0) return "hdrp";
            return "";
        }

        /// <summary>
        /// "android", "ios", "webgl", "console" or "pc" from the build target's name. It works on the name, so a
        /// target that only newer Unity versions know needs no newer API here.
        /// </summary>
        internal static string PlatformWord(string buildTargetName)
        {
            string name = (buildTargetName ?? "").ToLowerInvariant();
            if (name == "android") return "android";
            if (name == "ios" || name == "tvos" || name == "visionos") return "ios";
            if (name == "webgl") return "webgl";
            if (name.StartsWith("ps", StringComparison.Ordinal) || name.StartsWith("switch", StringComparison.Ordinal) ||
                name.IndexOf("xbox", StringComparison.Ordinal) >= 0 || name.IndexOf("gamecore", StringComparison.Ordinal) >= 0)
                return "console";
            return "pc";
        }

        /// <summary>The name users know an AI by, from the id its tool server was started with. Null when unknown.</summary>
        internal static string AiName(string cliId)
        {
            switch ((cliId ?? "").ToLowerInvariant())
            {
                case "claude": return "Claude";
                case "codex": return "ChatGPT";
                case "antigravity": return "Gemini";
                default: return null;
            }
        }

        // ---- Main thread: script reloads, quitting, tests ----

        /// <summary>
        /// Before a script reload and on quit: refuse new requests, give the running ones up to half a second, write
        /// down which notes were recalled, then write the counters and let go of the store, so no thread is cut off
        /// while it holds the store's lock.
        /// </summary>
        internal static void Close()
        {
            _closing = true;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref _running) > 0 && watch.ElapsedMilliseconds < CloseWaitMs) Thread.Sleep(5);

            KeepSession();

            MemoryStore store;
            lock (Gate)
            {
                store = _store;
                _store = null;
                _service = null;
            }
            if (store == null) return;
            // Dispose writes the use counters itself. It waits for another Editor that holds the store, but only shortly:
            // this is Unity's main thread, and the counters may be lost. A reload must go on.
            store.LockTimeoutMs = CloseLockMs;
            try { store.Dispose(); } catch (Exception) { }
        }

        /// <summary>On quit the token dies with the session, so its file goes too.</summary>
        internal static void Quit()
        {
            Close();
            OnBridgeStopped();
        }

        private static void TryDelete(string file)
        {
            try { if (File.Exists(file)) File.Delete(file); } catch (Exception) { /* a stale token file opens nothing */ }
        }

        /// <summary>What a script reload does to this class: every static forgotten, the store closed. For tests.</summary>
        internal static void Forget()
        {
            Close();
            _context = null;
            _token = null;
            _problem = null;
            _root = null;
            _tokenFile = null;
            _loaded = false;
            _warnedTokenFile = false;
            _closing = false;
            _trashEmptied = false;
            lock (IdsGate) KeptIds.Clear();
            lock (SharedGate) _sharedKnown = false;
        }

        /// <summary>The live state of this class, set aside while tests run against temporary folders.</summary>
        internal sealed class HostState
        {
            public MemoryStore Store;
            public MemoryService Service;
            public MemoryContext Context;
            public string Token, Problem, TokenFile, Root;
            public bool Closing, Loaded, TrashEmptied;
            public List<string> KeptIds;
        }

        /// <summary>Take the live state out without closing it and start empty. A test puts it back with <see cref="Attach"/>.</summary>
        internal static HostState Detach()
        {
            lock (Gate)
            {
                var state = new HostState();
                state.Store = _store;
                state.Service = _service;
                state.Context = _context;
                state.Token = _token;
                state.Problem = _problem;
                state.TokenFile = _tokenFile;
                state.Root = _root;
                state.Closing = _closing;
                state.Loaded = _loaded;
                state.TrashEmptied = _trashEmptied;
                lock (IdsGate)
                {
                    state.KeptIds = new List<string>(KeptIds);
                    KeptIds.Clear();
                }
                lock (SharedGate) _sharedKnown = false;
                _store = null;
                _service = null;
                _context = null;
                _token = null;
                _problem = null;
                _tokenFile = null;
                _root = null;
                _closing = false;
                _loaded = false;
                _trashEmptied = false;
                return state;
            }
        }

        internal static void Attach(HostState state)
        {
            if (state == null) return;
            lock (Gate)
            {
                _store = state.Store;
                _service = state.Service;
                _context = state.Context;
                _token = state.Token;
                _problem = state.Problem;
                _tokenFile = state.TokenFile;
                _root = state.Root;
                _closing = state.Closing;
                _loaded = state.Loaded;
                _trashEmptied = state.TrashEmptied;
                lock (IdsGate)
                {
                    KeptIds.Clear();
                    if (state.KeptIds != null) KeptIds.AddRange(state.KeptIds);
                }
                lock (SharedGate) _sharedKnown = false;
            }
        }
    }

    /// <summary>Tells the memory when the build target changes, so a search keeps fitting the platform being built for.</summary>
    internal sealed class MemoryBuildTargetWatcher : UnityEditor.Build.IActiveBuildTargetChanged
    {
        public int callbackOrder { get { return 0; } }

        public void OnActiveBuildTargetChanged(BuildTarget previousTarget, BuildTarget newTarget)
        {
            UserMemoryHost.RefreshContext();
        }
    }
}
