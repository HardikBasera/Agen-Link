using System;
using System.Collections.Generic;
using System.Linq;
using AgenLink.Handover;
using NUnit.Framework;

/// <summary>
/// The one rule, told as stories. A small stand-in for a project plays them: "c10" means a message in Claude's chat at 10 o'clock.
/// </summary>
public class HandoverRulesTests
{
    private static DateTime At(double hour) => new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc).AddHours(hour);

    private readonly List<Work> _works = new List<Work>();
    private DateTime _line;

    [SetUp]
    public void Clean()
    {
        _works.Clear();
        _line = default;
    }

    private Work Start(string ai, string view = Work.Chat)
    {
        var work = new Work { Id = "work" + (_works.Count + 1000), Ai = ai, View = view };
        _works.Add(work);
        return work;
    }

    private static void Say(Work work, params double[] hours)
    {
        foreach (double hour in hours) work.Turns.Add(new WorkTurn { At = At(hour), Asked = work.Ai + " " + hour });
    }

    /// <summary>What it would be told now, as "ai hour" of every turn, newest work first.</summary>
    private string Told(Work self, bool afterAll = false) =>
        string.Join(" | ", HandoverRules.Plan(_works, _line, self, afterAll).Works.Select(w => string.Join(", ", w.Turns.Select(t => t.Asked)) + (w.Unreadable ? w.Ai + " unreadable" : "")));

    /// <summary>The user sends a message there: what is waiting arrives with it.</summary>
    private void Send(Work self, double hour)
    {
        HandoverPlan plan = HandoverRules.Plan(_works, _line, self);
        if (plan.Waiting) HandoverRules.Accept(self, At(hour), false, plan.Unfinished);
        Say(self, hour);
    }

    private string MayRead(Work self)
    {
        bool declined;
        string text = string.Join(" | ", HandoverRules.MayRead(_works, _line, self, out declined).Select(w => string.Join(", ", w.Turns.Select(t => t.Asked))));
        return declined ? "declined" : text;
    }

    [Test]
    public void Switch_TellsTheOtherAiEverythingSinceNewChat()
    {
        Work claude = Start("claude");
        Say(claude, 9, 10);
        Assert.AreEqual("claude 9, claude 10", Told(Start("codex")));
    }

    [Test]
    public void AfterTheMessage_NothingIsToldTwice()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        Send(chatgpt, 10);
        Assert.AreEqual("", Told(chatgpt));
    }

    [Test]
    public void ThreeAis_TheThirdKnowsBoth()
    {
        Say(Start("claude"), 9);
        Send(Start("codex"), 10);
        Assert.AreEqual("codex 10 | claude 9", Told(Start("antigravity")));
    }

    [Test]
    public void GoingBack_TellsOnlyWhatHappenedMeanwhile()
    {
        Work claude = Start("claude"), chatgpt = Start("codex");
        Say(claude, 9);
        Send(chatgpt, 10);
        Send(chatgpt, 11);
        Assert.AreEqual("codex 10, codex 11", Told(claude));
        Send(claude, 12);
        Assert.AreEqual("claude 12", Told(chatgpt));
    }

    [Test]
    public void SwitchByMistakeAndBack_TellsNothing()
    {
        Work claude = Start("claude");
        Say(claude, 9);
        Start("codex");
        Assert.AreEqual("", Told(claude));
    }

    [Test]
    public void SameAiAfterUnityWasClosed_IsToldInTheChatButNotInTheTerminal()
    {
        Say(Start("claude"), 9);
        Assert.AreEqual("claude 9", Told(Start("claude")));
        Assert.AreEqual("", Told(Start("claude", Work.Terminal)));
        Assert.AreEqual("claude 9", Told(Start("antigravity", Work.Terminal)));
    }

    [Test]
    public void Terminal_IsToldEverythingWhenAnotherAiWorkedLast()
    {
        Say(Start("claude"), 9);
        Say(Start("codex"), 10);
        Assert.AreEqual("codex 10 | claude 9", Told(Start("claude", Work.Terminal)));
        Assert.AreEqual("", Told(Start("codex", Work.Terminal)));
    }

    [Test]
    public void TerminalReadLate_IsNotCalledTheNewest()
    {
        // The Terminal was used at 9, the chat at 10; the Terminal's words are read only now.
        Work chat = Start("claude"), terminal = Start("antigravity", Work.Terminal);
        Say(chat, 10);
        Say(terminal, 9);
        Assert.AreEqual("claude 10 | antigravity 9", Told(Start("codex")));
    }

    [Test]
    public void RunningChat_HearsAboutTheTerminalBesideIt()
    {
        Work chat = Start("claude"), terminal = Start("antigravity", Work.Terminal);
        Send(chat, 9);
        Say(terminal, 10);
        Assert.AreEqual("antigravity 10", Told(chat));
        Send(chat, 11);
        Assert.AreEqual("", Told(chat));
        Say(terminal, 12);
        Assert.AreEqual("antigravity 12", Told(chat));
    }

    [Test]
    public void OtherAiInTheTerminalHidesNothingInTheChat()
    {
        // The critics' case: ChatGPT in the chat, Claude in the Terminal had the last message, the user picks Claude in the chat.
        Say(Start("codex"), 9);
        Say(Start("claude", Work.Terminal), 10);
        Assert.AreEqual("claude 10 | codex 9", Told(Start("claude")));
    }

    [Test]
    public void NewChat_DrawsALine()
    {
        Work claude = Start("claude"), terminal = Start("codex", Work.Terminal);
        Say(claude, 9);
        Say(terminal, 9.5);
        _line = At(10);
        Assert.AreEqual("", Told(Start("claude")));
        Assert.AreEqual("", Told(Start("antigravity")));
        Assert.AreEqual("", MayRead(Start("antigravity")));
        Say(terminal, 11);
        Assert.AreEqual("codex 11", Told(Start("antigravity")), "Work after New chat counts again, the part before it does not.");
    }

    [Test]
    public void NewChatThenWorkThenSwitch_TellsOnlyTheNewWork()
    {
        Say(Start("claude"), 9);
        _line = At(10);
        Say(Start("claude"), 11);
        Assert.AreEqual("claude 11", Told(Start("codex")));
    }

    [Test]
    public void LeftOut_IsNotToldAndNotShownByTheTool()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        HandoverRules.LeaveOut(chatgpt, _line, At(10));
        Assert.AreEqual("", Told(chatgpt));
        Assert.AreEqual("declined", MayRead(chatgpt));
        Say(chatgpt, 11);
        Assert.AreEqual("declined", MayRead(chatgpt));
    }

    [Test]
    public void LeftOut_NewWorkElsewhereIsToldWithoutIt()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        HandoverRules.LeaveOut(chatgpt, _line, At(10));
        Send(chatgpt, 11);
        Say(Start("antigravity", Work.Terminal), 12);
        Assert.AreEqual("antigravity 12", Told(chatgpt));
        Send(chatgpt, 13);
        Assert.AreEqual("antigravity 12", MayRead(chatgpt));
    }

    /// <summary>Told at 10, a "no" at 12, then ChatGPT lost the chat. The new one has the "no", and what the lost one knew waits again.</summary>
    [Test]
    public void LeftOut_AgainAfterALostChat_CoversWhatTheLostOneKnew()
    {
        Say(Start("claude"), 9, 11);
        Work chatgpt = Start("codex");
        chatgpt.LeftOutFrom = At(10);
        chatgpt.LeftOutTo = At(12);
        Assert.AreEqual("claude 9", Told(chatgpt));
        HandoverRules.LeaveOut(chatgpt, _line, At(13));
        Assert.AreEqual("", Told(chatgpt));
        Assert.AreEqual("declined", MayRead(chatgpt));
        Assert.AreEqual("claude 9, claude 11", Told(chatgpt, true));
    }

    [Test]
    public void TellItAfterAll_TellsWhatWasLeftOut()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        HandoverRules.LeaveOut(chatgpt, _line, At(10));
        Say(chatgpt, 11);
        Assert.AreEqual("claude 9", Told(chatgpt, afterAll: true));
        HandoverRules.Accept(chatgpt, At(12), afterAll: true);
        Assert.AreEqual("", Told(chatgpt, afterAll: true));
        Assert.AreEqual("claude 9", MayRead(chatgpt));
    }

    [Test]
    public void LeftOutTwice_TellItAfterAllTellsBoth()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex"), terminal = Start("antigravity", Work.Terminal);
        HandoverRules.LeaveOut(chatgpt, _line, At(10));
        Say(chatgpt, 11);
        Say(terminal, 12);
        HandoverRules.LeaveOut(chatgpt, _line, At(13));
        Assert.AreEqual("antigravity 12 | claude 9", Told(chatgpt, afterAll: true));
    }

    /// <summary>The AI lost its conversation. The chat on screen is still the same, so the new one takes over what was left out.</summary>
    [Test]
    public void LeftOut_StaysLeftOut_WhenTheConversationStartsAnew()
    {
        Say(Start("claude"), 9);
        Work lost = Start("codex");
        HandoverRules.LeaveOut(lost, _line, At(10));
        Say(lost, 11);
        Work anew = Start("codex");
        anew.LeftOutFrom = lost.LeftOutFrom;
        anew.LeftOutTo = lost.LeftOutTo;
        Assert.AreEqual("codex 11", Told(anew));
        Assert.AreEqual("codex 11", MayRead(anew));
        Assert.AreEqual("codex 11 | claude 9", Told(anew, true));
    }

    [Test]
    public void LeftOutThere_IsStillToldElsewhere()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        HandoverRules.LeaveOut(chatgpt, _line, At(10));
        Say(chatgpt, 11);
        Assert.AreEqual("codex 11 | claude 9", Told(Start("antigravity")));
    }

    [Test]
    public void ARefusedMessage_ChangesNothing()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        Assert.AreEqual("claude 9", Told(chatgpt));
        Assert.AreEqual("claude 9", Told(chatgpt));
    }

    [Test]
    public void UnreadableTerminal_IsNamed()
    {
        Work terminal = Start("codex", Work.Terminal);
        terminal.Unreadable = true;
        terminal.Until = At(9);
        Assert.AreEqual("codex unreadable", Told(Start("claude")));
        _line = At(10);
        Assert.AreEqual("", Told(Start("claude")));
    }

    /// <summary>A Terminal that runs and cannot be read must not come back with every message to the chat beside it.</summary>
    [Test]
    public void UnreadableTerminal_ThatStillRuns_IsToldOnceAndOnceMoreAtItsEnd()
    {
        Work terminal = Start("codex", Work.Terminal), chat = Start("claude");
        terminal.Started = At(9);
        terminal.Unreadable = terminal.Running = true;
        terminal.Until = At(10);
        Assert.AreEqual("codex unreadable", Told(chat));
        Send(chat, 10);
        for (int hour = 11; hour < 14; hour++)
        {
            terminal.Until = At(hour);
            Assert.AreEqual("", Told(chat));
            Send(chat, hour);
        }
        terminal.Running = false;
        terminal.Until = At(14);
        Assert.AreEqual("codex unreadable", Told(chat));
        Send(chat, 15);
        Assert.AreEqual("", Told(chat));
    }

    /// <summary>Claude works on something in the Terminal while the user talks to ChatGPT: what came of it must reach ChatGPT too, but only once.</summary>
    [TestCase("Answered")]
    [TestCase("Stopped")]
    [TestCase("Unknown")]
    public void AMessageToldWhileTheAiWorkedOnIt_IsToldOnceMoreWithItsResult(string how)
    {
        var end = (TurnEnd)Enum.Parse(typeof(TurnEnd), how);
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        terminal.Running = true;
        Say(terminal, 9);
        Assert.AreEqual("claude 9", Told(chat));
        Send(chat, 10);
        Assert.AreEqual("", Told(chat));
        Say(Start("antigravity"), 11);
        Assert.AreEqual("antigravity 11", Told(chat));   // other news in between do not end the waiting
        Send(chat, 12);
        Assert.AreEqual("", Told(chat));
        terminal.Turns[0].End = end;
        terminal.Running = end != TurnEnd.Unknown;   // closed in the middle: no last word, but its files are changed
        Assert.AreEqual("claude 9", Told(chat));
        Send(chat, 13);
        Assert.AreEqual("", Told(chat));
        Assert.IsEmpty(chat.Unfinished);
    }

    [Test]
    public void TheResultOfAToldMessage_CanBeLeftOutToo()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        terminal.Running = true;
        Say(terminal, 9);
        Send(chat, 10);
        terminal.Turns[0].End = TurnEnd.Answered;
        HandoverRules.LeaveOut(chat, _line, At(11), HandoverRules.Plan(_works, _line, chat).Unfinished);
        Assert.AreEqual("", Told(chat));
        Assert.AreEqual("declined", MayRead(chat));
        Assert.AreEqual("claude 9", Told(chat, true));
    }

    /// <summary>The "no" is for what is waiting: the end of something told before is news of its own.</summary>
    [Test]
    public void LeavingOutSomethingElse_KeepsWaitingForTheResult()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        terminal.Running = true;
        Say(terminal, 9);
        Send(chat, 10);
        Say(Start("antigravity"), 11);
        HandoverRules.LeaveOut(chat, _line, At(12), HandoverRules.Plan(_works, _line, chat).Unfinished);
        Assert.AreEqual("", Told(chat));
        terminal.Turns[0].End = TurnEnd.Answered;
        Assert.AreEqual("claude 9", Told(chat));
        _line = At(13);   // New chat
        Assert.AreEqual("", Told(chat));
    }

    /// <summary>The second "no" reaches back to the first one, over something that was told in between.</summary>
    [Test]
    public void LeavingOutTwice_KeepsWaitingForWhatWasToldInBetween()
    {
        Say(Start("claude"), 8);
        Work chat = Start("codex"), terminal = Start("claude", Work.Terminal);
        HandoverRules.LeaveOut(chat, _line, At(8.5), HandoverRules.Plan(_works, _line, chat).Unfinished);
        terminal.Running = true;
        Say(terminal, 9);
        Send(chat, 10);
        Say(Start("antigravity"), 11);
        HandoverRules.LeaveOut(chat, _line, At(12), HandoverRules.Plan(_works, _line, chat).Unfinished);
        Assert.AreEqual("", Told(chat));
        Say(Start("antigravity"), 13);
        Send(chat, 14);
        terminal.Turns[0].End = TurnEnd.Answered;
        StringAssert.Contains("claude 9", MayRead(chat), "the tool must not take it from the list without showing it");
        Assert.AreEqual("claude 9", Told(chat));
        Send(chat, 15);
        Assert.AreEqual("", Told(chat));
    }

    /// <summary>Another program has a file of the Terminal's AI for a moment, for example a backup. <see cref="Free"/> ends that.</summary>
    /// <param name="words">The messages in that file; none for all.</param>
    private void Use(Work terminal, params double[] words)
    {
        _inUse = terminal.Turns.Where(t => words.Length == 0 || words.Any(w => t.At == At(w))).ToList();
        terminal.Until = terminal.Turns.Max(t => t.At);
        terminal.Turns.RemoveAll(_inUse.Contains);
        terminal.Gaps = true;
        terminal.Unreadable = terminal.Turns.Count == 0;
    }

    private void Free(Work terminal)
    {
        terminal.Turns = terminal.Turns.Concat(_inUse).OrderBy(t => t.At).ToList();
        terminal.Gaps = terminal.Unreadable = false;
    }

    private List<WorkTurn> _inUse;

    [Test]
    public void WordsThatCouldNotBeRead_AreToldOnceWhenTheyCan()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        Say(terminal, 9);
        Send(chat, 10);
        Say(terminal, 11);
        Use(terminal);
        Assert.AreEqual("claude unreadable", Told(chat));
        Send(chat, 12);
        Assert.AreEqual("", Told(chat), "said once");
        Send(chat, 13);
        Free(terminal);
        Assert.AreEqual("claude 11", Told(chat));
        Send(chat, 14);
        Assert.AreEqual("", Told(chat));
    }

    [Test]
    public void OneOfItsFilesCouldNotBeRead_OnlyThoseWordsAreToldLater()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        Say(terminal, 9, 9.5);
        Use(terminal, 9.5);
        Assert.AreEqual("claude 9", Told(chat));
        Send(chat, 10);
        Assert.AreEqual("", Told(chat), "still in use");
        Free(terminal);
        Assert.AreEqual("claude 9.5", Told(chat));
        Send(chat, 11);
        Assert.AreEqual("", Told(chat));
        Assert.IsEmpty(chat.Unfinished);
    }

    [Test]
    public void AFileInUse_KeepsWaitingForTheResult()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        terminal.Running = true;
        Say(terminal, 9);
        Send(chat, 10);
        Use(terminal);
        Say(Start("antigravity"), 11);
        Send(chat, 12);
        Free(terminal);
        Assert.AreEqual("", Told(chat), "not done yet");
        terminal.Turns[0].End = TurnEnd.Answered;
        Assert.AreEqual("claude 9", Told(chat));
        Send(chat, 13);
        Assert.AreEqual("", Told(chat));
    }

    /// <summary>The "no" holds for words that nobody could read then, and "Tell it after all" brings them too.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void LeftOutWhileItsFileWasInUse_StaysLeftOut(bool toldBefore)
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        Say(terminal, 9);
        Use(terminal);
        if (toldBefore) Send(chat, 10);   // "could not be read"
        HandoverRules.LeaveOut(chat, _line, At(11), HandoverRules.Plan(_works, _line, chat).Unfinished);
        Free(terminal);
        Assert.AreEqual("", Told(chat));
        Assert.AreEqual("declined", MayRead(chat));
        Assert.AreEqual("claude 9", Told(chat, true));
        Say(terminal, 12);
        Assert.AreEqual("claude 12", Told(chat));
    }

    [Test]
    public void ToldAfterAllWhileItsFileWasInUse_TheWordsComeLater()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        Say(terminal, 9);
        HandoverRules.LeaveOut(chat, _line, At(10), HandoverRules.Plan(_works, _line, chat).Unfinished);
        Use(terminal);
        Send(chat, 11);
        HandoverPlan plan = HandoverRules.Plan(_works, _line, chat, true);
        HandoverRules.Accept(chat, At(12), true, plan.Unfinished);
        Free(terminal);
        Assert.AreEqual("claude 9", Told(chat));
        _line = At(13);   // New chat
        Assert.AreEqual("", Told(chat));
    }

    [Test]
    public void LeftOutWhileTheAiWorksOnIt_StaysLeftOutWhenItIsDone()
    {
        Work terminal = Start("claude", Work.Terminal), chat = Start("codex");
        terminal.Running = true;
        Say(terminal, 9);
        HandoverRules.LeaveOut(chat, _line, At(10), HandoverRules.Plan(_works, _line, chat).Unfinished);
        terminal.Turns[0].End = TurnEnd.Answered;
        Assert.AreEqual("", Told(chat));
        Assert.AreEqual("declined", MayRead(chat));
    }

    /// <summary>Random days with "Leave it out" and "Tell it after all": the tool never shows what was left out, and nothing left out is lost.</summary>
    [Test]
    public void RandomDays_LeftOutStaysAwayUntilTheUserSaysSo()
    {
        var random = new Random(815);
        for (int day = 0; day < 5000; day++)
        {
            Clean();
            Work chat = Start("claude"), other = Start("codex", Work.Terminal);
            var leftOut = new HashSet<WorkTurn>();
            for (int step = 1; step < 16; step++)
            {
                List<WorkTurn> waiting = HandoverRules.Plan(_works, _line, chat).Works.SelectMany(w => w.Turns).ToList();
                bool declined;
                switch (random.Next(6))
                {
                    case 0: Say(other, step); break;
                    case 1: other = Start("antigravity", Work.Terminal); Say(other, step); break;
                    case 2:
                        if (waiting.Count == 0) break;
                        HandoverRules.LeaveOut(chat, _line, At(step));
                        leftOut.UnionWith(waiting);
                        break;
                    case 3:
                        if (!HandoverRules.LeftOut(chat)) break;
                        List<WorkTurn> all = HandoverRules.Plan(_works, _line, chat, true).Works.SelectMany(w => w.Turns).ToList();
                        Assert.IsTrue(leftOut.Where(t => t.At > _line).All(all.Contains), "lost on day " + day);
                        HandoverRules.Accept(chat, At(step), true);
                        leftOut.Clear();
                        break;
                    case 4: if (random.Next(4) == 0) _line = At(step); break;
                    default: Send(chat, step); break;
                }
                Assert.IsFalse(HandoverRules.MayRead(_works, _line, chat, out declined).SelectMany(w => w.Turns).Any(leftOut.Contains), "shown on day " + day);
            }
        }
    }

    [Test]
    public void TheTool_NeverShowsTheAskingConversation()
    {
        Work claude = Start("claude");
        Say(claude, 9, 10);
        Assert.AreEqual("", MayRead(claude));
    }

    [Test]
    public void TheTool_ShowsWhatWasToldBefore()
    {
        Say(Start("claude"), 9);
        Work chatgpt = Start("codex");
        Send(chatgpt, 10);
        Assert.AreEqual("claude 9", MayRead(chatgpt));
    }

    [Test]
    public void ClockPutBack_TheNextMessageIsStillTheNewest()
    {
        Work claude = Start("claude");
        Say(claude, 9);
        Assert.AreEqual(At(9).AddMilliseconds(1), HandoverRules.NextTime(At(3), default, _works));
        Assert.AreEqual(At(12).AddMilliseconds(1), HandoverRules.NextTime(At(3), At(12), _works));
        Assert.AreEqual(At(14), HandoverRules.NextTime(At(14), At(12), _works));
    }

    /// <summary>
    /// 10,000 random days: after every message the AI knows all the work since New chat, and is never told a message twice. In half of them
    /// a file of the Terminal is in use at some messages: then its words come with a later one.
    /// </summary>
    [Test]
    public void RandomDays_NothingIsMissedAndNothingIsToldTwice()
    {
        var random = new Random(4711);
        string[] ais = { "claude", "codex", "antigravity" };
        for (int day = 0; day < 10000; day++)
        {
            Clean();
            var known = new Dictionary<Work, HashSet<WorkTurn>>();
            Work chat = Start(ais[random.Next(3)]), terminal = null;
            known[chat] = new HashSet<WorkTurn>();
            for (int step = 1; step < 14; step++)
            {
                DateTime now = At(step);
                switch (random.Next(5))
                {
                    case 0:
                        chat = Start(ais[random.Next(3)]);
                        known[chat] = new HashSet<WorkTurn>();
                        break;
                    case 1:
                        if (random.Next(3) > 0) break;
                        _line = now;
                        chat = Start(chat.Ai);
                        known[chat] = new HashSet<WorkTurn>();
                        break;
                    case 2:
                        if (terminal == null || random.Next(2) == 0) terminal = Start(ais[random.Next(3)], Work.Terminal);
                        Say(terminal, step);
                        break;
                    default:
                        bool inUse = day % 2 == 1 && terminal != null && random.Next(3) == 0;
                        if (inUse) Use(terminal, terminal.Turns.Where(t => random.Next(2) == 0).Select(t => (t.At - At(0)).TotalHours).ToArray());
                        HandoverPlan plan = HandoverRules.Plan(_works, _line, chat);
                        foreach (WorkTurn turn in plan.Works.SelectMany(w => w.Turns)) Assert.IsTrue(known[chat].Add(turn), "told twice on day " + day);
                        if (plan.Waiting) HandoverRules.Accept(chat, now, false, plan.Unfinished);
                        foreach (Work other in _works.Where(w => w != chat))
                            foreach (WorkTurn turn in other.Turns.Where(t => t.At > _line)) Assert.IsTrue(known[chat].Contains(turn), "missed on day " + day);
                        if (inUse) Free(terminal);
                        Say(chat, step);
                        break;
                }
            }
        }
    }
}
