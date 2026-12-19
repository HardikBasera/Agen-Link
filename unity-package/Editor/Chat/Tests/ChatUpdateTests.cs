using System.Collections.Generic;
using NUnit.Framework;
using AgenLink.Chat;
using AgenLink.Setup;

namespace AgenLink.Chat.Tests
{
    /// <summary>The update card inside the chat. The install, the version and the chat helper are stand-ins.</summary>
    public class ChatUpdateTests
    {
        private readonly List<string> _sent = new List<string>();
        private Installer.State _run;
        private string _installed, _prefix;
        private int _installs;
        private bool _terminal;
        private ChatUpdate.Facts _facts;

        [SetUp]
        public void SetUp()
        {
            _prefix = VersionCheck.KeyPrefix;
            VersionCheck.KeyPrefix = "AgenLink.Test.ChatUpdate.";
            ChatUpdate.Forget();
            _sent.Clear();
            _run = Installer.State.Idle;
            _installed = "0.153.4";
            _installs = 0;
            _terminal = false;
            _facts = new ChatUpdate.Facts { Age = Age.Clearly, Installed = "0.153.4", Latest = new Latest { Version = "0.177.4", ModelsKnown = true }, CanUpdate = true };
        }

        [TearDown]
        public void TearDown()
        {
            ChatUpdate.Forget();
            VersionCheck.KeyPrefix = _prefix;
        }

        private static ChatModel Model(string phase)
        {
            var m = new ChatModel();
            m.Apply("{\"t\":\"snapshot\",\"session\":{\"phase\":\"" + phase + "\",\"cli\":\"codex\",\"login\":null,\"models\":[]},\"items\":[]}");
            return m;
        }

        private ChatUpdate View(ChatModel m) => new ChatUpdate(m, c => _sent.Add((string)c["t"]), p => _facts, p => new UpdateFlow.Ports
        {
            TerminalRunsIt = () => _terminal,
            Install = () => { _installs++; _run = Installer.State.Running; },
            RunState = () => _run,
            Installed = () => _installed,
            Reason = () => "No internet.",
        });

        private string Sent => string.Join(",", _sent);

        [Test]
        public void Card_ShowsInAReadyChat_AndNotNowHidesItForThatVersion()
        {
            ChatUpdate view = View(Model("ready"));
            view.Refresh();
            Assert.IsTrue(view.Showing);
            Assert.AreEqual("Your ChatGPT (Codex) is out of date: 0.153.4 → 0.177.4.", view.Line.text);
            Assert.IsTrue(ChatUpdate.Shown(view.UpdateButton));
            Assert.IsTrue(ChatUpdate.Shown(view.NotNowButton));
            Assert.IsFalse(ChatUpdate.Shown(view.CopyButton));

            view.ClickNotNow();
            Assert.IsFalse(view.Showing);
            ChatUpdate later = View(Model("ready"));
            later.Refresh();
            Assert.IsFalse(later.Showing, "Not now is remembered for this version");

            _facts.Latest.Version = "0.178.0";
            later.Refresh();
            Assert.IsTrue(later.Showing, "a newer version brings the card back");
        }

        [Test]
        public void Card_IsHiddenWhileTheAiAsksAQuestion_AndWhenNotAllowed()
        {
            ChatUpdate asking = View(Model("waiting"));
            asking.Refresh();
            Assert.IsFalse(asking.Showing);

            ChatUpdate view = View(Model("ready"));
            view.Refresh(false);
            Assert.IsFalse(view.Showing, "the setup list has the window");
        }

        [Test]
        public void Label_SaysUpdateAvailableWhenNoCardIsShown()
        {
            _facts.Age = Age.Slightly;
            ChatUpdate view = View(Model("ready"));
            view.Refresh();
            Assert.IsFalse(view.Showing, "slightly behind gets no card");
            Assert.AreEqual("Update available", view.Label);

            _facts.Age = Age.Clearly;
            view.Refresh();
            Assert.IsNull(view.Label, "the card says it already");
            view.ClickNotNow();
            Assert.AreEqual("Update available", view.Label, "hidden with Not now: the small label stays");

            _facts.Age = Age.Current;
            view.Refresh();
            Assert.IsNull(view.Label);
        }

        [Test]
        public void Card_OffersTheCommandWhenAgenLinkCanNotUpdateIt()
        {
            _facts.CanUpdate = false;
            _facts.Command = "winget upgrade OpenAI.Codex";
            ChatUpdate view = View(Model("ready"));
            view.Refresh();
            StringAssert.Contains("winget upgrade OpenAI.Codex", view.Line.text);
            Assert.IsTrue(ChatUpdate.Shown(view.CopyButton));
            Assert.IsFalse(ChatUpdate.Shown(view.UpdateButton));
        }

        [Test]
        public void Update_PausesTheChat_RunsTheUpdate_AndStartsTheChatAgain()
        {
            ChatUpdate view = View(Model("ready"));
            view.Refresh();
            view.ClickUpdate();
            Assert.AreEqual("pause", Sent);
            Assert.AreEqual(1, _installs);
            StringAssert.StartsWith("Updating ChatGPT (Codex)", view.Line.text);
            Assert.IsFalse(ChatUpdate.Shown(view.UpdateButton));

            _run = Installer.State.Done;
            view.Refresh();
            Assert.AreEqual("pause,restart", Sent, "the chat is back before the new version has been read");
            StringAssert.StartsWith("Updated ChatGPT (Codex). Reading its new version", view.Line.text);

            _installed = "0.177.4";
            _facts.Age = Age.Current;
            view.Refresh();
            Assert.AreEqual("pause,restart", Sent);
            Assert.AreEqual("ChatGPT (Codex) is now 0.177.4.", view.Line.text);
            Assert.IsTrue(ChatUpdate.Shown(view.OkButton));

            view.ClickOk();
            Assert.IsFalse(view.Showing);
        }

        [Test]
        public void Update_GoesOnInANewChatViewAfterARecompile()
        {
            ChatUpdate first = View(Model("ready"));
            first.Refresh();
            first.ClickUpdate();

            ChatUpdate second = View(Model("paused"));
            _run = Installer.State.Failed;
            second.Refresh();
            Assert.AreEqual("pause,restart", Sent, "the chat that was paused before the recompile is started again");
            StringAssert.Contains("didn't update. No internet.", second.Line.text);
            StringAssert.Contains("Version 0.153.4 is still there.", second.Line.text);
        }

        [Test]
        public void Update_IsBlockedByATerminalSessionOfTheSameAi()
        {
            _terminal = true;
            ChatUpdate view = View(Model("ready"));
            view.Refresh();
            view.ClickUpdate();
            Assert.AreEqual("", Sent);
            Assert.AreEqual(0, _installs);
            StringAssert.Contains("Close that session first", view.Line.text);
        }

        [Test]
        public void ChatView_APausedChatKeepsTheConversationReadable()
        {
            Assert.IsTrue(ChatView.InlineProblem("paused"));
            Assert.IsTrue(ChatView.InlineProblem("offline"));
            Assert.IsFalse(ChatView.InlineProblem("signedOut"));
        }
    }
}
