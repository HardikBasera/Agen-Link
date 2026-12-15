using System.IO;
using System.Linq;
using NUnit.Framework;
using AgenLink.Chat;

namespace AgenLink.Chat.Tests
{
    public class ChatTests
    {
        private static ChatModel Loaded()
        {
            var m = new ChatModel();
            m.Apply("{\"t\":\"snapshot\",\"session\":{\"phase\":\"ready\",\"login\":null,\"account\":{\"email\":\"a@b.c\",\"plan\":\"max\"},\"models\":[{\"id\":\"opus\",\"label\":\"Opus\",\"efforts\":[\"low\",\"high\"]}]}," +
                    "\"items\":[{\"id\":\"i1\",\"kind\":\"text\",\"text\":\"Hel\"}]}");
            return m;
        }

        [Test]
        public void Model_Snapshot_LoadsEverything()
        {
            ChatModel m = Loaded();
            Assert.AreEqual("ready", m.Phase);
            Assert.AreEqual("a@b.c", m.Email);
            Assert.AreEqual("", m.LoginUrl);
            Assert.AreEqual(2, m.Models.Single().Efforts.Length);
            Assert.AreEqual("Hel", m.Items.Single().Str("text"));
        }

        [Test]
        public void Model_DeltaAppends_ItemReplaces_ClearEmpties()
        {
            ChatModel m = Loaded();
            bool? isNew = null;
            m.ItemChanged = (i, n) => isNew = n;
            m.Apply("{\"t\":\"delta\",\"id\":\"i1\",\"text\":\"lo\"}");
            Assert.AreEqual("Hello", m.Items[0].Str("text"));
            Assert.IsFalse(isNew);
            m.Apply("{\"t\":\"item\",\"item\":{\"id\":\"i1\",\"kind\":\"text\",\"text\":\"Bye\"}}");
            Assert.AreEqual("Bye", m.Items.Single().Str("text"));
            m.Apply("{\"t\":\"item\",\"item\":{\"id\":\"i2\",\"kind\":\"step\"}}");
            Assert.IsTrue(isNew);
            m.Apply("{\"t\":\"clear\"}");
            Assert.IsEmpty(m.Items);
        }

        [Test]
        public void Model_UnknownOrBrokenEvents_AreIgnored()
        {
            ChatModel m = Loaded();
            m.Apply("not json");
            m.Apply("{\"t\":\"future\"}");
            m.Apply("{\"t\":\"delta\",\"id\":\"nope\",\"text\":\"x\"}");
            Assert.AreEqual(1, m.Items.Count);
        }

        [Test]
        public void Markdown_SplitsIntoBlocks()
        {
            var b = ChatMarkdown.Parse("# Title\nOne\ntwo\n\n- a\n  - b\n1. c\n```cs\nint x;\n```\n| A | B |\n|---|---|\n| 1 | 2 |\nafter");
            CollectionAssert.AreEqual(new[] { "Heading", "Paragraph", "Bullet", "Bullet", "Number", "Code", "Table", "Paragraph" }, b.Select(x => x.Kind.ToString()).ToArray());
            Assert.AreEqual("One\ntwo", b[1].Text);
            Assert.AreEqual(1, b[3].Indent);
            Assert.AreEqual("int x;", b[5].Text);
            Assert.AreEqual(2, b[6].Rows.Count);
        }

        [Test]
        public void Markdown_UnfinishedCodeBlock_StillShows() =>
            Assert.AreEqual("int x", ChatMarkdown.Parse("```cs\nint x").Single().Text);

        [Test]
        public void Markdown_Inline_AndTagsFromTheAiAreHarmless()
        {
            Assert.AreEqual("<b>bold</b> and <i>it</i>", ChatMarkdown.Rich("**bold** and *it*"));
            Assert.AreEqual("2 * 3 * 4", ChatMarkdown.Rich("2 * 3 * 4"));
            Assert.AreEqual("<b>A.mat</b>", ChatMarkdown.Rich("[A.mat](file:///D:/x/A.mat)"));
            StringAssert.Contains("https://example.test", ChatMarkdown.Rich("[here](https://example.test)")); // a web address stays visible
            Assert.AreEqual("<color=" + ChatMarkdown.CodeColor + ">a*b*c</color>", ChatMarkdown.Rich("`a*b*c`"));
            Assert.AreEqual("List<noparse><</noparse>int>", ChatMarkdown.Rich("List<int>"));
        }

        [Test]
        public void Undo_TakesBackTheReply_AndNothingBefore()
        {
            UnityEditor.Undo.IncrementCurrentGroup();
            var mine = new UnityEngine.GameObject("ChatUndoMine");
            UnityEditor.Undo.RegisterCreatedObjectUndo(mine, "mine");
            try
            {
                ChatUndo.Begin("u1");
                for (int i = 0; i < 3; i++)
                {
                    ChatUndo.OnCommand("create_gameobject", "");
                    UnityEditor.Undo.IncrementCurrentGroup();
                    UnityEditor.Undo.RegisterCreatedObjectUndo(new UnityEngine.GameObject("ChatUndoTheirs"), "theirs");
                }
                Assert.IsFalse(ChatUndo.Offers("u1"), "not while the reply is still going");
                ChatUndo.End();
                Assert.IsTrue(ChatUndo.Offers("u1") && ChatUndo.Ready);
                ChatUndo.Run();
                Assert.IsNull(UnityEngine.GameObject.Find("ChatUndoTheirs"));
                Assert.IsTrue(mine != null);
                Assert.IsTrue(ChatUndo.WasUndone("u1"));
                StringAssert.Contains("reverted", ChatUndo.TakeNews());
                Assert.AreEqual("", ChatUndo.TakeNews());
            }
            finally { ChatUndo.Clear(); UnityEditor.Undo.ClearUndo(mine); UnityEngine.Object.DestroyImmediate(mine); }
        }

        [Test]
        public void Undo_IsOff_AfterCodeOrAnotherEdit_AndNotOfferedWithoutSceneEdits()
        {
            try
            {
                ChatUndo.Begin("u1"); ChatUndo.OnCommand("find_gameobjects", ""); ChatUndo.End();
                Assert.IsFalse(ChatUndo.Offers("u1"));
                ChatUndo.Begin("u2"); ChatUndo.OnCommand("execute_code", ""); ChatUndo.End();
                Assert.IsFalse(ChatUndo.Ready);
                ChatUndo.Begin("u3"); ChatUndo.OnCommand("manage_scene", "save"); ChatUndo.End();
                Assert.IsTrue(ChatUndo.Ready);
                ChatUndo.Block("edited");
                Assert.IsFalse(ChatUndo.Ready);
            }
            finally { ChatUndo.Clear(); }
        }

        private static string TempFile(string name, byte[] data)
        {
            string dir = Path.Combine(Path.GetTempPath(), "agenlink-chat-tests");
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            File.WriteAllBytes(p, data);
            return p;
        }

        private static string Full(Newtonsoft.Json.Linq.JObject a) => Path.Combine(ConfigBuilder.ProjectRoot(), (string)a["path"]);

        [Test]
        public void Attach_OutsideFileIsCopied_OriginalUntouched()
        {
            string src = TempFile("notes.txt", new byte[] { 65, 66 });
            var a = ChatAttachments.FromFile(src);
            try
            {
                Assert.AreEqual("file", (string)a["kind"]);
                StringAssert.StartsWith("AgenLink~/attachments/", (string)a["path"]);
                Assert.AreEqual("AB", File.ReadAllText(Full(a)));
                Assert.IsTrue(File.Exists(src));
            }
            finally { File.Delete(Full(a)); File.Delete(src); }
        }

        [Test]
        public void Attach_TooBigMissingOrFolder_SaysWhy()
        {
            string big = TempFile("big.bin", new byte[0]);
            using (FileStream f = File.OpenWrite(big)) f.SetLength(ChatAttachments.MaxBytes + 1);
            StringAssert.Contains("20 MB", Assert.Throws<IOException>(() => ChatAttachments.FromFile(big)).Message);
            File.Delete(big);
            StringAssert.Contains("couldn't be found", Assert.Throws<IOException>(() => ChatAttachments.FromFile(big)).Message);
            StringAssert.Contains("folder", Assert.Throws<IOException>(() => ChatAttachments.FromFile(Path.GetTempPath())).Message);
        }

        [Test]
        public void Attach_WordDocument_BecomesText_AndABrokenOneSaysSo()
        {
            var ms = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
            using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
                w.Write("<w:document xmlns:w='x'><w:body><w:p><w:r><w:t>Hello </w:t></w:r><w:r><w:t>there</w:t></w:r></w:p><w:p><w:r><w:t>Two</w:t></w:r></w:p></w:body></w:document>");
            string good = TempFile("a.docx", ms.ToArray()), bad = TempFile("b.docx", new byte[] { 1, 2, 3 });
            Assert.AreEqual("Hello there\nTwo", ChatAttachments.DocxText(good));
            StringAssert.Contains("Word document", Assert.Throws<IOException>(() => ChatAttachments.DocxText(bad)).Message);
            File.Delete(good); File.Delete(bad);
        }

        [Test]
        public void Clipboard_Bitmap_BecomesPng_RightWayUp()
        {
            // 1 wide, 2 high, 24 bit, bottom row first: blue below, red above
            var dib = new byte[48];
            dib[0] = 40; dib[4] = 1; dib[8] = 2; dib[12] = 1; dib[14] = 24;
            dib[40] = 255; dib[46] = 255;
            var tex = new UnityEngine.Texture2D(2, 2);
            UnityEngine.ImageConversion.LoadImage(tex, WindowsClipboard.DibToPng(dib));
            Assert.AreEqual((1, 2), (tex.width, tex.height));
            Assert.AreEqual(255, ((UnityEngine.Color32)tex.GetPixel(0, 0)).b);
            Assert.AreEqual(255, ((UnityEngine.Color32)tex.GetPixel(0, 1)).r);
            UnityEngine.Object.DestroyImmediate(tex);
            Assert.IsNull(WindowsClipboard.DibToPng(new byte[10]));
            dib[5] = 100; // claims to be far wider than its data
            Assert.IsNull(WindowsClipboard.DibToPng(dib));
        }

        [TestCase("", false, "chat")]
        [TestCase("", true, "terminal")]
        [TestCase("chat", true, "chat")]
        [TestCase("terminal", false, "terminal")]
        public void DefaultView_NewUsersGetChat_ExistingUsersKeepTerminal(string saved, bool usedBefore, string expected) =>
            Assert.AreEqual(expected, BridgeSettings.ChooseView(saved, usedBefore));

        [TestCase("claude", "Claude")]
        [TestCase("codex", "ChatGPT")]
        [TestCase("antigravity", "Gemini")]
        public void Model_NamesTheAiTheHelperIsRunning(string cli, string name)
        {
            var m = new ChatModel();
            m.Apply("{\"t\":\"session\",\"session\":{\"phase\":\"ready\",\"cli\":\"" + cli + "\"}}");
            Assert.AreEqual(name, m.Ai);
        }

        [Test]
        public void Model_Clear_ForgetsThePreviousAi()
        {
            ChatModel m = Loaded();
            bool redrawn = false;
            m.Reset = () => redrawn = true;
            m.Clear();
            Assert.IsTrue(redrawn);
            Assert.AreEqual(0, m.Items.Count + m.Models.Count);
            Assert.AreEqual("", m.Email + m.Plan);
        }

        [Test]
        public void Antigravity_ChatConfig_UsesItsOwnFolderAndThisProject()
        {
            var config = AgenLink.Cli.CliRegistry.Find("antigravity").BuildChatConfig();
            StringAssert.Contains("AgenLink", (string)config["home"]);
            StringAssert.DoesNotContain(".gemini", (string)config["home"]);
            Assert.AreEqual(BridgeSettings.SessionPort.ToString(), (string)config["mcp"]["env"]["AGEN_LINK_PORT"]);
            Assert.AreEqual("antigravity", (string)config["mcp"]["env"]["AGEN_LINK_CLI"]);
        }

        [Test]
        public void Update_ItemsAndUndoSurviveTheMove()
        {
            try
            {
                ChatUndo.Begin("i1"); ChatUndo.OnCommand("create_gameobject", ""); ChatUndo.End();
                ChatModel m = Loaded();
                // The new helper's first snapshot already holds what the old one showed.
                m.Apply("{\"t\":\"snapshot\",\"session\":{\"phase\":\"ready\",\"conversation\":\"c-1\"},\"items\":[{\"id\":\"i1\",\"kind\":\"user\",\"text\":\"make\"}," +
                        "{\"id\":\"i2\",\"kind\":\"changes\",\"turn\":\"i1\"},{\"id\":\"i3\",\"kind\":\"turn\",\"turn\":\"i1\",\"status\":\"ok\"}]}");
                ChatView.KeepOrClearUndo(m);

                Assert.AreEqual(new[] { "i1", "i2", "i3" }, m.Items.Select(i => i.Id).ToArray());
                Assert.IsTrue(ChatUndo.Offers("i1"), "the undo card still offers to undo");
            }
            finally { ChatUndo.Clear(); }
        }

        [Test]
        public void Update_WithoutAConversationIdWaitsForTheUser()
        {
            ChatModel m = Loaded();
            Assert.AreEqual(ChatView.UpdateStep.Restart, ChatView.NextUpdateStep(m), "nothing sent yet: just restart");

            m.Apply("{\"t\":\"item\",\"item\":{\"id\":\"i2\",\"kind\":\"user\",\"text\":\"hi\"}}");
            Assert.AreEqual(ChatView.UpdateStep.AskFirst, ChatView.NextUpdateStep(m), "a helper from v0.4.5 gives no conversation id");
            Assert.AreEqual("Agen-Link was updated. Restart the chat to finish. This starts a new conversation.", ChatView.UpdatedNotice);

            m.Apply("{\"t\":\"session\",\"session\":{\"phase\":\"ready\",\"conversation\":\"c-1\"}}");
            Assert.AreEqual(ChatView.UpdateStep.Continue, ChatView.NextUpdateStep(m));
        }

        [Test]
        public void Retry_AfterAFailedMoveToAnUpdatedHelperKeepsTheConversation()
        {
            var move = new ChatView.HelperStart { Conversation = "c-1", Items = new Newtonsoft.Json.Linq.JArray("item") };

            ChatView.HelperStart again = ChatView.RetryStart(move, "offline");
            Assert.AreSame(move, again, "the same conversation and items again, not an empty chat");

            Assert.IsNull(ChatView.RetryStart(null, "offline"), "no move under way: a new chat");
            Assert.IsNull(ChatView.RetryStart(move, "error"), "the helper runs, so Restart asks it, as before");
            Assert.IsNull(ChatView.MoveStillPending(move, "ready"), "a move is over once the new helper is ready");
            Assert.AreSame(move, ChatView.MoveStillPending(move, "offline"));
            Assert.AreSame(move, ChatView.MoveStillPending(move, "starting"));
        }

        [Test]
        public void SetupList_ShowsOnlyOnceKnownThatSomethingIsMissing()
        {
            // After every script recompile nothing is known for a moment. That must not look like setup was lost.
            Assert.IsFalse(ChatView.ShowSetup(known: false, ready: false, helperAlive: false), "still looking: the normal connecting state");
            Assert.IsFalse(ChatView.ShowSetup(known: false, ready: false, helperAlive: true));
            Assert.IsTrue(ChatView.ShowSetup(known: true, ready: false, helperAlive: false), "known to be missing: the list");
            Assert.IsFalse(ChatView.ShowSetup(known: true, ready: true, helperAlive: false));
            Assert.IsFalse(ChatView.ShowSetup(known: true, ready: false, helperAlive: true), "a helper that still runs was set up");
        }

        [Test]
        public void Start_ReconnectsAtOnceToAHelperThatStillRuns()
        {
            Assert.IsTrue(ChatView.StartNow(ready: false, helperAlive: true), "no wait for the lookups after a recompile");
            Assert.IsTrue(ChatView.StartNow(ready: true, helperAlive: false));
            Assert.IsFalse(ChatView.StartNow(ready: false, helperAlive: false), "nothing to connect to, and not known to be ready");
        }
    }
}
