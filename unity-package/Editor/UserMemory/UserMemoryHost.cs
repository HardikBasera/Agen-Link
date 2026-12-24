using System;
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
    /// Statics die at every script reload. The store and the service are built again on first use; the token is
    /// kept in SessionState so the AI sessions that are already running keep working.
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

        // ---- State. Written under Gate or on the main thread; the volatile ones are read by socket threads. ----

        private static readonly object Gate = new object();
        private static MemoryStore _store;
        private static volatile MemoryService _service;
        private static volatile MemoryContext _context;
        private static volatile string _token;
        private static volatile string _problem;
        private static volatile bool _closing;
        private static string _tokenFile;
        private static bool _loaded;
        private static bool _warnedTokenFile;
        private static int _running;

        /// <summary>The AI named by the request this thread is answering, when the request says so.</summary>
        [ThreadStatic] private static string _requestAi;

        private static string TokenKey { get { return MemorySettings.KeyPrefix + "BridgeToken"; } }
        private static string LastAiKey { get { return MemorySettings.KeyPrefix + "LastAi"; } }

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

        /// <summary>One plain sentence saying why the memory cannot be used here, or null when it can.</summary>
        internal static string Problem
        {
            get
            {
                if (EnsureStarted()) return null;
                return _problem ?? BusySentence;
            }
        }

        // ---- Main thread: loading, the snapshot, the token ----

        /// <summary>Take the first snapshot and bring the switch files in line. Runs once per script load. Main thread.</summary>
        internal static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            RefreshContext();
            MemorySettings.WriteMirrorFiles();
        }

        /// <summary>
        /// Copy what a memory request needs to know about the open project into a snapshot that any thread may read.
        /// Main thread only. Called at load, when a switch or the build target changes, and when an AI is started.
        /// </summary>
        internal static void RefreshContext()
        {
            try
            {
                string folder = ProjectFolder();
                var context = new MemoryContext();
                context.ProjectFolder = folder;
                context.ProjectKey = ProjectKey.Of(folder);
                context.ProjectLabel = LabelOf(folder);
                context.UnityVersion = UnityVersion() ?? "";
                context.UnityMajor = MajorOf(context.UnityVersion);
                context.Pipeline = PipelineWord(PipelineTypeName());
                context.Platform = PlatformWord(BuildTargetName());
                string ai = SessionState.GetString(LastAiKey, "");
                context.Ai = string.IsNullOrEmpty(ai) ? null : ai;
                context.Mode = MemorySettings.EffectiveMode;
                SharedInfo shared = SharedProject.Detect(folder);
                context.Shared = shared != null && shared.IsGitRepo && shared.HasRemote;
                _context = context;
            }
            catch (Exception)
            {
                // The last snapshot stays. Without any snapshot the memory answers "busy" until the next try.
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
        /// Called by the bridge on the main thread each time it starts listening. Writes this session's token where
        /// the tool server looks for it. The file holds the token and nothing else. Never throws: a memory problem
        /// must not stop the bridge.
        /// </summary>
        internal static void OnBridgeListening(int port)
        {
            try
            {
                Load();
                string token = EnsureToken();
                string folder = BridgeFolder();
                // Never a relative path: that would put the token into the working folder, which is the project.
                if (string.IsNullOrEmpty(folder) || !Path.IsPathRooted(folder)) throw new InvalidOperationException("no folder");
                string file = Path.Combine(folder, "port-" + port + ".token");
                string old = _tokenFile;
                if (old != null && !string.Equals(old, file, StringComparison.OrdinalIgnoreCase)) TryDelete(old);
                _tokenFile = file;

                // After a script reload the file is already right: leave it alone.
                byte[] wanted = Encoding.ASCII.GetBytes(token);
                byte[] found = null;
                if (File.Exists(file))
                {
                    try { found = File.ReadAllBytes(file); } catch (Exception) { found = null; }
                }
                if (found == null || !MemoryCrypto.FixedTimeEquals(found, wanted)) MemoryFiles.WriteAtomic(file, wanted);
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

        /// <summary>This Editor session's token: 32 random bytes as base64url, made once and kept through script reloads.</summary>
        private static string EnsureToken()
        {
            string token = SessionState.GetString(TokenKey, "");
            if (!LooksLikeToken(token))
            {
                token = Base64Url(MemoryCrypto.RandomBytes(32));
                SessionState.SetString(TokenKey, token);
            }
            _token = token;
            return token;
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

        // ---- Socket thread: answering a request. No Unity API below this line until Close. ----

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
                _requestAi = Json.TryReadStringField(line, "cli", out cli) ? AiName(cli) : null;
                try
                {
                    response = MemoryCommands.Handle(line, service, _token, project);
                }
                finally
                {
                    _requestAi = null;
                }
                return true;
            }
            catch (Exception)
            {
                // Never the exception's own text: it could carry a path or a piece of a note.
                response = Answer(null, ProblemSentence);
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
                if (string.IsNullOrEmpty(root) || !Path.IsPathRooted(root))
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

                var store = new MemoryStore(root, protector);
                _store = store;
                _service = new MemoryService(store, CurrentContext);
                return true;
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

        /// <summary>The snapshot the service works with, naming the AI of the request in hand when the request said so.</summary>
        private static MemoryContext CurrentContext()
        {
            MemoryContext snapshot = _context;
            string ai = _requestAi;
            if (snapshot == null || string.IsNullOrEmpty(ai) || ai == snapshot.Ai) return snapshot;

            var copy = new MemoryContext();
            copy.ProjectFolder = snapshot.ProjectFolder;
            copy.ProjectKey = snapshot.ProjectKey;
            copy.ProjectLabel = snapshot.ProjectLabel;
            copy.UnityVersion = snapshot.UnityVersion;
            copy.UnityMajor = snapshot.UnityMajor;
            copy.Pipeline = snapshot.Pipeline;
            copy.Platform = snapshot.Platform;
            copy.Mode = snapshot.Mode;
            copy.Shared = snapshot.Shared;
            copy.Ai = ai;
            return copy;
        }

        /// <summary>
        /// A refusal made here, before the core is asked. It still wants the token first, so a program without it
        /// learns nothing, not even whether the memory is busy.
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
            }
            catch (Exception)
            {
                return Answer(null, UnreadableSentence);
            }
            return Answer(id, allowed ? sentence : RefusedSentence);
        }

        private static bool TokenMatches(JToken sent)
        {
            string expected = _token;
            if (string.IsNullOrEmpty(expected) || sent == null || sent.Type != JTokenType.String) return false;
            return MemoryCrypto.FixedTimeEquals(Encoding.UTF8.GetBytes((string)sent), Encoding.UTF8.GetBytes(expected));
        }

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
        /// Before a script reload and on quit: refuse new requests, give the running ones up to half a second, then
        /// write the counters and let go of the store, so no thread is cut off while it holds the store's lock.
        /// </summary>
        internal static void Close()
        {
            _closing = true;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref _running) > 0 && watch.ElapsedMilliseconds < CloseWaitMs) Thread.Sleep(5);

            MemoryStore store;
            lock (Gate)
            {
                store = _store;
                _store = null;
                _service = null;
            }
            if (store == null) return;
            try { store.Flush(); } catch (Exception) { /* counters are a nicety; a reload must go on */ }
            try { store.Dispose(); } catch (Exception) { }
        }

        /// <summary>On quit the token dies with the session, so its file goes too.</summary>
        internal static void Quit()
        {
            Close();
            string file = _tokenFile;
            _tokenFile = null;
            if (file != null) TryDelete(file);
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
            _tokenFile = null;
            _loaded = false;
            _warnedTokenFile = false;
            _closing = false;
        }

        /// <summary>The live state of this class, set aside while tests run against temporary folders.</summary>
        internal sealed class HostState
        {
            public MemoryStore Store;
            public MemoryService Service;
            public MemoryContext Context;
            public string Token, Problem, TokenFile;
            public bool Closing, Loaded;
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
                state.Closing = _closing;
                state.Loaded = _loaded;
                _store = null;
                _service = null;
                _context = null;
                _token = null;
                _problem = null;
                _tokenFile = null;
                _closing = false;
                _loaded = false;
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
                _closing = state.Closing;
                _loaded = state.Loaded;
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
