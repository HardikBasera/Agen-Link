using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using AgenLink;
using AgenLink.Cli;
using AgenLink.Setup;

/// <summary>
/// Every test builds its own folders and PATH values, so nothing installed on this PC can change a result.
/// </summary>
public class ProgramFinderTests
{
    private Func<string, EnvironmentVariableTarget, string> _savedReadPath;
    private Func<Environment.SpecialFolder, string> _savedSpecialFolder;
    private string _savedClaudePath, _savedCodexPath;
    private string _root;
    private Dictionary<EnvironmentVariableTarget, string> _path;

    [SetUp]
    public void SetUp()
    {
        _savedReadPath = ProgramFinder.ReadPath;
        _savedSpecialFolder = CliProvider.SpecialFolder;
        _savedClaudePath = BridgeSettings.ClaudePath;
        _savedCodexPath = BridgeSettings.CodexPath;

        _root = Path.Combine(Path.GetTempPath(), "agenlink-finder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        // An empty PATH everywhere unless a test sets one.
        _path = new Dictionary<EnvironmentVariableTarget, string>
        {
            [EnvironmentVariableTarget.Process] = "",
            [EnvironmentVariableTarget.User] = "",
            [EnvironmentVariableTarget.Machine] = "",
        };
        ProgramFinder.ReadPath = (name, target) => name == "PATH" ? _path[target] : null;
    }

    [TearDown]
    public void TearDown()
    {
        ProgramFinder.ReadPath = _savedReadPath;
        CliProvider.SpecialFolder = _savedSpecialFolder;
        BridgeSettings.ClaudePath = _savedClaudePath;
        BridgeSettings.CodexPath = _savedCodexPath;
        Environment.SetEnvironmentVariable("AGENLINK_TEST_HOME", null);
        Environment.SetEnvironmentVariable("AGENLINK_TEST_DIRS", null);
        try { Directory.Delete(_root, true); } catch { /* a locked temp folder is harmless */ }
    }

    /// <summary>Create &lt;root&gt;\&lt;relative folder&gt;\&lt;exe&gt; and return the folder.</summary>
    private string FakeProgram(string relativeFolder, string exe)
    {
        string folder = Path.Combine(_root, relativeFolder);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, exe), "fake");
        return folder;
    }

    private string EmptyFolder(string relativeFolder)
    {
        string folder = Path.Combine(_root, relativeFolder);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Point the per-user Windows folders at fake ones under the test root.</summary>
    private void FakeUserFolders()
    {
        var map = new Dictionary<Environment.SpecialFolder, string>
        {
            [Environment.SpecialFolder.UserProfile] = EmptyFolder("home"),
            [Environment.SpecialFolder.ApplicationData] = EmptyFolder(@"home\AppData\Roaming"),
            [Environment.SpecialFolder.LocalApplicationData] = EmptyFolder(@"home\AppData\Local"),
            [Environment.SpecialFolder.ProgramFiles] = EmptyFolder("Program Files"),
        };
        CliProvider.SpecialFolder = folder => map[folder];
    }

    [Test]
    public void Find_PrefersGivenFoldersOverPath()
    {
        string given = FakeProgram("given", "tool.exe");
        string onPath = FakeProgram("onpath", "tool.exe");
        _path[EnvironmentVariableTarget.Process] = onPath;

        Assert.AreEqual(Path.Combine(given, "tool.exe"), ProgramFinder.Find("tool.exe", given));
    }

    // Unity keeps the PATH it started with. A program installed afterwards is only on the User PATH.
    [Test]
    public void Find_UsesUserPathWhenProcessPathIsStale()
    {
        _path[EnvironmentVariableTarget.Process] = EmptyFolder("stale");
        string fresh = FakeProgram("fresh", "tool.exe");
        _path[EnvironmentVariableTarget.User] = fresh;

        Assert.AreEqual(Path.Combine(fresh, "tool.exe"), ProgramFinder.Find("tool.exe"));
    }

    [Test]
    public void Find_UsesMachinePathLast()
    {
        string machine = FakeProgram("machine", "tool.exe");
        _path[EnvironmentVariableTarget.Machine] = machine;

        Assert.AreEqual(Path.Combine(machine, "tool.exe"), ProgramFinder.Find("tool.exe"));
        Assert.IsNull(ProgramFinder.Find("missing.exe"));
    }

    [Test]
    public void Find_UserPathWinsOverMachinePath()
    {
        string machine = FakeProgram("machine", "tool.exe");
        string user = FakeProgram("user", "tool.exe");
        _path[EnvironmentVariableTarget.Machine] = machine;
        _path[EnvironmentVariableTarget.User] = user;

        Assert.AreEqual(Path.Combine(user, "tool.exe"), ProgramFinder.Find("tool.exe"));
    }

    [Test]
    public void Find_TreatsAnUnreadablePathAsEmpty()
    {
        string machine = FakeProgram("machine", "tool.exe");
        ProgramFinder.ReadPath = (name, target) =>
        {
            if (target == EnvironmentVariableTarget.User) throw new System.Security.SecurityException("no access");
            return target == EnvironmentVariableTarget.Machine ? machine : "";
        };

        Assert.AreEqual(Path.Combine(machine, "tool.exe"), ProgramFinder.Find("tool.exe"));
        Assert.AreEqual(machine, ProgramFinder.FreshPath());
    }

    [Test]
    public void FindAll_ListsEveryCopyOnceInSearchOrder()
    {
        string given = FakeProgram("given", "tool.exe");
        string user = FakeProgram("user", "tool.exe");
        _path[EnvironmentVariableTarget.Process] = given + ";" + user;
        _path[EnvironmentVariableTarget.User] = user + "\\";

        CollectionAssert.AreEqual(
            new[] { Path.Combine(given, "tool.exe"), Path.Combine(user, "tool.exe") },
            ProgramFinder.FindAll("tool.exe", given));
    }

    [Test]
    public void Find_SkipsMalformedEntries()
    {
        string good = FakeProgram("good", "tool.exe");
        _path[EnvironmentVariableTarget.Process] = "C:\\bad|dir;;   ;" + good;

        Assert.AreEqual(Path.Combine(good, "tool.exe"), ProgramFinder.Find("tool.exe", "C:\\bad|dir", null, ""));
    }

    [Test]
    public void Find_HandlesSpacesAndNonEnglishFolders()
    {
        string odd = FakeProgram(@"O'Brien ö हिन्दी\my tools", "tool.exe");
        string expected = Path.Combine(odd, "tool.exe");

        Assert.AreEqual(expected, ProgramFinder.Find("tool.exe", odd));

        _path[EnvironmentVariableTarget.User] = odd;
        Assert.AreEqual(expected, ProgramFinder.Find("tool.exe"));
    }

    [Test]
    public void FreshPath_AddsNewEntriesOnceKeepingOrder()
    {
        _path[EnvironmentVariableTarget.Process] = @"C:\A;C:\B";
        _path[EnvironmentVariableTarget.User] = @"c:\b\;C:\C;;C:\C";
        _path[EnvironmentVariableTarget.Machine] = @"C:\c\;C:\D;C:\A\";

        Assert.AreEqual(@"C:\A;C:\B;C:\C;C:\D", ProgramFinder.FreshPath());
    }

    // A User PATH stored in the registry often says %USERPROFILE%\...; File.Exists cannot follow that.
    [Test]
    public void ReadPath_ReturnsExpandedValues()
    {
        ProgramFinder.ReadPath = _savedReadPath;
        Environment.SetEnvironmentVariable("AGENLINK_TEST_HOME", @"C:\Users\Test User");
        Environment.SetEnvironmentVariable("AGENLINK_TEST_DIRS", @"%AGENLINK_TEST_HOME%\.local\bin;C:\Tools");

        Assert.AreEqual(@"C:\Users\Test User\.local\bin;C:\Tools",
            ProgramFinder.ReadPath("AGENLINK_TEST_DIRS", EnvironmentVariableTarget.Process));
    }

    [Test]
    public void Claude_PrefersNativeOverNpm()
    {
        FakeUserFolders();
        BridgeSettings.ClaudePath = "";
        string native = FakeProgram(@"home\.local\bin", "claude.exe");
        FakeProgram(@"home\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\bin", "claude.exe");

        Assert.AreEqual(Path.Combine(native, "claude.exe"), CliRegistry.Find("claude").ResolveExe());
    }

    [Test]
    public void Codex_FindsOfficialStandaloneFolder()
    {
        FakeUserFolders();
        BridgeSettings.CodexPath = "";
        string standalone = FakeProgram(@"home\AppData\Local\Programs\OpenAI\Codex\bin", "codex.exe");
        FakeProgram(@"home\AppData\Roaming\npm\node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin",
            "codex.exe");

        Assert.AreEqual(Path.Combine(standalone, "codex.exe"), CliRegistry.Find("codex").ResolveExe());
    }

    [Test]
    public void Codex_StillFindsTheNpmInstall()
    {
        FakeUserFolders();
        BridgeSettings.CodexPath = "";
        string npm = FakeProgram(@"home\AppData\Roaming\npm\node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin",
            "codex.exe");

        Assert.AreEqual(Path.Combine(npm, "codex.exe"), CliRegistry.Find("codex").ResolveExe());
    }

    [Test]
    public void MissingProgram_PointsToTheSetupWindow()
    {
        FakeUserFolders();
        BridgeSettings.ClaudePath = "";

        var e = Assert.Throws<Exception>(() => CliRegistry.Find("claude").ResolveExe());
        Assert.AreEqual("Claude isn't installed yet. Open Window \u25b8 Agen-Link Setup to install it.", e.Message);
    }

    [Test]
    public void Find_StopsAtTheFirstMatch()
    {
        string folder = Path.Combine(_root, "first");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "tool.exe"), "");
        File.WriteAllText(Path.Combine(_root, "tool.exe"), "");
        _path[EnvironmentVariableTarget.Process] = _root;
        var read = new List<EnvironmentVariableTarget>();
        ProgramFinder.ReadPath = (name, target) => { read.Add(target); return _path[target]; };

        Assert.AreEqual(Path.Combine(folder, "tool.exe"), ProgramFinder.Find("tool.exe", folder));
        CollectionAssert.IsEmpty(read, "no PATH is read once a folder has it");

        Assert.AreEqual(Path.Combine(_root, "tool.exe"), ProgramFinder.Find("tool.exe"));
        CollectionAssert.AreEqual(new[] { EnvironmentVariableTarget.Process }, read, "the User and Machine PATH aren't read");
    }
}
