using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using AgenLink.Cli;

namespace AgenLink.Setup
{
    /// <summary>
    /// Runs install and update scripts as separate, hidden PowerShell processes, so a script recompile can't stop them.
    /// Each program has one run folder, %LOCALAPPDATA%\AgenLink\setup\&lt;program&gt;\, holding run.ps1, log.txt,
    /// exit.txt and pid.txt (process id and start time). Nothing is kept in memory: <see cref="Check"/> reads the
    /// folder, so it gives the same answer after a recompile and in a second open Editor.
    /// </summary>
    internal static class Installer
    {
        public enum State { Idle, Running, Done, Failed }

        /// <summary>Agen-Link's folder for programs it installs. Replaced in tests, which never touch the real one.</summary>
        internal static string Root =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AgenLink");

        /// <summary>Whether a program can be found now. Replaced in tests.</summary>
        internal static Func<Program, bool> IsFound = FindProgram;

        private const string LockName = "start.lock";

        /// <summary>How long a run may take. Then it and everything it started are ended. Replaced in tests.</summary>
        internal static TimeSpan Limit = TimeSpan.FromMinutes(15);

        /// <summary>
        /// Ends a process and everything it started. Gives taskkill's exit code, or null when it didn't finish in time.
        /// Replaced in tests, to stand in for a stop that Windows refuses.
        /// </summary>
        internal static Func<int, int?> KillTree = TaskKill;

        /// <summary>How long to wait before trying again to end a run that is still going. Replaced in tests.</summary>
        internal static TimeSpan RetryEvery = TimeSpan.FromSeconds(5);

        /// <summary>How long a run may go on after it was told to end before we say that it can't be stopped. Replaced in tests.</summary>
        internal static TimeSpan StopPatience = TimeSpan.FromSeconds(15);

        private const string TooLong = "The install took longer than 15 minutes, so Agen-Link stopped it. Please try again.";
        private const string NoExitCode = "The install stopped before it finished, and didn't say why. Please try again.";
        private const string CantStop = "Agen-Link couldn't stop this install. Close any installer window that is still open, or restart your PC. Then try again.";

        // Written when Agen-Link begins to end a run: the time, so every Editor knows it was told to end.
        private const string EndName = "end.txt";

        // One run is ended at a time: the setup list and InstallWatch's timer can both ask.
        private static readonly object Gate = new object();
        private static readonly System.Collections.Generic.Dictionary<string, DateTime> LastTry =
            new System.Collections.Generic.Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Starts <paramref name="r"/>'s script for <paramref name="p"/>. Does nothing while a run for it is going,
        /// also one started by another Editor. Takes well under half a second.
        /// </summary>
        public static void Start(Program p, Recipe r)
        {
            if (r == null || r.Script == null) throw new ArgumentException("This recipe has no script to run.", nameof(r));
            string folder = RunFolder(p);
            Directory.CreateDirectory(folder);

            FileStream gate;
            try
            {
                gate = new FileStream(Path.Combine(folder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return;   // another Editor is starting this run right now, or just finished starting it
            }

            using (gate)
            {
                if (Check(p) == State.Running) return;

                foreach (string file in Directory.GetFiles(folder))
                    if (!string.Equals(Path.GetFileName(file), LockName, StringComparison.OrdinalIgnoreCase))
                        File.Delete(file);

                string script = Path.Combine(folder, "run.ps1");
                // Windows PowerShell 5.1 reads a file without a byte order mark in the local code page, which
                // would mangle paths with ö or Hindi letters in them.
                File.WriteAllText(script, Wrap(r.Script), new UTF8Encoding(true));

                var start = new ProcessStartInfo
                {
                    FileName = PowerShellExe(),
                    // Nobody sees this console, so a question must fail at once instead of waiting for good.
                    Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + script + "\"",
                    WorkingDirectory = folder,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                // Unity keeps the PATH it started with; the run must see programs installed since then.
                start.EnvironmentVariables["PATH"] = ProgramFinder.FreshPath();
                // A PSModulePath inherited from PowerShell 7 hides Windows PowerShell's own commands, such as
                // Get-FileHash. Without one, Windows PowerShell uses its default folders.
                start.EnvironmentVariables.Remove("PSModulePath");

                using (System.Diagnostics.Process process = System.Diagnostics.Process.Start(start))
                {
                    long started = process.StartTime.ToUniversalTime().Ticks;
                    File.WriteAllText(Path.Combine(folder, "pid.txt"),
                        process.Id.ToString(CultureInfo.InvariantCulture) + " " + started.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        /// <summary>
        /// How the last run for <paramref name="p"/> went, from its files alone. Done only when the script ended with
        /// 0 and the program is found; a run whose process is gone without an exit code failed. A run older than
        /// <see cref="Limit"/> is ended here, with everything it started, and fails.
        /// </summary>
        public static State Check(Program p)
        {
            State state = RunState(p);
            return state == State.Done && !IsFound(p) ? State.Failed : state;
        }

        /// <summary>
        /// Like <see cref="Check"/>, from the run's files and process alone, with no program lookup, so an open list can
        /// ask it often. Done here only means the script ended with 0; whether the program is there is the caller's to
        /// know (the setup list takes SetupState's answer).
        /// </summary>
        public static State RunState(Program p)
        {
            string folder = RunFolder(p);
            if (ReadExitCode(folder, out int code)) return code == 0 ? State.Done : State.Failed;

            string pid = ReadText(Path.Combine(folder, "pid.txt"));
            if (pid == null) return State.Idle;
            if (IsAlive(pid))
            {
                if (EndBegan(folder) != null)
                {
                    End(folder, null, false);   // told to end and still going: try again
                }
                else
                {
                    DateTime? started = StartedAt(p);
                    if (started == null || DateTime.UtcNow - started.Value < Limit) return State.Running;
                    End(folder, TooLong, false);
                }
                // A run has ended only once its process is gone. Until then it is still running, so nothing can
                // start a second one beside it.
                if (!ReadExitCode(folder, out code)) return State.Running;
                return code == 0 ? State.Done : State.Failed;
            }

            // The script writes its exit code just before it ends, so look once more before calling it lost.
            if (ReadExitCode(folder, out code)) return code == 0 ? State.Done : State.Failed;
            if (EndBegan(folder) != null)
            {
                lock (Gate) WriteFailed(folder);   // we ended it, and now it is gone
            }
            return State.Failed;
        }

        /// <summary>
        /// Ends the run for <paramref name="p"/> and everything it started; it counts as failed once it is gone. Works
        /// after a script recompile and from another Editor. Does nothing when no run is going.
        /// </summary>
        public static void Stop(Program p) => End(RunFolder(p), "You stopped the install.", true);

        /// <summary>Whether the run for <paramref name="p"/> was told to end and is still going.</summary>
        public static bool Stopping(Program p)
        {
            string folder = RunFolder(p);
            if (ReadExitCode(folder, out _) || EndBegan(folder) == null) return false;
            string pid = ReadText(Path.Combine(folder, "pid.txt"));
            return pid != null && IsAlive(pid);
        }

        /// <summary>What to tell the user when a run that was told to end keeps going. Null when there is nothing to say.</summary>
        public static string StopProblem(Program p)
        {
            if (!Stopping(p)) return null;
            DateTime? began = EndBegan(RunFolder(p));
            return began.HasValue && DateTime.UtcNow - began.Value >= StopPatience ? CantStop : null;
        }

        /// <summary>
        /// Looks at every run once, which ends the ones that took too long. For <see cref="InstallWatch"/>; uses no
        /// Unity call, so it can run on any thread.
        /// </summary>
        public static void Sweep()
        {
            foreach (Program p in (Program[])Enum.GetValues(typeof(Program)))
            {
                try
                {
                    if (File.Exists(Path.Combine(RunFolder(p), "pid.txt"))) RunState(p);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Looked at again on the next round.
                }
            }
        }

        /// <summary>When the run for <paramref name="p"/> started, in UTC, from pid.txt. Null when there is none.</summary>
        public static DateTime? StartedAt(Program p)
        {
            string pid = ReadText(Path.Combine(RunFolder(p), "pid.txt"));
            if (pid == null || !ParsePid(pid, out _, out long started)) return null;
            return new DateTime(started, DateTimeKind.Utc);
        }

        /// <summary>What the last run for <paramref name="p"/> printed, for the Details view. Empty when none.</summary>
        public static string Log(Program p) => Log(p, () => IsFound(p));

        /// <summary>
        /// <see cref="Log(Program)"/> with no program lookup: <paramref name="found"/> says whether the program is there,
        /// for the note on a run that ended with 0. For the setup list, which asks it while it is open.
        /// </summary>
        public static string Log(Program p, bool found) => Log(p, () => found);

        private static string Log(Program p, Func<bool> found)
        {
            string folder = RunFolder(p);
            string log = ReadText(Path.Combine(folder, "log.txt")) ?? "";
            string note = null;
            if (ReadExitCode(folder, out int code))
            {
                if (code == 0 && !found())
                    note = "The install finished, but Agen-Link can't find " + Recipes.NameOf(p) +
                           ". Try again, or install it from its download page.";
            }
            else
            {
                string pid = ReadText(Path.Combine(folder, "pid.txt"));
                // Look once more: the script writes its exit code just before it ends.
                // A run that Agen-Link ended has its reason in the log already.
                if (pid != null && !IsAlive(pid) && !ReadExitCode(folder, out code) && EndBegan(folder) == null) note = NoExitCode;
            }
            if (note == null) return log;
            if (log.Length > 0 && !log.EndsWith("\n")) log += Environment.NewLine;
            return log + note;
        }

        /// <summary>
        /// <paramref name="current"/> with <paramref name="folder"/> added at the end, every existing entry kept
        /// exactly as it is, including unexpanded %VARS% and empty entries. Unchanged when the folder is already
        /// there, compared ignoring case, spaces around it and a trailing backslash, before and after expanding.
        /// The PATH script in <see cref="Recipes.AddToUserPath"/> follows the same rule.
        /// </summary>
        internal static string AddToPath(string current, string folder)
        {
            current = current ?? "";
            string wanted = Normalize(folder);
            foreach (string entry in current.Split(';'))
            {
                if (Normalize(entry) == wanted || Normalize(Environment.ExpandEnvironmentVariables(entry)) == wanted)
                    return current;
            }
            if (current.Length == 0) return folder;
            return current.EndsWith(";") ? current + folder : current + ";" + folder;
        }

        private static string Normalize(string entry) => entry.Trim().TrimEnd('\\').ToLowerInvariant();

        private static string RunFolder(Program p) => Path.Combine(Root, "setup", p.ToString());

        private static string PowerShellExe()
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            return File.Exists(exe) ? exe : "powershell.exe";
        }

        /// <summary>
        /// The recipe inside a frame that turns TLS 1.2 on, writes everything to log.txt and the exit code to
        /// exit.txt, and gives recipes Save-File, Save-Script, Invoke-Native and Invoke-Script. $here is the run
        /// folder. Any error ends the run as failed.
        /// </summary>
        internal static string Wrap(string recipe)
        {
            return @"$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$here = $PSScriptRoot
$log = Join-Path $here 'log.txt'
# A log line that can't be written, say while a virus scanner holds the file, must not fail the install.
function Write-Log([string]$text) {
    try { Add-Content -LiteralPath $log -Value $text -Encoding UTF8 }
    catch { Start-Sleep -Milliseconds 100; try { Add-Content -LiteralPath $log -Value $text -Encoding UTF8 } catch { } }
}
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }

function Save-File([string]$url, [string]$file) {
    Write-Log ('Downloading ' + $url)
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $file
}

# Downloads an install script to a file. A web page in its place, such as a sign-in or error page, is not a script.
function Save-Script([string]$url, [string]$file) {
    Save-File $url $file
    $text = [IO.File]::ReadAllText($file)
    if ($text.TrimStart().StartsWith('<')) { throw ('The address gave a web page, not an install script: ' + $url) }
}

# Runs a program, logs what it prints, and fails when it ends with an error code. Its input is empty and closed:
# otherwise it reads this run's console, which nobody sees, and a question would wait for good.
function Invoke-Native([string]$exe, [string[]]$arguments) {
    $ErrorActionPreference = 'Continue'
    $null | & $exe @arguments 2>&1 | ForEach-Object { Write-Log ([string]$_) }
    if ($LASTEXITCODE -ne 0) { throw ('{0} ended with code {1}.' -f [IO.Path]::GetFileName($exe), $LASTEXITCODE) }
}

# Runs a downloaded script in its own PowerShell, so its exit or errors can't end this one early.
function Invoke-Script([string]$file) {
    $quoted = $file -replace '[''‘’‚‛]', '$0$0'
    $command = ""`$ProgressPreference = 'SilentlyContinue'; & '"" + $quoted + ""'; exit `$LASTEXITCODE""
    Invoke-Native (Join-Path $PSHOME 'powershell.exe') @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-Command', $command)
}

$code = 1
try {
    & {
" + recipe + @"
    } *>&1 | ForEach-Object { Write-Log ([string]$_) }
    $code = 0
} catch {
    Write-Log ('Failed: ' + $_.Exception.Message)
}
Set-Content -LiteralPath (Join-Path $here 'exit.txt') -Value $code -Encoding ASCII
exit $code
";
        }

        /// <summary>
        /// Ends the run in <paramref name="folder"/> with every process it started. The first time, it writes
        /// <paramref name="reason"/> to the log and the time to end.txt. The failed exit code is written only once the
        /// run's process is gone; while it is still there, a later look tries again, at most every
        /// <see cref="RetryEvery"/> unless <paramref name="now"/> is set. Only when the process in pid.txt is still the
        /// run: the same id and the same start time. Waits under half a second.
        /// </summary>
        private static void End(string folder, string reason, bool now)
        {
            lock (Gate)
            {
                string pidText = ReadText(Path.Combine(folder, "pid.txt"));
                if (pidText == null || !ParsePid(pidText, out int id, out long started)) return;
                System.Diagnostics.Process process;
                try { process = System.Diagnostics.Process.GetProcessById(id); }
                catch { return; }   // gone already
                // While this handle is open, Windows can't give the id to another process, so taskkill finds our run.
                using (process)
                {
                    try
                    {
                        if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != started) return;
                    }
                    catch { return; }   // not ours to look at

                    string marker = Path.Combine(folder, EndName);
                    bool began = File.Exists(marker);
                    if (began && !now && LastTry.TryGetValue(folder, out DateTime last) && DateTime.UtcNow - last < RetryEvery)
                        return;   // tried a moment ago
                    LastTry[folder] = DateTime.UtcNow;

                    if (!began && reason != null)
                    {
                        try
                        {
                            AppendLine(Path.Combine(folder, "log.txt"), reason);
                            File.WriteAllText(marker, DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture));
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            // Ended all the same; with no exit code the run counts as failed once its process is gone.
                        }
                    }

                    try { KillTree(id); }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogWarning("[Agen-Link] Could not stop the install: " + e.Message);
                    }

                    // The failed exit code is written only now that the run is really gone. If it is still there, the
                    // next look tries again.
                    bool gone;
                    try { gone = process.WaitForExit(50); }
                    catch { gone = false; }
                    if (gone) WriteFailed(folder);
                }
            }
        }

        /// <summary>Marks the run in <paramref name="folder"/> as failed, unless it wrote an exit code itself.</summary>
        private static void WriteFailed(string folder)
        {
            string file = Path.Combine(folder, "exit.txt");
            try
            {
                if (!File.Exists(file)) File.WriteAllText(file, "1");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // With no exit code the run counts as failed all the same, now that its process is gone.
            }
        }

        /// <summary>When Agen-Link began ending the run in <paramref name="folder"/>, in UTC. Null when it didn't.</summary>
        private static DateTime? EndBegan(string folder)
        {
            string text = ReadText(Path.Combine(folder, EndName));
            if (text == null) return null;
            bool read = long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)
                        && ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks;
            return read ? new DateTime(ticks, DateTimeKind.Utc) : DateTime.UtcNow;   // half written: it began just now
        }

        /// <summary>Windows' taskkill for a process and everything it started. Waits at most 0.4 s.</summary>
        private static int? TaskKill(int id)
        {
            using (System.Diagnostics.Process kill = System.Diagnostics.Process.Start(new ProcessStartInfo
                   {
                       FileName = TaskKillExe(),
                       Arguments = "/T /F /PID " + id.ToString(CultureInfo.InvariantCulture),
                       UseShellExecute = false,
                       CreateNoWindow = true,
                   }))
            {
                if (kill == null || !kill.WaitForExit(400)) return null;
                return kill.ExitCode;
            }
        }

        private static void AppendLine(string path, string line)
        {
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.WriteLine(line);
        }

        private static string TaskKillExe()
        {
            string exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe");
            return File.Exists(exe) ? exe : "taskkill.exe";
        }

        private static bool ParsePid(string pidText, out int id, out long started)
        {
            id = 0;
            started = 0;
            string[] parts = pidText.Trim().Split(' ');
            return parts.Length == 2
                   && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
                   && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out started);
        }

        private static bool ReadExitCode(string folder, out int code)
        {
            code = 0;
            string text = ReadText(Path.Combine(folder, "exit.txt"));
            return text != null && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out code);
        }

        /// <summary>Whether the process in pid.txt still runs: the same id and the same start time.</summary>
        private static bool IsAlive(string pidText)
        {
            if (!ParsePid(pidText, out int id, out long started)) return false;
            try
            {
                using (System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(id))
                {
                    // Windows reuses process ids, so only the start time proves it is still our run.
                    return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == started;
                }
            }
            catch
            {
                return false;   // gone, or not ours to look at
            }
        }

        /// <summary>A whole text file, read while the script may still be writing it. Null when it can't be read.</summary>
        private static string ReadText(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    return reader.ReadToEnd();
            }
            catch (IOException) { return null; }   // missing, or its folder is
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// HelperStore for Node, which looks again each time, so a fresh install counts at once; the Cli providers for
        /// the three AIs; GitIntegration's lookup for GitHub.
        /// </summary>
        private static bool FindProgram(Program p)
        {
            switch (p)
            {
                case Program.Node:
                    return HelperStore.Node != null;
                case Program.GitHub:
                    string gh = GitIntegration.GhExePath();
                    return Path.IsPathRooted(gh) && File.Exists(gh);
                default:
                    string id = p == Program.Claude ? "claude" : p == Program.Codex ? "codex" : "antigravity";
                    CliProvider provider = CliRegistry.Find(id);
                    if (provider == null) return false;
                    try { return File.Exists(provider.ResolveExe()); }
                    catch { return false; }   // not installed
            }
        }
    }

    /// <summary>
    /// Keeps the time limit for installs while no setup list is open: looks at every run now and then, from a timer of
    /// its own, because Unity's editor loop stands still while the Editor has no focus.
    /// </summary>
    [UnityEditor.InitializeOnLoad]
    internal static class InstallWatch
    {
        private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
        private static readonly object Gate = new object();
        private static System.Threading.Timer _timer;
        private static int _looking;

        static InstallWatch()
        {
            if (UnityEngine.Application.isBatchMode || UnityEditor.AssetDatabase.IsAssetImportWorkerProcess()) return;
            Start(Every);
            // A script recompile ends the timer's thread; the watch starts again when the scripts are loaded.
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Stop;
            UnityEditor.EditorApplication.quitting += Stop;
        }

        /// <summary>Whether the watch is going.</summary>
        public static bool Running
        {
            get { lock (Gate) return _timer != null; }
        }

        /// <summary>Starts looking at every run each <paramref name="every"/>. Starting again replaces the old watch.</summary>
        public static void Start(TimeSpan every)
        {
            lock (Gate)
            {
                _timer?.Dispose();
                _timer = new System.Threading.Timer(_ => Look(), null, every, every);
            }
        }

        /// <summary>Stops looking.</summary>
        public static void Stop()
        {
            lock (Gate)
            {
                _timer?.Dispose();
                _timer = null;
            }
        }

        private static void Look()
        {
            if (System.Threading.Interlocked.Exchange(ref _looking, 1) == 1) return;   // the look before is still going
            try { Installer.Sweep(); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[Agen-Link] Could not check the running installs: " + e.Message); }
            finally { System.Threading.Interlocked.Exchange(ref _looking, 0); }
        }
    }
}
