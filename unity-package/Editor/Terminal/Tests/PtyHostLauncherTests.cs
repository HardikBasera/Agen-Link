using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using AgenLink;
using AgenLink.Setup;
using AgenLink.Terminal;

/// <summary>Starting the terminal helper must never hang Unity, and must say why it failed.</summary>
public class PtyHostLauncherTests
{
    private Func<string> _savedSource, _savedRoot, _savedNodeRoot;
    private Func<List<string>> _savedFindNodes;
    private Func<int> _savedBuild;
    private int _savedLimit, _savedWait;
    private string _savedCli, _savedCodexPath;
    private string _temp;

    [SetUp]
    public void SetUp()
    {
        _savedSource = HelperStore.Source;
        _savedRoot = HelperStore.Root;
        _savedNodeRoot = HelperStore.NodeRoot;
        _savedFindNodes = HelperStore.FindNodes;
        _savedWait = HelperStore.NodeWaitMs;
        _savedBuild = PtyHostLauncher.WindowsBuild;
        _savedLimit = PtyHostLauncher.StartLimitMs;
        _savedCli = BridgeSettings.TerminalCli;
        _savedCodexPath = BridgeSettings.CodexPath;

        _temp = Path.Combine(Path.GetTempPath(), "agenlink-terminal-" + Guid.NewGuid().ToString("N"));
        HelperStore.Root = () => Path.Combine(_temp, "helpers");
        HelperStore.NodeRoot = () => Path.Combine(_temp, "node");
        HelperStore.Forget();

        // Codex builds its arguments without running anything, so a stand-in file is enough.
        string codex = Path.Combine(_temp, "codex.exe");
        Directory.CreateDirectory(_temp);
        File.WriteAllText(codex, "");
        BridgeSettings.TerminalCli = "codex";
        BridgeSettings.CodexPath = codex;
    }

    [TearDown]
    public void TearDown()
    {
        HelperStore.Source = _savedSource;
        HelperStore.Root = _savedRoot;
        HelperStore.NodeRoot = _savedNodeRoot;
        HelperStore.FindNodes = _savedFindNodes;
        HelperStore.NodeWaitMs = _savedWait;
        HelperStore.Forget();
        PtyHostLauncher.WindowsBuild = _savedBuild;
        PtyHostLauncher.StartLimitMs = _savedLimit;
        BridgeSettings.TerminalCli = _savedCli;
        BridgeSettings.CodexPath = _savedCodexPath;
        LaunchDiagnostics.McpFailure = null;
        try { Directory.Delete(_temp, true); } catch { /* a locked temp folder is harmless */ }
    }

    /// <summary>Helpers whose terminal host is <paramref name="script"/>, run by this PC's Node (never changed).</summary>
    private void FakeHelpers(string script)
    {
        string node = ProgramFinder.Find("node.exe", @"C:\Program Files\nodejs");
        if (node == null) Assert.Ignore("Node.js is needed to run a stand-in helper.");
        HelperStore.FindNodes = () => new List<string> { node };
        HelperStore.NodeWaitMs = 10000;

        string source = Path.Combine(_temp, "Helpers~");
        foreach (string file in new[] { "mcp-server/index.cjs", "pty-host/chat.js" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, file)));
            File.WriteAllText(Path.Combine(source, file), "");
        }
        File.WriteAllText(Path.Combine(source, "pty-host", "index.js"), script);
        HelperStore.Source = () => source;
    }

    [Test]
    public void TerminalStart_GivesUpOnASilentHelper()
    {
        FakeHelpers("setInterval(() => {}, 1000);");
        PtyHostLauncher.StartLimitMs = 1000;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.IsFalse(PtyHostLauncher.Start(80, 24, out string error));

        Assert.Less(watch.ElapsedMilliseconds, 4000);
        StringAssert.StartsWith("The terminal helper didn't start.", error);
        Assert.AreEqual(0, BridgeSettings.TerminalHostPid);
    }

    [Test]
    public void TerminalStart_ShowsTheHelpersOwnError()
    {
        FakeHelpers("console.error('first line'); console.error('Cannot find module conpty.node'); process.exit(1);");

        Assert.IsFalse(PtyHostLauncher.Start(80, 24, out string error));

        StringAssert.Contains("Cannot find module conpty.node", error);
    }

    [Test]
    public void TerminalStart_RefusesWindowsOlderThan1903()
    {
        PtyHostLauncher.WindowsBuild = () => 17763;

        Assert.IsFalse(PtyHostLauncher.Start(80, 24, out string error));

        Assert.AreEqual("The terminal needs Windows 10 version 1903 or newer.", error);
    }
}
