using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;
using NUnit.Framework;
using AgenLink.Setup;

/// <summary>
/// Every run goes into a throwaway root folder and every script is a fake, so no test downloads an installer, runs an AI
/// program, or touches the real PATH or %LOCALAPPDATA%\AgenLink. The PATH test uses its own registry key, deleted after.
/// </summary>
public class InstallerTests
{
    private string _savedRoot, _savedKey;
    private Func<Program, bool> _savedIsFound;
    private TimeSpan _savedLimit, _savedRetry, _savedPatience;
    private Func<int, int?> _savedKill;
    private string _root, _testKey, _plain;
    private bool _found;
    private System.Diagnostics.Process _sleeper;

    [SetUp]
    public void SetUp()
    {
        _savedRoot = Installer.Root;
        _savedKey = Recipes.EnvironmentKey;
        _savedIsFound = Installer.IsFound;
        _savedLimit = Installer.Limit;
        _savedRetry = Installer.RetryEvery;
        _savedPatience = Installer.StopPatience;
        _savedKill = Installer.KillTree;

        // Spaces, an apostrophe, ö and Hindi letters: the scripts must cope with all of them.
        _root = Path.Combine(Path.GetTempPath(), "agenlink-installer-" + Guid.NewGuid().ToString("N"), "Agen L'ink ö हिंदी");
        Directory.CreateDirectory(_root);
        Installer.Root = _root;
        _found = true;
        Installer.IsFound = p => _found;
        Recipes.EnvironmentKey = @"Software\AgenLinkTest-" + Guid.NewGuid().ToString("N");
        _testKey = Recipes.EnvironmentKey;
    }

    [TearDown]
    public void TearDown()
    {
        // Each step on its own, so one that fails can't leave the others undone.
        Try(() =>
        {
            if (_sleeper == null) return;
            try { if (!_sleeper.HasExited) _sleeper.Kill(); } catch { /* already gone */ }
            _sleeper.Dispose();
            _sleeper = null;
        });
        Try(InstallWatch.Stop);
        Try(() =>
        {
            Installer.KillTree = _savedKill;
            Installer.RetryEvery = _savedRetry;
            Installer.StopPatience = _savedPatience;
        });
        Try(StopLeftoverRuns);
        Try(() =>
        {
            Installer.Root = _savedRoot;
            Recipes.EnvironmentKey = _savedKey;
            Installer.IsFound = _savedIsFound;
            Installer.Limit = _savedLimit;
        });
        Try(() => Registry.CurrentUser.DeleteSubKeyTree(_testKey, false));
        Try(() => DeleteFolder(Path.GetDirectoryName(_root)));
        Try(() => DeleteFolder(_plain));
    }

    private static void Try(Action step)
    {
        try { step(); }
        catch (Exception e) { UnityEngine.Debug.LogException(e); }
    }

    /// <summary>A run writes its exit code just before its process ends, and that process works in the run folder.</summary>
    private static void DeleteFolder(string folder)
    {
        for (int attempt = 0; attempt < 20 && folder != null && Directory.Exists(folder); attempt++)
        {
            try { Directory.Delete(folder, true); }
            catch { Thread.Sleep(100); }
        }
    }

    /// <summary>Waits until the run ends, at most <paramref name="seconds"/>, and returns how it ended.</summary>
    private static Installer.State WaitForEnd(Program p, int seconds = 60)
    {
        var clock = Stopwatch.StartNew();
        Installer.State state;
        while ((state = Installer.Check(p)) == Installer.State.Running && clock.Elapsed < TimeSpan.FromSeconds(seconds))
            Thread.Sleep(200);
        return state;
    }

    /// <summary>
    /// Stops a run this test started that is still going, with everything it started, so a test that fails by
    /// waiting forever leaves nothing behind. Only runs in this test's own root folder are touched.
    /// </summary>
    private void StopLeftoverRuns()
    {
        foreach (Program p in Enum.GetValues(typeof(Program)))
        {
            if (Installer.Check(p) != Installer.State.Running) continue;
            string pid = File.ReadAllText(Path.Combine(RunFolder(p), "pid.txt")).Trim().Split(' ')[0];
            using (System.Diagnostics.Process kill = System.Diagnostics.Process.Start(new ProcessStartInfo
                   {
                       FileName = "taskkill.exe",
                       Arguments = "/T /F /PID " + pid,
                       UseShellExecute = false,
                       CreateNoWindow = true,
                   }))
                kill.WaitForExit(10000);
        }
    }

    /// <summary>
    /// Script lines that make the run's standard input its own hidden console, as it is when Unity was started from
    /// the Hub. Unity started from a terminal or a script often passes an empty input instead, which hides the problem.
    /// </summary>
    private const string UseHiddenConsoleAsInput = @"Add-Type -Namespace AgenLinkTest -Name Input -MemberDefinition @'
[DllImport(""kernel32.dll"", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern IntPtr CreateFile(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint creation, uint flags, IntPtr template);
[DllImport(""kernel32.dll"", SetLastError = true)]
public static extern bool SetStdHandle(int which, IntPtr handle);
[StructLayout(LayoutKind.Sequential)]
public struct SECURITY_ATTRIBUTES { public int Length; public IntPtr Descriptor; public bool Inherit; }
public static void UseConsole() {
    SECURITY_ATTRIBUTES sa = new SECURITY_ATTRIBUTES();
    sa.Length = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES));
    sa.Inherit = true;
    IntPtr input = CreateFile(""CONIN$"", 0xC0000000, 3, ref sa, 3, 0, IntPtr.Zero);
    if (input == new IntPtr(-1)) throw new Exception(""This run has no console, error "" + Marshal.GetLastWin32Error());
    if (!SetStdHandle(-10, input)) throw new Exception(""SetStdHandle failed, error "" + Marshal.GetLastWin32Error());
}
'@
[AgenLinkTest.Input]::UseConsole()
";

    private string RunFolder(Program p) => Path.Combine(_root, "setup", p.ToString());

    private static string FileUrl(string path) => new Uri(path).AbsoluteUri;

    // ----- PATH -----

    [Test]
    public void AddToPath_KeepsEveryExistingEntryExactly()
    {
        string current = @"%SystemRoot%\x;;C:\A B\";
        Assert.AreEqual(current + @";C:\Users\me\.local\bin", Installer.AddToPath(current, @"C:\Users\me\.local\bin"));
    }

    [Test]
    public void AddToPath_DoesNothingWhenPresent()
    {
        string current = @"C:\Tools;c:\users\me\.local\bin\;D:\Other";
        Assert.AreEqual(current, Installer.AddToPath(current, @"C:\Users\me\.local\bin"));
        Assert.AreEqual(@"C:\New", Installer.AddToPath("", @"C:\New"));
        Assert.AreEqual(@"C:\A;C:\New", Installer.AddToPath(@"C:\A;", @"C:\New"));
    }

    [Test]
    public void PathScript_KeepsTheValueAndItsTypeInAThrowawayKey()
    {
        string folder = @"C:\Agen Link Test\ö\bin";
        var cases = new[]
        {
            new { Kind = RegistryValueKind.ExpandString, Value = @"%SystemRoot%\x;;C:\A B\;%USERPROFILE%\Tools" },
            new { Kind = RegistryValueKind.String, Value = @"C:\Plain;D:\Other\" },
        };
        foreach (var c in cases)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_testKey))
                key.SetValue("Path", c.Value, c.Kind);

            for (int run = 0; run < 2; run++)   // the second run must change nothing
            {
                Installer.Start(Program.Claude, new Recipe { Name = "Claude", Script = Recipes.AddToUserPath(folder) });
                Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.Claude), Installer.Log(Program.Claude));
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_testKey))
                {
                    Assert.AreEqual(c.Kind, key.GetValueKind("Path"));
                    Assert.AreEqual(Installer.AddToPath(c.Value, folder),
                        key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                }
            }
        }
    }

    // ----- runs -----

    [Test]
    public void Start_ReportsDoneAfterSuccess()
    {
        Installer.Start(Program.Codex, new Recipe { Name = "ChatGPT (Codex)", Script = "Write-Output 'नमस्ते ö'" });
        Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.Codex), Installer.Log(Program.Codex));
        StringAssert.Contains("नमस्ते ö", Installer.Log(Program.Codex));
    }

    [Test]
    public void Start_ReportsFailedWithLog()
    {
        Installer.Start(Program.Codex, new Recipe { Name = "ChatGPT (Codex)", Script = "Write-Output 'step one'; throw 'boom'" });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Codex));
        string log = Installer.Log(Program.Codex);
        StringAssert.Contains("step one", log);
        StringAssert.Contains("boom", log);
    }

    [Test]
    public void Start_ReportsFailedWhenTheProgramIsStillMissing()
    {
        _found = false;
        Installer.Start(Program.Antigravity, new Recipe { Name = "Gemini (Antigravity)", Script = "Write-Output 'ok'" });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Antigravity));
        StringAssert.Contains("can't find Gemini (Antigravity)", Installer.Log(Program.Antigravity));
    }

    [Test]
    public void Start_ReportsFailedForAFailedProgram()
    {
        Installer.Start(Program.Codex, new Recipe { Script = "Invoke-Native (Join-Path $PSHOME 'powershell.exe') @('-NoProfile', '-Command', 'exit 7')" });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Codex));
        StringAssert.Contains("code 7", Installer.Log(Program.Codex));
    }

    [Test]
    public void Start_FailsWhenTheDownloadIsAWebPage()
    {
        string page = Path.Combine(_root, "page.html");
        File.WriteAllText(page, "<!DOCTYPE html><html><body>Sign in</body></html>");
        Installer.Start(Program.Claude, new Recipe { Script = "Save-Script '" + FileUrl(page).Replace("'", "''") + "' (Join-Path $here 'install.ps1')" });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude));
        StringAssert.Contains("web page", Installer.Log(Program.Claude));
    }

    [Test]
    public void Start_FailsWhenTheDownloadFails()
    {
        Installer.Start(Program.Claude, new Recipe { Script = "Save-Script 'http://127.0.0.1:9/install.ps1' (Join-Path $here 'install.ps1')" });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude));
        StringAssert.Contains("Downloading http://127.0.0.1:9/install.ps1", Installer.Log(Program.Claude));
    }

    // ----- questions nobody can answer -----
    // Nobody sees the run's console, so anything that waited for an answer would wait for good.

    [Test]
    public void Start_AQuestionInARecipeFailsInsteadOfWaiting()
    {
        Installer.Start(Program.Codex, new Recipe { Script = UseHiddenConsoleAsInput + "Read-Host 'Continue?'\nWrite-Output 'answered'" });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Codex, 20), Installer.Log(Program.Codex));
        string log = Installer.Log(Program.Codex);
        StringAssert.Contains("NonInteractive", log);
        StringAssert.DoesNotContain("answered", log);
    }

    [Test]
    public void Start_AProgramThatReadsInputGetsNoneInsteadOfWaiting()
    {
        // sort.exe reads all of its input before it ends.
        Installer.Start(Program.Claude, new Recipe
        {
            Script = UseHiddenConsoleAsInput + "Invoke-Native (Join-Path $env:SystemRoot 'System32\\sort.exe') @()\nWrite-Output 'sort ended'",
        });
        Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.Claude, 20), Installer.Log(Program.Claude));
        StringAssert.Contains("sort ended", Installer.Log(Program.Claude));
    }

    [Test]
    public void Start_AQuestionInAnInstallScriptDoesNotWait()
    {
        string script = Path.Combine(_root, "install.ps1");
        File.WriteAllText(script, "Read-Host 'Continue?'\r\n", new System.Text.UTF8Encoding(true));
        Installer.Start(Program.Antigravity, new Recipe
        {
            Script = UseHiddenConsoleAsInput + "Invoke-Script '" + script.Replace("'", "''") + "'",
        });
        Assert.AreNotEqual(Installer.State.Running, WaitForEnd(Program.Antigravity, 20), Installer.Log(Program.Antigravity));
        // The log says why the script got no answer.
        StringAssert.Contains("NonInteractive", Installer.Log(Program.Antigravity));
    }

    [Test]
    public void Start_TwiceDoesNotStartASecondRun()
    {
        string signal = Path.Combine(_root, "go.txt");
        var recipe = new Recipe
        {
            Script = "while (-not (Test-Path -LiteralPath '" + signal.Replace("'", "''") + "')) { Start-Sleep -Milliseconds 100 }",
        };
        Installer.Start(Program.GitHub, recipe);
        Assert.AreEqual(Installer.State.Running, Installer.Check(Program.GitHub));
        string first = File.ReadAllText(Path.Combine(RunFolder(Program.GitHub), "pid.txt"));

        Installer.Start(Program.GitHub, recipe);
        Assert.AreEqual(first, File.ReadAllText(Path.Combine(RunFolder(Program.GitHub), "pid.txt")));

        File.WriteAllText(signal, "go");
        Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.GitHub), Installer.Log(Program.GitHub));
    }

    [Test]
    public void Check_FindsARunningInstallAfterARecompile()
    {
        // No Start call: the state must come from the run folder alone, as it does after a script recompile.
        Assert.AreEqual(Installer.State.Idle, Installer.Check(Program.Node));

        _sleeper = System.Diagnostics.Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command Start-Sleep -Seconds 60",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        string folder = RunFolder(Program.Node);
        Directory.CreateDirectory(folder);
        long started = _sleeper.StartTime.ToUniversalTime().Ticks;
        string pidFile = Path.Combine(folder, "pid.txt");

        File.WriteAllText(pidFile, _sleeper.Id + " " + started);
        Assert.AreEqual(Installer.State.Running, Installer.Check(Program.Node));

        // Same id, other start time: Windows gave the id to a new process, so that run is over without an exit code.
        File.WriteAllText(pidFile, _sleeper.Id + " " + (started - TimeSpan.TicksPerHour));
        Assert.AreEqual(Installer.State.Failed, Installer.Check(Program.Node));

        File.WriteAllText(pidFile, _sleeper.Id + " " + started);
        File.WriteAllText(Path.Combine(folder, "exit.txt"), "0");
        Assert.AreEqual(Installer.State.Done, Installer.Check(Program.Node));

        // A process that is gone and left no exit code failed.
        File.Delete(Path.Combine(folder, "exit.txt"));
        _sleeper.Kill();
        _sleeper.WaitForExit(5000);
        Assert.AreEqual(Installer.State.Failed, Installer.Check(Program.Node));
    }

    /// <summary>A fake install that starts a second program, writes its id to child.txt, then waits a minute.</summary>
    private const string StartsAChildAndWaits =
        "$child = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList @('-NoProfile', '-Command', 'Start-Sleep -Seconds 60') -PassThru -WindowStyle Hidden\n" +
        "Set-Content -LiteralPath (Join-Path $here 'child.txt') -Value $child.Id\n" +
        "Start-Sleep -Seconds 60\n";

    /// <summary>Starts <see cref="StartsAChildAndWaits"/> for Claude and returns the child's id, waiting at most 20 s.</summary>
    private int StartRunWithChild()
    {
        Installer.Start(Program.Claude, new Recipe { Name = "Claude", Script = StartsAChildAndWaits });
        string file = Path.Combine(RunFolder(Program.Claude), "child.txt");
        var clock = Stopwatch.StartNew();
        while (!File.Exists(file) && clock.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(100);
        Assert.IsTrue(File.Exists(file), "the fake run started its child: " + Installer.Log(Program.Claude));
        Thread.Sleep(200);   // let it finish writing
        return int.Parse(File.ReadAllText(file).Trim());
    }

    private static bool Runs(int id)
    {
        try { using (System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(id)) return !p.HasExited; }
        catch { return false; }
    }

    private static bool EndsWithin(int id, int seconds)
    {
        var clock = Stopwatch.StartNew();
        while (Runs(id) && clock.Elapsed < TimeSpan.FromSeconds(seconds)) Thread.Sleep(100);
        return !Runs(id);
    }

    [Test]
    public void Stop_EndsTheRunAndEverythingItStarted()
    {
        int child = StartRunWithChild();
        Assert.AreEqual(Installer.State.Running, Installer.Check(Program.Claude));

        Installer.Stop(Program.Claude);

        Assert.IsTrue(EndsWithin(child, 10), "the program the run started was ended too");
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude, 10));
        StringAssert.Contains("You stopped the install.", Installer.Log(Program.Claude));
    }

    [Test]
    public void Check_EndsARunThatTakesTooLong()
    {
        Installer.Limit = TimeSpan.FromSeconds(1);
        int child = StartRunWithChild();

        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude, 20));
        Assert.IsTrue(EndsWithin(child, 10), "the program the run started was ended too");
        StringAssert.Contains("took longer than 15 minutes, so Agen-Link stopped it", Installer.Log(Program.Claude));
    }

    private static int Count(string text, string part) => text.Split(new[] { part }, StringSplitOptions.None).Length - 1;

    private string PidFile(Program p) => File.ReadAllText(Path.Combine(RunFolder(p), "pid.txt"));

    [Test]
    public void Stop_ARunThatIsStillGoingIsNotCalledEnded()
    {
        StartRunWithChild();
        string run = PidFile(Program.Claude);
        Installer.KillTree = id => null;   // the stop doesn't get through, as when Windows refuses it

        Installer.Stop(Program.Claude);
        Installer.Stop(Program.Claude);

        Assert.IsFalse(File.Exists(Path.Combine(RunFolder(Program.Claude), "exit.txt")), "no end is written while the run still runs");
        Assert.AreEqual(Installer.State.Running, Installer.Check(Program.Claude));
        Assert.IsTrue(Installer.Stopping(Program.Claude));
        Assert.AreEqual(1, Count(Installer.Log(Program.Claude), "You stopped the install."), "the reason is written once");

        Installer.Start(Program.Claude, new Recipe { Name = "Claude", Script = "Write-Output 'a second run'" });
        Assert.AreEqual(run, PidFile(Program.Claude), "no second run starts beside one that is still going");
    }

    [Test]
    public void Stop_TriesAgainUntilTheRunIsGone()
    {
        int child = StartRunWithChild();
        Installer.KillTree = id => null;
        Installer.Stop(Program.Claude);
        Assert.AreEqual(Installer.State.Running, Installer.Check(Program.Claude));

        Installer.KillTree = _savedKill;
        Installer.RetryEvery = TimeSpan.Zero;

        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude, 10), "a later look tries again");
        Assert.IsTrue(EndsWithin(child, 10), "the program the run started was ended too");
        Assert.IsFalse(Installer.Stopping(Program.Claude));
        Assert.AreEqual(1, Count(Installer.Log(Program.Claude), "You stopped the install."));
        StringAssert.DoesNotContain("didn't say why", Installer.Log(Program.Claude));
    }

    [Test]
    public void Stop_SaysSoWhenTheRunCanNotBeStopped()
    {
        StartRunWithChild();
        Assert.IsNull(Installer.StopProblem(Program.Claude), "nothing to say about a run nobody stopped");
        Installer.KillTree = id => null;
        Installer.StopPatience = TimeSpan.FromMinutes(5);

        Installer.Stop(Program.Claude);
        Assert.IsNull(Installer.StopProblem(Program.Claude), "ending a run may take a moment");

        Installer.StopPatience = TimeSpan.Zero;
        StringAssert.Contains("couldn't stop this install", Installer.StopProblem(Program.Claude));
    }

    [Test]
    public void Watch_EndsARunThatTakesTooLongWithNoListOpen()
    {
        Installer.Limit = TimeSpan.FromSeconds(1);
        int child = StartRunWithChild();
        string exit = Path.Combine(RunFolder(Program.Claude), "exit.txt");

        InstallWatch.Start(TimeSpan.FromMilliseconds(200));
        Assert.IsTrue(InstallWatch.Running);

        // Only the files are read here: asking Installer for the state would itself end the run.
        var clock = Stopwatch.StartNew();
        while (!File.Exists(exit) && clock.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(100);
        Assert.IsTrue(File.Exists(exit), "the watch ended the run by itself");
        Assert.IsTrue(EndsWithin(child, 10), "the program the run started was ended too");
        StringAssert.Contains("took longer than 15 minutes, so Agen-Link stopped it", File.ReadAllText(Path.Combine(RunFolder(Program.Claude), "log.txt")));

        InstallWatch.Stop();
        Assert.IsFalse(InstallWatch.Running);
    }

    [Test]
    public void Stop_LeavesAProcessWithAnotherStartTimeAlone()
    {
        _sleeper = System.Diagnostics.Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command Start-Sleep -Seconds 60",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        string folder = RunFolder(Program.Codex);
        Directory.CreateDirectory(folder);
        // Windows gave our old run's id to this process: same id, other start time.
        File.WriteAllText(Path.Combine(folder, "pid.txt"), _sleeper.Id + " " + (_sleeper.StartTime.ToUniversalTime().Ticks - TimeSpan.TicksPerHour));

        Installer.Stop(Program.Codex);
        Installer.Limit = TimeSpan.Zero;
        Installer.Check(Program.Codex);
        Thread.Sleep(1000);

        Assert.IsFalse(_sleeper.HasExited, "a process that isn't our run is never ended");
    }

    [Test]
    public void Log_SaysWhenARunEndedWithoutAnExitCode()
    {
        _sleeper = System.Diagnostics.Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = "-NoProfile -Command exit 0",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        long started = _sleeper.StartTime.ToUniversalTime().Ticks;
        _sleeper.WaitForExit(10000);
        string folder = RunFolder(Program.Node);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "log.txt"), "Downloading\n");
        File.WriteAllText(Path.Combine(folder, "pid.txt"), _sleeper.Id + " " + started);

        Assert.AreEqual(Installer.State.Failed, Installer.Check(Program.Node));
        StringAssert.Contains("The install stopped before it finished, and didn't say why.", Installer.Log(Program.Node));
    }

    /// <summary>A stand-in program in a plain folder that prints <paramref name="text"/> and ends with code 1.</summary>
    private string FailingProgram(string text)
    {
        _plain = _plain ?? Path.Combine(Path.GetTempPath(), "agenlink-plain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_plain);
        string exe = Path.Combine(_plain, "claude-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".cmd");
        File.WriteAllText(exe, "@echo " + text + "\r\n@exit /b 1\r\n");
        return exe;
    }

    [Test]
    public void Update_SaysCloseItOnlyWhenAFileIsInUse()
    {
        Installer.Start(Program.Claude, Recipes.Update(Program.Claude, FailingProgram("EBUSY: resource busy or locked, unlink claude.exe")));
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude));
        StringAssert.Contains("close it and try again", Installer.Log(Program.Claude));

        Installer.Start(Program.Claude, Recipes.Update(Program.Claude, FailingProgram("Could not reach the update server")));
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Claude));
        StringAssert.Contains("Could not reach the update server", Installer.Log(Program.Claude));
        StringAssert.DoesNotContain("close it and try again", Installer.Log(Program.Claude));
    }

    [Test]
    public void AddToPath_SeesAnUnexpandedUserProfileEntry()
    {
        string bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        string current = @"C:\Tools;%USERPROFILE%\.local\bin;D:\Other";
        Assert.AreEqual(current, Installer.AddToPath(current, bin));
    }

    [Test]
    public void PathScript_SeesAnUnexpandedUserProfileEntryInAThrowawayKey()
    {
        string bin = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
        string value = @"C:\Tools;%USERPROFILE%\.local\bin;D:\Other";
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(_testKey))
            key.SetValue("Path", value, RegistryValueKind.ExpandString);

        Installer.Start(Program.Claude, new Recipe { Name = "Claude", Script = Recipes.AddToUserPath(bin) });
        Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.Claude), Installer.Log(Program.Claude));
        StringAssert.Contains("already on your PATH", Installer.Log(Program.Claude));
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(_testKey))
        {
            Assert.AreEqual(RegistryValueKind.ExpandString, key.GetValueKind("Path"));
            Assert.AreEqual(value, key.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        }
    }

    // ----- Node -----

    [Test]
    public void Node_DoesNotDownloadWhenThatVersionIsThere()
    {
        string target = Path.Combine(_root, "node", Recipes.NodeVersion);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "node.exe"), "already here");
        string missing = FileUrl(Path.Combine(_root, "no-such-download.zip"));

        Installer.Start(Program.Node, new Recipe { Script = Recipes.NodeScript(missing, new string('0', 64), "x64") });

        Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.Node), Installer.Log(Program.Node));
        StringAssert.Contains("already installed", Installer.Log(Program.Node));
        StringAssert.DoesNotContain("Downloading", Installer.Log(Program.Node));
    }

    private static string Sha256(string file)
    {
        using (var sha = SHA256.Create())
        using (FileStream s = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
    }

    /// <summary>A tiny zip laid out like Node's: node-v26.15.0-win-x64\node.exe.</summary>
    private string FakeNodeZip()
    {
        string zip = Path.Combine(_root, "fake-node.zip");
        using (FileStream file = File.Create(zip))
        using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("node-v26.15.0-win-x64/node.exe").Open()))
            writer.Write("fake node");
        return zip;
    }

    [Test]
    public void Node_UnpacksIntoItsVersionFolder()
    {
        string zip = FakeNodeZip();
        Installer.Start(Program.Node, new Recipe { Script = Recipes.NodeScript(FileUrl(zip), Sha256(zip), "x64") });
        Assert.AreEqual(Installer.State.Done, WaitForEnd(Program.Node), Installer.Log(Program.Node));
        Assert.IsTrue(File.Exists(Path.Combine(_root, "node", "26.15.0", "node.exe")));
        Assert.AreEqual(1, Directory.GetFileSystemEntries(Path.Combine(_root, "node")).Length, "no unpack folder left behind");
        Assert.IsFalse(File.Exists(Path.Combine(RunFolder(Program.Node), "node.zip")));
    }

    [Test]
    public void Node_AWrongChecksumDeletesTheFileAndFails()
    {
        string zip = FakeNodeZip();
        Installer.Start(Program.Node, new Recipe { Script = Recipes.NodeScript(FileUrl(zip), new string('0', 64), "x64") });
        Assert.AreEqual(Installer.State.Failed, WaitForEnd(Program.Node));
        StringAssert.Contains("checksum", Installer.Log(Program.Node));
        Assert.IsFalse(File.Exists(Path.Combine(RunFolder(Program.Node), "node.zip")));
        Assert.IsFalse(Directory.Exists(Path.Combine(_root, "node", "26.15.0")));
    }

    // ----- recipes -----

    [Test]
    public void Install_UsesTheOfficialSources()
    {
        StringAssert.Contains("https://claude.ai/install.ps1", Recipes.Install(Program.Claude).Script);
        StringAssert.Contains(@".local\bin", Recipes.Install(Program.Claude).Script);
        StringAssert.Contains("CODEX_NON_INTERACTIVE", Recipes.Install(Program.Codex).Script);
        StringAssert.Contains("https://chatgpt.com/codex/install.ps1", Recipes.Install(Program.Codex).Script);
        StringAssert.Contains("https://antigravity.google/cli/install.ps1", Recipes.Install(Program.Antigravity).Script);
        StringAssert.Contains("'--scope', 'user'", Recipes.Install(Program.GitHub).Script);
        StringAssert.Contains("https://cli.github.com", Recipes.Install(Program.GitHub).Script);
        string node = Recipes.Install(Program.Node).Script;
        StringAssert.Contains("https://nodejs.org/dist/v26.15.0/node-v26.15.0-win-", node);
        Assert.IsTrue(node.Contains("879421a4c4fc4c77a55c8e12ac1e1dadb3c4d4a52292d89d86a853468ba97f53")
                      || node.Contains("bc314197252db356d936f0e3d9c5e6f7fe3440769d1e34360994dae99cbdf32b"));
        foreach (Program p in Enum.GetValues(typeof(Program)))
        {
            Recipe r = Recipes.Install(p);
            Assert.IsFalse(string.IsNullOrEmpty(r.Name) || string.IsNullOrEmpty(r.Publisher) || string.IsNullOrEmpty(r.Size)
                           || string.IsNullOrEmpty(r.Page), p.ToString());
        }
    }

    [Test]
    public void Update_PicksNpmForAnNpmCodex()
    {
        string exe = @"C:\Users\me\AppData\Roaming\npm\node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe";
        Recipe r = Recipes.Update(Program.Codex, exe);
        StringAssert.Contains("install', '-g', '@openai/codex@latest'", r.Script);
        StringAssert.DoesNotContain("chatgpt.com/codex/install.ps1", r.Script);
        Assert.AreEqual("npm install -g @openai/codex@latest", Recipes.ManualCommand(Program.Codex, exe));
    }

    [Test]
    public void Update_PicksOfficialScriptForStandaloneCodex()
    {
        string exe = @"C:\Users\me\AppData\Local\Programs\OpenAI\Codex\bin\codex.exe";
        Recipe r = Recipes.Update(Program.Codex, exe);
        StringAssert.Contains("https://chatgpt.com/codex/install.ps1", r.Script);
        StringAssert.Contains("CODEX_NON_INTERACTIVE", r.Script);
        StringAssert.DoesNotContain("npm", r.Script);
    }

    [Test]
    public void Update_ShowsACommandForWinget()
    {
        string exe = @"C:\Users\me\AppData\Local\Microsoft\WinGet\Links\codex.exe";
        Assert.IsNull(Recipes.Update(Program.Codex, exe).Script);
        Assert.AreEqual("winget upgrade --id OpenAI.Codex -e", Recipes.ManualCommand(Program.Codex, exe));
        Assert.IsNull(Recipes.Update(Program.Claude, @"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\Anthropic.ClaudeCode_x\claude.exe").Script);
    }

    [Test]
    public void Update_RunsTheProgramsOwnUpdateForClaudeAndGemini()
    {
        StringAssert.Contains(@"'C:\Users\me\.local\bin\claude.exe' @('update')",
            Recipes.Update(Program.Claude, @"C:\Users\me\.local\bin\claude.exe").Script);
        StringAssert.Contains(@"'C:\Users\o''brien\agy\bin\agy.exe' @('update')",
            Recipes.Update(Program.Antigravity, @"C:\Users\o'brien\agy\bin\agy.exe").Script);
        Assert.AreEqual("claude update", Recipes.ManualCommand(Program.Claude, @"C:\Users\me\.local\bin\claude.exe"));
    }
}
