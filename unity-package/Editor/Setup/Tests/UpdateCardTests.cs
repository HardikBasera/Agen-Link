using NUnit.Framework;
using AgenLink.Setup;

/// <summary>When the chat shows the "out of date" card and what it says. No lookups: every input is given.</summary>
public class UpdateCardTests
{
    private static Latest Newest(string version = "0.177.4", string model = null, bool modelsKnown = true) =>
        new Latest { Version = version, NeededFor = model, NeededVersion = model == null ? null : version, ModelsKnown = modelsKnown };

    private static UpdateCard.Card Card(Age age = Age.Clearly, Program p = Program.Codex, Latest latest = null, bool canUpdate = true,
        string command = "npm install -g @openai/codex@latest", string notNow = null, bool question = false) =>
        UpdateCard.Build(p, age, "0.153.4", latest ?? Newest(), canUpdate, command, notNow, question);

    [Test]
    public void Card_AppearsOnlyWhenClearlyBehind()
    {
        Assert.IsNull(Card(Age.Unknown));
        Assert.IsNull(Card(Age.Current));
        Assert.IsNull(Card(Age.Slightly), "slightly behind gets a small label, not a card");
        UpdateCard.Card card = Card(Age.Clearly);
        Assert.IsNotNull(card);
        StringAssert.StartsWith("Your ChatGPT (Codex) is out of date: 0.153.4 → 0.177.4.", card.Text);
        Assert.AreEqual("0.177.4", card.Version);
        Assert.IsNull(card.Command, "Agen-Link can update it, so the card has an Update button");
        Assert.IsNull(UpdateCard.Build(Program.Codex, Age.Clearly, "0.153.4", null, true, null, null, false), "nothing known about the newest version");
    }

    [Test]
    public void Later_HidesUntilANewerVersion()
    {
        Assert.IsNull(Card(notNow: "0.177.4"));
        Assert.IsNotNull(Card(latest: Newest("0.178.0"), notNow: "0.177.4"), "a newer version brings it back");
    }

    [Test]
    public void Card_NamesTheMissingModel()
    {
        StringAssert.EndsWith("You're missing newer models, including GPT-6.3-Astra.", Card(latest: Newest(model: "GPT-6.3-Astra")).Text);
        StringAssert.EndsWith("Newer models may be missing.", Card(latest: Newest(modelsKnown: false)).Text);
        StringAssert.DoesNotContain("models", Card(latest: Newest()).Text, "the list was read and nothing is missing");
        StringAssert.DoesNotContain("models", Card(p: Program.Claude, latest: Newest(modelsKnown: false)).Text, "only ChatGPT has a model list");
    }

    [Test]
    public void Card_IsNeverShownOverAnOpenQuestion()
    {
        Assert.IsNull(Card(question: true));
    }

    [Test]
    public void Card_ShowsTheCommandWhenAgenLinkCanNotUpdateIt()
    {
        UpdateCard.Card card = Card(canUpdate: false, command: "winget upgrade OpenAI.Codex");
        Assert.AreEqual("winget upgrade OpenAI.Codex", card.Command);
        Assert.IsNull(Card(canUpdate: false, command: null), "no update and no command: nothing useful to offer");
    }
}
