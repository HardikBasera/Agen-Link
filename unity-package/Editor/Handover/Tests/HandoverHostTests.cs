using System.IO;
using System.Linq;
using System.Text;
using AgenLink.Handover;
using NUnit.Framework;

/// <summary>The record of a project as a whole: the switch, also when another open Unity uses it, deleting, and files that cannot be read or written.</summary>
public class HandoverHostTests
{
    private TerminalLab _lab;

    [SetUp]
    public void SetUp() => _lab = new TerminalLab();

    [TearDown]
    public void TearDown() => _lab.Dispose();

    /// <summary>The click in Settings, here or in another open project. With that one only the folder is shared.</summary>
    private void Switch(bool on, bool here)
    {
        _lab.Later();
        if (here) HandoverHost.On = on;
        else HandoverStore.SetOff(HandoverHost.Root(), !on, _lab.Now);
    }

    /// <summary>What a new chat with this AI is told.</summary>
    private string Told(string ai)
    {
        _lab.Later();
        return HandoverHost.For(HandoverHost.Begin(ai, Work.Chat)).Text;
    }

    private string[] Files(string pattern) => Directory.GetFiles(HandoverHost.Root(), pattern, SearchOption.AllDirectories);

    /// <summary>What stands in the file of this conversation.</summary>
    private string Kept(Work work) => Encoding.UTF8.GetString(HandoverHost.Protector().Unprotect(File.ReadAllBytes(Files(work.Id + ".bin").Single())));

    // ---- the switch ----

    [TestCase(true)]
    [TestCase(false)]
    public void SwitchedOffAndOn_WhatWasKeptIsForgotten(bool here)
    {
        Work old = _lab.Chat("claude", "before New chat");
        _lab.Later();
        HandoverHost.DrawLine();
        _lab.Chat("claude", "after New chat");
        Switch(false, here);
        Switch(true, here);
        Assert.AreEqual("", Told("codex"));
        HandoverHost.Save(old);
        Assert.IsEmpty(Files("*.bin"), "nobody writes it again, whoever still holds it");
        _lab.Chat("claude", "new work");
        StringAssert.Contains("new work", Told("codex"));
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    [TestCase(false, true)]
    public void SwitchedOffAndOn_ARunningTerminalIsRecordedFromThenOn(bool here, bool recompiled)
    {
        TerminalHandover.Begin("claude", false);
        _lab.InTerminal("said before");
        Switch(false, here);
        if (recompiled) _lab.Recompile();
        _lab.Typed("said while off");
        Assert.AreEqual("", Told("codex"));
        Assert.IsEmpty(Files("*.live").Concat(Files("*.bin")), "nothing is kept");
        Switch(true, here);
        if (recompiled) _lab.Recompile();
        Assert.AreEqual("", Told("codex"));
        _lab.InTerminal("said after");
        string text = Told("codex");
        StringAssert.Contains("said after", text);
        StringAssert.DoesNotContain("said before", text);
        StringAssert.DoesNotContain("said while off", text);
    }

    [Test]
    public void ATerminalStartedWhileOff_IsRecordedAfterSwitchingOn()
    {
        HandoverHost.On = false;
        TerminalHandover.Begin("claude", false);
        string live = HandoverHost.LiveFile(HandoverHost.Current(Work.Terminal));   // the terminal host learns this path only now
        _lab.Typed("said while off");
        Switch(true, true);
        Assert.IsTrue(File.Exists(live));
        _lab.InTerminal("said after");
        string text = Told("codex");
        StringAssert.Contains("said after", text);
        StringAssert.DoesNotContain("said while off", text);
    }

    // ---- what is kept ----

    /// <summary>In the file of the next conversation the words would outlive the 30 days of the one they come from.</summary>
    [Test]
    public void TheTextAnAiGot_IsInNoFile()
    {
        _lab.Chat("claude", "make the purple door open");
        TerminalHandover.Begin("codex", false);
        StringAssert.Contains("purple", HandoverHost.Read(Work.Terminal, 0));
        StringAssert.DoesNotContain("purple", Kept(HandoverHost.Current(Work.Terminal)));

        Work chat = HandoverHost.Begin("antigravity", Work.Chat);
        HandoverMessage message = HandoverHost.For(chat);
        StringAssert.Contains("purple", message.Text);
        HandoverHost.Given(chat, message);
        StringAssert.DoesNotContain("purple", Kept(chat));
    }
}
