using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using AgenLink;
using AgenLink.Cli;
using AgenLink.Setup;
using AgenLink.Terminal;

public class CodexProviderTests
{
    private Func<string> _savedSource, _savedRoot, _savedNodeRoot;
    private Func<List<string>> _savedFindNodes;
    private Func<string, string> _savedReadVersion;
    private int _savedWait;
    private string _savedCodexPath;
    private int _savedPort;
    private Func<bool> _savedNoMemory;
    private string _temp, _node;

    [SetUp]
    public void SetUp()
    {
        // These tests are about Codex's start arguments without the personal memory. In a visible Editor the memory
        // may be on, which adds a sentence to the instructions and remembers which AI was started; switch it out
        // here, as in a batch-mode run. What the memory adds is tested in UserMemoryHostTests.
        _savedNoMemory = AgenLink.UserMemory.UserMemoryHost.NoBackgroundWork;
        AgenLink.UserMemory.UserMemoryHost.NoBackgroundWork = () => true;

        _savedSource = HelperStore.Source;
        _savedRoot = HelperStore.Root;
        _savedNodeRoot = HelperStore.NodeRoot;
        _savedFindNodes = HelperStore.FindNodes;
        _savedReadVersion = HelperStore.ReadVersion;
        _savedWait = HelperStore.NodeWaitMs;
        _savedCodexPath = BridgeSettings.CodexPath;
        _savedPort = BridgeSettings.Port;

        // Stand-ins for the shipped helpers and for Node, so nothing on this PC is used.
        _temp = Path.Combine(Path.GetTempPath(), "agenlink-codex-" + Guid.NewGuid().ToString("N"));
        string source = Path.Combine(_temp, "Helpers~");
        Directory.CreateDirectory(Path.Combine(source, "mcp-server"));
        File.WriteAllText(Path.Combine(source, "mcp-server", "index.cjs"), "// test stub");
        _node = Path.Combine(_temp, "nodejs", "node.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(_node));
        File.WriteAllText(_node, "v22.11.0");
        HelperStore.Source = () => source;
        HelperStore.Root = () => Path.Combine(_temp, "helpers");
        HelperStore.NodeRoot = () => Path.Combine(_temp, "node");
        HelperStore.FindNodes = () => new List<string> { _node };
        HelperStore.ReadVersion = File.ReadAllText;
        HelperStore.NodeWaitMs = 5000;
        HelperStore.Forget();
        BridgeSettings.Port = 6577;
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
        HelperStore.Forget();
        BridgeSettings.CodexPath = _savedCodexPath;
        BridgeSettings.Port = _savedPort;
        try { Directory.Delete(_temp, true); } catch { /* a locked temp folder is harmless */ }
        LaunchDiagnostics.McpFailure = null;
        AgenLink.UserMemory.UserMemoryHost.NoBackgroundWork = _savedNoMemory;
    }

    private static CodexProvider Codex() => (CodexProvider)CliRegistry.Find("codex");

    /// <summary>Every -c must be its own argv entry, immediately followed by its key=value entry.</summary>
    private static Dictionary<string, string> Overrides(List<string> args)
    {
        var map = new Dictionary<string, string>();
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] != "-c") continue;
            Assert.Less(i + 1, args.Count, "-c with no value at index " + i);
            string kv = args[i + 1];
            int eq = kv.IndexOf('=');
            Assert.Greater(eq, 0, "override is not key=value: " + kv);
            map[kv.Substring(0, eq)] = kv.Substring(eq + 1);
            i++;
        }
        return map;
    }

    [Test]
    public void BuildArgs_EmitsTheMcpServerOverrides()
    {
        var map = Overrides(Codex().BuildArgs());

        Assert.AreEqual(Toml.Str(_node), map["mcp_servers.agenlink.command"]);
        Assert.AreEqual("\"auto\"", map["mcp_servers.agenlink.default_tools_approval_mode"]);
        Assert.AreEqual("30", map["mcp_servers.agenlink.startup_timeout_sec"]);
    }

    [Test]
    public void BuildArgs_PassesTheMcpServerPathForwardSlashed()
    {
        var map = Overrides(Codex().BuildArgs());
        string argsValue = map["mcp_servers.agenlink.args"];

        Assert.IsFalse(argsValue.Contains("\\\\"), "path should be forward-slashed, got " + argsValue);
        StringAssert.StartsWith("[\"", argsValue);
        StringAssert.EndsWith("\"]", argsValue);
        StringAssert.Contains("/mcp-server/index.cjs", argsValue);
    }

    [Test]
    public void BuildArgs_PassesAllThreeBridgeEnvironmentVariables()
    {
        var map = Overrides(Codex().BuildArgs());
        string env = map["mcp_servers.agenlink.env"];

        StringAssert.StartsWith("{", env);
        StringAssert.EndsWith("}", env);
        StringAssert.Contains("AGEN_LINK_PORT=\"6577\"", env);
        StringAssert.Contains("AGEN_LINK_PROJECT_ROOT=\"", env);
        StringAssert.Contains("AGEN_LINK_CLI=\"codex\"", env);
    }

    // The steering string is the riskiest value we pass: it is long and space-heavy, and it travels
    // through TOML quoting, JSON argv serialization and node-pty's ConPTY command line.
    [Test]
    public void BuildArgs_PassesTheSharedSystemPromptAsDeveloperInstructions()
    {
        var map = Overrides(Codex().BuildArgs());
        string value = map["developer_instructions"];

        Assert.AreEqual(Toml.Str(CliProvider.SystemPrompt), value);
        StringAssert.StartsWith("\"", value);
        StringAssert.EndsWith("\"", value);
    }

    [Test]
    public void BuildArgs_ClearsTheMcpFailureWhenWiringSucceeds()
    {
        LaunchDiagnostics.McpFailure = "stale";
        Codex().BuildArgs();
        Assert.IsNull(LaunchDiagnostics.McpFailure);
    }

    // Without the MCP server there are no agen_* tools at all. Codex must still launch, but the
    // failure has to be recorded so the Terminal tab can show its banner.
    [Test]
    public void BuildArgs_WithNoMcpServer_ReportsFailureAndEmitsNoOverrides()
    {
        HelperStore.Source = () => Path.Combine(_temp, "no helpers here");
        LaunchDiagnostics.McpFailure = null;
        UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("helper files are missing"));

        List<string> args = Codex().BuildArgs();

        Assert.IsNotNull(LaunchDiagnostics.McpFailure);
        CollectionAssert.DoesNotContain(args, "-c");
    }

    [Test]
    public void Identity_IsStableAndDistinct()
    {
        var codex = Codex();
        Assert.AreEqual("codex", codex.Id);
        Assert.AreEqual("Codex", codex.DisplayName);
        Assert.AreEqual("codex.exe", codex.ExeFileName);
    }

    [Test]
    public void Registry_ListsCodexThirdAfterClaudeAndAntigravity()
    {
        var ids = new List<string>();
        foreach (var p in CliRegistry.All) ids.Add(p.Id);
        CollectionAssert.AreEqual(new[] { "claude", "antigravity", "codex" }, ids);
    }

    // BuildArgs must not require an installed Codex — it builds config text, nothing more.
    [Test]
    public void BuildArgs_WorksWithNoCodexInstalled()
    {
        BridgeSettings.CodexPath = Path.Combine(Path.GetTempPath(), "no-such-codex.exe");
        Assert.DoesNotThrow(() => Codex().BuildArgs());
        CollectionAssert.Contains(Codex().BuildArgs(), "-c");
    }

    [Test]
    public void PathOverride_RoundTripsThroughBridgeSettings()
    {
        Codex().PathOverride = @"C:\tools\codex.exe";
        Assert.AreEqual(@"C:\tools\codex.exe", BridgeSettings.CodexPath);
        Assert.AreEqual(@"C:\tools\codex.exe", Codex().PathOverride);
    }
}
