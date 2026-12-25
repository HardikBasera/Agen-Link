using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.TestTools;
using AgenLink;
using AgenLink.Chat;
using AgenLink.Cli;
using AgenLink.Handover;
using AgenLink.Setup;
using AgenLink.Terminal;

/// <summary>Starting the terminal helper must never hang Unity, and must say why it failed.</summary>
public class PtyHostLauncherTests
{
    private Func<string> _savedSource, _savedRoot, _savedNodeRoot;
    private Func<List<string>> _savedFindNodes;
    private Func<string, string> _savedReadVersion;
    private Func<int> _savedBuild;
    private int _savedLimit, _savedWait, _savedTermPid, _savedTermPort, _savedChatPid, _savedChatPort;
    private string _savedCli, _savedCodexPath, _savedTermToken, _savedTermHelpers, _savedChatToken, _savedChatHelpers;
    private string _temp;
    /// <summary>The conversations on screen, which a start replaces.</summary>
    private static readonly string[] OnScreen = { "AgenLink.Handover.chat", "AgenLink.Handover.terminal", TerminalHandover.StartKey };
    private string[] _savedOnScreen;
    private Func<string> _savedRecords, _savedHome;

    [SetUp]
    public void SetUp()
    {
        _savedOnScreen = Array.ConvertAll(OnScreen, key => SessionState.GetString(key, ""));
        _savedRecords = HandoverHost.Root;
        _savedHome = HandoverHost.Home;
        HandoverHost.Root = () => null;   // these starts are not the user's work, so nothing is written down
        HandoverHost.Home = () => _temp;
        HandoverHost.Forget();

        _savedSource = HelperStore.Source;
        _savedRoot = HelperStore.Root;
        _savedNodeRoot = HelperStore.NodeRoot;
        _savedFindNodes = HelperStore.FindNodes;
        _savedReadVersion = HelperStore.ReadVersion;
        _savedWait = HelperStore.NodeWaitMs;
        _savedBuild = PtyHostLauncher.WindowsBuild;
        _savedLimit = PtyHostLauncher.StartLimitMs;
        _savedCli = BridgeSettings.TerminalCli;
        _savedCodexPath = BridgeSettings.CodexPath;
        _savedTermPid = BridgeSettings.TerminalHostPid;
        _savedTermPort = BridgeSettings.TerminalHostPort;
        _savedTermToken = BridgeSettings.TerminalHostToken;
        _savedTermHelpers = BridgeSettings.TerminalHostHelpers;
        _savedChatPid = BridgeSettings.ChatHostPid;
        _savedChatPort = BridgeSettings.ChatHostPort;
        _savedChatToken = BridgeSettings.ChatHostToken;
        _savedChatHelpers = BridgeSettings.ChatHostHelpers;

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
        // A stand-in helper that a test started is stopped, then the earlier values come back.
        if (BridgeSettings.TerminalHostPid != _savedTermPid) PtyHostLauncher.Stop();
        if (BridgeSettings.ChatHostPid != _savedChatPid) ChatHostLauncher.Stop();
        BridgeSettings.TerminalHostPid = _savedTermPid;
        BridgeSettings.TerminalHostPort = _savedTermPort;
        BridgeSettings.TerminalHostToken = _savedTermToken;
        BridgeSettings.TerminalHostHelpers = _savedTermHelpers;
        BridgeSettings.ChatHostPid = _savedChatPid;
        BridgeSettings.ChatHostPort = _savedChatPort;
        BridgeSettings.ChatHostToken = _savedChatToken;
        BridgeSettings.ChatHostHelpers = _savedChatHelpers;

        HelperStore.Source = _savedSource;
        HelperStore.Root = _savedRoot;
        HelperStore.NodeRoot = _savedNodeRoot;
        HelperStore.FindNodes = _savedFindNodes;
        HelperStore.ReadVersion = _savedReadVersion;
        HelperStore.NodeWaitMs = _savedWait;
        HelperStore.Forget();
        PtyHostLauncher.WindowsBuild = _savedBuild;
        PtyHostLauncher.StartLimitMs = _savedLimit;
        HandoverHost.Root = _savedRecords;
        HandoverHost.Home = _savedHome;
        for (int i = 0; i < OnScreen.Length; i++) SessionState.SetString(OnScreen[i], _savedOnScreen[i]);
        HandoverHost.Forget();
        BridgeSettings.TerminalCli = _savedCli;
        BridgeSettings.CodexPath = _savedCodexPath;
        LaunchDiagnostics.McpFailure = null;
        try { Directory.Delete(_temp, true); } catch { /* a locked temp folder is harmless */ }
    }

    /// <summary>
    /// Helpers whose terminal host is <paramref name="script"/> and whose chat host is <paramref name="chatScript"/>,
    /// run by this PC's Node (never changed).
    /// </summary>
    private void FakeHelpers(string script, string chatScript = "")
    {
        string node = ProgramFinder.Find("node.exe", @"C:\Program Files\nodejs");
        if (node == null) Assert.Ignore("Node.js is needed to run a stand-in helper.");
        HelperStore.FindNodes = () => new List<string> { node };
        HelperStore.NodeWaitMs = 10000;

        string source = Path.Combine(_temp, "Helpers~");
        Directory.CreateDirectory(Path.Combine(source, "mcp-server"));
        Directory.CreateDirectory(Path.Combine(source, "pty-host"));
        File.WriteAllText(Path.Combine(source, "mcp-server", "index.cjs"), "");
        File.WriteAllText(Path.Combine(source, "pty-host", "chat.js"), chatScript);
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

    /// <summary>The helper gets the file whose time it keeps current, the AI only the names of the others.</summary>
    [Test]
    public void TerminalStart_AfterWorkWithAnotherAi()
    {
        string given = Path.Combine(_temp, "given.json").Replace('\\', '/');
        FakeHelpers("require('fs').writeFileSync('" + given + "', JSON.stringify([process.env.AGEN_LINK_LIVE, process.env.UBPTY_ARGS])); " +
                    "console.log('UBPTY_PORT=4325'); setInterval(() => {}, 1000);");
        HandoverHost.Root = () => Path.Combine(_temp, "handover");
        Work chat = HandoverHost.Begin("claude", Work.Chat);
        chat.Turns.Add(new WorkTurn { At = HandoverHost.NextTime(), Asked = "make the purple door open" });
        HandoverHost.Save(chat);

        Assert.IsTrue(PtyHostLauncher.Start(80, 24, out string error), error);
        JArray got = JArray.Parse(File.ReadAllText(given));
        Assert.AreEqual(HandoverHost.LiveFile(HandoverHost.Current(Work.Terminal)), (string)got[0]);
        Assert.IsTrue(File.Exists((string)got[0]), "it is there from the first moment");
        StringAssert.Contains("developer_instructions=\\\"The user worked on this project with Claude and has now switched to you.", (string)got[1]);
        StringAssert.DoesNotContain("purple", (string)got[1]);
        PtyHostLauncher.Stop();

        Assert.IsTrue(PtyHostLauncher.Start(80, 24, out error, withoutHandover: true), error);
        StringAssert.DoesNotContain("switched to you", (string)JArray.Parse(File.ReadAllText(given))[1]);
    }

    [Test]
    public void TerminalStart_WhereNothingIsKept_NamesNoFile()
    {
        string given = Path.Combine(_temp, "given.json").Replace('\\', '/');
        FakeHelpers("require('fs').writeFileSync('" + given + "', JSON.stringify([process.env.AGEN_LINK_LIVE || ''])); console.log('UBPTY_PORT=4326'); setInterval(() => {}, 1000);");
        Assert.IsTrue(PtyHostLauncher.Start(80, 24, out string error), error);
        Assert.AreEqual("[\"\"]", File.ReadAllText(given));
    }

    /// <summary>
    /// Right after Unity starts, nothing has asked Node for its version yet, and the chat starts itself at once. A slow
    /// answer (a busy disk, a virus scan) must not leave the chat offline with "still checking".
    /// </summary>
    [UnityTest]
    public IEnumerator ChatStart_WaitsForASlowNodeCheck()
    {
        FakeHelpers("", "console.log('UBCHAT_PORT=4321'); setInterval(() => {}, 1000);");
        SlowNodeCheck();

        string error = "not called";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ChatHostLauncher.StartWhenReady(CliRegistry.Find("codex"), null, e => error = e);
        Assert.Less(watch.ElapsedMilliseconds, 1000, "the window must not wait for Node");

        yield return Finished(() => error != "not called");

        Assert.IsNull(error);
        Assert.AreEqual(4321, BridgeSettings.ChatHostPort);
    }

    [UnityTest]
    public IEnumerator TerminalStart_WaitsForASlowNodeCheck()
    {
        FakeHelpers("console.log('UBPTY_PORT=4322'); setInterval(() => {}, 1000);");
        SlowNodeCheck();

        string error = "not called";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        PtyHostLauncher.StartWhenReady(80, 24, e => error = e);
        Assert.Less(watch.ElapsedMilliseconds, 1000, "the window must not wait for Node");

        yield return Finished(() => error != "not called");

        Assert.IsNull(error);
        Assert.AreEqual(4322, BridgeSettings.TerminalHostPort);
    }

    /// <summary>Node's version takes longer to read than the main thread may wait for it.</summary>
    private static void SlowNodeCheck()
    {
        HelperStore.NodeWaitMs = 100;
        HelperStore.ReadVersion = exe => { System.Threading.Thread.Sleep(1500); return "v22.0.0"; };
    }

    private static IEnumerator Finished(Func<bool> done)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && watch.ElapsedMilliseconds < 15000) yield return null;
        Assert.IsTrue(done(), "it never finished");
    }

    /// <summary>
    /// After a recompile nobody reads the helper's output any more. A helper that then writes a lot of errors must keep
    /// working, and the terminal with it.
    /// </summary>
    [UnityTest]
    public IEnumerator TerminalHelper_KeepsWorkingWhenNobodyReadsItsErrors()
    {
        string alive = Path.Combine(_temp, "alive.txt").Replace('\\', '/');
        FakeHelpers("console.log('UBPTY_PORT=4323'); setTimeout(() => { process.stderr.write('x'.repeat(1024 * 1024)); " +
                    "require('fs').writeFileSync('" + alive + "', 'yes'); }, 500); setInterval(() => {}, 1000);");

        // A recompile closes the reading end, as this does.
        Func<StreamReader, System.Threading.Tasks.Task<string>> saved = PtyHostLauncher.ReadErrors;
        PtyHostLauncher.ReadErrors = errors => { errors.Close(); return System.Threading.Tasks.Task.FromResult(""); };
        try
        {
            Assert.IsTrue(PtyHostLauncher.Start(80, 24, out string error), error);
        }
        finally { PtyHostLauncher.ReadErrors = saved; }

        yield return Finished(() => File.Exists(alive));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < 1000) yield return null;   // a write that failed ends a helper a moment later
        Assert.IsTrue(PtyHostLauncher.HostAlive(), "the helper still runs");
    }

    [Test]
    public void ChatStart_HandsTheItemsOverInAFreshFolder()
    {
        string copy = Path.Combine(_temp, "copy.json").Replace('\\', '/'), where = Path.Combine(_temp, "where.txt").Replace('\\', '/');
        FakeHelpers("", "const fs = require('fs'), f = JSON.parse(process.env.UBCHAT_CONFIG).restore; fs.copyFileSync(f, '" + copy + "'); " +
                        "fs.writeFileSync('" + where + "', f); console.log('UBCHAT_PORT=4324'); setInterval(() => {}, 1000);");
        string root = Path.Combine(_temp, "chat");
        Func<string> saved = ChatHostLauncher.RestoreRoot;
        ChatHostLauncher.RestoreRoot = () => root;
        string left = Path.Combine(root, "left");   // by a helper that could not delete it
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(left).FullName, "items.json"), "[]");
        Directory.SetCreationTimeUtc(left, DateTime.UtcNow.AddMinutes(-2));
        try
        {
            var items = JArray.Parse("[{\"id\":\"i1\",\"kind\":\"user\",\"text\":\"hi\"},{\"id\":\"i2\",\"kind\":\"changes\",\"turn\":\"i1\"}]");

            Assert.IsTrue(ChatHostLauncher.Start(CliRegistry.Find("codex"), out string error, "old-chat", items), error);

            Assert.IsTrue(JToken.DeepEquals(items, JArray.Parse(File.ReadAllText(copy))));
            Assert.AreEqual(root, Path.GetDirectoryName(Path.GetDirectoryName(File.ReadAllText(where))));
            Assert.IsFalse(Directory.Exists(left));
        }
        finally { ChatHostLauncher.RestoreRoot = saved; }
    }

    [Test]
    public void ChatStart_DeletesTheItemsFileWhenTheHelperNeverStarts()
    {
        FakeHelpers("", "process.exit(1);");
        string root = Path.Combine(_temp, "chat");
        Func<string> saved = ChatHostLauncher.RestoreRoot;
        ChatHostLauncher.RestoreRoot = () => root;
        try
        {
            Assert.IsFalse(ChatHostLauncher.Start(CliRegistry.Find("codex"), out _, "old-chat", new JArray(JObject.Parse("{\"id\":\"i1\"}"))));

            Assert.IsTrue(Directory.Exists(root), "the file was written");
            CollectionAssert.IsEmpty(Directory.GetFileSystemEntries(root));
        }
        finally { ChatHostLauncher.RestoreRoot = saved; }
    }
}
