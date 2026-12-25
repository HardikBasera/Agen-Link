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

/// <summary>Made-up files in the form Antigravity's agy 1.6.4 writes.</summary>
public class GeminiSessionsTests
{
    private SessionLab _lab;
    private string _project, _app;

    [SetUp]
    public void Make()
    {
        _lab = new SessionLab();
        _project = _lab.Project("My Game");
        _app = Path.Combine(_lab.Home, ".gemini", "antigravity-cli");
    }

    [TearDown]
    public void Remove() => _lab.Dispose();

    /// <summary>A conversation and its lines in the program's list of messages.</summary>
    private sealed class Talk
    {
        public readonly string Id = Guid.NewGuid().ToString();
        public readonly List<JObject> Records = new List<JObject>(), Typed = new List<JObject>();
        public string Workspace;
        public int Step;

        public JObject Add(DateTime at, string source, string type, string status, string content)
        {
            var r = new JObject { ["step_index"] = Step++, ["source"] = source, ["type"] = type, ["status"] = status, ["created_at"] = at.ToString("yyyy-MM-ddTHH:mm:ssZ"), ["content"] = content };
            Records.Add(r);
            return r;
        }

        public void Ask(DateTime at, string text)
        {
            var entry = new JObject { ["display"] = text, ["timestamp"] = new DateTimeOffset(at).ToUnixTimeMilliseconds(), ["workspace"] = Workspace };
            if (Typed.Count == 0) Typed.Add((JObject)entry.DeepClone());   // the first one is written twice, once without the id
            entry["conversationId"] = Id;
            if (text.StartsWith("/")) entry["type"] = "slash_command";
            Typed.Add(entry);
            if (text != "/clear" && text != "/exit") Add(at, "USER_EXPLICIT", "USER_INPUT", "DONE", "<USER_REQUEST>\n" + text + "\n</USER_REQUEST>\n<ADDITIONAL_METADATA>\nThe current local time is: now.\n</ADDITIONAL_METADATA>");
        }

        public JObject Say(DateTime at, string text, string status = "DONE") => Add(at, "MODEL", "PLANNER_RESPONSE", status, text);

        /// <param name="results">One status for each call.</param>
        public void Edit(DateTime at, JObject[] calls, params string[] results)
        {
            Say(at, "")["tool_calls"] = new JArray(calls);
            foreach (string status in results) Add(at, "MODEL", "GENERIC", status, "Created file.");
        }

        public static JObject Call(string name, string path, bool overwrite = false)
        {
            var args = new JObject { ["Content"] = "the file's text", ["Path"] = path };
            if (overwrite) args["Overwrite"] = true;
            return new JObject { ["name"] = name, ["args"] = args };
        }
    }

    private Talk Start(string workspace = null) => new Talk { Workspace = workspace ?? _project };

    private void Save(params Talk[] talks)
    {
        foreach (Talk talk in talks) SessionLab.Write(LogOf(talk), talk.Records);
        SessionLab.Write(Path.Combine(_app, "history.jsonl"), talks.SelectMany(t => t.Typed).OrderBy(e => (long)e["timestamp"]));
    }

    private string LogOf(Talk talk) => Path.Combine(_app, "brain", talk.Id, ".system_generated", "logs", "transcript_full.jsonl");

    private string Found(DateTime? from = null, DateTime? to = null, string project = null) => _lab.Found("antigravity", project ?? _project, from, to);

    private List<WorkTurn> Turns() => _lab.Works("antigravity", _project, _lab.At(0), _lab.At(60)).Single().Turns;

    private bool Unreadable()
    {
        bool unreadable;
        Assert.AreEqual(0, AiSessions.For("antigravity", _lab.Home).Find(_project, _lab.At(0), _lab.At(60), out unreadable).Count);
        return unreadable;
    }

    [Test]
    public void OneTurn_GivesMessageAnswerAndFiles()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "make the door open");
        talk.Edit(_lab.At(1), new[] { Talk.Call("write_file", Path.Combine(_project, "Assets", "Door.cs")), Talk.Call("edit_file", Path.Combine(_project, "Assets", "Bad.cs")), Talk.Call("edit_file", Path.Combine(_project, "Assets", "Key.cs")) }, "DONE", "ERROR", "DONE");
        talk.Edit(_lab.At(1), new[] { Talk.Call("edit_file", Path.Combine(_project, "Assets", "Door.cs")), Talk.Call("write_file", Path.Combine(_project, "Assets", "Old.cs"), overwrite: true), Talk.Call("write_file", Path.Combine(_app, "brain", "plan.md")) }, "DONE", "DONE", "DONE");
        talk.Edit(_lab.At(1), new[] { Talk.Call("read_file", Path.Combine(_project, "Assets", "Read.cs")) }, "DONE");
        talk.Say(_lab.At(2), "I changed [Door.cs](file:///C:/Users/someone/My%20Game/Assets/Door.cs).\n```\ncode\n```\nNext I would add the sound.");
        Save(talk);
        WorkTurn turn = Turns().Single();
        Assert.AreEqual(_lab.At(1), turn.At);
        Assert.AreEqual("make the door open", turn.Asked);
        Assert.AreEqual("I changed Door.cs.\n\nNext I would add the sound.", turn.Said);
        Assert.AreEqual(TurnEnd.Answered, turn.End);
        Assert.AreEqual("changed Assets/Key.cs, created Assets/Door.cs, changed Assets/Old.cs", string.Join(", ", turn.Changes.Select(c => c.Verb + " " + c.Name)));
    }

    [Test]
    public void TwoProjectsAndClear()
    {
        Talk mine = Start(), afterClear = Start(), theirs = Start(_lab.Project("My_Game"));
        mine.Ask(_lab.At(1), "first talk");
        mine.Ask(_lab.At(2), "/clear");
        afterClear.Ask(_lab.At(3), "second talk");
        theirs.Ask(_lab.At(4), "theirs");
        Save(mine, afterClear, theirs);
        Assert.AreEqual("second talk | first talk", Found());
        Assert.AreEqual("theirs", Found(project: _lab.Project("My_Game")));
    }

    [Test]
    public void TheChatScriptsAndHelpers_AreLeftOut()
    {
        // They have a log of the same kind, but nobody typed in the Terminal: they are not in the list. The chat has a folder of its own.
        Talk terminal = Start(), helper = Start();
        terminal.Ask(_lab.At(1), "terminal");
        helper.Ask(_lab.At(2), "the helper's task");
        helper.Typed.Clear();
        Save(terminal, helper);
        Assert.AreEqual("terminal", Found());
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
        Assert.AreEqual("today, new answer", Turns().Single().Asked + ", " + Turns().Single().Said);
        Assert.AreEqual("", Found(_lab.At(20), _lab.At(60)));
    }

    [Test]
    public void HowItEnded()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "stopped with Esc");
        JObject stopped = talk.Say(_lab.At(1), "Once upon", "ERROR");
        stopped["error"] = "context canceled by user";
        stopped["error_code"] = 2;
        talk.Ask(_lab.At(2), "failed");
        talk.Say(_lab.At(2), "", "ERROR")["error"] = "something else";
        talk.Ask(_lab.At(3), "limit");
        for (int i = 0; i < 2; i++)
        {
            JObject error = talk.Add(_lab.At(3), "SYSTEM", "ERROR_MESSAGE", "DONE", "");
            error["error"] = "API error (attempt " + i + "): Error 429, Message: You exceeded your current quota";
            error["error_code"] = 429;
        }
        talk.Ask(_lab.At(4), "limit, but then it went on");
        talk.Add(_lab.At(4), "SYSTEM", "ERROR_MESSAGE", "DONE", "")["error_code"] = 429;
        talk.Say(_lab.At(4), "Here I am.");
        talk.Ask(_lab.At(5), "closed while a tool ran");
        talk.Edit(_lab.At(5), new[] { Talk.Call("write_file", Path.Combine(_project, "Assets", "A.cs")) });
        talk.Ask(_lab.At(6), "closed in the middle");
        talk.Say(_lab.At(6), "Half an", "CANCELED");
        Save(talk);
        Assert.AreEqual("Once upon Stopped, | Unknown, | Limit, |Here I am. Answered, | Unknown, |Half an CutOff,".Replace("|", ""), string.Join(" ", Turns().Select(t => t.Said + " " + t.End + ",")));
        Assert.AreEqual(0, Turns().Sum(t => t.Changes.Count));
        Assert.IsTrue(Turns().All(t => t.EndNote == ""), "No time is known and the program's sentence is not ours.");
    }

    [Test]
    public void MessagesTakenBack_AreNotHandedOver()
    {
        // The program goes on writing in the same file and gives the numbers of the steps again.
        Talk talk = Start();
        talk.Ask(_lab.At(1), "one");
        talk.Say(_lab.At(1), "answer one");
        talk.Ask(_lab.At(2), "two, wrong");
        talk.Edit(_lab.At(2), new[] { Talk.Call("write_file", Path.Combine(_project, "Assets", "Wrong.cs")) }, "DONE");
        talk.Say(_lab.At(2), "wrong answer");
        talk.Step = 2;
        talk.Ask(_lab.At(3), "instead");
        talk.Say(_lab.At(3), "better");
        Save(talk);
        Assert.AreEqual("one: answer one, instead: better", string.Join(", ", Turns().Select(t => t.Asked + ": " + t.Said)));
        Assert.AreEqual(0, Turns().Sum(t => t.Changes.Count));
    }

    [Test]
    public void CompactionAndNotesOfTheProgram_AreNoMessages()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "before");
        talk.Add(_lab.At(1), "SYSTEM_SDK", "SYSTEM_MESSAGE", "DONE", "The following is a <SYSTEM_MESSAGE> not actually sent by the user");
        talk.Say(_lab.At(1), "half", "CANCELED");
        talk.Ask(_lab.At(2), "/compact");
        talk.Add(_lab.At(2), "SYSTEM", "CHECKPOINT", "DONE", "# Resuming from a compaction");
        talk.Ask(_lab.At(3), "after");
        Save(talk);
        Assert.AreEqual("before half CutOff, after  Unknown", string.Join(", ", Turns().Select(t => t.Asked + " " + t.Said + " " + t.End)));
    }

    [Test]
    public void DamagedAndDangerousLines_AreSkipped()
    {
        Talk talk = Start();
        talk.Ask(_lab.At(1), "kept");
        Save(talk);
        File.AppendAllText(LogOf(talk), "nonsense\n{\"step_index\":\"x\"}\n{\"step_index\":9}\n{\"half");
        string list = Path.Combine(_app, "history.jsonl"), bad = new JObject { ["display"] = "x", ["timestamp"] = new DateTimeOffset(_lab.At(5)).ToUnixTimeMilliseconds(), ["workspace"] = _project, ["conversationId"] = "..\\..\\elsewhere" }.ToString(Formatting.None);
        File.AppendAllText(list, bad + "\n[]\n{}\n{\"timestamp\":\"soon\"}\n{\"display\":");
        Assert.AreEqual("kept", Found());
    }

    [Test]
    public void AMissingLogOrANewForm_IsUnreadable()
    {
        Assert.IsFalse(Unreadable(), "never used");
        Talk talk = Start();
        talk.Ask(_lab.At(1), "x");
        talk.Say(_lab.At(1), "an answer");
        Save(talk);
        SessionLab.Write(LogOf(talk), talk.Records.Skip(1));
        Assert.IsTrue(Unreadable(), "The AI answered to a message we do not see.");
        File.Delete(LogOf(talk));
        Assert.IsTrue(Unreadable(), "no log");
        File.Delete(Path.Combine(_app, "history.jsonl"));
        Assert.IsTrue(Unreadable(), "conversations, but no list of them");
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
        for (int i = 0; i < 1000; i++)
        {
            talk.Edit(_lab.At(1), new[] { Talk.Call("read_file", "x") });
            talk.Add(_lab.At(1), "MODEL", "GENERIC", "DONE", new string('r', 50000));
        }
        talk.Ask(_lab.At(2), "the newest message");
        Save(talk);
        Assert.Greater(new FileInfo(LogOf(talk)).Length, 50 << 20 - 1);
        Found();   // warm
        Stopwatch watch = Stopwatch.StartNew();
        Assert.AreEqual("the newest message", Found());
        Assert.Less(watch.ElapsedMilliseconds, 500);
    }
}
