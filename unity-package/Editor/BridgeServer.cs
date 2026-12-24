using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace AgenLink
{
    /// <summary>
    /// Localhost TCP listener that lets the external MCP server query the live Editor. Newline-delimited
    /// compact JSON: one request line in, one response line out. Each request is executed on the main thread
    /// via <see cref="MainThreadDispatcher"/>. Auto-starts on load and restarts itself after every domain
    /// reload (recompile), so it's always available once the package is installed.
    /// </summary>
    [InitializeOnLoad]
    internal static class BridgeServer
    {
        private static TcpListener _listener;
        private static Thread _acceptThread;
        private static volatile bool _running;
        private static int _activePort = -1;

        // Accepted client connections, tracked so Stop() can close them. An MCP client (kept alive by a
        // running terminal session) otherwise holds the port open past Stop(), so the rebind on the next
        // domain reload / "Restart bridge" fails ("access forbidden" or "address already in use").
        private static readonly List<TcpClient> _clients = new List<TcpClient>();
        private static readonly object _clientsLock = new object();

        public static bool IsRunning => _running;
        public static int ActivePort => _activePort;

        /// <summary>
        /// How long a socket thread waits for Unity's main thread before giving up. Kept just under the MCP
        /// client's own per-request timeout so the caller gets our diagnostic message rather than a bare
        /// client-side timeout. A const, not a setting: BridgeSettings reads EditorPrefs, which is main-thread
        /// only and therefore unusable from here.
        /// </summary>
        private const int MainThreadTimeoutMs = 12000;

        /// <summary>
        /// How long the accept thread waits for a connection per poll before re-checking whether it should
        /// still be running. It must NOT park in AcceptTcpClient instead: on Unity's Mono runtime, closing a
        /// socket does not wake a thread already blocked in a blocking Accept, and SafeSocketHandle is
        /// reference counted, so the real closesocket() is deferred until that call returns. It never does,
        /// the handle stays open, and the port is held for the life of the PROCESS — unreachable from managed
        /// code once the domain reloads, so no retry can ever reclaim it and only restarting Unity helps.
        /// That is the whole "Could not bind port" story. Poll returns the instant a connection is pending,
        /// so this costs no accept latency; the timeout only bounds how long teardown waits.
        /// </summary>
        private const int AcceptPollMicroseconds = 500000;

        /// <summary>Teardown budget for the accept thread. Must exceed <see cref="AcceptPollMicroseconds"/>.</summary>
        private const int AcceptJoinTimeoutMs = 3000;

        // Health check: re-bind whenever the listener or its accept thread has gone away.
        private const double HealthCheckIntervalSec = 3.0;
        private const double BindErrorLogIntervalSec = 30.0;
        /// <summary>
        /// How long a bind failure must keep failing before it stops being the routine hand-off after a
        /// domain reload and starts being a real problem worth an error.
        /// </summary>
        internal const double BindFailurePersistentSec = 60.0;

        /// <summary>Whether a bind failure that has been retrying for this long is a real problem.</summary>
        internal static bool BindFailureIsPersistent(double failingForSec) => failingForSec >= BindFailurePersistentSec;

        /// <summary>
        /// What the bind error tells the reader once the bind has kept failing. Start binds the session port,
        /// which is chosen once per Editor session, so a new Port setting only counts after "Restart bridge"
        /// (or an Editor restart). Restarting just the AI session would hand it the same blocked port.
        /// </summary>
        internal static string PersistentBindAdvice(int port, double failingForSec) =>
            $"Still failing after {failingForSec:0}s, so the bridge is down and " +
            $"tool calls will not reach the Editor. Run  netstat -ano | findstr :{port}  " +
            "to see who holds it: this Unity's own PID means a socket leaked from an " +
            "earlier session and only restarting the Editor frees it; another PID means " +
            "a second Editor or an unrelated program; no row at all means the port is " +
            "reserved by Windows (Hyper-V/WSL reserve ranges at boot). For the last two, " +
            "pick another port in Agen-Link ▸ Settings, click \"Restart bridge\", then " +
            "restart the AI session so it uses the new port.";

#if UNITY_EDITOR_WIN
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        private const uint HandleFlagInherit = 0x00000001;
#endif

        /// <summary>
        /// Stops child processes from inheriting this socket, which is the difference between a port we can
        /// reclaim and one held until the Editor exits.
        ///
        /// Windows creates socket handles INHERITABLE by default, and every process Unity spawns after the
        /// bridge binds therefore receives a duplicate of our listening socket: the pty-host, the CLI it
        /// starts, and the MCP server that one starts. A duplicate keeps the port bound no matter what we do
        /// on our side, so Stop() closes the listener, reports success, and the port stays LISTENING under
        /// Unity's PID with nothing able to accept on it. Proven live: an in-process test bind immediately
        /// after Stop() still failed, with zero clients and the accept thread already gone, while the
        /// pty-host node process (spawned by Unity 100s after the bind) sat holding the inherited handle.
        ///
        /// That is the real "Could not bind port" bug, and why only restarting Unity ever cleared it --
        /// restarting kills the terminal's process tree along with its inherited copies.
        /// </summary>
        private static void DenyHandleInheritance(Socket socket)
        {
#if UNITY_EDITOR_WIN
            if (socket == null) return;
            try
            {
                if (!SetHandleInformation(socket.Handle, HandleFlagInherit, 0))
                    Debug.LogWarning("[Agen-Link] Could not stop child processes from inheriting the bridge " +
                                     "socket, so opening the Terminal tab may hold the port until this Editor " +
                                     $"restarts (Win32 error {Marshal.GetLastWin32Error()}).");
            }
            catch (Exception e)
            {
                // Guidance first: a socket exception message can carry a NUL, and Unity's native logger
                // stops dead at one, silently dropping everything after it.
                Debug.LogWarning("[Agen-Link] Could not stop child processes from inheriting the bridge " +
                                 "socket, so opening the Terminal tab may hold the port until this Editor " +
                                 $"restarts. {e.GetType().Name}: {e.Message}");
            }
#endif
        }

        private static double _nextHealthCheckAt;
        private static double _lastBindErrorAt = -1000.0;
        private static double _bindFailingSince = -1.0;   // -1 = the last bind attempt succeeded

        /// <summary>
        /// Runs on every editor tick (throttled). The bridge has now failed three distinct ways — a restart
        /// hook that never fired, a socket orphaned across a domain reload, and an accept thread that outlived
        /// its domain — and in every case the listener was gone or wedged while nothing noticed. Rather than
        /// keep adding one-shot hooks for each new way it can die, this simply asserts the invariant every few
        /// seconds: the listener is bound AND its accept thread is alive. If not, rebuild it.
        /// </summary>
        private static void HealthTick()
        {
            if (EditorApplication.timeSinceStartup < _nextHealthCheckAt) return;
            _nextHealthCheckAt = EditorApplication.timeSinceStartup + HealthCheckIntervalSec;

            if (_running && _listener != null && _acceptThread != null && _acceptThread.IsAlive) return;

            // Half-dead (bound but no accept thread, or flagged running with no listener): tear the remains
            // down first so Stop() closes the socket and joins the thread, then rebind cleanly.
            if (_running || _listener != null) Stop();
            Start();
        }

        /// <summary>
        /// Says which half is actually stuck. If the editor loop is still ticking, the command itself is slow;
        /// if it is not, Unity is blocked or parked and no amount of reconnecting will help.
        /// </summary>
        private static string MainThreadTimeoutMessage()
        {
            long idleMs = MainThreadDispatcher.MsSinceLastPump;
            if (idleMs < CommandHandlers.MainThreadStallMs)
                return $"Agen-Link: this command did not finish within {MainThreadTimeoutMs}ms, but Unity's " +
                       $"editor loop IS ticking (last tick {idleMs}ms ago, {MainThreadDispatcher.QueueDepth} " +
                       "queued). The bridge and the Editor are both healthy — this specific command is slow " +
                       "or stuck. Retry it, or try a narrower request.";

            return $"Agen-Link: Unity's main thread has not ticked for {idleMs}ms, so it is blocked (asset " +
                   "import, shader compile, modal dialog or progress bar) or the editor is parked. The bridge " +
                   "itself is fine — call agen_ping to confirm; it answers without the main thread. Clicking " +
                   "the Editor will NOT help if it is blocked: look at the Unity window, a progress bar there " +
                   "names the operation. Wait for it to clear and retry — do not switch to writing editor scripts.";
        }

        static BridgeServer()
        {
            // Asset Import Workers (-adb2 -batchMode) and other secondary processes load the editor
            // domain and run [InitializeOnLoad] too. Only the main Editor process should own the
            // listener socket; otherwise each worker fights the main process for the port and logs
            // "Only one usage of each socket address…" after every recompile. Bail out in workers.
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            // Batch mode (builds, CI, test runs) has no AI to serve, and must not take a port from an open Editor.
            if (Application.isBatchMode) return;

            // delayCall ensures EditorPrefs / other statics are ready before we read the port.
            EditorApplication.delayCall += Start;

            // ...but delayCall needs an editor TICK to fire, and an unfocused/parked editor does not tick.
            // A domain reload that lands while the editor is in the background therefore leaves the listener
            // dead until the user clicks into Unity — silently, because Start (which logs on both success and
            // failure) is never even called. Confirmed in Editor.log: 4 domain reloads, 2 "Listening" lines,
            // 0 errors; the dead window ran until the *next* recompile happened to land with the editor
            // focused. EditorWake cannot rescue it either — it only nudges when MainThreadDispatcher receives
            // work, and with no listener nothing ever connects to enqueue any.
            //
            // afterAssemblyReload fires as part of the reload itself (right after InitializeOnLoad), so it
            // does not depend on a tick. Start is idempotent, so whichever hook fires first wins.
            AssemblyReloadEvents.afterAssemblyReload += Start;

            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;

            // Backstop for every failure mode we have not thought of yet — see HealthTick.
            EditorApplication.update -= HealthTick;
            EditorApplication.update += HealthTick;
        }

        /// <summary>A click on "Restart bridge": choose the port again, so a changed Port setting is used.</summary>
        public static void Restart()
        {
            Stop();
            BridgeSettings.ForgetSessionPort();
            Start();
        }

        public static void Start()
        {
            if (_running) return;
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;

            // Read here, on the main thread: the socket threads answer pings with it and can't call Unity.
            CommandHandlers.ProjectFolder = ConfigBuilder.ProjectRoot();

            // Chosen once per Editor session. After a recompile the same port is always retried, because a busy
            // port then is almost always our own socket from the old domain, still being released.
            if (!BridgeSettings.SessionPortChosen)
                BridgeSettings.SessionPort = ChoosePort(BridgeSettings.Port, CommandHandlers.ProjectFolder, ProjectAt, IsFree);
            int port = BridgeSettings.SessionPort;
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, port);

                // NOT SO_REUSEADDR. On Windows that option lets a socket bind over an *actively listening*
                // one (unlike Unix, where it only covers TIME_WAIT), and which of the two then receives
                // connections is undefined. Verified on this machine: a second listener binds over Unity's
                // live one and succeeds. That turned a leaked accept thread into a silent catastrophe — the
                // orphan kept the port, the new Start bound a second socket and logged "Listening", the
                // kernel handed connections to the orphan, and every request was accepted by stale code that
                // answered nothing. Symptom: port LISTENING, connects fine, even agen_ping times out, and
                // CLOSE_WAIT piles up.
                //
                // ExclusiveAddressUse makes that collision an outright bind failure instead, which we log and
                // the health check retries. Loud and recoverable beats silent and wedged.
                _listener.ExclusiveAddressUse = true;
                _listener.Start();
                // Before anything can be spawned that would inherit it. See DenyHandleInheritance.
                DenyHandleInheritance(_listener.Server);
                _activePort = port;
                _running = true;
                // Before the first request can arrive: the personal memory makes a new token for this bind and puts
                // it where the AI's tool server reads it. Never throws.
                UserMemory.UserMemoryHost.OnBridgeListening(port);
                _acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "AgenLink.Accept" };
                _acceptThread.Start();
                // Unity does not clear the Console on a domain reload, so a bind warning logged moments ago
                // stays on screen looking unresolved long after the port became ours. Say so explicitly.
                if (_bindFailingSince >= 0.0)
                    Debug.Log($"[Agen-Link] Listening on 127.0.0.1:{port} (bg-wake enabled) — recovered after " +
                              $"{EditorApplication.timeSinceStartup - _bindFailingSince:0.#}s of the port being " +
                              "held; the bind warnings above are resolved.");
                else
                    Debug.Log($"[Agen-Link] Listening on 127.0.0.1:{port} (bg-wake enabled)");

                _bindFailingSince = -1.0;
                _lastBindErrorAt = -1000.0;
            }
            catch (Exception e)
            {
                _running = false;
                _activePort = -1;
                // Nothing listens, so no token may stay valid and no token file of ours may stay behind. Never throws.
                UserMemory.UserMemoryHost.OnBridgeStopped();
                // Setting ExclusiveAddressUse above already forced the underlying Socket into existence, so
                // just dropping the reference abandons a live handle to the GC — on the one path that runs
                // precisely when things are already going wrong, and that the watchdog retries every 3s.
                try { _listener?.Server?.Close(); } catch { /* ignored */ }
                try { _listener?.Stop(); } catch { /* ignored */ }
                _listener = null;
                // A rebind that loses the race with the socket from the previous domain recovers on its own,
                // so the first failures are routine and must NOT be errors: a red Console entry for a
                // condition that heals itself sent us hunting a dead bridge that was already coming back.
                // Only a failure that keeps failing means the port is genuinely taken and the bridge unusable.
                if (_bindFailingSince < 0.0) _bindFailingSince = EditorApplication.timeSinceStartup;
                double failingFor = EditorApplication.timeSinceStartup - _bindFailingSince;

                // Log sparingly so the retry loop cannot spam the Console, but always log the first failure.
                if (EditorApplication.timeSinceStartup - _lastBindErrorAt > BindErrorLogIntervalSec)
                {
                    _lastBindErrorAt = EditorApplication.timeSinceStartup;
                    // Windows socket messages arrive with trailing CR/LF and a NUL. Unity logs through a
                    // native char* and stops dead at the NUL, so anything appended after it - including the
                    // sentence explaining what to do - silently never reaches the Console. Trim() does not
                    // help: NUL is not whitespace, so it shields the trailing blanks from being trimmed.
                    var clean = new StringBuilder(e.Message.Length);
                    foreach (char ch in e.Message) clean.Append(char.IsControl(ch) ? ' ' : ch);
                    string reason = clean.ToString().Trim();
                    string detail = $"[Agen-Link] Could not bind port {port}: {reason}";
                    if (BindFailureIsPersistent(failingFor))
                        // Do NOT name a cause we have not checked. This used to assert "another Editor most
                        // likely holds the port", which was wrong on the very case that produced it — one
                        // Editor, holding the port itself — and sent us hunting a second Unity that did not
                        // exist. Say what is observable and let the reader see which case they are in.
                        Debug.LogError($"{detail} {PersistentBindAdvice(port, failingFor)}");
                    else
                        Debug.LogWarning($"{detail} That is normally the previous socket not yet released " +
                                         "after a domain reload; retrying every few seconds.");
                }
            }
        }

        /// <summary>How many ports above the setting are tried when another project's Editor holds it.</summary>
        internal const int PortSearchRange = 20;

        /// <summary>How long the ping to a busy port may take. Only one port is ever asked, so this bounds the wait.</summary>
        private const int ProjectAskTimeoutMs = 300;

        /// <summary>
        /// The port for this Editor session. Two projects open at once used to share one port, so the second
        /// project's AI could reach the first project's Editor. Keeps <paramref name="wanted"/> when it is free,
        /// when nobody answers there (busy but silent is our own socket being released, which the health check
        /// waits out) or when the answer comes from this same project. Moves to the next free port, up to
        /// <see cref="PortSearchRange"/> higher, when another project answers. An empty answer counts as another
        /// project: an Editor with Agen-Link 0.4.5 sends no project, so its requests could not be told apart.
        /// </summary>
        /// <param name="projectAt">The project folder a port's Editor reports; null when nobody answers.</param>
        /// <param name="free">Whether a port can be bound right now.</param>
        internal static int ChoosePort(int wanted, string project, Func<int, string> projectAt, Func<int, bool> free)
        {
            if (free(wanted)) return wanted;
            string owner = projectAt(wanted);
            if (owner == null || SameFolder(owner, project)) return wanted;

            for (int port = wanted + 1; port <= wanted + PortSearchRange && port < 65536; port++)
                if (free(port)) return port;
            return wanted;   // nothing free nearby: keep the setting, so the bind warning names it
        }

        /// <summary>Whether two paths name the same folder, ignoring case, slash direction and a trailing slash.</summary>
        internal static bool SameFolder(string a, string b)
        {
            if (a == null || b == null) return false;
            string Norm(string p) => p.Replace('\\', '/').TrimEnd('/');
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether a port on 127.0.0.1 can be bound right now, tested with the same exclusive bind Start uses.</summary>
        private static bool IsFree(int port)
        {
            var probe = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
            try { probe.Start(); return true; }
            catch { return false; }
            finally
            {
                try { probe.Server.Close(); } catch { /* ignored */ }
                try { probe.Stop(); } catch { /* ignored */ }
            }
        }

        /// <summary>
        /// Asks the Editor on a port which project it has open, with a ping and a short time limit. Null when nobody
        /// answers in time; "" when it answers without a project (Agen-Link 0.4.5).
        /// </summary>
        private static string ProjectAt(int port)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(ProjectAskTimeoutMs);
            int Left() => Math.Max(1, (int)(deadline - DateTime.UtcNow).TotalMilliseconds);
            try
            {
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    DenyHandleInheritance(socket);
                    IAsyncResult connecting = socket.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (!connecting.AsyncWaitHandle.WaitOne(Left())) return null;
                    socket.EndConnect(connecting);

                    socket.Send(Encoding.UTF8.GetBytes("{\"id\":\"agenlink-port-check\",\"command\":\"ping\"}\n"));
                    var reply = new StringBuilder();
                    var buffer = new byte[4096];
                    while (reply.ToString().IndexOf('\n') < 0)
                    {
                        if (DateTime.UtcNow >= deadline) return null;
                        socket.ReceiveTimeout = Left();
                        int read = socket.Receive(buffer);   // throws when the time is up
                        if (read <= 0) return null;
                        reply.Append(Encoding.UTF8.GetString(buffer, 0, read));
                    }
                    return Json.TryReadStringField(reply.ToString(), "project", out string project) && project != null ? project : "";
                }
            }
            catch { return null; }
        }

        public static void Stop()
        {
            if (!_running && _listener == null) return;
            _running = false;
            // First of all: the personal memory's token stops opening anything and its file goes (before a script
            // reload, on "Restart bridge", on quit). The next bind makes a new one. Never throws.
            UserMemory.UserMemoryHost.OnBridgeStopped();

            // Close the underlying socket as well as the listener. Stop() alone has been observed to leave
            // the accept thread parked in AcceptTcpClient; that thread then survives the domain reload (Unity
            // does not abort managed background threads), keeps the port bound, and services later
            // connections with stale code. Closing the socket guarantees AcceptTcpClient throws and the loop
            // exits.
            try { _listener?.Server?.Close(); } catch { /* ignored */ }
            try { _listener?.Stop(); } catch { /* ignored */ }
            _listener = null;

            // Do not return until the accept thread is actually gone, so it cannot outlive this domain. The
            // loop polls rather than blocking in Accept precisely so this join can succeed; if it ever times
            // out, the socket handle above is still referenced and the port is about to be lost until Unity
            // restarts, which is worth saying out loud rather than swallowing.
            try
            {
                if (_acceptThread != null && _acceptThread.IsAlive && !_acceptThread.Join(AcceptJoinTimeoutMs))
                    Debug.LogWarning($"[Agen-Link] The accept thread did not exit within {AcceptJoinTimeoutMs}ms. " +
                                     $"Port {_activePort} may stay held until this Editor is restarted.");
            }
            catch { /* ignored */ }
            _acceptThread = null;
            // Close live client connections too (e.g. the MCP server kept alive by a running terminal
            // session). Closing only the listener leaves the port held by these, so the next rebind
            // fails. Each HandleClient thread removes itself from the list as its socket tears down.
            lock (_clientsLock)
            {
                foreach (var c in _clients) { try { c.Close(); } catch { /* ignored */ } }
                _clients.Clear();
            }
            _activePort = -1;
        }

        private static void AcceptLoop()
        {
            RunAcceptLoop(_listener, () => _running, client =>
            {
                // An accepted socket is bound to the same local port as the listener, so an inherited copy
                // of one pins the port just as effectively. Same treatment.
                DenyHandleInheritance(client.Client);
                lock (_clientsLock) _clients.Add(client);
                var t = new Thread(() => HandleClient(client)) { IsBackground = true, Name = "AgenLink.Client" };
                t.Start();
            });
        }

        /// <summary>
        /// The accept loop, with the listener and the run flag passed in so it can be driven from a test.
        /// Polls instead of blocking in AcceptTcpClient — see <see cref="AcceptPollMicroseconds"/> for why
        /// that distinction is the difference between a port we can reclaim and one held until Unity exits.
        /// </summary>
        internal static void RunAcceptLoop(TcpListener listener, Func<bool> isRunning, Action<TcpClient> onAccepted)
        {
            while (isRunning())
            {
                TcpClient client;
                try
                {
                    // False means the poll simply timed out: loop back and re-test isRunning so a stopped
                    // bridge tears down within one poll interval instead of parking here forever.
                    if (!listener.Server.Poll(AcceptPollMicroseconds, SelectMode.SelectRead)) continue;
                    if (!isRunning()) break;
                    client = listener.AcceptTcpClient();
                }
                catch { break; } // listener stopped / disposed
                onAccepted(client);
            }
        }

        private static void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, new UTF8Encoding(false)))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" })
                {
                    string line;
                    while (_running && (line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0) continue;
                        string response;

                        // Health probe answered right here, on the socket thread, touching no Unity API — so
                        // it still replies while the main thread is wedged. That is what tells a caller
                        // "the bridge is alive, Unity is busy" instead of leaving it to guess.
                        if (CommandHandlers.TryHandleOffMainThread(line, out response))
                        {
                            writer.WriteLine(response);
                            continue;
                        }

                        try
                        {
                            // Hop to the main thread to touch Unity APIs, then wait for the result.
                            // DispatchAsync lets a command span multiple editor frames (its Task completes on
                            // a later frame) without holding up the main thread meanwhile.
                            var task = MainThreadDispatcher.RunAsyncTask(() => CommandHandlers.DispatchAsync(line));

                            // BOUNDED wait. This used to be an unconditional GetResult(), which blocked this
                            // thread forever whenever the main thread stalled: the socket was never disposed,
                            // so it sat in CLOSE_WAIT, and every retry leaked another thread and another
                            // socket. Waiting on the handle (rather than Task.Wait) does not wrap a faulted
                            // task in an AggregateException, so GetResult below still surfaces the original.
                            if (((IAsyncResult)task).AsyncWaitHandle.WaitOne(MainThreadTimeoutMs))
                                response = task.GetAwaiter().GetResult();
                            else
                                response = CommandHandlers.Error(null, MainThreadTimeoutMessage());
                        }
                        catch (Exception e)
                        {
                            response = CommandHandlers.Error(null, e.Message);
                        }
                        writer.WriteLine(response);
                    }
                }
            }
            catch
            {
                // Client disconnected or domain reload tore us down; nothing to do.
            }
            finally
            {
                lock (_clientsLock) _clients.Remove(client);
            }
        }
    }
}
