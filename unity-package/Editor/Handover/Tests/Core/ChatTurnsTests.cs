using System;
using System.Collections.Generic;
using System.Linq;
using AgenLink.Handover;
using AgenLink.UserMemory;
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

    private static JObject Item(string json) => MemoryJson.ParseObject(json.Replace('\'', '"'));

    private static JObject[] Chat(params string[] items) => items.Select(Item).ToArray();

    private static readonly string[] Door =
    {
        "{'id':'i1','kind':'user','text':'make the door open','attachments':[{'name':'door.png','kind':'image','path':'x'},{'name':'Door','kind':'unity'}]}",
        "{'id':'i2','kind':'step','status':'fail','tool':'Edit','label':'Changed Door.cs','why':'CS1002: ; expected'}",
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

    /// <summary>The next AI has to ask it again, so it must know the question.</summary>
    [Test]
    public void AQuestionWithoutAnAnswer_IsTold()
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'i want to save the game'}", "{'id':'i2','kind':'text','text':'Two things decide how I build it.'}",
            "{'id':'i3','kind':'question','status':'denied','questions':[{'question':'When should it save?','options':[{'label':'At checkpoints'},{'label':'Every minute'}]},{'question':'How many slots?'}]}",
            "{'id':'i4','kind':'step','status':'fail','tool':'AskUserQuestion','label':'Asked you a question','why':'closed'}", "{'id':'i5','kind':'turn','turn':'i1','status':'stopped'}"), Facts());
        Assert.AreEqual("Two things decide how I build it.\n(asked the user, no answer yet: When should it save? At checkpoints / Every minute)\n(asked the user, no answer yet: How many slots?)", _work.Turns[0].Said);
        Assert.IsEmpty(_work.Turns[0].Failed);
        Assert.AreEqual("i want to save the game", _work.Turns[0].Asked);
    }

    /// <summary>What the AI had found out stands in the words before the last ones, and nobody summed it up.</summary>
    [TestCase("'status':'error','why':'limit','message':'You have hit your limit.'", "Found it: the keys are stored by name.\nNow the console.")]
    [TestCase("'status':'error','message':'Error. Now the console. Try again.'", "Found it: the keys are stored by name.")]
    [TestCase("'status':'stopped'", "Found it: the keys are stored by name.\nNow the console.")]
    [TestCase("'status':'ok'", "Now the console.")]
    public void OnlyAnAnsweredReply_IsTheLastWordsAlone(string end, string said)
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}", "{'id':'i2','kind':'text','text':'Found it: the keys are stored by name.'}", "{'id':'i3','kind':'step','status':'ok','tool':'Edit','label':'Changed KeyRing.cs'}",
            "{'id':'i4','kind':'text','text':'  '}", "{'id':'i5','kind':'text','text':'Now the console.'}", "{'id':'i6','kind':'turn','turn':'i1'," + end + "}"), Facts());
        Assert.AreEqual(said, _work.Turns[0].Said);
    }

    /// <summary>The first line that a command printed can be anything, also a line of a private file. The same goes for code, a web page and another program's tool.</summary>
    [Test]
    public void FailedSteps_OnlyWithAReason_AndNeverWhatACommandPrinted()
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}",
            "{'id':'i2','kind':'step','status':'fail','tool':'Bash','label':'Ran a command','why':'Invoice 114, 14,200 EUR'}", "{'id':'i3','kind':'step','status':'fail','tool':'PowerShell','label':'Ran a command','why':'Invoice 115'}",
            "{'id':'i4','kind':'step','status':'fail','tool':'Patch','label':'Changed 4 files'}", "{'id':'i5','kind':'step','status':'fail','tool':'Edit','label':'Changed Lever.cs','why':'String to replace not found'}",
            "{'id':'j1','kind':'step','status':'fail','tool':'mcp__agenlink__agen_execute_code','label':'Ran code','why':'Invoice 116'}", "{'id':'j2','kind':'step','status':'fail','tool':'WebFetch','label':'Read a web page','why':'Invoice 117'}",
            "{'id':'j3','kind':'step','status':'fail','tool':'mcp__shop__orders','label':'Used shop / orders','why':'Invoice 118'}", "{'id':'j4','kind':'step','status':'fail','tool':'mcp__agenlink__agen_modify_gameobject','label':'Adjusted an object','why':'No layer Water'}",
            "{'id':'i6','kind':'turn','turn':'i1','status':'stopped'}"), Facts());
        Assert.AreEqual("Changed Lever.cs: String to replace not found|Adjusted an object: No layer Water", string.Join("|", _work.Turns[0].Failed));
    }

    [Test]
    public void OfManyFailuresAndRefusals_TheNewestStay_OfAPlanTheNextSteps()
    {
        var items = new List<string> { "{'id':'i1','kind':'user','text':'go'}" };
        for (int i = 0; i < 30; i++)
        {
            items.Add("{'id':'s" + i + "','kind':'step','status':'fail','tool':'Edit','label':'Changed A.cs','why':'number " + i + "'}");
            items.Add("{'id':'a" + i + "','kind':'ask','status':'denied','title':'Delete Cube" + i + "?'}");
        }
        items.Add("{'id':'t','kind':'turn','turn':'i1','status':'stopped','open':[" + string.Join(",", Enumerable.Range(0, 30).Select(i => "'step " + i + "'")) + "]}");
        ChatTurns.Update(_work, Chat(items.ToArray()), Facts());
        WorkTurn t = _work.Turns.Single();
        Assert.AreEqual("20 Changed A.cs: number 10 Changed A.cs: number 29", t.Failed.Count + " " + t.Failed[0] + " " + t.Failed[19]);
        Assert.AreEqual("20 Delete Cube10 Delete Cube29", t.Refused.Count + " " + t.Refused[0] + " " + t.Refused[19]);
        Assert.AreEqual("20 step 0 step 19", t.Open.Count + " " + t.Open[0] + " " + t.Open[19]);
    }

    /// <summary>"The user did not allow: Run a command" would read as if all commands were forbidden, and a no that became a yes is none.</summary>
    [Test]
    public void ARefusal_NamesWhatItWas_AndEndsWhenTheUserAllowsIt()
    {
        var items = new List<string>
        {
            "{'id':'i1','kind':'user','text':'go'}", "{'id':'i2','kind':'ask','status':'denied','title':'Change Player.cs?'}", "{'id':'i3','kind':'ask','status':'denied','title':'Run a command?'}",
            "{'id':'i4','kind':'ask','status':'denied','title':'Run a command: Delete the old scripts?'}", "{'id':'i5','kind':'ask','status':'denied','title':'Delete Wall?'}", "{'id':'i6','kind':'turn','turn':'i1','status':'ok'}",
        };
        ChatTurns.Update(_work, Chat(items.ToArray()), Facts());
        Assert.AreEqual("Change Player.cs|Run a command: Delete the old scripts|Delete Wall", string.Join("|", _work.Turns[0].Refused));
        items.AddRange(new[] { "{'id':'i7','kind':'user','text':'its ok, do it'}", "{'id':'i8','kind':'ask','status':'allowed','title':'Change Player.cs?'}", "{'id':'i9','kind':'ask','status':'denied','title':'Delete Gate?'}",
            "{'id':'j1','kind':'ask','status':'allowed','title':'Delete Gate?'}", "{'id':'j2','kind':'ask','status':'allowed','title':'Delete Tree?'}", "{'id':'j3','kind':'ask','status':'denied','title':'Delete Tree?'}", "{'id':'j4','kind':'turn','turn':'i7','status':'ok'}" });
        ChatTurns.Update(_work, Chat(items.ToArray()), Facts());
        Assert.AreEqual("Run a command: Delete the old scripts|Delete Wall / Delete Tree", string.Join("|", _work.Turns[0].Refused) + " / " + string.Join("|", _work.Turns[1].Refused));
    }

    /// <summary>"Allow for this chat" changes a file without a card, so only the change says that the no is over. A no to deleting a file stays when it was only changed.</summary>
    [TestCase("Change Player.cs?", "Changed", "")]
    [TestCase("Create Player.cs?", "Created", "")]
    [TestCase("Delete Player.cs?", "Removed", "")]
    [TestCase("Delete Player.cs?", "Changed", "Delete Player.cs")]
    [TestCase("Change BigPlayer.cs?", "Changed", "Change BigPlayer.cs")]
    public void ANoToAFile_EndsWhenItWasDoneLaterWithoutACard(string card, string verb, string left)
    {
        string first = "{'id':'i1','kind':'user','text':'go'}|{'id':'i2','kind':'ask','status':'denied','title':'" + card + "'}|{'id':'i3','kind':'turn','turn':'i1','status':'ok'}";
        ChatTurns.Update(_work, Chat(first.Split('|')), Facts());
        Assert.AreEqual(card.TrimEnd('?'), _work.Turns[0].Refused.Single());
        ChatTurns.Update(_work, Chat((first + "|{'id':'i4','kind':'user','text':'ok then do it'}|{'id':'i5','kind':'changes','files':[{'path':'Assets/Player.cs','verb':'" + verb + "'}]}|{'id':'i6','kind':'turn','turn':'i4','status':'ok'}").Split('|')), Facts());
        Assert.AreEqual(left, string.Join("|", _work.Turns[0].Refused));
    }

    /// <summary>AIs give objects by number. After a no they are still there, so Unity knows their names.</summary>
    [TestCase("Delete an object?", "12", "Delete Door")]
    [TestCase("Delete 3 objects?", "12\\n13\\n14", "Delete Door and 2 more")]
    [TestCase("Delete 2 objects?", "13\\n14", "Delete 2 objects")]
    public void RefusedObjectsGivenByNumber_GetTheirNames(string card, string code, string told)
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}", "{'id':'i2','kind':'ask','status':'denied','title':'" + card + "','code':'" + code + "'}"), Facts());
        Assert.AreEqual(told, _work.Turns[0].Refused.Single());
    }

    /// <summary>A yes to one command is no yes to another one that only has the same title.</summary>
    [Test]
    public void ARefusal_StaysWhenOnlyTheTitleIsTheSame()
    {
        const string cards = "{'id':'i1','kind':'user','text':'go'}|{'id':'i2','kind':'ask','status':'denied','title':'Run code inside Unity?','act':'a1'}|{'id':'i3','kind':'ask','status':'allowed','title':'Run code inside Unity?','act':'b2'}|{'id':'i4','kind':'turn','turn':'i1','status':'ok'}";
        ChatTurns.Update(_work, Chat(cards.Split('|')), Facts());
        Assert.AreEqual("Run code inside Unity", _work.Turns[0].Refused.Single());
        ChatTurns.Update(_work, Chat((cards + "|{'id':'i5','kind':'user','text':'now you may'}|{'id':'i6','kind':'ask','status':'allowed','title':'Run code inside Unity?','act':'a1'}").Split('|')), Facts());
        Assert.IsEmpty(_work.Turns[0].Refused);
    }

    [TestCase("mcp__agenlink__agen_create_gameobject", true)]
    [TestCase("Write", true)]
    [TestCase("mcp__agenlink__agen_execute_code", false)]
    [TestCase("mcp__github__get_issue", false)]
    [TestCase("WebFetch", false)]
    [TestCase("Task", false)]
    public void TheReasonOfAFailedStep_IsKeptOnlyForToolsOfTheProject(string tool, bool kept)
    {
        ChatTurns.Update(_work, Chat("{'id':'i1','kind':'user','text':'go'}", "{'id':'i2','kind':'step','status':'fail','tool':'" + tool + "','label':'Did it','why':'No parent Room'}", "{'id':'i3','kind':'turn','turn':'i1','status':'ok'}"), Facts());
        Assert.AreEqual(kept ? "Did it: No parent Room" : "", string.Join("|", _work.Turns[0].Failed));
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
