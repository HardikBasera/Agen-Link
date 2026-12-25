using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgenLink.Chat;
using AgenLink.UserMemory;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine.UIElements;

namespace AgenLink.Handover.Tests
{
    /// <summary>
    /// The Chat's side of the handover, with the real host in a folder of its own. The chat helper is a stand-in: these tests send
    /// its events. The user's own record is never read or written.
    /// </summary>
    public class ChatRecordTests
    {
        private sealed class TurnAround : IKeyProtector
        {
            public string Name => "test";
            public bool Available => true;
            public Func<bool> DiskFull;
            public byte[] Protect(byte[] key) => DiskFull() ? throw new IOException("disk full") : key.Select(b => (byte)~b).ToArray();
            public byte[] Unprotect(byte[] wrapped) => wrapped.Select(b => (byte)~b).ToArray();
        }

        private static readonly string[] Keys =
        {
            "AgenLink.Handover.chat", "AgenLink.Handover.terminal", "AgenLink.Handover.Seen", "AgenLink.Handover.Sent", "AgenLink.Chat.Kept.claude", "AgenLink.Chat.Kept.codex",
            "AgenLink.Chat.Kept.antigravity", "AgenLink.Chat.Cli", "AgenLink.Handover.NewChat", "AgenLink.Handover.AfterAll", "AgenLink.Handover.Switched",
        };

        private readonly Dictionary<string, string> _before = new Dictionary<string, string>();
        private string _top, _real;
        private string[] _realFiles;
        private Func<string> _root, _project, _restore;
        private Func<DateTime> _clock;
        private Func<IKeyProtector> _protector;
        private Func<string, IAiSessions> _sessions;
        private DateTime _now;
        private bool _diskFull;

        private ChatModel _model;
        private ChatRecord _record;
        private Action _changed;

        [SetUp]
        public void SetUp()
        {
            foreach (string key in Keys) { _before[key] = SessionState.GetString(key, ""); SessionState.EraseString(key); }
            SessionState.EraseInt("AgenLink.Handover.Stopped");
            _root = HandoverHost.Root; _project = HandoverHost.ProjectFolder; _clock = HandoverHost.Clock; _protector = HandoverHost.Protector; _sessions = HandoverHost.Sessions;
            _real = _root();
            _realFiles = Files(_real);
            _top = Path.Combine(Path.GetTempPath(), "agenlink-record-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_top, "My Game", "Assets"));
            _now = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
            _restore = ChatHostLauncher.RestoreRoot;
            ChatHostLauncher.RestoreRoot = () => Path.Combine(_top, "chat");
            HandoverHost.Root = () => Path.Combine(_top, "handover");
            HandoverHost.ProjectFolder = () => Path.Combine(_top, "My Game");
            HandoverHost.Clock = () => _now;
            HandoverHost.Protector = () => new TurnAround { DiskFull = () => _diskFull };
            _diskFull = false;
            HandoverHost.Sessions = ai => null;
            HandoverHost.Forget();
            Start("claude");
        }

        [TearDown]
        public void TearDown()
        {
            HandoverHost.Changed -= _changed;
            ChatHostLauncher.RestoreRoot = _restore;
            HandoverHost.Root = _root; HandoverHost.ProjectFolder = _project; HandoverHost.Clock = _clock; HandoverHost.Protector = _protector; HandoverHost.Sessions = _sessions;
            HandoverHost.Forget();
            foreach (KeyValuePair<string, string> k in _before) if (k.Value.Length > 0) SessionState.SetString(k.Key, k.Value); else SessionState.EraseString(k.Key);
            Directory.Delete(_top, true);
        }

        private static string[] Files(string folder) => string.IsNullOrEmpty(folder) || !Directory.Exists(folder) ? new string[0] : Directory.GetFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray();

        /// <summary>A chat window that connects: wired as the Chat's view does it.</summary>
        private void Start(string ai)
        {
            if (_changed != null) HandoverHost.Changed -= _changed;
            SessionState.SetString("AgenLink.Chat.Cli", ai);
            _model = new ChatModel();
            _record = new ChatRecord(_model);
            _changed = _record.Changed;
            HandoverHost.Changed += _changed;
            _model.Reset = _record.Opened;
            _model.ItemChanged = (item, isNew) => { if (isNew) _record.Item(item); };
        }

        private void Snapshot(string ai, params string[] items) =>
            _model.Apply(("{'t':'snapshot','session':{'phase':'ready','cli':'" + ai + "','conversation':'c-" + ai + "'},'items':[" + string.Join(",", items) + "]}").Replace('\'', '"'));

        private void Item(string json) => _model.Apply("{\"t\":\"item\",\"item\":" + json.Replace('\'', '"') + "}");

        private static string User(string id, string text) => "{'id':'" + id + "','kind':'user','text':'" + text + "'}";
        private static string End(string id, string turn, string status = "ok") => "{'id':'" + id + "','kind':'turn','turn':'" + turn + "','status':'" + status + "'}";

        private void Say(string id, string text, string turn, string status = "ok")
        {
            _now = _now.AddMinutes(1);
            Item(User(id, text));
            _now = _now.AddMinutes(1);
            Item(End(turn, id, status));
        }

        /// <summary>As the user picks another AI: the chat is left and the new helper starts, with the earlier chat if there is one.</summary>
        private ChatView.HelperStart Switch(string to)
        {
            _record.Leave();
            SessionState.SetString("AgenLink.Chat.Cli", to);
            _model.Clear();
            ChatView.HelperStart back = _record.Back(to);
            Snapshot(to, back == null ? new string[0] : back.Items.Select(i => i.ToString()).ToArray());
            return back;
        }

        private JObject Send()
        {
            var command = new JObject { ["t"] = "send", ["text"] = "next" };
            _record.Sending(command);
            return command;
        }

        private static Work Chat => HandoverHost.Current(Work.Chat);

        [Test]
        public void Switch_TellsTheNextAi_OnceTheMessageCarriedIt()
        {
            Snapshot("claude");
            Say("i1", "make the door open", "i2");
            Switch("codex");
            Assert.IsTrue(_record.Message.Waiting);
            Assert.AreEqual("Claude", _record.Message.From);
            Assert.AreEqual("make the door open", _record.Message.LastAsked);

            JObject command = Send();
            Assert.AreEqual("Claude", (string)command["handover"]["from"]);
            StringAssert.Contains("make the door open", (string)command["handover"]["text"]);
            Item(User("i1", "next"));
            Assert.IsTrue(_record.Message.Waiting, "only the item of the summary proves that it arrived");
            Item("{'id':'i2','kind':'handover','from':'Claude','text':'x'}");
            Assert.IsFalse(_record.Message.Waiting);
            Assert.AreEqual((string)command["handover"]["text"], Chat.Given);
            Assert.AreEqual("codex", Chat.Ai);
            Item(End("i3", "i1"));
            Assert.AreEqual("next", Chat.Turns.Single().Asked);
        }

        /// <summary>"thanks" reminds nobody of what the work was about.</summary>
        [Test]
        public void TheEmptyChat_ShowsTheLastRequestThatSaysSomething()
        {
            Snapshot("claude");
            Say("i1", "make the door open", "i2");
            Say("i3", "thanks", "i4");
            Switch("codex");
            Assert.AreEqual("Claude: make the door open", _record.Message.LastAi + ": " + _record.Message.LastAsked);
        }

        [Test]
        public void GoingBack_BringsTheChatBack_AndTellsOnlyWhatHappenedMeanwhile()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            string claude = Chat.Id;
            Assert.IsNull(Switch("codex"));
            Send();
            Say("i1", "make it red", "i2");
            Item("{'id':'i3','kind':'handover','from':'Claude','text':'x'}");

            ChatView.HelperStart back = Switch("claude");
            Assert.AreEqual("c-claude", back.Conversation);
            Assert.AreEqual("make a door", (string)back.Items[0]["text"]);
            Assert.AreEqual(claude, Chat.Id);
            Assert.AreEqual("ChatGPT", _record.Message.From);
            StringAssert.Contains("make it red", _record.Message.Text);
            StringAssert.DoesNotContain("make a door", _record.Message.Text);
            Assert.AreEqual(1, Chat.Turns.Count, "nothing is recorded twice");
        }

        [Test]
        public void NewChat_DrawsALine_AndForgetsTheOtherChats()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            _model.Apply("{\"t\":\"clear\",\"why\":\"new\"}");
            Assert.IsFalse(_record.Message.Waiting);
            Assert.IsNull(Switch("claude"), "Claude starts fresh too");
            Assert.IsFalse(_record.Message.Waiting);
        }

        /// <summary>A chat helper from before an update gives no reason, or one that is not known here.</summary>
        [TestCase("{\"t\":\"clear\"}")]
        [TestCase("{\"t\":\"clear\",\"why\":\"\"}")]
        [TestCase("{\"t\":\"clear\",\"why\":\"Account\"}")]
        public void AClearedChat_IsANewChat_UnlessTheAccountChanged(string clear)
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            _model.Apply(clear);
            Assert.IsFalse(_record.Message.Waiting);
            Assert.IsNull(Switch("claude"), "Claude starts fresh too");
            Assert.IsFalse(_record.Message.Waiting);
        }

        /// <summary>Between the click and the helper's answer scripts can recompile, or the user goes on to another AI at once.</summary>
        [Test]
        public void NewChat_IsRememberedUntilTheChatIsEmpty()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            _record.NewChat();
            HandoverHost.Forget();   // what a recompile does to every static
            Start("claude");
            Snapshot("claude", User("i1", "make a door"), End("i2", "i1"));   // the helper has not come to it yet
            Assert.AreEqual(1, Chat.Turns.Count);
            HandoverHost.Forget();
            Start("claude");
            Snapshot("claude");
            Assert.IsFalse(_record.Message.Waiting);
            Assert.IsNull(Switch("codex"));
            Assert.IsFalse(_record.Message.Waiting);

            Say("i1", "make a wall", "i2");
            _record.NewChat();
            Assert.IsNull(Switch("claude"));
            Assert.IsFalse(_record.Message.Waiting);
            Assert.IsNull(Switch("codex"), "a closed chat is not kept");
        }

        [Test]
        public void NewChat_ThatWasRefused_ClosesNothingOnceTheChatGoesOn()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            _record.NewChat();
            Send();
            Say("i3", "make a wall", "i4");
            Switch("codex");
            StringAssert.Contains("make a door", _record.Message.Text);
        }

        [Test]
        public void NewChat_WithAFullDisk_TellsNothingEither()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            _diskFull = true;   // the line under the old work cannot be written
            _model.Apply("{\"t\":\"clear\",\"why\":\"new\"}");
            Switch("codex");
            Assert.IsFalse(_record.Message.Waiting);
            HandoverHost.Forget();
            Start("codex");
            Snapshot("codex");
            Assert.IsFalse(_record.Message.Waiting, "also after a recompile");
        }

        [Test]
        public void SigningIn_StartsANewChat_ThatIsToldTheOldOne()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            string first = Chat.Id;
            _model.Apply("{\"t\":\"clear\",\"why\":\"account\"}");
            Assert.AreNotEqual(first, Chat.Id);
            Assert.IsTrue(_record.Message.Waiting && _record.Message.SameAi);
        }

        [Test]
        public void ARefusedMessage_LeavesEverythingWaiting()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Send();
            _record.Rejected();
            Assert.IsTrue(_record.Message.Waiting);
            Assert.IsFalse(_record.Failed);
            Assert.AreEqual("", Chat.Given);
        }

        [Test]
        public void WhenItDidNotArrive_ItSaysSo_AndTheNextMessageCarriesItAgain()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Send();
            Say("i1", "next", "i2");
            Assert.IsTrue(_record.Failed);
            Assert.IsTrue(_record.Message.Waiting);
            Assert.IsNotNull(Send()["handover"]);
            Assert.IsFalse(_record.Failed);
        }

        [Test]
        public void WhenItDidNotArrive_ItCanBeSeenAndLeftOut()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Send();
            var line = new HandoverLine(_model, _record);
            _record.Redraw = line.Draw;
            Say("i1", "next", "i2");
            Assert.AreEqual("ChatGPT didn't get the summary. OpenAI gets it with your next message.", line.Line.text);
            Assert.IsTrue(ChatUpdate.Shown(line.SeeButton) && ChatUpdate.Shown(line.LeaveButton) && !ChatUpdate.Shown(line.TellButton));
            line.Toggle();
            StringAssert.Contains("make a door", TextOf(line.Details));

            _record.LeaveOut();
            Assert.IsNull(Send()["handover"]);
            Assert.AreEqual("ChatGPT doesn't know about your work with Claude.", line.Line.text);
        }

        /// <summary>What didn't arrive was deleted. Something new that waits later has not failed.</summary>
        [Test]
        public void WhenItDidNotArrive_AndWasDeleted_TheNextSummaryIsAnOrdinaryOne()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Send();
            Say("i1", "next", "i2");
            Assert.IsTrue(_record.Failed);
            HandoverHost.DeleteRecord();
            Assert.IsFalse(_record.Failed);
        }

        [Test]
        public void LeavingItOut_AndTellingItAfterAll()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            _record.LeaveOut();
            Assert.IsFalse(_record.Message.Waiting);
            Assert.AreEqual("Claude", _record.Left.From);
            Assert.IsNull(Send()["handover"]);
            _record.TellAfterAll();
            Assert.IsTrue(_record.Message.Waiting && _record.Message.AfterAll);
            Send();
            Item(User("i1", "next"));
            Item("{'id':'i2','kind':'handover','from':'Claude','text':'x'}");
            Assert.IsFalse(HandoverRules.LeftOut(Chat));
            Assert.IsFalse(_record.Left.Waiting);
        }

        /// <summary>The user said yes in one chat and went on to another, in which it is still left out.</summary>
        [Test]
        public void TellingItAfterAll_IsForThatChatOnly()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            _record.LeaveOut();
            Say("i1", "hello", "i2");
            Switch("antigravity");
            _record.LeaveOut();
            _record.TellAfterAll();
            StringAssert.Contains("make a door", _record.Message.Text);
            Assert.IsNotNull(Switch("codex"));
            StringAssert.DoesNotContain("make a door", _record.Message.Text);
            JObject command = Send();
            StringAssert.DoesNotContain("make a door", command["handover"] == null ? "" : (string)command["handover"]["text"]);
        }

        /// <summary>The yes counts until a message has carried it, as everything else about the chat does.</summary>
        [Test]
        public void TellingItAfterAll_SurvivesARecompileAndALostConversation()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            _record.LeaveOut();
            Say("i1", "hello", "i2");
            _record.TellAfterAll();
            string[] onScreen = { User("i1", "hello"), End("i2", "i1") };

            HandoverHost.Forget();   // what a recompile does to every static
            Start("codex");
            Snapshot("codex", onScreen);
            Assert.IsTrue(_record.Message.Waiting && _record.Message.AfterAll);
            StringAssert.Contains("make a door", _record.Message.Text);

            _model.Apply(("{'t':'snapshot','lost':true,'session':{'phase':'ready','cli':'codex'},'items':[" + string.Join(",", onScreen) + "]}").Replace('\'', '"'));
            StringAssert.Contains("make a door", (string)Send()["handover"]["text"]);
            Item(User("i3", "next"));
            Item("{'id':'i4','kind':'handover','from':'Claude','text':'x'}");
            Assert.IsFalse(_record.Message.Waiting || _record.Left.Waiting);
        }

        /// <summary>Deleted, or switched off, while a summary was on its way: it was told, but nothing of it is kept again.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void ASummaryThatArrivesAfterDeleting_IsNotKept(bool delete)
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Chat.Notes.Add("no real id");
            Switch("codex");
            Send();
            _now = _now.AddMinutes(1);
            Item(User("i1", "next"));
            HandoverMessage onItsWay = _record.Message;
            Assert.IsTrue(onItsWay.Waiting && onItsWay.Notes.Contains("no real id"));
            HandoverHost.Changed -= _changed;   // no chat on screen that could do it
            if (delete) HandoverHost.DeleteRecord(); else HandoverHost.On = false;
            Assert.AreEqual("", SessionState.GetString("AgenLink.Handover.Sent", ""), "not in the Editor's memory either");
            if (!delete) Assert.AreEqual("", SessionState.GetString("AgenLink.Chat.Kept.claude", ""));
            Work work = Chat ?? HandoverHost.Begin("codex", Work.Chat);
            HandoverHost.Given(work, onItsWay);
            Assert.AreNotEqual(default(DateTime), work.Told);
            Assert.AreEqual("", work.Given);
            CollectionAssert.DoesNotContain(work.Notes, "no real id");
            if (!delete) Assert.IsEmpty(Files(_top).Where(f => f.EndsWith(".bin")));
            HandoverHost.Forget();
            HandoverHost.On = true;
            foreach (Work kept in new[] { Chat }.Where(w => w != null))
            {
                Assert.AreEqual("", kept.Given);
                CollectionAssert.DoesNotContain(kept.Notes, "no real id");
            }
        }

        [Test]
        public void DeleteTheRecord_WhatWasSaidBeforeIsNotRecordedAgain()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            HandoverHost.DeleteRecord();
            Assert.IsFalse(_record.Message.Waiting);
            Assert.AreEqual(0, Files(_top).Count(f => f.EndsWith(".bin")));
            Switch("claude");   // back to the kept chat, whose words are gone from the record
            Assert.IsNotEmpty(_model.Items, "the chat itself is still there");
            Assert.IsEmpty(Chat.Turns);
            Say("i3", "make a wall", "i4");
            Assert.AreEqual("make a wall", Chat.Turns.Single().Asked);
        }

        [Test]
        public void ARecompile_GoesOnWithTheSameChat_AndSeesASummaryThatArrivedMeanwhile()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            JObject command = Send();
            Item(User("i1", "next"));
            string id = Chat.Id;

            HandoverHost.Forget();   // what a recompile does to every static
            Start("codex");
            Snapshot("codex", User("i1", "next"), "{'id':'i2','kind':'handover','from':'Claude','text':'x'}", End("i3", "i1"));
            Assert.AreEqual(id, Chat.Id);
            Assert.AreEqual((string)command["handover"]["text"], Chat.Given);
            Assert.IsFalse(_record.Message.Waiting);
            Assert.AreEqual(1, Chat.Turns.Count);
        }

        [Test]
        public void AStopForTheSwitch_WasNotTheUsersWishToEndTheWork()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2", "stopped");
            _record.Leave();
            Assert.AreEqual(TurnEnd.CutOff, Chat.Turns.Single().End);
            Assert.AreEqual("the user switched AI", Chat.Turns.Single().EndNote);
        }

        /// <summary>The reply had written a script, so Unity recompiles between Stop and the switch.</summary>
        [Test]
        public void AStopForTheSwitch_IsStillKnownAfterARecompile()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2", "stopped");
            HandoverHost.Forget();   // what a recompile does to every static
            Start("claude");
            Snapshot("claude", User("i1", "make a door"), End("i2", "i1", "stopped"));
            _record.Leave();
            Assert.AreEqual(TurnEnd.CutOff, Chat.Turns.Single().End);
        }

        [Test]
        public void AStopInOneChat_SaysNothingAboutAnother()
        {
            Start("codex");
            Snapshot("codex", User("i1", "make a wall"), End("i2", "i1", "stopped"));   // long ago
            Work codex = Chat;
            Switch("claude");
            Say("i1", "make a door", "i2", "stopped");
            Switch("codex");
            Switch("claude");
            Assert.AreEqual(TurnEnd.Stopped, codex.Turns.Single().End);
        }

        [Test]
        public void SwitchedOff_NothingIsKept_AndOnAgainOnlyWhatIsSaidFromThenOn()
        {
            Snapshot("claude");
            HandoverHost.On = false;
            Say("i1", "make a door", "i2");
            Assert.IsEmpty(Files(_top).Where(f => f.EndsWith(".bin")));
            HandoverHost.On = true;
            Say("i3", "make a wall", "i4");
            Assert.AreEqual("make a wall", Chat.Turns.Single().Asked);
        }

        /// <summary>Another open project uses the switch. This one learns it only from the folder, when it looks again.</summary>
        [Test]
        public void SwitchedOffAndOnInAnotherUnity_OnlyWhatIsSaidFromThenOnIsKept()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            HandoverStore.SetOff(HandoverHost.Root(), true, _now = _now.AddMinutes(1));
            Say("i3", "make a wall", "i4");
            Assert.IsEmpty(Files(_top).Where(f => f.EndsWith(".bin")));
            HandoverStore.SetOff(HandoverHost.Root(), false, _now = _now.AddMinutes(1));
            Say("i5", "make a roof", "i6");
            Assert.AreEqual("make a roof", Chat.Turns.Single().Asked);
            Switch("codex");
            StringAssert.Contains("make a roof", _record.Message.Text);
            StringAssert.DoesNotContain("make a door", _record.Message.Text);
            StringAssert.DoesNotContain("make a wall", _record.Message.Text);
        }

        [Test]
        public void AReplyThatRanWhenUnityClosed_WasCutOff()
        {
            Snapshot("claude");
            _now = _now.AddMinutes(1);
            Item(User("i1", "make a door"));   // the helper sends this before it says "working"
            Assert.AreEqual(TurnEnd.Running, Chat.Turns.Single().End);
            string before = Chat.Id;
            HandoverHost.Forget();
            SessionState.EraseString("AgenLink.Handover.chat");   // Unity was closed
            Start("claude");
            Snapshot("claude");
            Assert.AreEqual(TurnEnd.CutOff, HandoverHost.Find(before).Turns.Single().End);
            Assert.AreEqual("the chat was closed", HandoverHost.Find(before).Turns.Single().EndNote);
            StringAssert.Contains("make a door", _record.Message.Text);
            Assert.IsTrue(_record.Message.SameAi);
        }

        [Test]
        public void NothingIsWrittenOutsideTheTestFolder()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Send();
            Say("i1", "next", "i2");
            _record.LeaveOut();
            HandoverHost.DeleteRecord();
            CollectionAssert.AreEqual(_realFiles, Files(_real), "the user's own record is untouched");
            Assert.IsTrue(Files(_top).All(f => f.StartsWith(_top)));
        }

        [Test]
        public void AKeptChatWhoseHelperDidNotStart_LosesNothing()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            string claude = Chat.Id;
            Switch("codex");
            _record.Leave();
            SessionState.SetString("AgenLink.Chat.Cli", "claude");
            _model.Clear();
            Assert.IsNotNull(_record.Back("claude"));
            _record.Disconnected(false);   // what the chat does when the helper stops
            Assert.AreEqual("make a door", HandoverHost.Find(claude).Turns.Single().Asked);
            _record.Leave();   // on to another AI before it ever started
            Assert.IsNotNull(_record.Back("claude"), "still kept");
        }

        [Test]
        public void AHelperThatStops_EndsTheReply()
        {
            Snapshot("claude");
            _now = _now.AddMinutes(1);
            Item(User("i1", "make a door"));
            _model.Phase = "offline";
            _record.Disconnected(false);
            Assert.AreEqual(TurnEnd.CutOff, Chat.Turns.Single().End);
        }

        [Test]
        public void ALostConversation_IsANewOne_ThatIsToldTheOldOne()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            string first = Chat.Id;
            _model.Apply(("{'t':'snapshot','lost':true,'session':{'phase':'ready','cli':'claude'},'items':[" + User("i1", "make a door") + "," + End("i2", "i1") + "]}").Replace('\'', '"'));
            Assert.AreNotEqual(first, Chat.Id);
            Assert.IsEmpty(Chat.Turns, "the messages on screen belong to the lost conversation");
            Assert.IsTrue(_record.Message.Waiting && _record.Message.SameAi);
        }

        /// <summary>The AI lost the conversation at a restart. The same chat is still on screen, so the user's no still counts in it.</summary>
        [Test]
        public void ALostConversation_StillLeavesOutWhatTheUserLeftOut()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            _record.LeaveOut();
            Say("i1", "make a wall", "i2");
            string[] onScreen = { User("i1", "make a wall"), End("i2", "i1") };
            _model.Apply(("{'t':'snapshot','lost':true,'session':{'phase':'ready','cli':'codex'},'items':[" + string.Join(",", onScreen) + "]}").Replace('\'', '"'));

            StringAssert.Contains("make a wall", _record.Message.Text, "its own words, which it lost");
            StringAssert.DoesNotContain("make a door", _record.Message.Text);
            StringAssert.DoesNotContain("make a door", (string)Send()["handover"]["text"]);
            StringAssert.DoesNotContain("make a door", HandoverHost.Read(Work.Chat, 1), "the tool keeps to it too");

            HandoverHost.Forget();   // what a recompile does to every static
            Start("codex");
            Snapshot("codex", onScreen);
            StringAssert.DoesNotContain("make a door", _record.Message.Text + HandoverHost.Read(Work.Chat, 1));
            _record.TellAfterAll();
            StringAssert.Contains("make a door", _record.Message.Text, "the user can still change their mind");
        }

        /// <summary>The summary arrived, then the conversation was lost, and both while scripts recompiled: the new conversation doesn't know it.</summary>
        [Test]
        public void ASummaryThatWentWithALostConversation_IsToldAgain()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Send();
            HandoverHost.Forget();   // what a recompile does to every static
            Start("codex");
            _model.Apply(("{'t':'snapshot','lost':true,'session':{'phase':'ready','cli':'codex'},'items':[" +
                          User("i1", "next") + ",{'id':'i2','kind':'handover','from':'Claude','text':'x'}," + End("i3", "i1", "stopped") + "]}").Replace('\'', '"'));
            StringAssert.Contains("make a door", _record.Message.Text);
            Assert.IsFalse(_record.Failed);
        }

        // ---- a chat that starts anew, comes back or is taken over ----

        /// <summary>The chat stopped, and Restart brought a helper with an empty list. It counts its items from i1 again.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void ANewHelperAfterDeleting_StartsANewConversation(bool delete)
        {
            Snapshot("claude");
            if (!delete) HandoverHost.On = false;
            Say("i1", "make a door", "i2");
            if (delete) HandoverHost.DeleteRecord();
            string before = Chat.Id;
            Snapshot("claude");
            Assert.AreNotEqual(before, Chat.Id);
            if (!delete) HandoverHost.On = true;
            Say("i1", "make a wall", "i2");
            Assert.AreEqual("make a wall", Chat.Turns.Single().Asked);
        }

        /// <summary>The chat came back and went on. Then its helper stopped, and the user went on to another AI from the empty chat.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void TheCopyOfAChatThatWentOn_DoesNotComeBack(bool recompiled)
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Switch("claude");
            string claude = Chat.Id;
            if (recompiled)
            {
                HandoverHost.Forget();   // what a recompile does to every static
                Start("claude");
                Snapshot("claude", User("i1", "make a door"), End("i2", "i1"), User("i3", "make a wall"), End("i4", "i3"));
            }
            else Say("i3", "make a wall", "i4");
            Assert.AreEqual(2, Chat.Turns.Count);
            Snapshot("claude");
            Switch("codex");
            Assert.IsNull(Switch("claude"), "it would show only the first message");
            CollectionAssert.AreEqual(new[] { "make a door", "make a wall" }, HandoverHost.Find(claude).Turns.Select(t => t.Asked));
            StringAssert.Contains("make a wall", _record.Message.Text);
        }

        /// <summary>Signing out while the AI replies empties the list without an end of the reply, and so does a helper that died during a recompile.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void AReplyThatRanWhenItsChatEnded_WasCutOff(bool recompiled)
        {
            Snapshot("claude");
            _now = _now.AddMinutes(1);
            Item(User("i1", "make a door"));
            string before = Chat.Id;
            if (recompiled)
            {
                HandoverHost.Forget();   // what a recompile does to every static
                Start("claude");
                Snapshot("claude");
            }
            else _model.Apply("{\"t\":\"clear\",\"why\":\"account\"}");
            StringAssert.DoesNotContain("still working on it", _record.Message.Text);
            StringAssert.Contains("the answer was cut off (the chat was closed)", _record.Message.Text);
            HandoverHost.Forget();
            Assert.AreEqual(TurnEnd.CutOff, HandoverHost.Find(before).Turns.Single().End, "also on the disk");
        }

        /// <summary>A second Agen-Link window opens and takes the chat over. The first one stays open with what it showed.</summary>
        /// <param name="test">Gets the first window's record.</param>
        private void InASecondWindow(Action<ChatRecord> test)
        {
            ChatRecord first = _record;
            Action changed = _changed;
            _changed = null;
            try
            {
                Start("claude");
                test(first);
            }
            finally { HandoverHost.Changed -= changed; }
        }

        [Test]
        public void ASecondWindowThatTakesTheChatOver_RecordsTheReplyAsItEnded()
        {
            Snapshot("claude");
            _now = _now.AddMinutes(1);
            Item(User("i1", "make a door"));
            Item("{'id':'i2','kind':'text','text':'I begin.'}");
            InASecondWindow(first =>
            {
                _model.Apply(("{'t':'snapshot','session':{'phase':'working','cli':'claude'},'items':[" + User("i1", "make a door") + ",{'id':'i2','kind':'text','text':'I begin.'}]}").Replace('\'', '"'));
                first.Disconnected(true);
                Item("{'id':'i3','kind':'text','text':'The door is ready.'}");
                Item(End("i4", "i1"));
                Assert.AreEqual("Answered: The door is ready.", Chat.Turns.Single().End + ": " + Chat.Turns.Single().Said);
            });
        }

        /// <summary>The second window went on with the chat, its helper stopped, and Restart in the first window begins a new one.</summary>
        [Test]
        public void RestartInTheWindowThatLostTheChat_BeginsANewConversation()
        {
            Snapshot("claude");
            ChatModel firstModel = _model;
            InASecondWindow(first =>
            {
                Snapshot("claude");
                first.Disconnected(true);
                Say("i1", "make a door", "i2");
                Say("i3", "make it red", "i4");
                string before = Chat.Id;
                _record.Disconnected(false);
                _record = first;
                _model = firstModel;
                Snapshot("claude");
                Assert.AreNotEqual(before, Chat.Id);
                Say("i1", "make a wall", "i2");
                Assert.AreEqual("make a wall", Chat.Turns.Single().Asked);
                Assert.AreEqual("make a door, make it red", string.Join(", ", HandoverHost.Find(before).Turns.Select(t => t.Asked)));
            });
        }

        /// <summary>In the first window the user picks an AI, after the second went on with another one or with the same.</summary>
        [TestCase("codex")]
        [TestCase("claude")]
        public void AWindowThatLostTheChat_ChangesNoRecord(string ai)
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            string claude = Chat.Id;
            InASecondWindow(first =>
            {
                Snapshot("claude", User("i1", "make a door"), End("i2", "i1"));
                first.Disconnected(true);
                if (ai != "claude") { Switch(ai); Say("i1", "make a floor", "i2"); }
                Say("i3", "make a wall", "i4");
                string kept = SessionState.GetString("AgenLink.Chat.Kept.claude", "");
                first.Leave();
                Assert.AreEqual(2, Chat.Turns.Count);
                Assert.AreEqual("make a wall", Chat.Turns.Last().Asked);
                Assert.AreEqual(kept, SessionState.GetString("AgenLink.Chat.Kept.claude", ""), "Claude's chat as the second window kept it");
                Assert.AreEqual("make a door", HandoverHost.Find(claude).Turns.First().Asked);
            });
        }

        /// <summary>
        /// Messages keep their order when the PC's clock is put back, so their times are later than the clock. Once everything is deleted no
        /// time is left to compare with, and what was said before must still stay out of the record.
        /// </summary>
        [TestCase("off and on")]
        [TestCase("delete, recompile")]
        [TestCase("delete, recompile, go back")]
        public void DeletedMessages_AreNotRecordedAgain_AlsoWhenTheClockWasPutBack(string how)
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            _now = _now.AddHours(-1);
            Say("i3", "make a wall", "i4");
            string[] onScreen = { User("i1", "make a door"), End("i2", "i1"), User("i3", "make a wall"), End("i4", "i3") };
            if (how == "off and on")
            {
                HandoverHost.On = false;
                HandoverHost.On = true;
            }
            else
            {
                string ai = how.EndsWith("back") ? "codex" : "claude";
                if (ai == "codex") Switch(ai);
                HandoverHost.DeleteRecord();
                HandoverHost.Forget();   // what a recompile does to every static
                Start(ai);
                Snapshot(ai, ai == "codex" ? new string[0] : onScreen);
                if (ai == "codex") Assert.IsNotNull(Switch("claude"));
            }
            Say("i5", "make a floor", "i6");
            CollectionAssert.AreEqual(new[] { "make a floor" }, Chat.Turns.Select(t => t.Asked));
            Switch("codex");
            StringAssert.DoesNotContain("make a wall", _record.Message.Text);
            StringAssert.Contains("make a floor", _record.Message.Text);
        }

        /// <summary>It was on its way while scripts recompiled, so it is new although the record began after it was sent.</summary>
        [Test]
        public void AMessageThatArrivesAfterDeletingAndARecompile_IsRecorded()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            HandoverHost.DeleteRecord();
            HandoverHost.Forget();   // what a recompile does to every static
            Start("claude");
            Snapshot("claude", User("i1", "make a door"), End("i2", "i1"), User("i3", "make a wall"), End("i4", "i3"));
            CollectionAssert.AreEqual(new[] { "make a wall" }, Chat.Turns.Select(t => t.Asked));
        }

        // ---- undo ----

        private Action _undoChanged;

        [SetUp]
        public void KeepUndo() => _undoChanged = ChatUndo.Changed;

        [TearDown]
        public void PutUndoBack()
        {
            ChatUndo.Changed = _undoChanged;
            ChatUndo.Clear();
            Make("ChatRecordMine");   // a new step, so that Ctrl+Y brings nothing of the test back
            foreach (string name in new[] { "ChatRecordMine", "ChatRecordDoor" })
                for (UnityEngine.GameObject o; (o = UnityEngine.GameObject.Find(name)) != null;) { Undo.ClearUndo(o); UnityEngine.Object.DestroyImmediate(o); }
        }

        private static void Make(string name)
        {
            Undo.IncrementCurrentGroup();
            Undo.RegisterCreatedObjectUndo(new UnityEngine.GameObject(name), name);
        }

        /// <summary>The user makes two objects, the AI makes a door, and the user clicks "Undo scene changes". Wired as the Chat's view does it.</summary>
        private void MakeADoor_AndUndoIt()
        {
            MakeADoor(undo: true);
            Assert.IsTrue(ChatUndo.WasUndone("i1") && Chat.Turns.All(t => t.Undone));
        }

        private void MakeADoor(bool undo)
        {
            Make("ChatRecordMine");
            Make("ChatRecordMine");
            ChatUndo.Changed = () => _record.UndoChanged();
            _model.Reset = () => { ChatView.KeepOrClearUndo(_model); _record.Opened(); };
            Snapshot(SessionState.GetString("AgenLink.Chat.Cli", ""));
            _now = _now.AddMinutes(1);
            Item(User("i1", "make a door"));
            ChatUndo.Begin("i1");
            ChatUndo.OnCommand("create_gameobject", "");
            Make("ChatRecordDoor");
            Item("{'id':'i2','kind':'changes','turn':'i1','objects':[{'verb':'Added','name':'ChatRecordDoor'}],'files':[]}");
            ChatUndo.End();
            Item(End("i3", "i1"));
            if (undo) ChatUndo.Run();
        }

        /// <summary>The AI's own chat says nothing about the undo, and the handover tells it only what others did.</summary>
        [Test]
        public void GoingBack_TellsTheAiThatItsChangesWereUndone_AndTheCardStillSaysSo()
        {
            MakeADoor_AndUndoIt();
            Switch("codex");
            Assert.AreEqual("", ChatUndo.TakeNews(), "that was not ChatGPT's reply");
            Assert.IsFalse(ChatUndo.WasUndone("i1"));
            Say("i1", "hello", "i2");
            Switch("claude");
            Assert.IsTrue(ChatUndo.WasUndone("i1"));
            StringAssert.Contains("reverted", ChatUndo.TakeNews());

            Say("i4", "make a wall", "i5");   // Claude was told with this one
            Switch("codex");
            Switch("claude");
            Assert.IsTrue(ChatUndo.WasUndone("i1"));
            Assert.AreEqual("", ChatUndo.TakeNews(), "not twice");
        }

        /// <summary>Gemini carries out "/usage" itself, so the note about the undo stays with the helper, and is lost with it.</summary>
        [Test]
        public void GoingBack_TellsTheUndoAgain_WhenOnlyACommandWasSentAfterIt()
        {
            MakeADoor_AndUndoIt();
            StringAssert.Contains("reverted", ChatUndo.TakeNews());
            Item("{'id':'i4','kind':'user','text':'/usage','untold':true}");
            Item(End("i5", "i4"));
            Switch("codex");
            Switch("claude");
            StringAssert.Contains("reverted", ChatUndo.TakeNews());
        }

        private void LoseTheChat() =>
            _model.Apply(("{'t':'snapshot','lost':true,'session':{'phase':'ready','cli':'claude','conversation':'c2'},'items':[" + User("i1", "make a door") + "," + End("i3", "i1") + "]}").Replace('\'', '"'));

        /// <summary>What was undone belongs to the list on screen. The record of it can be new and empty.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void GoingBack_StillKnowsWhatWasUndone_WhenTheRecordIsNew(bool deleted)
        {
            MakeADoor_AndUndoIt();
            if (deleted) HandoverHost.DeleteRecord();
            else LoseTheChat();
            Switch("codex");
            Assert.IsNotNull(Switch("claude"));
            Assert.IsTrue(ChatUndo.WasUndone("i1"));
            StringAssert.Contains("reverted", ChatUndo.TakeNews());
        }

        /// <summary>The card stays on screen when the AI lost the conversation, and what it changed stands in the record of the lost one.</summary>
        [Test]
        public void AnUndo_AfterTheAiLostTheChat_IsRecordedWhereTheReplyIs()
        {
            MakeADoor(undo: false);
            string first = Chat.Id;
            LoseTheChat();
            Assert.AreNotEqual(first, Chat.Id);
            ChatUndo.Run();
            Assert.IsTrue(HandoverHost.Find(first).Turns.Single().Undone);
            StringAssert.Contains("the user undid this", _record.Message.Text, "the text for the same AI, which knows nothing any more");
        }

#if UNITY_2022_2_OR_NEWER
        /// <summary>The card says "Ctrl+Y brings them back". What the user undid after it comes back first.</summary>
        [TestCase(0)]
        [TestCase(2)]
        public void Redo_BringsTheChangesBack_AndNobodyIsToldThatTheyWereUndone(int more)
        {
            MakeADoor_AndUndoIt();
            for (int i = 0; i < more; i++) Undo.PerformUndo();
            for (int i = 0; i < more; i++) Undo.PerformRedo();
            Assert.IsTrue(ChatUndo.WasUndone("i1") && Chat.Turns.Single().Undone, "only the user's own steps came back");
            Undo.PerformRedo();
            Assert.IsFalse(ChatUndo.WasUndone("i1"));
            Assert.AreEqual("", ChatUndo.TakeNews());
            Switch("codex");
            StringAssert.Contains("ChatRecordDoor", _record.Message.Text);
            StringAssert.DoesNotContain("undid", _record.Message.Text);
        }

        [Test]
        public void Redo_OfALaterStep_BringsNothingOfTheReplyBack()
        {
            MakeADoor_AndUndoIt();
            Make("ChatRecordMine");
            Undo.PerformUndo();
            Undo.PerformRedo();
            Assert.IsTrue(ChatUndo.WasUndone("i1") && Chat.Turns.Single().Undone);
        }

        /// <summary>With the switch off nothing is on record, and after a recompile the chat on screen gets a new one.</summary>
        [Test]
        public void Redo_IsNoticedWithoutARecordToo()
        {
            HandoverHost.On = false;
            MakeADoor_AndUndoIt();
            HandoverHost.Forget();   // what a recompile does to every static
            Start("claude");
            Snapshot("claude", User("i1", "make a door"), End("i3", "i1"));
            Undo.PerformRedo();
            Assert.IsFalse(ChatUndo.WasUndone("i1"));
            Assert.AreEqual("", ChatUndo.TakeNews());
        }

        /// <summary>Each chat counts its messages from i1.</summary>
        [Test]
        public void Redo_InOneChat_LeavesTheUndoneReplyOfAnother()
        {
            MakeADoor_AndUndoIt();
            Switch("codex");
            MakeADoor_AndUndoIt();
            Switch("claude");
            Undo.PerformRedo();   // ChatGPT's door is back
            Assert.IsTrue(ChatUndo.WasUndone("i1"));
            StringAssert.Contains("reverted", ChatUndo.TakeNews());
            Switch("codex");
            Assert.IsFalse(ChatUndo.WasUndone("i1"));
            Assert.AreEqual("", ChatUndo.TakeNews());
        }

        [Test]
        public void Redo_WhileAnotherAiIsOnScreen_CountsForTheChatThatWasLeft()
        {
            MakeADoor_AndUndoIt();
            Switch("codex");
            StringAssert.Contains("the user undid this", _record.Message.Text);
            Undo.PerformRedo();
            StringAssert.DoesNotContain("undid", _record.Message.Text);
            Switch("claude");
            Assert.IsFalse(ChatUndo.WasUndone("i1"));
            Assert.AreEqual("", ChatUndo.TakeNews());
        }
#endif

        // ---- the switch and the menu ----

        [Test]
        public void Settings_OffDeletesWhatWasKept_AndIsHiddenWhereNothingCanBeKept()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Assert.IsTrue(HandoverHost.On && HandoverHost.Usable());
            Assert.IsNotEmpty(Files(_top).Where(f => f.EndsWith(".bin")));
            HandoverHost.On = false;
            Assert.IsEmpty(Files(_top).Where(f => f.EndsWith(".bin")));
            Assert.IsFalse(HandoverHost.On);
            Switch("codex");
            Assert.IsFalse(_record.Message.Waiting);
            HandoverHost.Root = () => null;
            HandoverHost.Forget();
            Assert.IsFalse(HandoverHost.Usable());
            Assert.IsFalse(HandoverHost.On);
        }

        [Test]
        public void TheMenu_SaysThatTheChatIsKept_OnlyWhenThereIsOne()
        {
            Snapshot("claude");
            var menu = new VisualElement();
            ChatMenus.FillAi(menu, _model, id => { });
            StringAssert.Contains("Switching AI starts a new chat", TextOf(menu));
            Say("i1", "make a door", "i2");
            ChatMenus.FillAi(menu = new VisualElement(), _model, id => { });
            StringAssert.Contains("Your chat with Claude is kept. The new AI gets a short summary of it.", TextOf(menu));
            Assert.IsTrue(menu.Q<Label>(className: "ai-hint").ClassListContains("wrap"), "the sentence is wider than the menu");
        }

        [Test]
        public void TheMenu_SaysThatAnEarlierChatComesBack()
        {
            string Hint()
            {
                var menu = new VisualElement();
                ChatMenus.FillAi(menu, _model, id => { });
                return menu.Q<Label>(className: "ai-hint").text;
            }

            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");   // by mistake, say
            Assert.AreEqual("Your chat with Claude comes back when you switch to it.", Hint());
            Say("i1", "make a wall", "i2");
            Assert.AreEqual("Your chat with ChatGPT is kept. The new AI gets a short summary of it.", Hint());
            Switch("antigravity");
            StringAssert.IsMatch("^Your chats with (Claude and ChatGPT|ChatGPT and Claude) come back when you switch to them\\.$", Hint());
            _model.Apply("{\"t\":\"clear\",\"why\":\"new\"}");
            Assert.AreEqual("Switching AI starts a new chat", Hint(), "New chat closes them all");
        }

        [Test]
        public void From_NamesTheOtherAis_NotTheOneThatAsks()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            Say("i1", "make a wall", "i2");
            _model.Apply("{\"t\":\"clear\",\"why\":\"account\"}");
            Assert.AreEqual("Claude", _record.Message.From, "its own earlier chat is in the text, but no news about another AI");
            Assert.IsFalse(_record.Message.SameAi);
        }

        // ---- the line and the chat ----

        private static string TextOf(VisualElement e) => string.Join(" ", e.Query<Label>().ToList().Where(l => ChatUpdate.Shown(l)).Select(l => l.text));

        [Test]
        public void TheLine_SaysWhatWaits_AndGoesAwayWithIt()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            var line = new HandoverLine(_model, _record);
            _record.Redraw = line.Draw;
            Assert.IsFalse(ChatUpdate.Shown(line), "nothing was done elsewhere");

            Switch("codex");
            Assert.AreEqual("ChatGPT will know what you did with Claude. OpenAI gets a short summary with your next message.", line.Line.text);
            Assert.AreEqual("Start without it", line.LeaveButton.Q<Label>().text);
            Assert.IsFalse(ChatUpdate.Shown(line.TellButton));

            _record.LeaveOut();
            Assert.AreEqual("ChatGPT doesn't know about your work with Claude.", line.Line.text);
            Assert.IsTrue(ChatUpdate.Shown(line.TellButton) && !ChatUpdate.Shown(line.LeaveButton) && !ChatUpdate.Shown(line.SeeButton));

            _record.TellAfterAll();
            Send();
            Say("i1", "next", "i2");
            Assert.AreEqual("ChatGPT didn't get the summary. OpenAI gets it with your next message.", line.Line.text);
            Assert.AreEqual("Leave it out", line.LeaveButton.Q<Label>().text, "the chat has messages now");
            Send();
            Item("{'id':'i3','kind':'handover','from':'Claude','text':'x'}");
            Assert.IsFalse(ChatUpdate.Shown(line));
        }

        /// <summary>Coming back to the window looks again. A button that is replaced under the mouse loses its click.</summary>
        [Test]
        public void ComingBack_ChangesNothingOnScreen_UnlessSomethingIsNew()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Work claude = Chat;
            Switch("codex");
            var thread = new ChatThread(_model, c => { }, t => { }, () => _record.Message);
            var line = new HandoverLine(_model, _record);
            _record.Redraw = () => { line.Draw(); thread.RefreshEmpty(); };
            thread.Rebuild();
            line.Toggle();
            Button goOn = thread.Q<Button>(className: "suggest");
            VisualElement details = line.Details[0];

            _record.Look();
            Assert.AreSame(goOn, thread.Q<Button>(className: "suggest"));
            Assert.AreSame(details, line.Details[0], "filled again it would scroll back to the top");

            claude.Turns.Add(new WorkTurn { At = _now.AddMinutes(1), Asked = "make a roof", End = TurnEnd.Answered });
            _record.Look();
            StringAssert.Contains("Last you asked Claude: \"make a roof\"", TextOf(thread));
            StringAssert.Contains("make a roof", TextOf(line.Details));

            _record.LeaveOut();
            StringAssert.Contains("Build a cannon", TextOf(thread));
            Assert.AreEqual(0, line.Details.childCount);
        }

        [Test]
        public void TheThread_ShowsTheSummaryAndTheEmptyChatOffersToGoOn()
        {
            Snapshot("claude");
            Say("i1", "make a door", "i2");
            Switch("codex");
            string suggested = null, switched = null;
            var thread = new ChatThread(_model, c => { }, t => suggested = t, () => _record.Message, id => switched = id);
            thread.Rebuild();
            StringAssert.Contains("Last you asked Claude: \"make a door\"", TextOf(thread));
            StringAssert.DoesNotContain("Build a cannon", TextOf(thread));
            StringAssert.Contains("Go on with this", TextOf(thread));

            Snapshot("codex", User("i1", "next"), "{'id':'i2','kind':'handover','from':'Claude','text':'the exact text'}", "{'id':'i3','kind':'turn','turn':'i1','status':'error','why':'limit','message':'You have reached your limit.'}");
            thread.Rebuild();
            StringAssert.Contains("ChatGPT got a short summary of your work with Claude. See it", TextOf(thread));
            StringAssert.DoesNotContain("the exact text", TextOf(thread));
            Assert.IsTrue(suggested == null && switched == null);
        }
    }
}
