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
            Assert.AreEqual("<color=#D9A441>a*b*c</color>", ChatMarkdown.Rich("`a*b*c`"));
            Assert.AreEqual("List<noparse><</noparse>int>", ChatMarkdown.Rich("List<int>"));
        }

        [TestCase("", false, "chat")]
        [TestCase("", true, "terminal")]
        [TestCase("chat", true, "chat")]
        [TestCase("terminal", false, "terminal")]
        public void DefaultView_NewUsersGetChat_ExistingUsersKeepTerminal(string saved, bool usedBefore, string expected) =>
            Assert.AreEqual(expected, BridgeSettings.ChooseView(saved, usedBefore));
    }
}
