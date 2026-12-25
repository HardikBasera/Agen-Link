using AgenLink;
using AgenLink.Handover;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>The bridge command behind the tool agen_handover: it hands out the user's own words, so it looks who is asking.</summary>
public class HandoverCommandsTests
{
    private const string Asked = "make the purple door open";
    private TerminalLab _lab;
    private string _token;

    [SetUp]
    public void SetUp()
    {
        _lab = new TerminalLab();
        _token = _lab.Token();
        _lab.Chat("claude", Asked);
        TerminalHandover.Begin("codex", false);
    }

    [TearDown]
    public void TearDown() => _lab.Dispose();

    /// <summary>One request, as the tool server of ChatGPT in the Terminal sends it.</summary>
    private JObject Request() => new JObject
    {
        ["id"] = "t1", ["command"] = "handover_read", ["project"] = ConfigBuilder.ProjectRoot(), ["token"] = _token,
        ["params"] = new JObject { ["page"] = 0, ["view"] = "terminal", ["cli"] = "codex" },
    };

    private static JObject Send(JObject request) => JObject.Parse(CommandHandlers.DispatchAsync(request.ToString(Newtonsoft.Json.Formatting.None)).Result);

    private static string TextOf(JObject answer)
    {
        Assert.IsTrue((bool)answer["ok"], answer.ToString());
        return (string)answer["data"]["text"];
    }

    private void IsRefused(JObject request, string why)
    {
        JObject answer = Send(request);
        Assert.IsFalse((bool)answer["ok"]);
        Assert.AreEqual(why, (string)answer["error"]);
        StringAssert.DoesNotContain("purple", answer.ToString());
        Assert.AreEqual("", HandoverHost.Current(Work.Terminal).Given, "and nobody was told");
    }

    [Test]
    public void Asked_ItGivesTheTextAndRemembersThat()
    {
        string text = TextOf(Send(Request()));
        StringAssert.StartsWith(HandoverText.Begin, text);
        StringAssert.Contains(Asked, text);
        Assert.AreEqual(text, HandoverHost.Current(Work.Terminal).Given);
    }

    [Test]
    public void WithAPage_ItGivesTheLongerRecord()
    {
        JObject request = Request();
        request["params"]["page"] = 1;
        string page = TextOf(Send(request));
        StringAssert.Contains(Asked, page);
        Assert.AreEqual(page, HandoverHost.Current(Work.Terminal).Given, "it asked for this first");
        request["params"]["page"] = 9007199254740991;
        TextOf(Send(request));
        Assert.AreEqual(page, HandoverHost.Current(Work.Terminal).Given, "there is no such page");
    }

    [Test]
    public void WithoutTheToken_ItIsRefused()
    {
        JObject request = Request();
        request.Remove("token");
        IsRefused(request, HandoverCommands.NotAllowed);
        request["token"] = _token.ToLowerInvariant() + "x";
        IsRefused(request, HandoverCommands.NotAllowed);
        request["token"] = 5;
        IsRefused(request, HandoverCommands.NotAllowed);
    }

    /// <summary>The tool server asks a second time when a refusal begins like this one: the token may be a new one.</summary>
    [Test]
    public void ARefusedToken_IsSaidTheWayTheToolServerExpects() => StringAssert.StartsWith("This request may not ", HandoverCommands.NotAllowed);

    [Test]
    public void FromAnotherProjectOrNone_ItIsRefused()
    {
        JObject request = Request();
        request["project"] = "D:/Games/Another Game";
        Assert.IsFalse((bool)Send(request)["ok"]);
        request.Remove("project");
        IsRefused(request, AgenLink.UserMemory.MemoryCommands.OtherProject);
    }

    /// <summary>Gemini's settings file is shared: the user's own agy in this folder asks here too, while another AI runs in the Terminal.</summary>
    [Test]
    public void FromAnAiThatWasNotStartedHere_ItGivesNothing()
    {
        JObject request = Request();
        request["params"]["cli"] = "antigravity";
        Assert.AreEqual(HandoverHost.NothingSentence, TextOf(Send(request)));
        request["params"]["cli"] = "codex";
        request["params"]["view"] = "chat";
        Assert.AreEqual(HandoverHost.NothingSentence, TextOf(Send(request)), "the chat on screen is Claude's");
        Assert.AreEqual("", HandoverHost.Current(Work.Terminal).Given);
    }

    [Test]
    public void SwitchedOff_ItGivesNothing()
    {
        HandoverHost.On = false;
        Assert.AreEqual(HandoverHost.NothingSentence, TextOf(Send(Request())));
    }
}
