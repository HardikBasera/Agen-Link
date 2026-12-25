using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AgenLink;
using AgenLink.Cli;
using AgenLink.Handover;
using AgenLink.Terminal;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>A Terminal start: what the AI's program is given, and what the line over the terminal says.</summary>
public class TerminalHandoverTests
{
    private const string Asked = "make the purple door open";
    private const string Sniffed = "AgenLink.Claude.AppendSysPrompt";   // where the launcher remembers what this Claude can do
    private TerminalLab _lab;
    private string _claudePath, _sniffed;

    [SetUp]
    public void SetUp()
    {
        _lab = new TerminalLab();
        _claudePath = BridgeSettings.ClaudePath;
        _sniffed = SessionState.GetString(Sniffed, "");
        string exe = Path.Combine(_lab.Temp, "claude.exe");
        File.WriteAllText(exe, "stand-in");
        BridgeSettings.ClaudePath = exe;
        SessionState.SetString(Sniffed, "1");
    }

    [TearDown]
    public void TearDown()
    {
        BridgeSettings.ClaudePath = _claudePath;
        SessionState.SetString(Sniffed, _sniffed);
        _lab.Dispose();
    }

    /// <summary>What a Terminal start gives this AI's program on its command line.</summary>
    private static List<string> Start(string ai, bool without = false) => CliRegistry.Find(ai).BuildArgs(Work.Terminal, TerminalHandover.Begin(ai, without));

    private static string Sentence(string from) =>
        "The user worked on this project with " + from + " and has now switched to you. Before your first answer, call the tool agen_handover once: it returns a short record of that work.";

    private static string Root => ConfigBuilder.ProjectRoot().Replace('\\', '/');
    private static string Port => BridgeSettings.SessionPort.ToString();
    private static string Server => AgenLink.Setup.HelperStore.McpServer.Replace('\\', '/');

    private string GeminiFile => Path.Combine(_lab.Home, ".gemini", "config", "mcp_config.json");
    private JObject GeminiServer => (JObject)JObject.Parse(File.ReadAllText(GeminiFile))["mcpServers"]["agenlink"];
    private static JObject ClaudeEnv(List<string> args) => (JObject)JObject.Parse(File.ReadAllText(args[args.IndexOf("--mcp-config") + 1]))["mcpServers"]["agenlink"]["env"];

    // ---- nothing waits ----

    /// <summary>Written out, not computed: these are the arguments and files of the version before there were handovers.</summary>
    [Test]
    public void NothingWaits_TheStartIsTheOneFromBefore()
    {
        List<string> claude = Start("claude");
        CollectionAssert.AreEqual(new[] { "--mcp-config", claude[1], "--append-system-prompt", CliProvider.SystemPrompt }, claude);
        StringAssert.IsMatch(@"[\\/]agenlink-mcp-[0-9a-f]{8}\.json$", claude[1]);
        Assert.AreEqual("{\"mcpServers\":{\"agenlink\":{\"command\":" + Json.Str(_lab.Node) + ",\"args\":[" + Json.Str(Server) + "],\"env\":{\"AGEN_LINK_PORT\":\"" + Port +
                        "\",\"AGEN_LINK_PROJECT_ROOT\":" + Json.Str(Root) + ",\"AGEN_LINK_CLI\":\"claude\"}}}}", File.ReadAllText(claude[1]));

        CollectionAssert.AreEqual(new[]
        {
            "-c", "mcp_servers.agenlink.command=" + Toml.Str(_lab.Node),
            "-c", "mcp_servers.agenlink.args=[" + Toml.Str(Server) + "]",
            "-c", "mcp_servers.agenlink.env={AGEN_LINK_PORT=\"" + Port + "\",AGEN_LINK_PROJECT_ROOT=" + Toml.Str(Root) + ",AGEN_LINK_CLI=\"codex\"}",
            "-c", "mcp_servers.agenlink.default_tools_approval_mode=\"auto\"",
            "-c", "mcp_servers.agenlink.startup_timeout_sec=30",
            "-c", "developer_instructions=" + Toml.Str(CliProvider.SystemPrompt),
        }, Start("codex"));

        CollectionAssert.IsEmpty(Start("antigravity"));
        Assert.AreEqual("{\"command\":" + Json.Str(_lab.Node) + ",\"args\":[" + Json.Str(Server) + "],\"env\":{\"AGEN_LINK_PORT\":\"" + Port + "\",\"AGEN_LINK_PROJECT_ROOT\":" + Json.Str(Root) +
                        ",\"AGEN_LINK_CLI\":\"antigravity\"}}", GeminiServer.ToString(Formatting.None));
    }

    [Test]
    public void TheSameAiAgain_StartsFresh()
    {
        _lab.Chat("claude", Asked);
        CollectionAssert.DoesNotContain(Start("claude"), "--allowedTools");
        Assert.IsNull(TerminalHandover.Line());
    }

    // ---- work with another AI waits ----

    [Test]
    public void Claude_IsToldFirstAndMayLookItUpWithoutAsking()
    {
        _lab.Chat("codex", Asked);
        List<string> args = Start("claude");
        CollectionAssert.AreEqual(new[]
        {
            "--mcp-config", args[1], "--append-system-prompt", Sentence("ChatGPT") + " " + CliProvider.SystemPrompt, "--allowedTools", "mcp__agenlink__agen_handover",
        }, args);
        Assert.AreEqual("ChatGPT", (string)ClaudeEnv(args)["AGEN_LINK_HANDOVER"]);
        Assert.AreEqual("terminal", (string)ClaudeEnv(args)["AGEN_LINK_VIEW"]);
    }

    /// <summary>It would end at a flag it does not know. Its tool server says the sentence.</summary>
    [Test]
    public void AnOldClaude_GetsNoNewFlags()
    {
        SessionState.SetString(Sniffed, "0");
        _lab.Chat("codex", Asked);
        List<string> args = Start("claude");
        CollectionAssert.AreEqual(new[] { "--mcp-config", args[1] }, args);
        Assert.AreEqual("ChatGPT", (string)ClaudeEnv(args)["AGEN_LINK_HANDOVER"]);
    }

    [Test]
    public void ChatGpt_IsToldFirst()
    {
        _lab.Chat("claude", Asked);
        _lab.Chat("antigravity", Asked);
        List<string> args = Start("codex");
        Assert.AreEqual("developer_instructions=" + Toml.Str(Sentence("Gemini and Claude") + " " + CliProvider.SystemPrompt), args.Last());
        StringAssert.EndsWith(",AGEN_LINK_CLI=\"codex\",AGEN_LINK_VIEW=\"terminal\",AGEN_LINK_HANDOVER=\"Gemini and Claude\"}", args.Single(a => a.StartsWith("mcp_servers.agenlink.env=")));
    }

    /// <summary>Gemini takes no start prompt from us: its tool server says it. Its settings file is shared, so the next start cleans up.</summary>
    [Test]
    public void Gemini_IsToldByItsToolServer_AndOnlyThisOnce()
    {
        _lab.Chat("claude", Asked);
        CollectionAssert.IsEmpty(Start("antigravity"));
        Assert.AreEqual("Claude", (string)GeminiServer["env"]["AGEN_LINK_HANDOVER"]);
        Assert.AreEqual("terminal", (string)GeminiServer["env"]["AGEN_LINK_VIEW"]);

        _lab.InTerminal("and now a window");   // the newest work is Gemini's own now
        Start("antigravity");
        Assert.IsNull(GeminiServer["env"]["AGEN_LINK_HANDOVER"]);
        Assert.IsNull(GeminiServer["env"]["AGEN_LINK_VIEW"]);
    }

    [Test]
    public void NoWordOfTheConversation_IsOnTheCommandLineOrInAFile()
    {
        _lab.Chat("antigravity", Asked);
        List<string> args = Start("claude");
        string all = string.Join("\n", args) + File.ReadAllText(args[1]) + string.Join("\n", Start("codex"));
        _lab.Chat("claude", Asked);
        Start("antigravity");
        StringAssert.DoesNotContain("purple", all + File.ReadAllText(GeminiFile));
    }

    [Test]
    public void SwitchedOff_NothingIsToldOrKept()
    {
        _lab.Chat("codex", Asked);
        HandoverHost.On = false;
        CollectionAssert.DoesNotContain(Start("claude"), "--allowedTools");
        Assert.IsNull(TerminalHandover.Line());
        Assert.IsFalse(File.Exists(HandoverHost.LiveFile(HandoverHost.Current(Work.Terminal))));
    }

    // ---- the Chat beside it ----

    [Test]
    public void ChatAndTerminal_DoNotOverwriteEachOther()
    {
        List<string> terminal = Start("claude"), chat = ((JArray)CliRegistry.Find("claude").BuildChatConfig()["args"]).Select(a => (string)a).ToList();
        StringAssert.IsMatch(@"[\\/]agenlink-mcp-[0-9a-f]{8}-chat\.json$", chat[1]);
        Assert.AreEqual("chat", (string)ClaudeEnv(chat)["AGEN_LINK_VIEW"]);
        Assert.IsNull(ClaudeEnv(terminal)["AGEN_LINK_VIEW"], "the Terminal's file is still the Terminal's");

        StringAssert.Contains("AGEN_LINK_VIEW=\"chat\"", string.Join("\n", ((JArray)CliRegistry.Find("codex").BuildChatConfig()["args"]).Select(a => (string)a)));
        Assert.AreEqual("chat", (string)CliRegistry.Find("antigravity").BuildChatConfig()["mcp"]["env"]["AGEN_LINK_VIEW"]);
    }

    [Test]
    public void Sentence_IsTheOneOfTheToolServer()
    {
        Assert.AreEqual(Sentence("Claude and Gemini"), CliProvider.HandoverPrompt("Claude and Gemini"));
        string source = Path.Combine(AgenLink.Setup.PackageFiles.Folder, "..", "mcp-server", "src", "says.ts");
        if (!File.Exists(source)) Assert.Ignore("The tool server's source isn't here: " + source);
        StringAssert.Contains(CliProvider.HandoverPrompt("${from}"), Regex.Replace(File.ReadAllText(source), "[\"`]\\s*\\+\\s*[\"`]", ""));
    }

    // ---- the line over the terminal ----

    [Test]
    public void Line_SaysWhoWillBeToldAndThenWhoWas()
    {
        _lab.Chat("claude", Asked);
        Start("antigravity");
        TerminalLine line = TerminalHandover.Line();
        Assert.AreEqual("Gemini will look up what you did with Claude. Google gets a short summary.", line.Text);
        Assert.AreEqual("", line.Given, "nothing to see yet: it offers to restart without it");

        string text = HandoverHost.Read(Work.Terminal, 0);
        StringAssert.Contains(Asked, text);
        line = TerminalHandover.Line();
        Assert.AreEqual("Gemini has read what you did with Claude.", line.Text);
        Assert.AreEqual(text, line.Given, "exactly what the AI got");
        StringAssert.StartsWith("This is what Gemini got.", line.Details);
    }

    [Test]
    public void Line_StaysThroughARecompile()
    {
        _lab.Chat("claude", Asked);
        Start("codex");
        _lab.Recompile();
        Assert.AreEqual("ChatGPT will look up what you did with Claude. OpenAI gets a short summary.", TerminalHandover.Line().Text);
        string text = HandoverHost.Read(Work.Terminal, 0);
        _lab.Recompile();
        Assert.AreEqual(text, TerminalHandover.Line().Given);
    }

    [Test]
    public void Line_IsShownWhenTheUserAskedForEarlierWork()
    {
        _lab.Chat("claude", Asked);
        Start("claude");
        Assert.IsNull(TerminalHandover.Line());
        HandoverHost.Read(Work.Terminal, 0);
        Assert.AreEqual("Claude has read what you did here before.", TerminalHandover.Line().Text);
    }

    [Test]
    public void Line_ClosedStaysClosedUntilTheNextStart()
    {
        _lab.Chat("claude", Asked);
        Start("codex");
        TerminalHandover.Close();
        Assert.IsNull(TerminalHandover.Line());
        HandoverHost.Read(Work.Terminal, 0);
        Assert.IsNull(TerminalHandover.Line());
        Start("codex");
        Assert.IsNotNull(TerminalHandover.Line());
    }

    [Test]
    public void Line_GoesWithTheRecordAndWithTheSwitch()
    {
        _lab.Chat("claude", Asked);
        Start("codex");
        HandoverHost.Read(Work.Terminal, 0);
        _lab.Later();
        HandoverHost.DeleteRecord();
        Assert.IsNull(TerminalHandover.Line(), "what it got is deleted");

        _lab.Chat("claude", Asked);
        Start("codex");
        Assert.IsNotNull(TerminalHandover.Line());
        HandoverHost.On = false;
        Assert.IsNull(TerminalHandover.Line());
    }

    [Test]
    public void RestartWithoutIt_KeepsItAwayFromTheAiAndFromTheTool()
    {
        _lab.Chat("claude", Asked);
        Start("codex");
        _lab.Later();
        List<string> args = Start("codex", without: true);
        Assert.AreEqual("developer_instructions=" + Toml.Str(CliProvider.SystemPrompt), args.Last());
        Assert.IsNull(TerminalHandover.Line());
        // It names the way that exists here: the Terminal has no line and no button now.
        const string declined = "The user has not shared earlier work in this conversation. They can share it by restarting the Terminal.";
        Assert.AreEqual(declined, HandoverHost.Read(Work.Terminal, 0));
        Assert.AreEqual(declined, HandoverHost.Read(Work.Terminal, 1));
        Assert.IsNull(TerminalHandover.Line());

        StringAssert.Contains(Sentence("Claude"), Start("codex").Last(), "an ordinary Restart offers it again");
    }

    /// <summary>Stop, and at once on to the Chat: the AI in the Terminal is no longer at work there.</summary>
    [Test]
    public void Stop_EndsTheWorkAtOnce()
    {
        Start("claude");
        _lab.InTerminal(Asked);
        Work chat = HandoverHost.Begin("codex", Work.Chat);
        StringAssert.Contains("still running in the Terminal", HandoverHost.For(chat).Text);
        PtyHostLauncher.Stop();
        string text = HandoverHost.For(chat).Text;
        StringAssert.Contains(Asked, text);
        StringAssert.DoesNotContain("still running", text);
        Assert.IsNull(TerminalHandover.Line());
    }

    /// <summary>The user pressed it after the first answer: what was said to this AI meanwhile stays away too.</summary>
    [Test]
    public void RestartWithoutIt_AlsoAfterTheUserWroteSomething()
    {
        _lab.Chat("claude", Asked);
        Start("codex");
        _lab.InTerminal("hello");
        _lab.Later();
        Start("codex", without: true);
        Assert.AreEqual(HandoverHost.DeclinedInTerminal, HandoverHost.Read(Work.Terminal, 0));
    }
}
