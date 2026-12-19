using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.TestTools;
using AgenLink;
using AgenLink.Cli;
using AgenLink.Setup;
using AgenLink.Terminal;

/// <summary>
/// Every test works in its own temporary folders, with stand-ins for the helpers and for Node, so nothing on this PC
/// is read or changed.
/// </summary>
public class HelperStoreTests
{
    private Func<string> _savedSource, _savedRoot, _savedNodeRoot;
    private Func<List<string>> _savedFindNodes;
    private Func<string, string> _savedReadVersion;
    private Func<Environment.SpecialFolder, string> _savedSpecialFolder;
    private int _savedWait, _savedPort;
    private string _savedCodexPath;
    private string _temp, _source, _root;

    [SetUp]
    public void SetUp()
    {
        _savedSource = HelperStore.Source;
        _savedRoot = HelperStore.Root;
        _savedNodeRoot = HelperStore.NodeRoot;
        _savedFindNodes = HelperStore.FindNodes;
        _savedReadVersion = HelperStore.ReadVersion;
        _savedWait = HelperStore.NodeWaitMs;
        _savedSpecialFolder = CliProvider.SpecialFolder;
        _savedCodexPath = BridgeSettings.CodexPath;
        _savedPort = BridgeSettings.Port;

        _temp = Path.Combine(Path.GetTempPath(), "agenlink-helpers-" + Guid.NewGuid().ToString("N"));
        _source = Path.Combine(_temp, "package", "Helpers~");
        _root = Path.Combine(_temp, "LocalAppData", "AgenLink", "helpers");
        Write(_source, "mcp-server/index.cjs", "server");
        Write(_source, "pty-host/index.js", "terminal");
        Write(_source, "pty-host/chat.js", "chat");
        Write(_source, "pty-host/prebuilds/win32-x64/conpty.node", "native");

        HelperStore.Source = () => _source;
        HelperStore.Root = () => _root;
        HelperStore.NodeRoot = () => Path.Combine(_temp, "LocalAppData", "AgenLink", "node");
        HelperStore.FindNodes = () => new List<string>();
        HelperStore.ReadVersion = exe => File.ReadAllText(exe);   // a stand-in node.exe holds its own version
        HelperStore.BeforeMove = null;
        HelperStore.Forget();
    }

    [TearDown]
    public void TearDown()
    {
        HelperStore.Source = _savedSource;
        HelperStore.Root = _savedRoot;
        HelperStore.NodeRoot = _savedNodeRoot;
        HelperStore.FindNodes = _savedFindNodes;
        HelperStore.ReadVersion = _savedReadVersion;
        HelperStore.NodeWaitMs = _savedWait;
        HelperStore.BeforeMove = null;
        HelperStore.Forget();
        CliProvider.SpecialFolder = _savedSpecialFolder;
        BridgeSettings.CodexPath = _savedCodexPath;
        BridgeSettings.Port = _savedPort;
        LaunchDiagnostics.McpFailure = null;
        try { Directory.Delete(_temp, true); } catch { /* a locked temp folder is harmless */ }
    }

    private static void Write(string folder, string relative, string text)
    {
        string path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
    }

    private static string Read(string folder, string relative) => File.ReadAllText(Path.Combine(folder, relative));

    private string[] Folders() => Directory.GetDirectories(_root).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    /// <summary>A stand-in node.exe whose "version" is its content.</summary>
    private string FakeNode(string folder, string version)
    {
        string exe = Path.Combine(_temp, folder, "node.exe");
        Write(Path.GetDirectoryName(exe), "node.exe", version);
        return exe;
    }

    [Test]
    public void Install_CopiesOnceAndReusesTheFolder()
    {
        string first = HelperStore.Install(_source, _root);

        Assert.AreEqual(_root, Path.GetDirectoryName(first));
        Assert.AreEqual(16, Path.GetFileName(first).Length);
        Assert.AreEqual("terminal", Read(first, "pty-host/index.js"));
        Assert.AreEqual("native", Read(first, "pty-host/prebuilds/win32-x64/conpty.node"));
        DateTime copiedAt = File.GetLastWriteTimeUtc(Path.Combine(first, "mcp-server", "index.cjs"));

        Assert.AreEqual(first, HelperStore.Install(_source, _root));
        Assert.AreEqual(1, Folders().Length);
        Assert.AreEqual(copiedAt, File.GetLastWriteTimeUtc(Path.Combine(first, "mcp-server", "index.cjs")));

        // Changed helpers, as after an update, get a folder of their own beside the old one.
        Write(_source, "pty-host/chat.js", "chat, updated");
        string second = HelperStore.Install(_source, _root);
        Assert.AreNotEqual(first, second);
        Assert.AreEqual("chat", Read(first, "pty-host/chat.js"));
        Assert.AreEqual("chat, updated", Read(second, "pty-host/chat.js"));
    }

    [Test]
    public void Install_RepairsAFolderWithAMissingFile()
    {
        string first = HelperStore.Install(_source, _root);
        File.Delete(Path.Combine(first, "mcp-server", "index.cjs"));

        string repaired = HelperStore.Install(_source, _root);

        Assert.AreEqual(first + "-2", repaired);
        Assert.AreEqual("server", Read(repaired, "mcp-server/index.cjs"));
        Assert.IsFalse(File.Exists(Path.Combine(first, "mcp-server", "index.cjs")), "the damaged folder is left as it was");
        Assert.AreEqual(repaired, HelperStore.Install(_source, _root));
        Assert.AreEqual(2, Folders().Length, "no temporary folder is left behind");
    }

    [Test]
    public void Install_TreatsAFileOfTheWrongSizeAsDamaged()
    {
        string first = HelperStore.Install(_source, _root);
        File.WriteAllText(Path.Combine(first, "pty-host", "index.js"), "term");   // cut short

        Assert.AreEqual(first + "-2", HelperStore.Install(_source, _root));
    }

    [Test]
    public void Install_IgnoresAnAbandonedTemporaryFolder()
    {
        string id = Path.GetFileName(HelperStore.Install(_source, _root));
        Directory.Delete(Path.Combine(_root, id), true);
        // An Editor that closed in the middle of copying left half a copy behind.
        string abandoned = Path.Combine(_root, id + ".tmp-999999");
        Write(abandoned, "mcp-server/index.cjs", "half");

        string installed = HelperStore.Install(_source, _root);

        Assert.AreEqual(Path.Combine(_root, id), installed);
        Assert.AreEqual("server", Read(installed, "mcp-server/index.cjs"));
        Assert.IsFalse(Directory.Exists(abandoned), "no process 999999 runs, so its half copy is removed");
    }

    [Test]
    public void Install_AcceptsACopyAnotherEditorFinishedFirst()
    {
        string theirs = null;
        HelperStore.BeforeMove = target =>
        {
            // Another Editor moves its finished copy into place while this one is still copying.
            theirs = target;
            foreach (string file in new[] { "mcp-server/index.cjs", "pty-host/index.js", "pty-host/chat.js", "pty-host/prebuilds/win32-x64/conpty.node" })
                Write(target, file, Read(_source, file));
            File.WriteAllText(Path.Combine(target, "theirs.txt"), "");
        };

        string installed = HelperStore.Install(_source, _root);

        Assert.AreEqual(theirs, installed);
        Assert.IsTrue(File.Exists(Path.Combine(installed, "theirs.txt")));
        CollectionAssert.AreEqual(new[] { Path.GetFileName(theirs) }, Folders(), "this Editor's temporary copy is removed");
    }

    [Test]
    public void Install_WorksInOddFolderNames()
    {
        string odd = Path.Combine(_temp, "O'Brien ö हिन्दी & (1)", "Local App Data");

        string installed = HelperStore.Install(_source, odd);

        Assert.AreEqual("chat", Read(installed, "pty-host/chat.js"));
        Assert.AreEqual(installed, HelperStore.Install(_source, odd));
    }

    [Test]
    public void Install_NeverChangesAnExistingVersionFolder()
    {
        string first = HelperStore.Install(_source, _root);
        File.WriteAllText(Path.Combine(first, "extra.txt"), "left by someone");
        string chat = Path.Combine(first, "pty-host", "chat.js");
        File.SetLastWriteTimeUtc(chat, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.AreEqual(first, HelperStore.Install(_source, _root));
        Assert.AreEqual("left by someone", Read(first, "extra.txt"));
        Assert.AreEqual(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(chat));
    }

    [Test]
    public void Properties_PointIntoTheInstalledCopy()
    {
        string installed = HelperStore.Install(_source, _root);
        HelperStore.Forget();

        Assert.AreEqual(Path.Combine(installed, "mcp-server", "index.cjs"), HelperStore.McpServer);
        Assert.AreEqual(Path.Combine(installed, "pty-host", "index.js"), HelperStore.TerminalHost);
        Assert.AreEqual(Path.Combine(installed, "pty-host", "chat.js"), HelperStore.ChatHost);
        Assert.AreEqual(Path.GetFileName(installed), HelperStore.Id);
        Assert.IsNull(HelperStore.Problem);
    }

    [Test]
    public void MissingHelpers_SaySoInPlainEnglish()
    {
        HelperStore.Source = () => Path.Combine(_temp, "nowhere");

        Assert.IsNull(HelperStore.McpServer);
        StringAssert.StartsWith("Agen-Link's helper files are missing.", HelperStore.Problem);
    }

    [Test]
    public void Node_PrefersTheNewestPrivateCopy()
    {
        string nodeRoot = HelperStore.NodeRoot();
        Write(Path.Combine(nodeRoot, "22.9.0"), "node.exe", "");
        Write(Path.Combine(nodeRoot, "22.12.0"), "node.exe", "");
        Write(Path.Combine(nodeRoot, "18.20.0"), "node.exe", "");
        HelperStore.FindNodes = () => new List<string> { FakeNode("installed", "v24.0.0") };

        Assert.AreEqual(Path.Combine(nodeRoot, "22.12.0", "node.exe"), HelperStore.Node);
    }

    [Test]
    public void Node_SkipsAnOldNodeThatComesFirst()
    {
        string old = FakeNode("Program Files", "v18.19.0");
        string fresh = FakeNode("on path", "v22.11.0");
        HelperStore.FindNodes = () => new List<string> { old, fresh };
        HelperStore.NodeWaitMs = 5000;

        Assert.AreEqual(fresh, HelperStore.Node);
    }

    [Test]
    public void Node_MissingSaysWhereToInstallIt()
    {
        HelperStore.FindNodes = () => new List<string> { FakeNode("old", "v16.0.0"), FakeNode("broken", "not a version") };
        HelperStore.NodeWaitMs = 5000;

        Assert.IsNull(HelperStore.Node);
        Assert.AreEqual("Node.js 20 or newer isn't installed yet. Open Window ▸ Agen-Link Setup to install it.", HelperStore.Problem);
    }

    [Test]
    public void Node_InstalledWhileUnityRunsIsFoundAtOnce()
    {
        // The installer asks HelperStore, so both agree, and a fresh install counts without restarting Unity.
        Assert.IsFalse(Installer.IsFound(Program.Node));
        Assert.IsNull(HelperStore.Node);

        Write(Path.Combine(HelperStore.NodeRoot(), Recipes.NodeVersion), "node.exe", "");

        Assert.IsTrue(Installer.IsFound(Program.Node));
        Assert.AreEqual(Path.Combine(HelperStore.NodeRoot(), Recipes.NodeVersion, "node.exe"), HelperStore.Node);
    }

    [Test]
    public void Node_NeverWaitsLongForAVersion()
    {
        string slow = FakeNode("slow", "v22.0.0");
        HelperStore.FindNodes = () => new List<string> { slow };
        HelperStore.ReadVersion = exe => { System.Threading.Thread.Sleep(1500); return File.ReadAllText(exe); };
        HelperStore.NodeWaitMs = 100;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.IsNull(HelperStore.Node);
        Assert.Less(watch.ElapsedMilliseconds, 1000);
        StringAssert.Contains("still checking", HelperStore.Problem);

        // The check carries on in the background, and its answer is used next time.
        HelperStore.NodeWaitMs = 5000;
        Assert.AreEqual(slow, HelperStore.Node);
    }

    [UnityTest]
    public IEnumerator WhenNodeKnown_WaitsForASlowCheckWithoutBlocking()
    {
        string slow = FakeNode("slow", "v22.0.0");
        HelperStore.FindNodes = () => new List<string> { slow };
        HelperStore.ReadVersion = exe => { System.Threading.Thread.Sleep(1500); return File.ReadAllText(exe); };
        HelperStore.NodeWaitMs = 100;

        string found = "not called";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        HelperStore.WhenNodeKnown(() => found = HelperStore.Node);
        Assert.Less(watch.ElapsedMilliseconds, 500);
        Assert.AreEqual("not called", found, "it must wait for the answer, not give up");

        while (found == "not called" && watch.ElapsedMilliseconds < 15000) yield return null;
        Assert.AreEqual(slow, found);
    }

    [Test]
    public void WhenNodeKnown_RunsAtOnceWhenTheAnswerIsKnown()
    {
        Write(Path.Combine(HelperStore.NodeRoot(), "22.11.0"), "node.exe", "");
        HelperStore.ReadVersion = exe => { throw new Exception("a private Node needs no version check"); };

        bool ran = false;
        HelperStore.WhenNodeKnown(() => ran = true);

        Assert.IsTrue(ran);
    }

    [Test]
    public void Configs_UseTheFullNodePath()
    {
        string node = FakeNode(@"Program Files\nodejs", "v22.11.0");
        HelperStore.FindNodes = () => new List<string> { node };
        HelperStore.NodeWaitMs = 5000;
        string server = HelperStore.McpServer.Replace("\\", "/");
        string home = Path.Combine(_temp, "home");
        CliProvider.SpecialFolder = folder => folder == Environment.SpecialFolder.UserProfile ? home : Path.Combine(_temp, folder.ToString());

        // Claude (Terminal and Chat)
        JObject claude = JObject.Parse(File.ReadAllText(ConfigBuilder.WriteMcpConfigTemp()));
        Assert.AreEqual(node, (string)claude["mcpServers"]["agenlink"]["command"]);
        Assert.AreEqual(server, (string)claude["mcpServers"]["agenlink"]["args"][0]);

        // Codex (Terminal and Chat)
        List<string> codex = CliRegistry.Find("codex").BuildArgs();
        CollectionAssert.Contains(codex, "mcp_servers.agenlink.command=" + Toml.Str(node));

        // Antigravity Terminal: the shared config in its home folder
        Assert.IsTrue(ConfigBuilder.WriteAntigravityMcpConfig());
        JObject agy = JObject.Parse(File.ReadAllText(Path.Combine(home, ".gemini", "config", "mcp_config.json")));
        Assert.AreEqual(node, (string)agy["mcpServers"]["agenlink"]["command"]);
        Assert.AreEqual(server, (string)agy["mcpServers"]["agenlink"]["args"][0]);

        // Antigravity Chat
        JObject chat = CliRegistry.Find("antigravity").BuildChatConfig();
        Assert.AreEqual(node, (string)chat["mcp"]["command"]);
        Assert.AreEqual(server, (string)chat["mcp"]["args"][0]);
    }

    [Test]
    public void Configs_WithoutNodeSayWhy()
    {
        LaunchDiagnostics.McpFailure = null;
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("Node\\.js 20 or newer"));

        CollectionAssert.DoesNotContain(CliRegistry.Find("codex").BuildArgs(), "-c");
        StringAssert.StartsWith("Node.js 20 or newer isn't installed yet.", LaunchDiagnostics.McpFailure);
        Assert.IsNull(CliRegistry.Find("antigravity").BuildChatConfig()["mcp"]);
    }

    [Test]
    public void Node_ThatCouldNotBeAskedIsAskedAgainSoon()
    {
        string exe = FakeNode("slow", "v22.11.0");
        int asked = 0;
        HelperStore.ReadVersion = path => { if (++asked == 1) throw new TimeoutException(); return File.ReadAllText(path); };
        HelperStore.FindNodes = () => new List<string> { exe };
        HelperStore.NodeWaitMs = 5000;
        int saved = HelperStore.AskAgainAfterMs;
        HelperStore.AskAgainAfterMs = 0;
        try
        {
            Assert.IsNull(HelperStore.Node, "the first answer was a time-out");
            Assert.AreEqual(exe, HelperStore.Node, "a time-out isn't remembered as too old");
            Assert.AreEqual(2, asked);
        }
        finally { HelperStore.AskAgainAfterMs = saved; }
    }

    [Test]
    public void Node_WhoseFileTimeChangesIsAskedAgain()
    {
        string exe = FakeNode("updated", "v18.19.0");
        HelperStore.FindNodes = () => new List<string> { exe };
        HelperStore.NodeWaitMs = 5000;
        Assert.IsNull(HelperStore.Node);

        File.WriteAllText(exe, "v22.11.0");   // same size, so only the file time tells
        File.SetLastWriteTimeUtc(exe, DateTime.UtcNow.AddMinutes(1));

        Assert.AreEqual(exe, HelperStore.Node);
    }

    [Test]
    public void InstalledCopy_WithAFileGoneIsInstalledAgain()
    {
        string first = Path.GetDirectoryName(Path.GetDirectoryName(HelperStore.McpServer));
        File.Delete(Path.Combine(first, "pty-host", "chat.js"));

        Assert.AreEqual(Path.Combine(first + "-2", "pty-host", "chat.js"), HelperStore.ChatHost);
        Assert.IsNull(HelperStore.Problem);
        Assert.AreEqual(Path.Combine(first + "-2", "mcp-server", "index.cjs"), HelperStore.McpServer, "everything comes from the new copy");
    }

    [Test]
    public void Install_RemovesLeftoverTemporaryFoldersOfEndedProcesses()
    {
        int ended = Enumerable.Range(1000001, 1000).First(pid => !Running(pid));
        string leftover = Path.Combine(_root, "abc.tmp-" + ended);
        Write(leftover, "pty-host/index.js", "old");
        File.SetAttributes(Path.Combine(leftover, "pty-host", "index.js"), FileAttributes.ReadOnly);
        string busy = Path.Combine(_root, "abc.tmp-" + System.Diagnostics.Process.GetCurrentProcess().Id);   // a running Editor
        Write(busy, "pty-host/index.js", "copying");

        HelperStore.Install(_source, _root);

        Assert.IsFalse(Directory.Exists(leftover), "read-only files don't keep it");
        Assert.IsTrue(Directory.Exists(busy), "a copy that is still being made is left alone");
    }

    private static bool Running(int pid)
    {
        try { using (System.Diagnostics.Process.GetProcessById(pid)) return true; }
        catch { return false; }
    }
}
