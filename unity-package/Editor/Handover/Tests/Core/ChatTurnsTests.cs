using System;
using System.Collections.Generic;
using System.Linq;
using AgenLink.Handover;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>The Chat's items become the record: words only, each turn read once after it ended.</summary>
public class ChatTurnsTests
{
    private static readonly DateTime Noon = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private readonly Dictionary<string, DateTime> _seen = new Dictionary<string, DateTime>();
    private readonly HashSet<string> _undone = new HashSet<string>();
    private int _clean;
    private Work _work;

    [SetUp]
    public void SetUp()
    {
        _seen.Clear();
        _undone.Clear();
        _clean = 0;
        _work = new Work { Id = "workwork1", Ai = "claude", Started = Noon };
    }

    private ChatFacts Facts(bool busy = false) => new ChatFacts
    {
        Busy = busy, Undone = _undone.Contains, Now = Noon, Zone = TimeZoneInfo.Utc,
        Clean = t => { _clean++; return t.Replace("hunter22", "(a password was left out)"); },
        Time = id => { DateTime at; if (!_seen.TryGetValue(id, out at)) _seen[id] = at = (_work.Started > Noon ? _work.Started : Noon).AddMinutes(1 + _seen.Count); return at; },
        ObjectName = o => (string)o["name"] == "#12" ? "Door" : (string)o["name"],
        File = p => p.StartsWith("Assets/") ? new WorkChange { Name = p, FileTime = Noon, FileSize = 5 } : null,
    };

    private static JObject Item(string json) => JObject.Parse(json.Replace('\'', '"'));

    private static JObject[] Chat(params string[] items) => items.Select(Item).ToArray();

    private static readonly string[] Door =
    {
        "{'id':'i1','kind':'user','text':'make the door open','attachments':[{'name':'door.png','kind':'image','path':'x'},{'name':'Door','kind':'unity'}]}",
        "{'id':'i2','kind':'step','status':'fail','label':'Changed Door.cs','why':'CS1002: ; expected'}",
        "{'id':'i3','kind':'ask','status':'denied','title':'Delete OldDoor?','detail':'secret detail','code':'rm everything'}",
        "{'id':'i4','kind':'text','text':'Here it is:\\n```cs\\nint x;\\n```\\nIt opens now.'}",
        "{'id':'i5','kind':'changes','turn':'i1','objects':[{'id':12,'name':'#12','verb':'Changed'}],'files':[{'path':'Assets/Door.cs','verb':'Created'},{'path':'C:/Users/x/notes.txt','verb':'Changed'}]}",
        "{'id':'i6','kind':'turn','turn':'i1','status':'ok','open':['test it']}",
    };

    [Test]
    public void ATurn_HoldsTheWordsAndNothingElse()
    {
        ChatTurns.Update(_work, Chat(Door), Facts());
        WorkTurn t = _work.Turns.Single();
        Assert.AreEqual("make the door open\n(with the Unity object Door)\n(with door.png)", t.Asked);
        StringAssert.EndsWith("It opens now.", t.Said);
        Assert.AreEqual(TurnEnd.Answered, t.End);
        Assert.AreEqual("Changed Door.cs: CS1002: ; expected", t.Failed.Single());
        Assert.AreEqual("Delete OldDoor", t.Refused.Single());
        Assert.AreEqual("test it", t.Open.Single());
        Assert.AreEqual("Door|created Assets/Door.cs|changed", string.Join("|", t.Changes.Select(c => c.InScene ? c.Name : c.Verb + " " + c.Name)) + "|" + t.Changes[0].Verb);
        Assert.AreEqual(5, t.Changes[1].FileSize);
        string all = string.Join(" ", new[] { t.Asked, t.Said }.Concat(t.Failed).Concat(t.Refused).Concat(t.Changes.Select(c => c.Name)));
        StringAssert.DoesNotContain("secret detail", all);
        StringAssert.DoesNotContain("rm everything", all);
        StringAssert.DoesNotContain("Users", all, "a file outside the project is left out");
    }

    [Test]
    public void AnEndedTurn_IsReadOnce_AndOnlyUndoneChanges()
    {
        ChatTurns.Update(_work, Chat(Door), Facts());
        int cleaned = _clean;
        _undone.Add("i1");
        Assert.IsEmpty(ChatTurns.Update(_work, Chat(Door), Facts()));
        Assert.AreEqual(cleaned, _clean, "nothing is cleaned twice");
        Assert.IsTrue(_work.Turns[0].Undone);
    }

    [Test]
    public void ARunningTurn_IsReadAgainUntilItEnds_AndKeepsItsTime()
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}"), Facts(true));
        Assert.AreEqual(TurnEnd.Running, _work.Turns[0].End);
        DateTime at = _work.Turns[0].At;
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}", "{'id':'i2','kind':'text','text':'Done.'}", "{'id':'i3','kind':'turn','turn':'i1','status':'stopped'}"), Facts());
        Assert.AreEqual(TurnEnd.Stopped, _work.Turns[0].End);
        Assert.AreEqual("Done.", _work.Turns[0].Said);
        Assert.AreEqual(at, _work.Turns[0].At);
    }

    [Test]
    public void WithoutAnEnd_AndNotRunning_ItWasCutOff()
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}"), Facts());
        Assert.AreEqual(TurnEnd.CutOff, _work.Turns[0].End);
    }

    [TestCase("limit", "2026-12-25T15:24:00Z", "Limit", "until 15:24")]
    [TestCase("limit", "2026-12-27T15:24:00Z", "Limit", "until 27 Dec 15:24")]
    [TestCase("limit", "", "Limit", "")]
    [TestCase("signin", "", "SignedOut", "")]
    [TestCase("offline", "", "NoConnection", "")]
    [TestCase("stopped", "", "CutOff", "")]
    [TestCase("", "", "Failed", "")]
    public void AnError_SaysWhy(string why, string until, string end, string note)
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}", "{'id':'i2','kind':'text','text':'You have hit your limit.'}",
            "{'id':'i3','kind':'turn','turn':'i1','status':'error','why':'" + why + "','until':'" + until + "','message':'You have hit your limit. It resets later.'}"), Facts());
        Assert.AreEqual(end, _work.Turns[0].End.ToString());
        Assert.AreEqual(note, _work.Turns[0].EndNote);
        Assert.AreEqual("", _work.Turns[0].Said, "the program's error is not the AI's words");
    }

    [Test]
    public void AnswersToTheAisQuestions_AreTheUsersWords()
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'make a door'}",
            "{'id':'i2','kind':'question','status':'allowed','questions':[{'question':'Which colour?'},{'question':'How big?'}],'answers':{'Which colour?':'red'}}"), Facts());
        Assert.AreEqual("make a door\n(answered \"Which colour?\" with \"red\")", _work.Turns[0].Asked);
    }

    [Test]
    public void MessagesFromBeforeTheRecordWasDeleted_AreNotRecordedAgain()
    {
        ChatTurns.Update(_work, Chat(Door), Facts());
        _work.Turns.Clear();
        _work.Started = Noon.AddHours(1);
        ChatTurns.Update(_work, Chat(Door.Concat(new[] { "{'id':'i7','kind':'user','text':'new'}" }).ToArray()), Facts());
        Assert.AreEqual("new", _work.Turns.Single().Asked);
        Assert.GreaterOrEqual(_work.Turns[0].At, _work.Started);
    }

    [Test]
    public void TextsAreCleaned_AlsoNames()
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'use hunter22','attachments':[{'name':'hunter22','kind':'unity'}]}",
            "{'id':'i2','kind':'changes','turn':'i1','objects':[{'id':0,'name':'Cube1','verb':'Added'}],'files':[{'path':'Assets/hunter22.txt','verb':'Created'}]}"), Facts());
        WorkTurn t = _work.Turns.Single();
        Assert.AreEqual("use (a password was left out)\n(with the Unity object (a password was left out))", t.Asked);
        Assert.AreEqual("Cube1", t.Changes[0].Name);
        Assert.AreEqual("Assets/(a password was left out).txt", t.Changes[1].Name);
    }

    [Test]
    public void TwoHundredTurns_AreFast()
    {
        var items = new List<string>();
        for (int i = 0; i < 200; i++)
        {
            items.Add("{'id':'i" + i * 3 + "','kind':'user','text':'" + new string('a', 400) + "'}");
            items.Add("{'id':'i" + (i * 3 + 1) + "','kind':'text','text':'" + new string('b', 2000) + "'}");
            items.Add("{'id':'i" + (i * 3 + 2) + "','kind':'turn','turn':'i" + i * 3 + "','status':'ok'}");
        }
        JObject[] chat = Chat(items.ToArray());
        var watch = System.Diagnostics.Stopwatch.StartNew();
        ChatTurns.Update(_work, chat, Facts());
        ChatTurns.Update(_work, chat, Facts());
        Assert.AreEqual(200, _work.Turns.Count);
        Assert.Less(watch.ElapsedMilliseconds, 300);
    }
}
