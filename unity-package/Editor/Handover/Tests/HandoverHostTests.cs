using System;
using System.IO;
using System.Linq;
using System.Text;
using AgenLink.Handover;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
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

    /// <summary>
    /// A chat that comes back goes to its helper in a plain file, which the helper deletes. Another program that was reading it can keep it there.
    /// </summary>
    [TestCase(true)]
    [TestCase(false)]
    public void AChatLeftInAPlainFile_GoesWithTheRecord(bool off)
    {
        string left = Path.Combine(_lab.Temp, "chat", "left", "items.json"), now = Path.Combine(_lab.Temp, "chat", "now", "items.json");
        foreach (string file in new[] { left, now })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, "[]");
        }
        Directory.SetCreationTimeUtc(Path.GetDirectoryName(left), DateTime.UtcNow.AddMinutes(-2));
        if (off) HandoverHost.On = false;
        else HandoverHost.DeleteRecord();
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(left)));
        Assert.IsTrue(File.Exists(now), "its helper may just be reading it");
    }

    /// <summary>"Last you asked" on the empty page: one line, never cut inside a character, and the end of a long request stays.</summary>
    [Test]
    public void TheLastRequestInOneLine_IsCutBetweenCharacters()
    {
        for (int shift = 0; shift < 8; shift++)
        {
            _lab.Chat("claude", new string('a', 60 + shift) + string.Concat(Enumerable.Repeat("\ud83d\udeaa", 60)) + " and paint it red");
            _lab.Later();
            string line = HandoverHost.For(HandoverHost.Begin("codex", Work.Chat)).LastAsked;
            Assert.LessOrEqual(line.Length, 160);
            StringAssert.EndsWith("paint it red", line);
            Assert.AreEqual(0, line.Replace("\ud83d\udeaa", "").Count(char.IsSurrogate), line);
        }
    }

    /// <summary>Its name in the record is not its real one, so nobody can look for it: then it is not called gone.</summary>
    [Test]
    public void AFileWhoseNameWasCleaned_IsNotCalledGone()
    {
        Work old = _lab.Chat("claude", "make a door");
        old.Turns[0].Changes.Add(new WorkChange { Verb = "changed", Name = "Assets/[removed: key]/Door.cs" });
        old.Turns[0].Changes.Add(new WorkChange { Verb = "changed", Name = "Assets/Roof.cs" });
        HandoverHost.Save(old);
        string told = Told("codex");
        StringAssert.Contains("\"Assets/Roof.cs\" (changed, gone)", told);
        StringAssert.Contains("\"Assets/[removed: key]/Door.cs\" (changed)", told);
    }

    // ---- private notes whose words may be in the record ----

    private const string Note = "abcdefgh23";

    /// <summary>Some AIs ask for page 1 straight away.</summary>
    [Test]
    public void APageAskedForFirst_CountsAsGiven()
    {
        Work old = _lab.Chat("claude", "make a door");
        old.Notes.Add(Note);
        HandoverHost.Save(old);
        TerminalHandover.Begin("codex", false);
        string page = HandoverHost.Read(Work.Terminal, 1);
        StringAssert.Contains("make a door", page);
        CollectionAssert.Contains(UserMemoryHost.RecalledIds, Note, "the commit guard knows it");
        Assert.AreEqual("ChatGPT has read what you did with Claude.", TerminalHandover.Line().Text);
        Assert.AreEqual(page, TerminalHandover.Line().Given);
        string text = HandoverHost.Read(Work.Terminal, 0);
        HandoverHost.Read(Work.Terminal, 1);
        Assert.AreEqual(text, TerminalHandover.Line().Given, "after the short record a page is only more of it");
    }

    /// <summary>The words come from the AI's own file, also after a crash of Unity: then the work must know the note already.</summary>
    [Test]
    public void ANoteLookedUpInTheTerminal_IsWrittenDownAtOnce()
    {
        TerminalHandover.Begin("claude", false);
        UserMemoryHost.AddRecalledIds(new[] { Note });
        HandoverHost.KeepNotes();
        StringAssert.Contains(Note, Kept(HandoverHost.Current(Work.Terminal)));
    }

    // ---- files in use while something is deleted or left out ----

    /// <summary>A backup or a virus scanner is reading this file: nobody can delete or replace it now.</summary>
    private static FileStream Reading(string file) => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

    [TestCase(false)]
    [TestCase(true)]
    public void DeletedWhileAFileIsInUse_ItsWordsNeverComeBack(bool thenNewChat)
    {
        string file = Files(_lab.Chat("claude", "make a door").Id + ".bin").Single();
        _lab.Later();
        using (Reading(file)) HandoverHost.DeleteRecord();
        Assert.IsTrue(File.Exists(file));
        _lab.Later();
        if (thenNewChat) HandoverHost.DrawLine();
        _lab.Recompile();
        Assert.AreEqual("", Told("codex"));
        Assert.IsFalse(File.Exists(file), "it goes as soon as it is free");
    }

    /// <summary>Not even the line can be drawn: then the window must not say that the record is deleted.</summary>
    [Test]
    public void DeletedWhileNothingCanBeWritten_ItSaysSo()
    {
        HandoverHost.DrawLine();
        string file = Files(_lab.Chat("claude", "make a door").Id + ".bin").Single();
        using (Reading(file))
        using (Reading(Files("line.bin").Single())) Assert.IsFalse(HandoverHost.DeleteRecord());
        Assert.IsTrue(HandoverHost.DeleteRecord(), "tried again");
        _lab.Recompile();
        Assert.AreEqual("", Told("codex"));
    }

    [Test]
    public void SwitchedOffAndOnWhileAFileIsInUse_ItsWordsNeverComeBack()
    {
        string file = Files(_lab.Chat("claude", "make a door").Id + ".bin").Single();
        using (Reading(file))
        {
            Switch(false, true);
            Switch(true, true);
            Assert.AreEqual("", Told("codex"));
        }
        _lab.Recompile();
        Assert.AreEqual("", Told("codex"));
        Assert.IsFalse(File.Exists(file), "it goes as soon as it is free");
    }

    [Test]
    public void LeftOutWhileItsFileIsInUse_ItStaysLeftOut()
    {
        _lab.Chat("claude", "make a door");
        Work chat = _lab.Chat("codex", "hello");
        chat.Told = default;
        HandoverMessage message = HandoverHost.For(chat);
        StringAssert.Contains("make a door", message.Text);
        using (Reading(Files(chat.Id + ".bin").Single())) HandoverHost.LeaveOut(chat, message);
        _lab.Recompile();
        Assert.AreEqual("", HandoverHost.For(HandoverHost.Current(Work.Chat)).Text);
        StringAssert.DoesNotContain("make a door", HandoverHost.Read(Work.Chat, 1));
    }

    // ---- files that cannot be read, and files that need not be ----

    /// <summary>In doubt nothing is told: New chat's file is there, but says nothing.</summary>
    [Test]
    public void NewChatsFileCannotBeRead_NothingIsTold()
    {
        _lab.Chat("claude", "before New chat");
        _lab.Later();
        HandoverHost.DrawLine();
        string line = Files("line.bin").Single();
        using (new FileStream(line, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.AreEqual("", Told("codex"), "in use");
        _lab.Chat("claude", "after New chat");
        StringAssert.Contains("after New chat", Told("codex"));
        File.WriteAllText(line, "damaged");
        Assert.AreEqual("", Told("codex"), "damaged");
        _lab.Chat("claude", "new work");
        string text = Told("codex");
        StringAssert.Contains("new work", text, "the line is whole again");
        StringAssert.DoesNotContain("New chat", text);
    }

    /// <summary>A backup or a virus scanner has the AI's file for a moment, just when it is read for the first time.</summary>
    [Test]
    public void ATerminalsFileInUseForAMoment_IsReadAtTheNextQuestion()
    {
        TerminalHandover.Begin("claude", false);
        _lab.InTerminal("make a door");
        HandoverHost.End(Work.Terminal);
        _lab.Now = _lab.Now.AddMinutes(5);
        _lab.InUse = true;
        StringAssert.DoesNotContain("make a door", Told("codex"));
        _lab.InUse = false;
        StringAssert.Contains("make a door", Told("codex"));
        int looks = _lab.Looks;
        StringAssert.Contains("make a door", Told("codex"));
        Assert.AreEqual(looks, _lab.Looks, "a finished one is read once");
    }

    /// <summary>The same at the moment when a message goes out: it says that the words could not be read, and the next one brings them.</summary>
    [Test]
    public void ATerminalsFileInUseWhenAMessageGoesOut_IsToldWithTheNextOne()
    {
        TerminalHandover.Begin("claude", false);
        _lab.InTerminal("make a door");
        HandoverHost.End(Work.Terminal);
        _lab.Now = _lab.Now.AddMinutes(5);
        Work chat = _lab.Chat("codex", "hello");
        chat.Told = default;
        _lab.InUse = true;
        HandoverMessage message = HandoverHost.For(chat);
        StringAssert.Contains("could not be read", message.Text);
        HandoverHost.Given(chat, message);
        Assert.AreEqual("", HandoverHost.For(chat).Text);
        _lab.InUse = false;
        _lab.Recompile();
        chat = HandoverHost.Current(Work.Chat);
        message = HandoverHost.For(chat);
        StringAssert.Contains("make a door", message.Text);
        HandoverHost.Given(chat, message);
        Assert.AreEqual("", HandoverHost.For(chat).Text);
    }

    /// <summary>"Delete the record" could not write the running Terminal's new start. What is said there from then on is recorded all the same.</summary>
    [Test]
    public void DeletedWhileTheRunningTerminalsFileIsInUse_ItsNewWordsAreTold()
    {
        TerminalHandover.Begin("claude", false);
        _lab.InTerminal("old words");
        string file = Files(HandoverHost.Current(Work.Terminal).Id + ".bin").Single();
        _lab.Later();
        using (Reading(file)) Assert.IsTrue(HandoverHost.DeleteRecord());
        _lab.Later();
        _lab.InTerminal("new words");
        _lab.Recompile();
        Assert.IsNotNull(HandoverHost.Current(Work.Terminal), "on record again");
        _lab.InTerminal("newer words");
        string text = Told("codex");
        StringAssert.Contains("new words", text);
        StringAssert.Contains("newer words", text);
        StringAssert.DoesNotContain("old words", text);
        Assert.IsTrue(File.Exists(file));
    }

    [Test]
    public void ATerminalThatEndedBeforeNewChat_IsNotReadAgain()
    {
        TerminalHandover.Begin("claude", false);
        _lab.InTerminal("before New chat");
        HandoverHost.End(Work.Terminal);
        _lab.Later();
        HandoverHost.DrawLine();
        _lab.Recompile();
        int looks = _lab.Looks;
        Assert.AreEqual("", Told("codex"));
        Assert.AreEqual(looks, _lab.Looks);
    }

    /// <summary>Each message in the Chat asks again while a Terminal runs beside it, and the file there can have many megabytes.</summary>
    [Test]
    public void TheFileOfARunningTerminal_IsReadAgainOnlyWhenItChanged()
    {
        Func<string, string> setting = AiSessions.Setting;
        AiSessions.Setting = name => null;
        HandoverHost.Sessions = ai => AiSessions.For(ai, _lab.Home);
        try
        {
            TerminalHandover.Begin("claude", false);
            string file = Path.Combine(_lab.Home, ".claude", "projects", ClaudeSessions.FolderName(HandoverHost.ProjectFolder()), Guid.NewGuid().ToString("D") + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string words = Typed("a purple door");
            DateTime at = Write(file, words);
            StringAssert.Contains("a purple door", Told("codex"));
            Write(file, words.Replace("door", "roof"), at);
            StringAssert.Contains("a purple door", Told("codex"), "the same size and time: nobody read it");
            Write(file, words.Replace("door", "roof") + Typed("a green wall"));
            string text = Told("codex");
            StringAssert.Contains("a purple roof", text);
            StringAssert.Contains("a green wall", text);
        }
        finally
        {
            AiSessions.Setting = setting;
        }
    }

    // ---- how much is read of old work in the Terminal: Unity stands still meanwhile ----

    /// <summary>Four starts of Claude in the Terminal, a minute apart, then a script reload.</summary>
    private void FourTerminals()
    {
        for (int i = 1; i <= 4; i++)
        {
            TerminalHandover.Begin("claude", false);
            _lab.InTerminal("request " + i);
            _lab.Later();
        }
        _lab.Recompile();
        _lab.Looks = 0;
    }

    [Test]
    public void ManyOldTerminals_WhenTheTimeIsUp_TheNewestIsTold()
    {
        TimeSpan readFor = HandoverHost.ReadFor;
        try
        {
            HandoverHost.ReadFor = TimeSpan.Zero;
            FourTerminals();
            string text = Told("codex");
            Assert.AreEqual(1, _lab.Looks);
            StringAssert.Contains("request 4", text);
            StringAssert.DoesNotContain("request 1", text);
            HandoverHost.ReadFor = TimeSpan.FromMinutes(1);
            StringAssert.Contains("request 1", Told("codex"), "with enough time all of them are read");
            Assert.AreEqual(4, _lab.Looks, "and none of them twice");
        }
        finally { HandoverHost.ReadFor = readFor; }
    }

    /// <summary>The next look would have time for more. But then the message would carry something that "See it" didn't show.</summary>
    [Test]
    public void ManyOldTerminals_WhatIsSentIsWhatWasShown()
    {
        TimeSpan readFor = HandoverHost.ReadFor;
        try
        {
            HandoverHost.ReadFor = TimeSpan.Zero;
            FourTerminals();
            Work chat = HandoverHost.Begin("codex", Work.Chat);
            string shown = HandoverHost.For(chat).Text;
            Assert.AreEqual(shown, HandoverHost.For(chat).Text);
            Assert.AreEqual(1, _lab.Looks);
            StringAssert.Contains("request 3", Told("antigravity"), "another conversation has time of its own");
            Assert.AreEqual(shown, HandoverHost.For(chat).Text);
            _lab.InTerminal("the news");
            string text = HandoverHost.For(chat).Text;
            StringAssert.Contains("the news", text, "what is new is told");
            StringAssert.DoesNotContain("request 3", text);
            string record = HandoverHost.Read(Work.Chat, 1);
            StringAssert.Contains("request 1", record);
            StringAssert.Contains("This is the end of the record.", record, "so the longer record has to have all of it");
            Assert.AreEqual(text, HandoverHost.For(chat).Text, "which changes nothing for the others");
        }
        finally { HandoverHost.ReadFor = readFor; }
    }

    /// <summary>A file in use is tried again at every look. When that takes longer the second time, what was shown stays.</summary>
    [Test]
    public void WhatWasShown_DoesNotRunOutOfTimeLater()
    {
        TimeSpan readFor = HandoverHost.ReadFor;
        try
        {
            HandoverHost.ReadFor = TimeSpan.FromMinutes(1);
            foreach (string ai in new[] { "antigravity", "claude" })
            {
                TerminalHandover.Begin(ai, false);
                _lab.InTerminal("words for " + ai);
                _lab.Later();
            }
            _lab.Recompile();
            _lab.InUse = true;
            Work chat = HandoverHost.Begin("codex", Work.Chat);
            HandoverMessage shown = HandoverHost.For(chat);
            Assert.AreEqual("Claude and Gemini", shown.From);
            HandoverHost.ReadFor = TimeSpan.Zero;
            HandoverMessage sent = HandoverHost.For(chat);
            Assert.AreEqual(shown.Text, sent.Text);
            HandoverHost.Given(chat, sent);
            _lab.InUse = false;
            _lab.Later();
            string text = HandoverHost.For(chat).Text;
            StringAssert.Contains("words for claude", text);
            StringAssert.Contains("words for antigravity", text, "it was promised to follow");
        }
        finally { HandoverHost.ReadFor = readFor; }
    }

    [Test]
    public void TheTerminalsLine_NamesWhatTheAiReallyGot()
    {
        TimeSpan readFor = HandoverHost.ReadFor;
        try
        {
            TerminalHandover.Begin("antigravity", false);
            _lab.InTerminal("paint the red door");
            _lab.Later();
            TerminalHandover.Begin("claude", false);
            _lab.InTerminal("open the blue door");
            _lab.Later();
            _lab.Recompile();
            HandoverHost.ReadFor = TimeSpan.Zero;
            Assert.AreEqual("Claude", TerminalHandover.Begin("codex", false));
            StringAssert.DoesNotContain("red door", HandoverHost.Read(Work.Terminal, 0));
            Assert.AreEqual("ChatGPT has read what you did with Claude.", TerminalHandover.Line().Text);
            HandoverHost.ReadFor = TimeSpan.FromMinutes(1);
            _lab.Recompile();
            StringAssert.Contains("red door", HandoverHost.Read(Work.Terminal, 0));
            Assert.AreEqual("ChatGPT has read what you did with Claude and Gemini.", TerminalHandover.Line().Text);
            // An AI that asks for a page of the longer record first: this one is about Claude only, although Gemini is spoken of.
            for (int i = 0; i < 8; i++) _lab.Chat("claude", "ask Gemini? " + new string('x', 900));
            Assert.AreEqual("Claude and Gemini", TerminalHandover.Begin("codex", false));
            StringAssert.DoesNotContain("red door", HandoverHost.Read(Work.Terminal, 1));
            Assert.AreEqual("ChatGPT has read what you did with Claude.", TerminalHandover.Line().Text);
            TerminalHandover.Close();
            HandoverHost.Read(Work.Terminal, 0);
            Assert.IsNull(TerminalHandover.Line(), "the user closed it");
        }
        finally { HandoverHost.ReadFor = readFor; }
    }

    [Test]
    public void TheTerminalsOwnConversation_IsNotReadForItself()
    {
        TimeSpan readFor = HandoverHost.ReadFor;
        try
        {
            TerminalHandover.Begin("codex", false);
            _lab.InTerminal("make the red door");
            _lab.Later();
            TerminalHandover.Begin("claude", false);
            _lab.InTerminal("go on");
            _lab.Recompile();
            _lab.Looks = 0;
            HandoverHost.ReadFor = TimeSpan.Zero;
            StringAssert.Contains("make the red door", HandoverHost.Read(Work.Terminal, 0));
            Assert.AreEqual(1, _lab.Looks);
        }
        finally { HandoverHost.ReadFor = readFor; }
    }

    [Test]
    public void AfterARecompile_AChatThatKnowsIt_ReadsNoOldTerminalAgain()
    {
        FourTerminals();
        Work chat = HandoverHost.Begin("codex", Work.Chat);
        HandoverMessage message = HandoverHost.For(chat);
        StringAssert.Contains("request 1", message.Text);
        _lab.Later();
        HandoverHost.Given(chat, message);
        _lab.Recompile();
        _lab.Looks = 0;
        Assert.AreEqual("", HandoverHost.For(HandoverHost.Current(Work.Chat)).Text);
        Assert.AreEqual(0, _lab.Looks);
        TerminalHandover.Begin("claude", false);   // it is told of the other AI's chat, so this start looks at the old ones
        _lab.InTerminal("the news");
        _lab.Looks = 0;
        string text = HandoverHost.For(HandoverHost.Current(Work.Chat)).Text;
        StringAssert.Contains("the news", text);
        StringAssert.DoesNotContain("request 4", text);
        Assert.AreEqual(1, _lab.Looks);
    }

    [Test]
    public void AResultThatAChatWaitsFor_IsReadHoweverLittleTimeThereIs()
    {
        TimeSpan readFor = HandoverHost.ReadFor;
        try
        {
            TerminalHandover.Begin("claude", false);
            _lab.InTerminal("the long job");
            _lab.Written.Last().Turns[0].End = TurnEnd.Running;
            Work chat = HandoverHost.Begin("codex", Work.Chat);
            HandoverMessage message = HandoverHost.For(chat);
            StringAssert.Contains("the long job", message.Text);
            HandoverHost.Given(chat, message);
            Assert.IsNotEmpty(chat.Unfinished, "its result is still to come");
            _lab.Written.Last().Turns[0].End = TurnEnd.Answered;
            FourTerminals();
            HandoverHost.ReadFor = TimeSpan.Zero;
            string text = HandoverHost.For(HandoverHost.Current(Work.Chat)).Text;
            StringAssert.Contains("the long job", text);
            StringAssert.Contains("request 4", text, "and it takes no time from the newest work");
        }
        finally { HandoverHost.ReadFor = readFor; }
    }

    [Test]
    public void TheSameAiAgainInTheTerminal_ReadsNothing_WhenNoOtherAiWasHere()
    {
        FourTerminals();
        Assert.AreEqual("", TerminalHandover.Begin("claude", false));
        Assert.AreEqual(0, _lab.Looks);
        StringAssert.Contains("request 4", HandoverHost.Read(Work.Terminal, 0), "it can still look it up");
        _lab.Later();
        Assert.AreEqual("Claude", TerminalHandover.Begin("codex", false), "another AI is told");
    }

    /// <summary>A message in the form in which Claude writes it into its own file.</summary>
    private string Typed(string text) => new JObject
    {
        ["type"] = "user", ["message"] = new JObject { ["role"] = "user", ["content"] = text }, ["promptSource"] = "typed", ["turnOrigin"] = "human", ["uuid"] = Guid.NewGuid().ToString(),
        ["parentUuid"] = Guid.NewGuid().ToString(), ["timestamp"] = _lab.Later().ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), ["entrypoint"] = "cli", ["cwd"] = HandoverHost.ProjectFolder(),
    }.ToString(Formatting.None) + "\n";

    /// <summary>The Terminal's program wrote this file; the terminal host keeps our own one current.</summary>
    private DateTime Write(string file, string lines, DateTime? at = null)
    {
        DateTime time = at ?? _lab.Later();
        File.WriteAllText(file, lines);
        File.SetCreationTimeUtc(file, time);
        File.SetLastWriteTimeUtc(file, time);
        File.SetLastWriteTimeUtc(HandoverHost.LiveFile(HandoverHost.Current(Work.Terminal)), _lab.Now.AddMinutes(1));
        return time;
    }
}
