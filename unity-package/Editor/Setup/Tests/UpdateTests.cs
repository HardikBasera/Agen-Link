using System;
using System.Collections.Generic;
using NUnit.Framework;
using AgenLink.Setup;

/// <summary>The steps of an update from the chat. Everything it touches is a stand-in: nothing is installed or started.</summary>
public class UpdateTests
{
    private readonly List<string> _did = new List<string>();
    private bool _reply, _chatUsesIt, _terminal;
    private Installer.State _run;
    private string _installed;
    private DateTime _now;
    private UpdateFlow.Ports _ports;

    [SetUp]
    public void SetUp()
    {
        _did.Clear();
        _reply = false; _chatUsesIt = true; _terminal = false;
        _run = Installer.State.Idle;
        _installed = "0.153.4";
        _now = new DateTime(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);
        _ports = new UpdateFlow.Ports
        {
            ReplyRunning = () => _reply,
            ChatUsesIt = () => _chatUsesIt,
            TerminalRunsIt = () => _terminal,
            Pause = () => _did.Add("pause"),
            Restart = () => _did.Add("restart"),
            Install = () => { _did.Add("install"); _run = Installer.State.Running; },
            RunState = () => _run,
            CheckNow = () => _did.Add("check"),
            Installed = () => _installed,
            Reason = () => "ChatGPT (Codex) is open in another program. Close it and try again.",
            Now = () => _now,
        };
    }

    private string Did => string.Join(",", _did);

    [Test]
    public void Update_WaitsForTheReplyThenPausesInstallsChecksAndRestarts()
    {
        var flow = new UpdateFlow(_ports);
        _reply = true;
        flow.Begin("ChatGPT (Codex)", "0.153.4");
        flow.Tick();
        Assert.AreEqual("", Did, "nothing happens while a reply is running");
        Assert.IsTrue(flow.Busy);

        _reply = false;
        flow.Tick();
        Assert.AreEqual("pause,install", Did);
        flow.Tick();
        Assert.AreEqual("pause,install", Did, "waits for the run");

        _run = Installer.State.Done;
        flow.Tick();
        Assert.AreEqual("pause,install,restart,check", Did, "the chat comes back as soon as the run has ended");
        flow.Tick();
        Assert.IsTrue(flow.Busy, "the version has not been read again yet");

        _installed = "0.177.4";
        flow.Tick();
        Assert.AreEqual("pause,install,restart,check", Did);
        Assert.AreEqual(UpdateFlow.Step.Done, flow.M.Step);
        Assert.AreEqual("ChatGPT (Codex) is now 0.177.4.", flow.Message);
        Assert.IsFalse(flow.Busy);
    }

    [Test]
    public void Update_AFailedRunStillRestartsTheChatAndSaysTheOldVersionIsThere()
    {
        var flow = new UpdateFlow(_ports);
        flow.Begin("ChatGPT (Codex)", "0.153.4");
        _run = Installer.State.Failed;
        flow.Tick();
        Assert.AreEqual("pause,install,restart", Did);
        Assert.AreEqual(UpdateFlow.Step.Failed, flow.M.Step);
        StringAssert.Contains("is open in another program. Close it and try again.", flow.Message);
        StringAssert.Contains("Version 0.153.4 is still there.", flow.Message);
    }

    [Test]
    public void Update_ThatCanNotStartStillRestartsTheChat()
    {
        _ports.Install = () => { _did.Add("install"); throw new InvalidOperationException("Another install is still running."); };
        var flow = new UpdateFlow(_ports);
        flow.Begin("Claude", "0.153.4");
        Assert.AreEqual("pause,install,restart", Did, "a chat that was paused is never left paused");
        Assert.AreEqual(UpdateFlow.Step.Failed, flow.M.Step);
        StringAssert.Contains("Another install is still running.", flow.Message);
        flow.Tick();
        Assert.AreEqual("pause,install,restart", Did, "and it does not try again by itself");
    }

    [Test]
    public void Update_IsDoneOnlyWhenTheVersionChanged()
    {
        var flow = new UpdateFlow(_ports);
        flow.Begin("Claude", "0.153.4");
        _run = Installer.State.Done;
        flow.Tick();
        _now += UpdateFlow.CheckFor + TimeSpan.FromSeconds(1);
        flow.Tick();
        Assert.AreEqual(UpdateFlow.Step.Failed, flow.M.Step, "the run ended well, but the old version is still the one installed");
        StringAssert.Contains("didn't change", flow.Message);
        Assert.AreEqual("pause,install,restart,check", Did);
    }

    [Test]
    public void Update_ARunningTerminalSessionBlocksItAndNothingIsStopped()
    {
        _terminal = true;
        var flow = new UpdateFlow(_ports);
        flow.Begin("Gemini (Antigravity)", "1.5.30");
        flow.Tick();
        Assert.AreEqual("", Did, "the terminal session is never closed for the user, and nothing else starts");
        Assert.AreEqual(UpdateFlow.Step.Blocked, flow.M.Step);
        StringAssert.Contains("Close that session first", flow.Message);
        Assert.IsFalse(flow.Busy);
    }

    [Test]
    public void Update_AChatOnAnotherAiIsLeftAlone()
    {
        _chatUsesIt = false;
        var flow = new UpdateFlow(_ports);
        flow.Begin("Claude", "0.153.4");
        _run = Installer.State.Done;
        flow.Tick();
        _installed = "0.200.0";
        flow.Tick();
        Assert.AreEqual("install,check", Did, "no pause and no restart");
        Assert.AreEqual(UpdateFlow.Step.Done, flow.M.Step);
    }

    [Test]
    public void Update_GoesOnAfterARecompile()
    {
        var first = new UpdateFlow(_ports);
        first.Begin("ChatGPT (Codex)", "0.153.4");
        Assert.AreEqual("pause,install", Did);

        // A recompile throws the object away; what it remembered comes back from the session.
        string kept = UnityEngine.JsonUtility.ToJson(first.M);
        var second = new UpdateFlow(_ports, UnityEngine.JsonUtility.FromJson<UpdateFlow.Memory>(kept));
        Assert.IsTrue(second.Busy);
        _run = Installer.State.Failed;
        second.Tick();
        Assert.AreEqual("pause,install,restart", Did, "the chat it paused before the recompile is started again");
    }
}
