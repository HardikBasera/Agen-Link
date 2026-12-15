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

        private const string TooLong = "The install took longer than 15 minutes, so Agen-Link stopped it. Please try again.";
        private const string NoExitCode = "The install stopped before it finished, and didn't say why. Please try again.";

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
                DateTime? started = StartedAt(p);
                if (started == null || DateTime.UtcNow - started.Value < Limit) return State.Running;
                End(folder, TooLong);
                return State.Failed;
            }

            // The script writes its exit code just before it ends, so look once more before calling it lost.
            return ReadExitCode(folder, out code) && code == 0 ? State.Done : State.Failed;
        }

        /// <summary>
        /// Ends the run for <paramref name="p"/> and everything it started; it then counts as failed. Works after a
        /// script recompile and from another Editor. Does nothing when no run is going.
        /// </summary>
        public static void Stop(Program p) => End(RunFolder(p), "You stopped the install.");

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
                if (pid != null && !IsAlive(pid) && !ReadExitCode(folder, out code)) note = NoExitCode;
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
        private static string Wrap(string recipe)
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
        /// Ends the run in <paramref name="folder"/> with every process it started, after writing <paramref name="reason"/>
        /// to its log and a failed exit code. Only when the process in pid.txt is still the run: the same id and the same
        /// start time. Waits at most 0.4 s.
        /// </summary>
        private static void End(string folder, string reason)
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

                try
                {
                    AppendLine(Path.Combine(folder, "log.txt"), reason);
                    File.WriteAllText(Path.Combine(folder, "exit.txt"), "1");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    // Ended all the same; with no exit code the run counts as failed once its process is gone.
                }
                try
                {
                    using (System.Diagnostics.Process kill = System.Diagnostics.Process.Start(new ProcessStartInfo
                           {
                               FileName = TaskKillExe(),
                               Arguments = "/T /F /PID " + id.ToString(CultureInfo.InvariantCulture),
                               UseShellExecute = false,
                               CreateNoWindow = true,
                           }))
                        kill?.WaitForExit(400);
                }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogWarning("[Agen-Link] Could not stop the install: " + e.Message);
                }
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
}
