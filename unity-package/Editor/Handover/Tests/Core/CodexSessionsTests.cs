using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using AgenLink.Handover;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>Made-up files in the form Codex 0.177.4 writes.</summary>
public class CodexSessionsTests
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

    private sealed class Talk
    {
        public readonly List<JObject> Records = new List<JObject>();
        public string Thread, Rollout;
        public bool Terminal = true;
        private DateTime _start;
        private int _turns;

        public Talk(DateTime start, string cwd, bool terminal = true, JObject more = null)
        {
            _start = start;
            Thread = Rollout = Id(start);
            Terminal = terminal;
            var head = new JObject { ["id"] = Thread, ["timestamp"] = SessionLab.Iso(start), ["cwd"] = cwd, ["originator"] = terminal ? "codex-tui" : "agen-link", ["cli_version"] = "0.177.4", ["source"] = terminal ? "cli" : "vscode" };
            if (terminal) head["thread_source"] = "user";
            head["base_instructions"] = new JObject { ["text"] = new string('i', 18000) };
            if (more != null) head.Merge(more);
            Add(start, "session_meta", head);
        }

        /// <summary>The ids of the program begin with the time.</summary>
        public static string Id(DateTime at)
        {
            string ms = new DateTimeOffset(at).ToUnixTimeMilliseconds().ToString("x12"), rest = Guid.NewGuid().ToString("N");
            return ms.Substring(0, 8) + "-" + ms.Substring(8) + "-7" + rest.Substring(0, 3) + "-8" + rest.Substring(3, 3) + "-" + rest.Substring(6, 12);
        }

        public void Add(DateTime at, string type, JObject payload) =>
            Records.Add(new JObject { ["timestamp"] = SessionLab.Iso(at), ["ordinal"] = Records.Count, ["type"] = type, ["payload"] = payload });

        public void Event(DateTime at, string type, JObject more = null)
        {
            var p = new JObject { ["type"] = type, ["turn_id"] = "turn-" + _turns };
            if (more != null) p.Merge(more);
            Add(at, "event_msg", p);
        }

        public void Item(DateTime at, string type, JObject item)
        {
            item.AddFirst(new JProperty("type", type));
            Event(at, "item_completed", new JObject { ["item"] = item });
        }

        /// <summary>The Terminal gives every message an id of its own, the chat does not.</summary>
        public void Ask(DateTime at, string text, bool? inTerminal = null, bool newTurn = true)
        {
            if (newTurn)
            {
                _turns++;
                Event(at, "task_started");
            }
            Add(at, "response_item", new JObject { ["type"] = "message", ["role"] = "user", ["content"] = new JArray(new JObject { ["type"] = "input_text", ["text"] = text }) });
            var item = new JObject { ["id"] = Id(at), ["content"] = new JArray(new JObject { ["type"] = "text", ["text"] = text, ["text_elements"] = new JArray() }) };
            if (inTerminal ?? Terminal) item["client_id"] = Guid.NewGuid().ToString();
            Item(at, "UserMessage", item);
        }

        public void Say(DateTime at, string text) => Item(at, "AgentMessage", new JObject { ["id"] = "msg", ["content"] = new JArray(new JObject { ["type"] = "Text", ["text"] = text }) });

        public void Edit(DateTime at, string how, string path, string status = "completed", string movedTo = null)
        {
            var change = new JObject { ["type"] = how, ["content"] = "the file's text" };
            if (movedTo != null) change["move_path"] = movedTo;
            Item(at, "FileChange", new JObject { ["id"] = "exec", ["changes"] = new JObject { [path] = change }, ["status"] = status, ["stdout"] = "Success" });
        }

        public void Done(DateTime at, string last, string error = null)
        {
            var more = new JObject { ["last_agent_message"] = last };
            if (error != null) more["error"] = new JObject { ["message"] = "You've hit your usage limit. Try again at 8:34 AM.", ["codex_error_info"] = error };
            Event(at, "task_complete", more);
        }

        public string Name => "rollout-" + _start.ToLocalTime().ToString("yyyy-MM-ddTHH-mm-ss") + "-" + Thread + (Rollout == Thread ? "" : "_" + Rollout) + ".jsonl";
        public string Day => _start.ToLocalTime().ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    private string Save(Talk talk, string home = null)
    {
        string file = Path.Combine(home ?? Path.Combine(_lab.Home, ".codex"), "sessions", talk.Day, talk.Name);
        SessionLab.Write(file, talk.Records);
        return file;
    }

    private string Found(DateTime? from = null, DateTime? to = null, string project = null) => _lab.Found("codex", project ?? _project, from, to);

    private WorkTurn Only() => _lab.Works("codex", _project, _lab.At(0), _lab.At(60)).Single().Turns.Single();

    private bool Unreadable()
    {
        bool unreadable;
        Assert.AreEqual(0, AiSessions.For("codex", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable).Count);
        return unreadable;
    }

    [Test]
    public void OneTurn_GivesMessageAnswerAndFiles()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "make the door open");
        talk.Say(_lab.At(1), "I look at it.");
        talk.Edit(_lab.At(1), "add", Path.Combine(_project, "Assets", "Door.cs"));
        talk.Edit(_lab.At(1), "update", Path.Combine(_project, "Assets", "Door.cs"));
        talk.Edit(_lab.At(1), "update", Path.Combine(_project, "Assets", "Key.cs"));
        talk.Edit(_lab.At(1), "delete", Path.Combine(_project, "Assets", "Old.cs"));
        talk.Edit(_lab.At(1), "update", Path.Combine(_project, "Assets", "A.cs"), movedTo: Path.Combine(_project, "Assets", "B.cs"));
        talk.Edit(_lab.At(1), "update", Path.Combine(_project, "Assets", "Refused.cs"), "declined");
        talk.Edit(_lab.At(1), "update", Path.Combine(_lab.Home, "notes.txt"));
        talk.Say(_lab.At(2), "It opens now.\n~~~\ncode\n~~~\nNext I would add the sound.");
        talk.Done(_lab.At(2), "It opens now.\n~~~\ncode\n~~~\nNext I would add the sound.");
        Save(talk);
        WorkTurn turn = Only();
        Assert.AreEqual(_lab.At(1), turn.At);
        Assert.AreEqual("make the door open", turn.Asked);
        Assert.AreEqual("It opens now.\n\nNext I would add the sound.", turn.Said);
        Assert.AreEqual(TurnEnd.Answered, turn.End);
        Assert.AreEqual("created Assets/Door.cs, changed Assets/Key.cs, deleted Assets/Old.cs, deleted Assets/A.cs, created Assets/B.cs", string.Join(", ", turn.Changes.Select(c => c.Verb + " " + c.Name)));
    }

    [Test]
    public void OtherProjects_AreLeftOut()
    {
        var mine = new Talk(_lab.At(0), _project.ToUpperInvariant());
        var theirs = new Talk(_lab.At(0), _lab.Project("My_Game"));
        mine.Ask(_lab.At(1), "mine");
        theirs.Ask(_lab.At(1), "theirs");
        Save(mine);
        Save(theirs);
        Assert.AreEqual("mine", Found());
        Assert.AreEqual("", Found(project: _lab.Project("My")));
    }

    [Test]
    public void TheChatScriptsHelpersAndReviewers_AreLeftOut()
    {
        var others = new[]
        {
            new Talk(_lab.At(0), _project, terminal: false),
            new Talk(_lab.At(0), _project, more: new JObject { ["source"] = "exec", ["originator"] = "codex_exec" }),
            new Talk(_lab.At(0), _project, more: new JObject { ["source"] = new JObject { ["subagent"] = new JObject { ["thread_spawn"] = new JObject() } }, ["thread_source"] = "subagent", ["parent_thread_id"] = "x" }),
            new Talk(_lab.At(0), _project, more: new JObject { ["thread_source"] = "guardian_review" }),
            new Talk(_lab.At(0), _project, more: new JObject { ["source"] = "vscode", ["originator"] = "Codex Desktop" }),
        };
        foreach (Talk talk in others)
        {
            talk.Ask(_lab.At(1), "not the Terminal");
            talk.Say(_lab.At(1), "an answer");
            Save(talk);
        }
        Assert.IsFalse(Unreadable());
        var terminal = new Talk(_lab.At(0), _project);
        terminal.Ask(_lab.At(1), "terminal");
        Save(terminal);
        Assert.AreEqual("terminal", Found());
    }

    [Test]
    public void AConversationOfTheChatOpenedInTheTerminal_OnlyTheTerminalsMessagesCount()
    {
        var talk = new Talk(_lab.At(0), _project, terminal: false);
        talk.Ask(_lab.At(1), "in the chat");
        talk.Say(_lab.At(1), "chat answer");
        talk.Done(_lab.At(1), "chat answer");
        talk.Ask(_lab.At(2), "in the terminal", inTerminal: true);
        talk.Say(_lab.At(2), "terminal answer");
        talk.Done(_lab.At(2), "terminal answer");
        talk.Ask(_lab.At(3), "in the chat again");
        talk.Records.Last()["payload"]["item"]["client_id"] = null;
        talk.Say(_lab.At(3), "chat answer");
        Save(talk);
        WorkTurn turn = Only();
        Assert.AreEqual("in the terminal, terminal answer", turn.Asked + ", " + turn.Said);
    }

    [Test]
    public void TheFilesDateStandsStill_ButItsMessagesCount()
    {
        var older = new Talk(_lab.At(0), _project);
        older.Ask(_lab.At(1), "first");
        older.Ask(_lab.At(40), "much later");
        var newer = new Talk(_lab.At(10), _project);
        newer.Ask(_lab.At(10), "in between");
        File.SetLastWriteTimeUtc(Save(older), _lab.At(1));
        File.SetLastWriteTimeUtc(Save(newer), _lab.At(10));
        Assert.AreEqual("first, much later | in between", Found(), "The one with the newest message comes first.");
    }

    [Test]
    public void OnlyMessagesOfThatTime_AlsoInAResumedConversation()
    {
        var talk = new Talk(_lab.At(-3000), _project);
        talk.Ask(_lab.At(-3000), "yesterday");
        talk.Say(_lab.At(-3000), "old answer");
        talk.Ask(_lab.At(10), "today");
        talk.Say(_lab.At(10), "new answer");
        talk.Done(_lab.At(10), "new answer");
        talk.Ask(_lab.At(100), "later");
        Save(talk);
        WorkTurn turn = Only();
        Assert.AreEqual("today, new answer", turn.Asked + ", " + turn.Said);
    }

    [Test]
    public void LimitReached_WithTheTimeInOurWords()
    {
        DateTime resets = _lab.At(30);
        Func<double, DateTime, JObject> window = (used, at) => new JObject { ["used_percent"] = used, ["window_minutes"] = 300, ["resets_at"] = new DateTimeOffset(at).ToUnixTimeSeconds() };
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "make it blue");
        talk.Event(_lab.At(1), "token_count", new JObject { ["info"] = null, ["rate_limits"] = new JObject { ["limit_id"] = "codex", ["primary"] = window(100, resets), ["secondary"] = window(40, _lab.At(5000)) } });
        talk.Done(_lab.At(1), null, "usage_limit_exceeded");
        string file = Save(talk);
        Assert.AreEqual(TurnEnd.Limit, Only().End);
        Assert.AreEqual(AiSessions.Until(resets, _lab.At(1)), Only().EndNote);
        Assert.AreEqual("", Only().Said, "The program's sentence is not the AI's words.");

        talk.Records[talk.Records.Count - 2]["payload"]["rate_limits"]["primary"] = null;
        SessionLab.Write(file, talk.Records);
        Assert.AreEqual("Limit ", Only().End + " " + Only().EndNote);

        talk.Records.Last()["payload"]["error"]["codex_error_info"] = new JObject { ["http_connection_failed"] = new JObject() };
        SessionLab.Write(file, talk.Records);
        Assert.AreEqual(TurnEnd.Unknown, Only().End);
    }

    [Test]
    public void Stopped_AlsoWhenTheConversationWasCompactedAfterwards()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "tell a story");
        talk.Say(_lab.At(1), "Once upon a time");
        talk.Event(_lab.At(1), "turn_aborted", new JObject { ["reason"] = "interrupted" });
        talk.Event(_lab.At(2), "task_started");
        talk.Item(_lab.At(2), "ContextCompaction", new JObject { ["id"] = "c" });
        talk.Done(_lab.At(2), null);
        Save(talk);
        WorkTurn turn = Only();
        Assert.AreEqual("Once upon a time Stopped", turn.Said + " " + turn.End);
    }

    [Test]
    public void TypedWhileItWorked_IsAMessageOfItsOwn()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "run it");
        talk.Say(_lab.At(1), "I start.");
        talk.Ask(_lab.At(2), "also make it red", newTurn: false);
        talk.Say(_lab.At(3), "Both done.");
        talk.Done(_lab.At(3), "Both done.");
        Save(talk);
        List<WorkTurn> turns = _lab.Works("codex", _project, _lab.At(0), _lab.At(60)).Single().Turns;
        Assert.AreEqual("run it: I start. Unknown, also make it red: Both done. Answered", string.Join(", ", turns.Select(t => t.Asked + ": " + t.Said + " " + t.End)));
    }

    /// <summary>Continues a file from the end of one of its records on, in a file of its own.</summary>
    private Talk GoneBack(Talk from, int keep, DateTime at, string thread)
    {
        long end = Encoding.UTF8.GetByteCount(string.Concat(from.Records.Take(keep).Select(r => r.ToString(Formatting.None) + "\n")));
        return new Talk(at, _project, more: new JObject { ["history_base"] = new JObject { ["thread_id"] = from.Rollout, ["end_ordinal_exclusive"] = keep, ["end_byte_offset"] = end } }) { Thread = thread };
    }

    [Test]
    public void MessagesTakenBack_AreNotHandedOver()
    {
        var first = new Talk(_lab.At(0), _project);
        first.Ask(_lab.At(1), "one");
        int afterOne = first.Records.Count;
        first.Ask(_lab.At(2), "two");
        int afterTwo = first.Records.Count;
        first.Ask(_lab.At(3), "three, wrong");
        Talk second = GoneBack(first, afterTwo, _lab.At(4), first.Thread);
        second.Ask(_lab.At(4), "four, wrong too");
        Save(first);
        Save(second);
        Assert.AreEqual("four, wrong too | one, two", Found());

        // Back once more, to before "two": the second file is no part of the conversation any more.
        Talk third = GoneBack(first, afterOne, _lab.At(5), first.Thread);
        third.Ask(_lab.At(5), "five");
        Save(third);
        Assert.AreEqual("five | one", Found());
        Assert.AreEqual("one", Found(to: _lab.At(4.5)), "What was taken back later stays taken back.");
    }

    /// <summary>Every start of a Terminal looks through this folder. Opening hundreds of files, of all projects and of later days, takes seconds.</summary>
    [Test]
    public void AFileMadeLater_IsOpenedOnlyWhereItContinuesAnEarlierOne()
    {
        var first = new Talk(_lab.At(0), _project);
        first.Ask(_lab.At(1), "one");
        int afterOne = first.Records.Count;
        first.Ask(_lab.At(2), "two, wrong");
        Talk back = GoneBack(first, afterOne, _lab.At(20), first.Thread), other = new Talk(_lab.At(21), _project);
        back.Ask(_lab.At(20), "instead");
        other.Ask(_lab.At(21), "something else");
        Save(first);
        File.SetCreationTimeUtc(Save(back), _lab.At(20));
        string later = Save(other);
        File.SetCreationTimeUtc(later, _lab.At(21));
        Assert.AreEqual("one", Found(to: _lab.At(10)), "what was taken back later stays taken back");
        using (new FileStream(later, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            bool unreadable;
            Assert.AreEqual(0, AiSessions.For("codex", _lab.Home).Find(_project, _lab.At(-10), _lab.At(-5), out unreadable).Count);
            Assert.IsFalse(unreadable, "the later conversation is not opened");
        }
    }

    [Test]
    public void AForkedConversation_LeavesTheOldOneWhole()
    {
        var first = new Talk(_lab.At(0), _project);
        first.Ask(_lab.At(1), "one");
        int afterOne = first.Records.Count;
        first.Ask(_lab.At(2), "two");
        Talk fork = GoneBack(first, afterOne, _lab.At(3), Talk.Id(_lab.At(3)));
        fork.Ask(_lab.At(3), "in the fork");
        Save(first);
        Save(fork);
        Assert.AreEqual("in the fork | one, two", Found());
    }

    [Test]
    public void OlderVersions_AreReadToo()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Event(_lab.At(1), "user_message", new JObject { ["message"] = "make the door open", ["images"] = new JArray() });
        talk.Event(_lab.At(1), "patch_apply_end", new JObject { ["success"] = true, ["changes"] = new JObject { [Path.Combine(_project, "Assets", "Door.cs")] = new JObject { ["type"] = "add" } } });
        talk.Event(_lab.At(1), "patch_apply_end", new JObject { ["success"] = false, ["changes"] = new JObject { [Path.Combine(_project, "Assets", "Bad.cs")] = new JObject { ["type"] = "add" } } });
        talk.Event(_lab.At(1), "agent_message", new JObject { ["message"] = "It opens now." });
        talk.Done(_lab.At(1), "It opens now.");
        foreach (JObject r in talk.Records) r.Remove("ordinal");
        Save(talk);
        WorkTurn turn = Only();
        Assert.AreEqual("make the door open, It opens now., Answered, created Assets/Door.cs", turn.Asked + ", " + turn.Said + ", " + turn.End + ", " + string.Join(" ", turn.Changes.Select(c => c.Verb + " " + c.Name)));
    }

    [Test]
    public void OnlyAPicture_IsNamedAsOne()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "x");
        talk.Records.Last()["payload"]["item"]["content"] = new JArray(new JObject { ["type"] = "local_image", ["path"] = "C:/x.png" });
        Save(talk);
        Assert.AreEqual("(with a picture)", Found());
    }

    [Test]
    public void ConversationsBroughtInFromOtherPrograms_AreLeftOut()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "x");
        foreach (JObject r in talk.Records.Skip(1)) if (r["payload"]["turn_id"] != null) r["payload"]["turn_id"] = "external-import-turn-1";
        Save(talk);
        Assert.IsFalse(Unreadable());
    }

    [Test]
    public void PackedLockedOrUnknown_IsUnreadable()
    {
        var talk = new Talk(_lab.At(1), _project);
        talk.Ask(_lab.At(1), "x");
        string file = Save(talk);
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.IsTrue(Unreadable(), "locked");
        File.WriteAllBytes(file + ".zst", new byte[] { 0x28, 0xB5, 0x2F, 0xFD, 1, 2, 3 });
        File.Delete(file);
        Assert.IsTrue(Unreadable(), "packed");
        File.Move(file + ".zst", Path.Combine(Path.GetDirectoryName(file), "rollout-2026-01-01T00-00-00-" + Talk.Id(_lab.At(-5000)) + ".jsonl.zst"));
        Assert.IsFalse(Unreadable(), "packed, but from another time");
        talk.Records.Last()["payload"]["item"]["type"] = "HumanMessage";
        talk.Say(_lab.At(1), "an answer");
        Save(talk);
        Assert.IsTrue(Unreadable(), "The AI answered to a message we do not see.");
    }

    [Test]
    public void ItsOwnFolder_IsRespected()
    {
        string own = Path.Combine(_lab.Home, "elsewhere");
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "elsewhere");
        Save(talk, own);
        Assert.AreEqual("", Found());
        AiSessions.Setting = name => name == "CODEX_HOME" ? own : null;
        Assert.AreEqual("elsewhere", Found());
    }

    [Test]
    public void TheProgramKeepsTheFileOpen()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "still open");
        using (var stream = new FileStream(Save(talk), FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            stream.Write(Encoding.UTF8.GetBytes("{\"timestamp\":\"half a li"), 0, 23);
            stream.Flush();
            Assert.AreEqual("still open", Found());
        }
    }

    [Test]
    public void OurOwnText_IsNoMessage()
    {
        string ours = SessionLab.OursOrIgnore();
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), ours);
        talk.Ask(_lab.At(2), ours + "\nmake a door");
        Save(talk);
        Assert.AreEqual("make a door", Found());
    }

    [Test]
    public void FiftyMegabytes_TakeLessThanHalfASecond()
    {
        var talk = new Talk(_lab.At(0), _project);
        talk.Ask(_lab.At(1), "the message");
        string file = Save(talk);
        var filler = new Talk(_lab.At(0), _project);
        filler.Records.Clear();
        for (int i = 0; i < 30; i++)
        {
            filler.Add(_lab.At(1), "response_item", new JObject { ["type"] = "function_call_output", ["output"] = new string('r', 20000) });
            filler.Item(_lab.At(1), "CommandExecution", new JObject { ["aggregated_output"] = new string('s', 20000) });
            filler.Event(_lab.At(1), "token_count", new JObject { ["rate_limits"] = null });
        }
        filler.Say(_lab.At(1), "still working");
        byte[] part = Encoding.UTF8.GetBytes(string.Concat(filler.Records.Select(r => r.ToString(Formatting.None) + "\n")));
        using (var stream = new FileStream(file, FileMode.Append))
            for (int n = 0; n < 50 << 20; n += part.Length) stream.Write(part, 0, part.Length);
        talk.Records.Clear();
        talk.Ask(_lab.At(2), "the newest message");
        File.AppendAllText(file, string.Concat(talk.Records.Select(r => r.ToString(Formatting.None) + "\n")));
        Found();   // warm
        Stopwatch watch = Stopwatch.StartNew();
        Assert.AreEqual("the newest message", Found());
        Assert.Less(watch.ElapsedMilliseconds, 500);
    }
}
