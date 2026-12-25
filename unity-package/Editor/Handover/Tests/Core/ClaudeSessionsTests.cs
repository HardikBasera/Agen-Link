using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using AgenLink.Handover;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>Made-up files in the form Claude Code 2.1.358 writes.</summary>
public class ClaudeSessionsTests
{
    private SessionLab _lab;
    private string _project;

    [SetUp]
    public void Make()
    {
        _lab = new SessionLab();
        _project = _lab.Project("My Game");
    }

    [TearDown]
    public void Remove() => _lab.Dispose();

    /// <summary>One session file; every record hangs on the one before it, as in the real files.</summary>
    private sealed class Talk
    {
        public readonly List<JObject> Records = new List<JObject>();
        public string Cwd, Entry = "cli", Last;
        private int _calls;

        public JObject Add(string type, DateTime at, JObject more, string parent = null)
        {
            string id = Guid.NewGuid().ToString();
            var r = new JObject { ["parentUuid"] = parent ?? Last, ["isSidechain"] = false };
            r["type"] = type;
            foreach (JProperty p in more.Properties()) r[p.Name] = p.Value;
            r["uuid"] = id;
            r["timestamp"] = SessionLab.Iso(at);
            r["entrypoint"] = Entry;
            r["cwd"] = Cwd;
            Records.Add(r);
            Last = id;
            return r;
        }

        public JObject Ask(DateTime at, string text, string parent = null) =>
            Add("user", at, new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = text }, ["origin"] = new JObject { ["kind"] = "human" }, ["promptSource"] = "typed", ["turnOrigin"] = "human" }, parent);

        public JObject Say(DateTime at, string text, string stop = "end_turn", string id = null) => Add("assistant", at, new JObject
        {
            ["message"] = new JObject { ["id"] = id ?? "msg_" + Records.Count, ["role"] = "assistant", ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = text }), ["stop_reason"] = stop },
        });

        public void Edit(DateTime at, string tool, string path, bool fails = false, bool answered = true, bool creates = false)
        {
            string id = "toolu_" + ++_calls;
            Add("assistant", at, new JObject
            {
                ["message"] = new JObject { ["id"] = "msg_" + Records.Count, ["role"] = "assistant", ["stop_reason"] = "tool_use", ["content"] = new JArray(new JObject
                    { ["type"] = "tool_use", ["id"] = id, ["name"] = tool, ["input"] = new JObject { [tool == "NotebookEdit" ? "notebook_path" : "file_path"] = path } }) },
            });
            if (answered) Result(at, id, "done", fails, creates);
        }

        /// <param name="idLast">As Claude writes a failed step and an approved plan: the id stands behind the text.</param>
        public void Result(DateTime at, string id, string text, bool fails = false, bool creates = false, bool idLast = false)
        {
            var block = new JObject();
            if (!idLast) block["tool_use_id"] = id;
            block["type"] = "tool_result";
            block["content"] = text;
            if (fails) block["is_error"] = true;
            if (idLast) block["tool_use_id"] = id;
            Add("user", at, new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = new JArray(block) }, ["toolUseResult"] = new JObject { ["type"] = creates ? "create" : "update", ["content"] = text } });
        }
    }

    private Talk Start(string cwd = null, string entry = "cli") => new Talk { Cwd = cwd ?? _project, Entry = entry };

    private string Save(Talk talk, string id = null)
    {
        string folder = Path.Combine(_lab.Home, ".claude", "projects", ClaudeSessions.FolderName(talk.Cwd)), file = Path.Combine(folder, (id ?? Guid.NewGuid().ToString()) + ".jsonl");
        SessionLab.Write(file, talk.Records);
        return file;
    }

    private string Found(DateTime? from = null, DateTime? to = null, string project = null) => _lab.Found("claude", project ?? _project, from, to);

    [Test]
    public void OneTurn_GivesMessageAnswerAndFiles()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "make the door open");
        talk.Say(_lab.At(1), "I will write it.", "tool_use");
        talk.Edit(_lab.At(1), "Write", Path.Combine(_project, "Assets", "Door.cs"), creates: true);
        talk.Edit(_lab.At(1), "Edit", Path.Combine(_project, "Assets", "Door.cs"));
        talk.Edit(_lab.At(1), "Edit", _project.Replace('\\', '/') + "/Assets/Key.cs");
        talk.Edit(_lab.At(1), "Edit", Path.Combine(_lab.Home, ".claude", "plans", "plan.md"));
        talk.Edit(_lab.At(1), "Edit", Path.Combine(_project, "Assets", "Refused.cs"), fails: true);
        talk.Edit(_lab.At(1), "Edit", Path.Combine(_project, "Assets", "NeverDone.cs"), answered: false);
        talk.Say(_lab.At(2), "It opens now.\n```csharp\nclass Door {}\n```\nNext I would add the sound.");
        Save(talk);
        List<Work> works = _lab.Works("claude", _project, _lab.At(0), _lab.At(60));
        WorkTurn turn = works.Single().Turns.Single();
        Assert.AreEqual(_lab.At(1), turn.At);
        Assert.AreEqual(DateTimeKind.Utc, turn.At.Kind);
        Assert.AreEqual("make the door open", turn.Asked);
        Assert.AreEqual("It opens now.\n\nNext I would add the sound.", turn.Said);
        Assert.AreEqual(TurnEnd.Answered, turn.End);
        Assert.AreEqual("created Assets/Door.cs, changed Assets/Key.cs", string.Join(", ", turn.Changes.Select(c => c.Verb + " " + c.Name)));
        Assert.AreEqual("claude terminal", works[0].Ai + " " + works[0].View);
    }

    [Test]
    public void ALongResultWithTheIdBehindIt_IsNoMessage()
    {
        string longText = new string('e', 900);
        Talk talk = Start();
        talk.Ask(_lab.At(1), "make the door slide");
        talk.Edit(_lab.At(1), "Edit", Path.Combine(_project, "Assets", "Refused.cs"), answered: false);
        talk.Result(_lab.At(1), "toolu_1", longText, fails: true, idLast: true);
        talk.Result(_lab.At(1), "toolu_plan", longText, idLast: true);
        talk.Edit(_lab.At(1), "Edit", Path.Combine(_project, "Assets", "Door.cs"), answered: false);
        talk.Result(_lab.At(1), "toolu_2", longText, idLast: true);
        talk.Edit(_lab.At(1), "Write", Path.Combine(_project, "Assets", "Key.cs"), answered: false);
        talk.Result(_lab.At(1), "toolu_3", longText, creates: true, idLast: true);
        talk.Say(_lab.At(2), "The door slides now.");
        Save(talk);
        WorkTurn turn = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();
        Assert.AreEqual("The door slides now. Answered", turn.Said + " " + turn.End);
        Assert.AreEqual("changed Assets/Door.cs, created Assets/Key.cs", string.Join(", ", turn.Changes.Select(c => c.Verb + " " + c.Name)));
    }

    [Test]
    public void TwoProjectsInOneFolder_AreKeptApart()
    {
        string other = _lab.Project("My_Game");
        Assert.AreEqual(ClaudeSessions.FolderName(_project), ClaudeSessions.FolderName(other));
        Talk mine = Start(), theirs = Start(other);
        mine.Ask(_lab.At(1), "mine");
        theirs.Ask(_lab.At(2), "theirs");
        Save(mine);
        Save(theirs);
        Assert.AreEqual("mine", Found());
        Assert.AreEqual("theirs", Found(project: other));
        Assert.AreEqual("", Found(project: _lab.Project("My-Game")));
    }

    [Test]
    public void FolderName_IsMadeAsClaudeMakesIt()
    {
        Assert.AreEqual("C--Games-My-Game--v1-0--x", ClaudeSessions.FolderName("C:\\Games\\My Game (v1.0)_x\\"));
        Assert.AreEqual("C--Zo---", ClaudeSessions.FolderName("C:/Zo\u00eb \u00fc"));
        Assert.AreEqual("C----", ClaudeSessions.FolderName("C:/\u95e8\u6e38"));
    }

    [Test]
    public void AccentsInTheFolder_AreFound()
    {
        string project = _lab.Project("Zo\u00eb \u95e8 Spiel");
        Talk talk = Start(project);
        talk.Ask(_lab.At(1), "bonjour");
        Save(talk);
        Assert.AreEqual("bonjour", Found(project: project));
    }

    [Test]
    public void ACdInTheConversation_LosesNothing()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "one");
        string file = Save(talk);
        talk.Cwd = Path.Combine(_project, "Assets");
        talk.Ask(_lab.At(2), "two");
        SessionLab.Write(file, talk.Records);
        Assert.AreEqual("one, two", Found());
    }

    [Test]
    public void AGreetingAfterTheRealWork_DoesNotHideIt()
    {
        Talk work = Start(), hello = Start();
        work.Ask(_lab.At(1), "real work");
        work.Say(_lab.At(1), "done");
        hello.Ask(_lab.At(5), "hi");
        Save(work);
        Save(hello);
        Assert.AreEqual("hi | real work", Found());
    }

    [Test]
    public void TheChatAndScripts_AreLeftOut()
    {
        Talk terminal = Start(), chat = Start(entry: "sdk-cli");
        terminal.Ask(_lab.At(1), "terminal");
        chat.Ask(_lab.At(2), "chat");
        chat.Say(_lab.At(2), "chat answer");
        Save(terminal);
        Save(chat);
        Assert.AreEqual("terminal", Found());
        bool unreadable;
        Assert.AreEqual(0, AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(1.5), _lab.At(60), out unreadable).Count);
        Assert.IsFalse(unreadable, "A chat is no unreadable Terminal.");
    }

    [Test]
    public void AChatContinuedInTheTerminal_OnlyTheTerminalsMessagesCount()
    {
        Talk talk = Start(entry: "sdk-cli");
        talk.Ask(_lab.At(1), "in the chat");
        talk.Say(_lab.At(1), "chat answer");
        talk.Entry = "cli";
        talk.Ask(_lab.At(2), "in the terminal");
        talk.Entry = "sdk-cli";
        talk.Ask(_lab.At(3), "in the chat again");
        talk.Say(_lab.At(3), "second chat answer");
        Save(talk);
        Assert.AreEqual("in the terminal", Found());
        Assert.AreEqual("", _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single().Said);
    }

    [Test]
    public void OnlyMessagesOfThatTime_AlsoInAResumedConversation()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(-3000), "yesterday");
        talk.Say(_lab.At(-3000), "old answer");
        talk.Ask(_lab.At(10), "today");
        talk.Say(_lab.At(10), "new answer");
        talk.Ask(_lab.At(100), "later");
        Save(talk);
        Assert.AreEqual("today", Found());
        Assert.AreEqual("new answer", _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single().Said);
    }

    [Test]
    public void Clear_BothConversationsCount()
    {
        Talk before = Start(), after = Start();
        before.Ask(_lab.At(1), "first talk");
        after.Add("user", _lab.At(2), new JObject { ["isMeta"] = true, ["message"] = new JObject { ["role"] = "user", ["content"] = "<local-command-caveat>x</local-command-caveat>" }, ["rowSource"] = "harness" });
        after.Add("user", _lab.At(2), new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = "<command-name>/clear</command-name>\n<command-message>clear</command-message>" }, ["rowSource"] = "local" });
        Save(before);
        string file = Save(after);
        Assert.AreEqual("first talk", Found(), "A new conversation with only /clear in it");
        after.Ask(_lab.At(3), "second talk");
        SessionLab.Write(file, after.Records);
        Assert.AreEqual("second talk | first talk", Found());
    }

    [Test]
    public void OnlyACommandTyped_IsNoUnreadableWork()
    {
        Talk talk = Start();
        talk.Add("user", _lab.At(2), new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = "<command-name>/clear</command-name>" }, ["rowSource"] = "local" });
        Save(talk);
        bool unreadable;
        AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable);
        Assert.IsFalse(unreadable);
    }

    [Test]
    public void AnswersWithoutARecognisedMessage_AreUnreadable()
    {
        Talk talk = Start();
        talk.Add("typed-by-user", _lab.At(1), new JObject { ["words"] = "a new form" });
        talk.Say(_lab.At(1), "an answer");
        Save(talk);
        bool unreadable;
        Assert.AreEqual(0, AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable).Count);
        Assert.IsTrue(unreadable);
        AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(10), _lab.At(60), out unreadable);
        Assert.IsFalse(unreadable, "not in that time");
    }

    [Test]
    public void ALockedFile_IsUnreadable()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "x");
        bool unreadable;
        using (new FileStream(Save(talk), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual(0, AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable).Count);
        Assert.IsTrue(unreadable);
    }

    [Test]
    public void ALockedFile_IsReadAsSoonAsItIsFree()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "x");
        var read = new Dictionary<string, SessionFile>();
        bool unreadable;
        using (new FileStream(Save(talk), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable, read);
        Assert.AreEqual(1, AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable, read).Count);
        Assert.IsFalse(unreadable);
    }

    /// <summary>Whoever asks must know that there may be more, and look again.</summary>
    [Test]
    public void OneOfTwoFilesLocked_IsSaidToo()
    {
        Talk one = Start(), two = Start();
        one.Ask(_lab.At(1), "one");
        two.Ask(_lab.At(2), "two");
        Save(one);
        bool unreadable;
        using (new FileStream(Save(two), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual(1, AiSessions.For("claude", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable).Count);
        Assert.IsTrue(unreadable);
    }

    [Test]
    public void LimitReached_WithTheTimeInOurWords()
    {
        DateTime resets = _lab.At(30);
        Talk talk = Start();
        talk.Ask(_lab.At(1), "make it blue");
        JObject error = talk.Say(_lab.At(1), "You've hit your 5-hour limit", "stop_sequence");
        error["isApiErrorMessage"] = true;
        error["error"] = "rate_limit";
        error["quotaLimits"] = new JObject { ["status"] = "rejected", ["resetsAt"] = new DateTimeOffset(resets).ToUnixTimeSeconds(), ["rateLimitType"] = "five_hour" };
        string file = Save(talk);
        WorkTurn turn = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();
        Assert.AreEqual(TurnEnd.Limit, turn.End);
        Assert.AreEqual(AiSessions.Until(resets, _lab.At(1)), turn.EndNote);
        Assert.AreEqual("", turn.Said, "The program's sentence is not the AI's words.");
        foreach (JToken unknown in new JToken[] { null, new JObject { ["resetsAt"] = null }, new JObject() })
        {
            error["quotaLimits"] = unknown;
            SessionLab.Write(file, talk.Records);
            turn = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();
            Assert.AreEqual("Limit ", turn.End + " " + turn.EndNote);
        }
        error["error"] = "server_error";
        SessionLab.Write(file, talk.Records);
        Assert.AreEqual(TurnEnd.Unknown, _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single().End);
    }

    [Test]
    public void Until_NamesTheDayOnlyWhenItIsAnother()
    {
        var at = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Local);
        Assert.AreEqual("until 15:24", AiSessions.Until(new DateTime(2026, 12, 25, 15, 24, 0, DateTimeKind.Local).ToUniversalTime(), at.ToUniversalTime()));
        Assert.AreEqual("until 27 Dec 15:24", AiSessions.Until(new DateTime(2026, 12, 27, 15, 24, 0, DateTimeKind.Local).ToUniversalTime(), at.ToUniversalTime()));
    }

    [Test]
    public void Stopped_KeepsTheHalfAnswer()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "tell a story");
        talk.Say(_lab.At(1), "Once upon a", null)["isAbortedMidStream"] = true;
        talk.Add("user", _lab.At(1), new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = "[Request interrupted by user]" }) }, ["rowSource"] = "harness" });
        Save(talk);
        WorkTurn turn = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();
        Assert.AreEqual("Once upon a", turn.Said);
        Assert.AreEqual(TurnEnd.Stopped, turn.End);
    }

    [Test]
    public void KilledInTheMiddle_SaysNothingAboutTheEnd()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "one");
        talk.Say(_lab.At(1), "answer one");
        talk.Ask(_lab.At(2), "two");
        Save(talk);
        List<WorkTurn> turns = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns;
        Assert.AreEqual("answer one Answered,  Unknown", string.Join(", ", turns.Select(t => t.Said + " " + t.End)));
    }

    [Test]
    public void MessagesTakenBack_AreNotHandedOver()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "first");
        talk.Say(_lab.At(1), "answer");
        string here = talk.Last;
        talk.Ask(_lab.At(2), "second, wrong");
        talk.Edit(_lab.At(2), "Edit", Path.Combine(_project, "Assets", "Wrong.cs"));
        talk.Say(_lab.At(2), "wrong answer");
        talk.Ask(_lab.At(3), "third, wrong");
        talk.Ask(_lab.At(4), "instead do this", here);
        talk.Say(_lab.At(4), "better");
        string file = Save(talk);
        Assert.AreEqual("first, instead do this", Found());
        Assert.AreEqual(0, _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Sum(t => t.Changes.Count));

        // Gone back and then left without another message: only the traces of /exit hang on the old place.
        talk.Records.RemoveRange(talk.Records.Count - 2, 2);
        talk.Add("user", _lab.At(5), new JObject { ["isMeta"] = true, ["message"] = new JObject { ["role"] = "user", ["content"] = "<local-command-caveat>x</local-command-caveat>" } }, here);
        SessionLab.Write(file, talk.Records);
        Assert.AreEqual("first", Found());

        // Back to before the very first message: both have no parent.
        talk.Ask(_lab.At(6), "from the beginning");
        talk.Records.Last()["parentUuid"] = null;
        SessionLab.Write(file, talk.Records);
        Assert.AreEqual("from the beginning", Found());
    }

    [Test]
    public void ABranch_DoesNotRepeatTheOldMessages()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "shared");
        talk.Say(_lab.At(1), "answer");
        Save(talk);
        talk.Ask(_lab.At(2), "in the branch");
        Save(talk);
        Assert.AreEqual("shared, in the branch", string.Join(", ", _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).SelectMany(w => w.Turns).OrderBy(t => t.At).Select(t => t.Asked)));
    }

    [Test]
    public void Compaction_IsNoMessageAndHidesNothing()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "before");
        talk.Say(_lab.At(1), "answer");
        string last = talk.Last;
        talk.Add("system", _lab.At(2), new JObject { ["subtype"] = "compact_boundary", ["logicalParentUuid"] = last });
        talk.Records.Last()["parentUuid"] = null;
        talk.Add("user", _lab.At(2), new JObject { ["isCompactSummary"] = true, ["message"] = new JObject { ["role"] = "user", ["content"] = "This session is being continued" } });
        talk.Ask(_lab.At(3), "after");
        Save(talk);
        Assert.AreEqual("before, after", Found());
    }

    [Test]
    public void TypedWhileClaudeWorked_IsAMessage()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "run it");
        talk.Say(_lab.At(1), "I start.", "tool_use");
        talk.Add("attachment", _lab.At(2), new JObject { ["attachment"] = new JObject { ["type"] = "queued_command", ["prompt"] = "also make it red", ["commandMode"] = "prompt", ["origin"] = new JObject { ["kind"] = "human" } } });
        talk.Add("attachment", _lab.At(2), new JObject { ["attachment"] = new JObject { ["type"] = "queued_command", ["prompt"] = "a helper has finished", ["commandMode"] = "task-notification", ["origin"] = new JObject { ["kind"] = "task" } } });
        talk.Add("attachment", _lab.At(2), new JObject { ["attachment"] = new JObject { ["type"] = "queued_command", ["prompt"] = "and bigger", ["commandMode"] = "prompt", ["origin"] = null } });
        talk.Add("attachment", _lab.At(2), new JObject { ["attachment"] = new JObject { ["type"] = "total_tokens_reminder", ["text"] = "queued" } });
        talk.Say(_lab.At(3), "Finished.");
        Save(talk);
        Assert.AreEqual("run it, also make it red, and bigger", Found());
    }

    [Test]
    public void CommandsAndProgramTexts()
    {
        Talk talk = Start();
        talk.Add("user", _lab.At(1), new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = "<command-message>fix-door</command-message>\n<command-name>/fix-door</command-name>\n<command-args>the red one</command-args>" }, ["turnOrigin"] = "human" });
        talk.Add("user", _lab.At(2), new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = "<task-notification>helper done</task-notification>" }, ["promptSource"] = "system", ["turnOrigin"] = "task_notification" });
        talk.Add("user", _lab.At(3), new JObject { ["message"] = new JObject { ["role"] = "user", ["content"] = "<bash-input>ls</bash-input>" }, ["rowSource"] = "local" });
        talk.Ask(_lab.At(4), "\n<pasted_content id=\"5\">\npasted\n</pasted_content>\nand this<system-reminder>not mine</system-reminder>");
        Save(talk);
        Assert.AreEqual("/fix-door the red one, pasted\n\nand this", Found());
    }

    [Test]
    public void HelperAgents_AreNoConversation()
    {
        Talk talk = Start(), helper = Start();
        talk.Ask(_lab.At(1), "let a helper do it");
        string file = Save(talk);
        helper.Ask(_lab.At(2), "the helper's task");
        helper.Say(_lab.At(2), "the helper's report");
        foreach (JObject r in helper.Records) r["isSidechain"] = true;
        SessionLab.Write(Path.Combine(file.Substring(0, file.Length - 6), "subagents", "agent-a1.jsonl"), helper.Records);
        SessionLab.Write(file, talk.Records.Concat(helper.Records));   // older versions kept them in the same file
        Assert.AreEqual("let a helper do it", Found());
        Assert.AreEqual("", _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single().Said);
    }

    /// <summary>Cut first, a key at the end would lose its second half, and half a key doesn't look like one.</summary>
    [Test]
    public void LongTexts_AreCleanedBeforeTheyAreCut()
    {
        Func<string, string> secrets = AiSessions.WithoutSecrets;
        string code = new string('x', AgenLink.UserMemory.SecretScrubber.MaxLength - 6);
        AiSessions.WithoutSecrets = t => t.Replace("SECRET", "[removed]").Replace(code, "");
        try
        {
            Talk talk = Start();
            talk.Ask(_lab.At(1), code + " SECRET and more");
            Save(talk);
            Assert.AreEqual("[removed] and more", _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single().Asked);
        }
        finally
        {
            AiSessions.WithoutSecrets = secrets;
        }
    }

    [Test]
    public void EveryTextIsCleaned_OursFirst()
    {
        Func<string, string> ours = AiSessions.WithoutOurs, secrets = AiSessions.WithoutSecrets;
        AiSessions.WithoutOurs = t => t.StartsWith("OURS") ? "" : t.Replace("OURS", "");
        AiSessions.WithoutSecrets = t => t.Replace("SECRET", "[removed]");
        try
        {
            Talk talk = Start();
            talk.Ask(_lab.At(1), "x");
            talk.Records[0]["message"]["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = "my SECRET word" }, new JObject { ["type"] = "text", ["text"] = "OURS: a note" });
            talk.Say(_lab.At(1), "your SECRETOURS");
            talk.Ask(_lab.At(2), "OURS only");
            Save(talk);
            WorkTurn turn = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();
            Assert.AreEqual("my [removed] word|your [removed]", turn.Asked + "|" + turn.Said);
        }
        finally
        {
            AiSessions.WithoutOurs = ours;
            AiSessions.WithoutSecrets = secrets;
        }
    }

    [Test]
    public void TheNamesOfFilesAreCleanedToo()
    {
        Func<string, string> ours = AiSessions.WithoutOurs, secrets = AiSessions.WithoutSecrets;
        AiSessions.WithoutSecrets = t => t.Replace("SECRET", "[removed]");
        try
        {
            Talk talk = Start();
            talk.Ask(_lab.At(1), "x");
            talk.Edit(_lab.At(1), "Write", Path.Combine(_project, "Assets", "SECRET", "Door.cs"), creates: true);
            talk.Edit(_lab.At(1), "Edit", Path.Combine(_project, "Assets", "SECRET", "Door.cs"));
            talk.Say(_lab.At(1), "done");
            Save(talk);
            WorkChange change = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single().Changes.Single();
            Assert.AreEqual("created Assets/[removed]/Door.cs", change.Verb + " " + change.Name);
        }
        finally
        {
            AiSessions.WithoutOurs = ours;
            AiSessions.WithoutSecrets = secrets;
        }
    }

    [Test]
    public void LongTexts_KeepTheirStartAndEnd()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "the log\n" + string.Concat(Enumerable.Repeat("a few words\n", 5000)) + "whats wrong with the second key??");
        talk.Say(_lab.At(1), "my plan\n" + string.Concat(Enumerable.Repeat("some more words\n", 5000)) + "Shall I start with the hit detection?");
        Save(talk);
        WorkTurn turn = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();
        Assert.That(turn.Asked.Length, Is.InRange(HandoverStore.MaxAsked - 100, HandoverStore.MaxAsked));
        Assert.That(turn.Said.Length, Is.InRange(HandoverStore.MaxSaid - 100, HandoverStore.MaxSaid));
        Assert.IsTrue(turn.Asked.StartsWith("the log\na few") && turn.Asked.EndsWith("\na few words\nwhats wrong with the second key??") && turn.Asked.Contains(" ... "), turn.Asked);
        Assert.IsTrue(turn.Said.StartsWith("my plan\nsome") && turn.Said.EndsWith("\nsome more words\nShall I start with the hit detection?") && turn.Said.Contains(" ... "), turn.Said);
    }

    /// <summary>What it had found out stands in the words before the last ones, and nobody summed it up. A code block that never ends hides only its own text.</summary>
    [Test]
    public void AReplyWithoutAnEnd_KeepsAllItsWords()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "the first door does not open anymore");
        talk.Say(_lab.At(1), "Let me look.", "tool_use");
        talk.Say(_lab.At(1), "It opens again.");
        talk.Ask(_lab.At(2), "and the second key?");
        talk.Say(_lab.At(2), "Found it: KeyRing stores the keys by display name.\n```csharp\nkeys.Add(name);", "tool_use");
        talk.Edit(_lab.At(2), "Edit", Path.Combine(_project, "Assets", "KeyRing.cs"));
        talk.Say(_lab.At(2), "Now the console.", "tool_use");
        Save(talk);
        List<WorkTurn> turns = _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Single().Turns;
        Assert.AreEqual("It opens again. | Found it: KeyRing stores the keys by display name. Now the console.", string.Join(" | ", turns.Select(t => string.Join(" ", t.Said.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)))));
        Assert.AreEqual("Assets/KeyRing.cs", turns[1].Changes.Single().Name);
    }

    [Test]
    public void StrangeFilesAndRecords_AreSkipped()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "kept");
        string file = Save(talk), folder = Path.GetDirectoryName(file);
        File.AppendAllText(file, "{\"type\":\"user\",\"message\":7}\n[]\nnonsense\n{\"parentUuid\":{},\"type\":\"user\",\"message\":{\"content\":[1,null,{\"type\":[]}]},\"timestamp\":5}\n{\"parentUuid\":null,\"type\":\"assistant\"}\n{\"half");
        File.Copy(file, file + ".superseded-1");
        File.Copy(file, Path.Combine(folder, "notes.jsonl"));
        File.Copy(file, file.Replace(".jsonl", ".orphaned-1.jsonl"));
        Assert.AreEqual("kept", Found());
        Assert.AreEqual(1, _lab.Works("claude", _project, _lab.At(0), _lab.At(60)).Count);
    }

    [Test]
    public void OurOwnText_IsNoMessage()
    {
        string ours = SessionLab.OursOrIgnore();
        Talk talk = Start();
        talk.Ask(_lab.At(1), ours);
        talk.Ask(_lab.At(2), ours + "\nmake a door");
        Save(talk);
        Assert.AreEqual("make a door", Found());
    }

    [Test]
    public void FiftyMegabytes_TakeLessThanHalfASecond()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "the message");
        for (int i = 0; i < 40; i++) talk.Say(_lab.At(1), "step " + i, "tool_use");
        string file = Save(talk);
        var filler = Start();
        for (int i = 0; i < 25; i++) filler.Result(_lab.At(1), "toolu_x" + i, new string('r', 40000));
        filler.Say(_lab.At(1), "still working", "tool_use");
        filler.Add("attachment", _lab.At(1), new JObject { ["attachment"] = new JObject { ["type"] = "prompt_snapshot", ["text"] = new string('s', 60000) } });
        byte[] part = Encoding.UTF8.GetBytes(string.Concat(filler.Records.Select(r => r.ToString(Newtonsoft.Json.Formatting.None) + "\n")));
        using (var stream = new FileStream(file, FileMode.Append))
            for (int n = 0; n < 50 << 20; n += part.Length) stream.Write(part, 0, part.Length);
        talk.Records.Clear();
        talk.Ask(_lab.At(2), "the newest message");
        using (var stream = new FileStream(file, FileMode.Append))
        {
            byte[] last = Encoding.UTF8.GetBytes(talk.Records[0].ToString(Newtonsoft.Json.Formatting.None) + "\n");
            stream.Write(last, 0, last.Length);
        }
        Found();   // warm
        Stopwatch watch = Stopwatch.StartNew();
        Assert.AreEqual("the newest message", Found());
        Assert.Less(watch.ElapsedMilliseconds, 500);
    }
}
