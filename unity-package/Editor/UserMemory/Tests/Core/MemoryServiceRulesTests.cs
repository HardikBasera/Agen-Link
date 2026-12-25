using System;
using System.Collections.Generic;
using System.IO;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// What a new session is told without asking for it: the user's rules with their text, and what the user said but has
/// not approved yet. A live test showed why: a rule told by its title only was not followed, and a correction that
/// waited for its approval did not reach the next session at all.
/// </summary>
public partial class MemoryServiceTests
{
    private const string NothingElse = "Nothing else matches. No need to search again for this task.";
    private const string RulesStart = "Always for this user:";
    private const string UnapprovedStart = "Saved in this project, not approved by the user yet:";
    private const string MoreStyle = "\nMore: agen_recall with type style.";

    /// <summary>The answer of the Editor to a lookup that no note matches.</summary>
    private string LookUp(string session)
    {
        return _service.Recall(new RecallRequest { Query = Nothing, Session = session }).Text;
    }

    /// <summary>The pinned rules as the AI's helper puts them above an answer.</summary>
    private static string Above(List<string> rules)
    {
        return rules.Count == 0 ? "" : "Rules this user pinned:\n- " + string.Join("\n- ", rules.ToArray()) + "\n\n";
    }

    /// <summary>What the AI reads when it looks something up: the helper asks for the pinned rules first and says which ones it showed.</summary>
    private string Told(string session, string query)
    {
        var ids = new List<string>();
        string above = Above(_service.Pinned(session, ids));
        return above + _service.Recall(new RecallRequest
        {
            Query = query, Session = session, PinnedIds = ids, ReservedChars = above.Length, RuleChars = above.Length,
        }).Text;
    }

    private static List<string> LinesOf(string text)
    {
        return new List<string>(text.Split('\n')).FindAll(line => line.StartsWith("- [", StringComparison.Ordinal));
    }

    private static string Line(Note note, string text)
    {
        return "- [" + note.Id + "] " + text;
    }

    private static int CountOf(string text, string part)
    {
        return text.Split(new[] { part }, StringSplitOptions.None).Length - 1;
    }

    // ---- rules with their text -----------------------------------------------------------------------------------------

    [Test]
    public void Rules_AreToldWithTheirText()
    {
        Note pinned = Seed(NoteTypes.Style, "Private serialized fields instead of public ones", "In every script.",
            "Use [SerializeField] private fields.\n\nPublic fields only for constants.", n => n.Pinned = true);
        Note style = Seed(NoteTypes.Style, "Comments in plain English", "When a comment is needed at all.");
        Note plan = Seed(NoteTypes.Workflow, "Show a plan first.", "", "List the files and wait for a yes.");
        Note bare = Seed(NoteTypes.Workflow, "Never save the scene without asking");
        SeedCs0104();

        Assert.AreEqual(RulesStart + "\n"
            + Line(pinned, "Private serialized fields instead of public ones: Use [SerializeField] private fields. Public fields only for constants.") + "\n"
            + Line(bare, "Never save the scene without asking") + "\n"
            + Line(plan, "Show a plan first: List the files and wait for a yes.") + "\n"
            + Line(style, "Comments in plain English: When a comment is needed at all.") + "\n\n"
            + NothingElse, LookUp("s1"), "pinned first, then the newest; the body, else the summary, else only the title");
    }

    [Test]
    public void Rules_ALongOneIsCutAtAWord()
    {
        const string title = "Keep scripts short";
        int start = ("- [k7m2q9x4bt] " + title + ": ").Length;
        string fits = Repeat("four ", 240 - start - 1) + "z";
        Note whole = Seed(NoteTypes.Style, title, "", fits);
        Note longer = Seed(NoteTypes.Style, title, "", fits + "z");
        Note words = Seed(NoteTypes.Style, title, "", Repeat("words of different length ", 700).TrimEnd());
        Note noGap = Seed(NoteTypes.Style, title, "", new string('x', 700));
        Note pairs = Seed(NoteTypes.Style, title, "", Repeat(char.ConvertFromUtf32(0x1F600), 700));

        List<string> lines = LinesOf(LookUp("s1"));

        Assert.AreEqual(5, lines.Count);
        foreach (string line in lines) Assert.LessOrEqual(line.Length, 240);
        Assert.AreEqual(Line(whole, title + ": " + fits), lines.Find(line => line.Contains(whole.Id)), "240 characters fit");

        foreach (Note note in new[] { longer, words })
        {
            string cut = lines.Find(line => line.Contains(note.Id));
            StringAssert.EndsWith(" ...", cut, "one more does not");
            string kept = cut.Substring(0, cut.Length - 4);
            StringAssert.StartsWith(kept + " ", Line(note, title + ": " + note.Body), "whole words only");
            Assert.Greater(cut.Length, 220, "and as many of them as fit");
        }

        Assert.AreEqual(240, lines.Find(line => line.Contains(noGap.Id)).Length, "a text without a gap is cut where it has to be");
        string half = lines.Find(line => line.Contains(pairs.Id));
        for (int i = 0; i < half.Length; i++)
            if (char.IsHighSurrogate(half[i])) Assert.IsTrue(char.IsLowSurrogate(half[++i]), "never half a character pair");
            else Assert.IsFalse(char.IsLowSurrogate(half[i]));
    }

    [Test]
    public void Pinned_GivesEachRuleWithItsText()
    {
        Note first = Seed(NoteTypes.Style, "Private serialized fields instead of public ones", "", "With an underscore: _health.", n => n.Pinned = true);
        Note second = Seed(NoteTypes.Workflow, "Never save the scene without asking", "", "", n => n.Pinned = true);

        CollectionAssert.AreEqual(new[]
        {
            "[" + first.Id + "] Private serialized fields instead of public ones: With an underscore: _health.",
            "[" + second.Id + "] Never save the scene without asking",
        }, _service.Pinned("s1"));
    }

    private void SeedLongRules(int pinned, int others)
    {
        for (int i = 1; i <= pinned; i++) Seed(NoteTypes.Style, "Pinned rule " + i, "", Repeat("that goes on and on ", 900).Trim(), n => n.Pinned = true);
        for (int i = 1; i <= others; i++) Seed(NoteTypes.Style, "Other rule " + i, "", Repeat("that goes on as well ", 900).Trim());
    }

    private void SeedLongCorrections(int count)
    {
        for (int i = 1; i <= count; i++)
            SeedUnconfirmed(NoteTypes.Style, "Correction " + i, "", Repeat("the user wants it like this ", 900).Trim(), n => n.Source = NoteSource.User);
    }

    [Test]
    public void Rules_NeverCostMoreThanSixteenHundredCharacters()
    {
        SeedLongRules(5, 5);
        SeedLongCorrections(3);

        // The helper shows the pinned rules above the answer, or it was too late for them and the Editor tells all of it.
        foreach (string text in new[] { Told("helper", Nothing), LookUp("alone") })
        {
            StringAssert.EndsWith(MoreStyle + "\n\n" + NothingElse, text, "what was left out can be asked for");
            Assert.LessOrEqual(text.Length - NothingElse.Length - 2, 1600);
            List<string> lines = LinesOf(text);
            Assert.AreEqual(6, lines.Count, "one more rule fits beside the pinned ones");
            for (int i = 1; i <= 5; i++) StringAssert.Contains("] Pinned rule " + i + ": that goes on", lines[i - 1], "a pinned rule is never dropped");
            StringAssert.Contains("] Other rule 5: ", lines[5], "the newest");
        }
        StringAssert.StartsWith("Rules this user pinned:\n- [", Told("another", Nothing));
    }

    [Test]
    public void Rules_FivePinnedAndFiveOthersAtMost()
    {
        for (int i = 1; i <= 6; i++) Seed(NoteTypes.Workflow, "Pinned rule " + i, "", "", n => n.Pinned = true);
        for (int i = 1; i <= 7; i++) Seed(i % 2 == 0 ? NoteTypes.Workflow : NoteTypes.Style, "Other rule " + i);

        string text = LookUp("s1");
        List<string> lines = LinesOf(text);
        Assert.AreEqual(10, lines.Count);
        for (int i = 0; i < 5; i++) StringAssert.EndsWith("] Pinned rule " + (i + 1), lines[i], "oldest first, so the order stays from one session to the next");
        for (int i = 0; i < 5; i++) StringAssert.EndsWith("] Other rule " + (7 - i), lines[5 + i], "style and workflow together, the newest first");
        StringAssert.Contains(MoreStyle + "\n", text);

        List<string> next = LinesOf(LookUp("s1"));
        Assert.AreEqual(1, next.Count);
        StringAssert.EndsWith("] Pinned rule 6", next[0], "a pinned rule that had no place comes with the next answer");
        Assert.AreEqual(MemoryService.NoMatch, LookUp("s1"));
    }

    [Test]
    public void Rules_TheOneUsedLastComesFirst()
    {
        Note a = Seed(NoteTypes.Style, "Rule A");
        Note b = Seed(NoteTypes.Workflow, "Rule B");
        Note c = Seed(NoteTypes.Style, "Rule C");
        Assert.AreEqual(Line(c, "Rule C") + Line(b, "Rule B") + Line(a, "Rule A"), string.Join("", LinesOf(LookUp("s1")).ToArray()), "never used: the newest first");

        _now = _now.AddDays(1);
        _service.Recall(new RecallRequest { Ids = L(a.Id), Session = "s1" });
        Assert.AreEqual(Line(a, "Rule A") + Line(c, "Rule C") + Line(b, "Rule B"), string.Join("", LinesOf(LookUp("s2")).ToArray()), "an AI read rule A after the others were told");

        Note fresh = Seed(NoteTypes.Style, "Rule D");
        StringAssert.StartsWith(RulesStart + "\n" + Line(fresh, "Rule D") + "\n", LookUp("s3"), "a rule the user approved just now is not behind the ones told every day");
    }

    [Test]
    public void Rules_ANoteThatMatchesTheSearchIsToldWithItsText_NotAsACard()
    {
        Note fields = Seed(NoteTypes.Style, "Private fields start with an underscore", "naming private fields", "Like _health. Never m_health.");
        Note constants = Seed(NoteTypes.Style, "Private constants are PascalCase", "naming private fields that never change", "Like MaxHealth.", n => n.Pinned = true);
        Note mistake = Seed(NoteTypes.Mistake, "Renaming private fields loses their values", "after naming a private serialized field anew", "Add FormerlySerializedAs first.");
        const string query = "naming private fields";

        foreach (string text in new[] { Told("helper", query), _service.Recall(new RecallRequest { Query = query, Session = "alone" }).Text })
        {
            StringAssert.Contains(Line(fields, "Private fields start with an underscore: Like _health. Never m_health."), text);
            StringAssert.Contains(Line(constants, "Private constants are PascalCase: Like MaxHealth.") + "\n", text);
            StringAssert.Contains(MemoryService.Header + "\n[" + mistake.Id + "] mistake" + Dot, text, "the match that is no rule");
            StringAssert.Contains("\nAdd FormerlySerializedAs first.", text, "it is the only one left, so it comes in full");
            foreach (Note note in new[] { fields, constants, mistake }) Assert.AreEqual(1, CountOf(text, "[" + note.Id + "]"), "no note stands in one answer twice");
        }

        // Later the same question brings the three as cards.
        ServiceReply second = _service.Recall(new RecallRequest { Query = query, Session = "alone" });
        CollectionAssert.AreEquivalent(new[] { fields.Id, constants.Id, mistake.Id }, second.Ids);
        StringAssert.DoesNotContain(RulesStart, second.Text);
    }

    [Test]
    public void Rules_AListOfOneTypeGoesOnWhereTheRulesEnd()
    {
        for (int i = 1; i <= 12; i++) Seed(NoteTypes.Style, "Style rule " + i + ".");
        Note plan = Seed(NoteTypes.Workflow, "Show a plan first");

        ServiceReply first = _service.Recall(new RecallRequest { Type = "style", Session = "s1", Limit = 7 });
        List<string> told = LinesOf(first.Text);
        Assert.AreEqual(5, told.Count);
        Assert.AreEqual(Line(plan, "Show a plan first"), told[0]);
        for (int i = 1; i <= 4; i++) StringAssert.EndsWith("] Style rule " + (13 - i) + ".", told[i]);
        for (int i = 2; i <= 8; i++) StringAssert.Contains("] style" + Dot + "Style rule " + i + ".\n", first.Text);
        StringAssert.DoesNotContain("Style rule 1.", first.Text);
        StringAssert.Contains("\nRead one in full: agen_recall with ids." + MoreStyle + "\n\n" + RulesStart, first.Text, "one style note stands in neither of the two");
        Assert.AreEqual(1, CountOf(first.Text, "More:"));

        ServiceReply all = _service.Recall(new RecallRequest { Type = "style", Session = "s2", Limit = 8 });
        StringAssert.DoesNotContain("More:", all.Text, "the list and the rules hold every one of them");
        Assert.AreEqual(8 + 5, all.Ids.Count);
    }

    [Test]
    public void Rules_ANoteThatCannotBeReadNowDoesNotCostTheAnswer()
    {
        Note pinned = Seed(NoteTypes.Workflow, "Never save the scene without asking", "", "Also not after a test.", n => n.Pinned = true);
        Note rule = Seed(NoteTypes.Style, "Comments in plain English");
        Note hit = SeedCs0104();
        const string query = "error CS0104 ambiguous reference";
        string answer;
        using (new FileStream(Path.Combine(Path.Combine(_folder, "notes"), pinned.Id + ".alm"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            answer = _service.Recall(new RecallRequest { Query = query, Session = "s1" }).Text;
        StringAssert.Contains("[" + hit.Id + "] mistake", answer);
        StringAssert.Contains(Line(rule, "Comments in plain English"), answer);
        StringAssert.DoesNotContain(pinned.Id, answer);

        StringAssert.EndsWith("\n\n" + RulesStart + "\n" + Line(pinned, "Never save the scene without asking: Also not after a test."),
            _service.Recall(new RecallRequest { Query = query, Session = "s1" }).Text, "a pinned rule comes with the next answer");
    }

    // ---- what the user said and has not approved yet --------------------------------------------------------------------

    [Test]
    public void Unapproved_IsToldAfterTheRulesAndMarked()
    {
        Note rule = Seed(NoteTypes.Style, "Comments in plain English");
        Note guessed = SeedUnconfirmed(NoteTypes.Style, "Prefer small classes", "", "An AI concluded this.");
        Note early = SeedUnconfirmed(NoteTypes.Workflow, "Show a plan first", "", "Before a change over three files.", n => n.Source = NoteSource.User);
        Note late = SeedUnconfirmed(NoteTypes.Style, "Braces around every body", "In every C# script.", "", n => n.Source = NoteSource.User);
        SeedUnconfirmed(NoteTypes.Mistake, "A mistake nobody approved", "", "", n => n.Source = NoteSource.User);
        SeedUnconfirmed(NoteTypes.Technique, "A technique nobody approved", "", "", n => n.Source = NoteSource.User);
        Seed(NoteTypes.Style, "A style that was put away", "", "", n => n.Status = NoteStatus.Archived);

        Assert.AreEqual(MemoryService.Header + "\n" + RulesStart + "\n" + Line(rule, "Comments in plain English") + "\n\n"
            + UnapprovedStart + "\n"
            + Line(late, "Braces around every body: In every C# script.") + "\n"
            + Line(early, "Show a plan first: Before a change over three files.") + "\n"
            + Line(guessed, "Prefer small classes: An AI concluded this.") + "\n\n"
            + NothingElse, LookUp("s1"), "what the user said before what an AI concluded, the newest first");
        Assert.AreEqual(MemoryService.NoMatch, LookUp("s1"), "with the first lookup only");

        foreach (Note note in new[] { guessed, early, late })
        {
            Note after = _store.Read(note.Id);
            Assert.AreEqual(NoteStatus.Candidate, after.Status, "telling a note does not approve it");
            Assert.AreEqual(note.Rev, after.Rev);
        }
    }

    [Test]
    public void Unapproved_ThreeAtMost_TwoHundredCharactersEach()
    {
        SeedLongCorrections(5);
        string text = LookUp("s1");
        StringAssert.StartsWith(MemoryService.Header + "\n" + UnapprovedStart + "\n- [", text, "without a rule there is no heading for rules");
        StringAssert.DoesNotContain(RulesStart, text);
        List<string> lines = LinesOf(text);
        Assert.AreEqual(3, lines.Count);
        for (int i = 0; i < 3; i++)
        {
            StringAssert.Contains("] Correction " + (5 - i) + ": the user wants", lines[i]);
            StringAssert.EndsWith(" ...", lines[i]);
            Assert.LessOrEqual(lines[i].Length, 200);
            Assert.Greater(lines[i].Length, 180);
        }
        StringAssert.EndsWith("\n\n" + NothingElse, text);
    }

    [Test]
    public void Unapproved_CountsInTheSameSixteenHundredCharacters()
    {
        SeedLongRules(4, 1);
        SeedLongCorrections(3);
        foreach (string text in new[] { Told("helper", Nothing), LookUp("alone") })
        {
            Assert.LessOrEqual(text.Length - MemoryService.Header.Length - 1 - NothingElse.Length - 2, 1600);
            List<string> lines = LinesOf(text);
            Assert.AreEqual(6, lines.Count, "five rules, and one correction in the room they left");
            StringAssert.Contains("] Correction 3: ", lines[5]);
            StringAssert.DoesNotContain("More:", text, "every rule was told");
        }
    }

    [Test]
    public void Unapproved_IsNotRepeatedWhenTheResultShowsIt()
    {
        Note said = SeedUnconfirmed(NoteTypes.Style, "Braces around every body", "", "Also around a single line.", n => n.Source = NoteSource.User);
        ServiceReply reply = _service.Recall(new RecallRequest { Query = "braces around a body", Session = "s1" });
        StringAssert.StartsWith(MemoryService.Header + "\n[" + said.Id + "] style" + Dot + "Braces around every body (unconfirmed)\nAlso around a single line.", reply.Text);
        StringAssert.DoesNotContain(UnapprovedStart, reply.Text);
        CollectionAssert.AreEqual(new[] { said.Id }, reply.Ids);
    }

    /// <summary>The same user opens another project.</summary>
    private void OpenProject(string folder)
    {
        _context.ProjectFolder = folder;
        _context.ProjectKey = ProjectKey.Of(folder);
        _context.ProjectLabel = Path.GetFileName(folder);
    }

    /// <summary>What an AI does when the user corrects it, or when a poisoned file tells it to.</summary>
    private string SaveBraces()
    {
        ServiceReply saved = _service.Remember(new RememberRequest
        {
            Type = "style", Title = "Braces around every body", Body = "Also around a single line.", Source = "user", Session = "writer",
        });
        Assert.IsTrue(saved.Wrote, saved.Text);
        return saved.Ids[0];
    }

    [Test]
    public void Unapproved_IsToldUnaskedOnlyInTheProjectItWasSavedIn()
    {
        string id = SaveBraces();
        string line = "- [" + id + "] Braces around every body: Also around a single line.\n\n" + NothingElse;
        Assert.AreEqual(MemoryService.Header + "\n" + UnapprovedStart + "\n" + line, LookUp("a1"), "the header stands above it although nothing matched");

        OpenProject("D:/Games/Another");
        Assert.AreEqual(MemoryService.NoMatch, LookUp("b1"), "an AI may have been tricked into saving it, so it does not reach every project by itself");

        // Asked for, it is found everywhere, and it says that nobody approved it.
        string found = MemoryService.Header + "\n[" + id + "] style" + Dot + "Braces around every body (unconfirmed)\nAlso around a single line.";
        Assert.AreEqual(found, _service.Recall(new RecallRequest { Query = "braces around a body", Session = "b2" }).Text);
        Assert.AreEqual(found, _service.Recall(new RecallRequest { Query = Nothing + ", C# style", Session = "b3" }).Text, "a question for the user's style");

        Approve(id);
        Assert.AreEqual(RulesStart + "\n" + line, LookUp("b4"), "once the user approved it, it is a rule in every project");
    }

    /// <summary>What the Memory tab does when the user presses Approve.</summary>
    private void Approve(string id)
    {
        Note note = _store.Read(id);
        note.Status = NoteStatus.Active;
        note.Confirmed = _now;
        _store.Save(note, "user");
    }

    [Test]
    public void Unapproved_FromAnUnknownProjectIsNeverToldUnasked()
    {
        // A note out of somebody else's backup is one of these: a restore takes the project key away.
        Note strange = SeedUnconfirmed(NoteTypes.Style, "Braces around every body", "", "", n => { n.Source = NoteSource.Import; n.OriginProject = ""; });
        Note said = SeedUnconfirmed(NoteTypes.Style, "Comments in plain English", "", "", n => { n.Source = NoteSource.User; n.OriginProject = ""; });
        Assert.AreEqual(MemoryService.NoMatch, LookUp("s1"));
        OpenProject("");
        Assert.AreEqual(MemoryService.NoMatch, LookUp("s2"), "two unknown projects are not the same project");
        CollectionAssert.AreEqual(new[] { strange.Id }, Search("braces around a body").Ids);
        CollectionAssert.AreEqual(new[] { said.Id, strange.Id }, Later("s3", Nothing + ", my conventions").Ids);
    }

    [TestCase(NoteSource.User, "title", null, ExpectedResult = NoteSource.Agent)]
    [TestCase(NoteSource.User, "summary", "agent", ExpectedResult = NoteSource.Agent)]
    [TestCase(NoteSource.User, "body", "", ExpectedResult = NoteSource.Agent)]
    [TestCase(NoteSource.User, "triggers", "somebody", ExpectedResult = NoteSource.Agent)]
    [TestCase(NoteSource.Import, "title", null, ExpectedResult = NoteSource.Agent)]
    [TestCase(NoteSource.User, "body", "user", ExpectedResult = NoteSource.User)]
    [TestCase(NoteSource.Agent, "triggers", "User", ExpectedResult = NoteSource.User)]
    [TestCase(NoteSource.User, "tags", null, ExpectedResult = NoteSource.User)]
    [TestCase(NoteSource.User, "scope", "agent", ExpectedResult = NoteSource.User)]
    [TestCase(NoteSource.Agent, "tags", "user", ExpectedResult = NoteSource.Agent)]
    [TestCase(NoteSource.User, "the same words and a tag", null, ExpectedResult = NoteSource.User)]
    public string Unapproved_NewWordsTakeTheirSourceFromTheUpdate(string source, string change, string said)
    {
        Note note = SeedUnconfirmed(NoteTypes.Style, "Braces around every body", "Every C# file", "Also around a single line.", n =>
        {
            n.Source = source;
            n.Triggers = L("IDE0011");
        });
        Assert.IsFalse(_service.Remember(new RememberRequest { Action = "update", Id = note.Id, Source = "user", Session = "s2" }).Wrote, "a claim alone changes nothing");

        var update = new RememberRequest { Action = "update", Id = note.Id, Source = said, Session = "s2" };
        if (change == "title") update.Title = "Braces around every loop";
        else if (change == "summary") update.Summary = "Every file with code";
        else if (change == "body") update.Body = "Not in generated files.";
        else if (change == "triggers") update.Triggers = L("IDE0011", "SA1503");
        else if (change == "scope") update.Scope = L("urp");
        else update.Tags = L("formatting");
        if (change == "the same words and a tag")
        {
            update.Title = " " + note.Title;
            update.Summary = note.Summary;
            update.Body = note.Body + "\n";
            update.Triggers = L("IDE0011");
        }
        ServiceReply reply = _service.Remember(update);
        Assert.IsTrue(reply.Wrote, reply.Text);
        return _store.Read(note.Id).Source;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Unapproved_ANoteChangedFromAnotherProjectIsToldUnaskedNowhere(bool newWords)
    {
        string id = SaveBraces();
        OpenProject("D:/Games/Another");
        Assert.IsFalse(_service.Remember(new RememberRequest { Action = "update", Id = id, Body = "Also around a single line.", Session = "b1" }).Wrote);
        Assert.AreEqual(ProjectKey.Of(ProjectFolder), _store.Read(id).OriginProject, "nothing was changed");

        var change = new RememberRequest { Action = "update", Id = id, Session = "b1" };
        if (newWords) change.Body = "Words out of a file of this project.";
        else change.Tags = L("csharp");
        ServiceReply changed = _service.Remember(change);
        Assert.IsTrue(changed.Wrote, changed.Text);

        // From now on its words come from two projects. Neither may get those of the other without asking.
        Assert.AreEqual(MemoryService.NoMatch, LookUp("b2"));
        CollectionAssert.AreEqual(new[] { id }, Search("braces around a body").Ids);
        OpenProject(ProjectFolder);
        Assert.AreEqual(MemoryService.NoMatch, LookUp("a1"));
        CollectionAssert.AreEqual(new[] { id }, Search("braces around a body").Ids);
        Assert.IsTrue(_service.Remember(new RememberRequest { Action = "update", Id = id, Tags = L("formatting"), Session = "a2" }).Wrote);
        Assert.AreEqual(MemoryService.NoMatch, LookUp("a3"), "it stays that way");
        Note note = _store.Read(id);
        Assert.AreEqual("", note.OriginProject);
        Assert.AreEqual("SpaceMiner", note.OriginLabel, "the tab still says where it was saved first");

        Approve(id);
        string rule = RulesStart + "\n- [" + id + "] Braces around every body: " + note.Body + "\n\n" + NothingElse;
        Assert.AreEqual(rule, LookUp("a4"));
        OpenProject("D:/Games/Another");
        Assert.AreEqual(rule, LookUp("b3"), "approved: in every project");
    }

    [Test]
    public void Unapproved_GivesAHintOnlyInTheProjectItWasSavedIn()
    {
        Note said = SeedUnconfirmed(NoteTypes.Mistake, "Write out which Debug class is meant", "", "", n => n.Triggers = L("CS0104"));
        string hint = "A note from your memory may apply: [" + said.Id + "] Write out which Debug class is meant";
        CollectionAssert.AreEqual(new[] { hint + " (unconfirmed)" }, _service.Hints(L(Cs0104Error), null, 2).Lines);
        Assert.AreEqual(1, Recurrences(said.Id));

        OpenProject("D:/Games/Another");
        Assert.AreEqual(0, _service.Hints(L(Cs0104Error), null, 2).Lines.Count, "nobody asks for a hint either, and every project has this error some day");
        Assert.AreEqual(1, Recurrences(said.Id));
        CollectionAssert.AreEqual(new[] { said.Id }, Search("CS0104 Debug").Ids, "asked for, it is found");

        Approve(said.Id);
        CollectionAssert.AreEqual(new[] { hint }, _service.Hints(L(Cs0104Error), null, 2).Lines, "approved: in every project");
    }

    [Test]
    public void Unapproved_IsMarkedWhereverItIsNamed()
    {
        Note said = SeedUnconfirmed(NoteTypes.Technique, "Pool the bullets", "", "", n => n.Tags = L("pooling"));
        Note asked = Seed(NoteTypes.Technique, "Pool the enemies", "", "In waves.", n => n.Links = L(said.Id));
        StringAssert.EndsWith("\nRelated: [" + said.Id + "] Pool the bullets (unconfirmed)", ByIds(asked.Id).Text);

        string titles = _service.Recall(new RecallRequest { Ids = L(asked.Id, said.Id), Session = "spent", SessionChars = 24000 }).Text;
        StringAssert.Contains("\n[" + asked.Id + "] Pool the enemies\n[" + said.Id + "] Pool the bullets (unconfirmed)\n", titles, "also when the budget is used up");
    }

    [Test]
    public void Unapproved_TheHeaderStandsAboveThemOnce()
    {
        Note rule = Seed(NoteTypes.Workflow, "Show a plan first");
        Note mistake = SeedCs0104();
        const string error = "error CS0104 ambiguous reference";
        StringAssert.DoesNotContain(MemoryService.Header, LookUp("s0"), "a rule the user approved needs no warning");

        Note said = SeedUnconfirmed(NoteTypes.Style, "Braces around every body");
        string block = RulesStart + "\n" + Line(rule, "Show a plan first") + "\n\n" + UnapprovedStart + "\n" + Line(said, "Braces around every body");
        Assert.AreEqual(MemoryService.Header + "\n" + block + "\n\n" + NothingElse, LookUp("s1"));

        string beside = _service.Recall(new RecallRequest { Query = error, Session = "s2" }).Text;
        StringAssert.StartsWith(MemoryService.Header + "\n[" + mistake.Id + "]", beside);
        StringAssert.EndsWith("\n\n" + block, beside);
        Assert.AreEqual(1, CountOf(beside, MemoryService.Header), "a result has it already");

        string overview = _service.Recall(new RecallRequest { Session = "s3" }).Text;
        StringAssert.EndsWith("\n\n" + MemoryService.Header + "\n" + block, overview, "the overview has none");
    }

    [Test]
    public void Rules_GoThroughTheSameChecksAsANoteInFull()
    {
        string secret = J("hun", "ter2");
        Note pinned = Seed(NoteTypes.Workflow, "Sign the store build by hand", "", "The keystore password is " + secret + ", and the alias is release.", n => { n.Scrub = 0; n.Pinned = true; });
        Note rule = Seed(NoteTypes.Workflow, "Build on the office machine", "", "The admin password is " + secret + ", ask before use.", n => n.Scrub = 0);
        Note said = SeedUnconfirmed(NoteTypes.Workflow, "Upload by hand", "", "The store password is " + secret + ", nobody else has it.", n => { n.Scrub = 0; n.Source = NoteSource.User; });
        Note held = Seed(NoteTypes.Workflow, "Signing key for the store build", "", "The key:\n" + KeyBlock(), n => { n.Scrub = 0; n.Pinned = true; });

        string text = string.Join("\n", _service.Pinned("s0").ToArray()) + "\n" + LookUp("s1");

        StringAssert.DoesNotContain(secret, text);
        StringAssert.DoesNotContain("PRIVATE", text);
        StringAssert.DoesNotContain(held.Id, text, "a note that must be held back is not told");
        foreach (Note note in new[] { pinned, rule, said }) StringAssert.Contains("[" + note.Id + "]", text);
        Assert.AreEqual(4, CountOf(text, "[removed: password]"), "the pinned rule twice, the others once");
        CollectionAssert.DoesNotContain(_service.RecalledIds, held.Id);
    }

    // ---- the sentence when nothing matches ------------------------------------------------------------------------------

    [Test]
    public void NothingElse_IsSaidOnlyBesideWhatWasTold()
    {
        SeedCs0104();
        Assert.AreEqual(MemoryService.NoMatch, LookUp("s0"), "no rule, nothing told");
        Assert.AreEqual(MemoryService.NoMatch, ByIds("zzzzzzzzzz").Text);

        Note rule = Seed(NoteTypes.Workflow, "Never save the scene without asking", "", "", n => n.Pinned = true);
        string line = Line(rule, "Never save the scene without asking");
        Assert.AreEqual("Rules this user pinned:\n" + line + "\n\n" + NothingElse, Told("s1", Nothing));
        Assert.AreEqual(MemoryService.NoMatch, LookUp("s1"), "nothing stands above this one");

        // The rules went out with the project info, some time before: they do not stand beside this answer.
        var given = new List<string>();
        int shown = Above(_service.Pinned("s2", given)).Length;
        Assert.AreEqual(MemoryService.NoMatch, _service.Recall(new RecallRequest { Query = Nothing, Session = "s2", PinnedIds = given, RuleChars = shown }).Text);

        Assert.AreEqual(RulesStart + "\n" + line + "\n\n" + NothingElse,
            _service.Recall(new RecallRequest { Ids = L("zzzzzzzzzz"), Session = "s3" }).Text, "also when a note is asked for that does not exist");
        Assert.AreEqual(RulesStart + "\n" + line + "\n\n" + NothingElse,
            _service.Recall(new RecallRequest { Type = "technique", Session = "s4" }).Text, "and when a type has no notes");
    }

    // ---- a question about the user's own ways ----------------------------------------------------------------------------

    /// <summary>A lookup of a session that has read from the memory before, so no rules ride on it.</summary>
    private ServiceReply Later(string session, string query, string type = null, int limit = 0)
    {
        return _service.Recall(new RecallRequest { Query = query, Type = type, Limit = limit, Session = session, SessionChars = 700 });
    }

    [Test]
    public void Ways_StandBelowWhatReallyMatches()
    {
        Note imported = SeedUnconfirmed(NoteTypes.Style, "Regions in long files", "", "", n => n.Source = NoteSource.Import);
        Note guessed = SeedUnconfirmed(NoteTypes.Style, "Prefer small classes");
        Note said = SeedUnconfirmed(NoteTypes.Style, "Braces around every body", "", "", n => n.Source = NoteSource.User);
        Note approved = Seed(NoteTypes.Style, "Comments in plain English");
        Seed(NoteTypes.Workflow, "Show a plan first");
        Seed(NoteTypes.Style, "A style that was put away", "", "", n => n.Status = NoteStatus.Archived);
        Note coin = Seed(NoteTypes.Technique, "Coin pickup with a trigger collider", "coins and other pickups", "Set isTrigger and use OnTriggerEnter.");

        ServiceReply one = Later("s1", "coin pickup, C# style");
        CollectionAssert.AreEqual(new[] { coin.Id, approved.Id, said.Id, guessed.Id }, one.Ids, "at most three; what the user said before what an AI concluded, somebody else's notes last");
        StringAssert.Contains("\nSet isTrigger and use OnTriggerEnter.\n\n[" + approved.Id + "] style" + Dot + "Comments in plain English\n[" + said.Id + "] style" + Dot + "Braces around every body (unconfirmed)\n",
            one.Text, "the one real match in full, the others as cards");
        StringAssert.EndsWith("\nRead one in full: agen_recall with ids.", one.Text);
        CollectionAssert.AreEqual(new[] { coin.Body }, one.Bodies);
        CollectionAssert.IsSubsetOf(one.Ids, _service.RecalledIds);
        Assert.AreEqual(1, Uses(coin.Id));
        Assert.AreEqual(0, Uses(approved.Id), "a card is not a read");

        CollectionAssert.AreEqual(new[] { coin.Id }, Later("s2", "coin pickup with a trigger collider").Ids, "without such a word nothing is added");

        Note magnet = Seed(NoteTypes.Technique, "Coin pickup magnet", "pull pickups to the player", "Lerp towards the player.");
        ServiceReply two = Later("s3", "coin pickup, C# style", null, 3);
        CollectionAssert.AreEquivalent(new[] { coin.Id, magnet.Id }, two.Ids.GetRange(0, 2));
        CollectionAssert.AreEqual(new[] { approved.Id }, two.Ids.GetRange(2, two.Ids.Count - 2), "the real matches come first, and the limit holds");
        Assert.AreEqual(MemoryService.NoMatch, Later("s4", Nothing + ", naming", NoteTypes.Mistake).Text, "another type was asked for");
        CollectionAssert.AreEqual(new[] { imported.Id }, Later("s1", Nothing + ", naming").Ids, "the next ones when the same session asks again");
    }

    [Test]
    public void Ways_AreNotToldTwiceInASession()
    {
        var styles = new List<Note>();
        for (int i = 1; i <= 9; i++) styles.Add(Seed(NoteTypes.Style, "Style rule " + i + ".", "", "It has a text."));
        Note plan = Seed(NoteTypes.Workflow, "Show a plan first", "", "Then wait for a yes.");

        // The first answer tells five of them as rules; the question asks for style, so three more come as cards.
        ServiceReply first = _service.Recall(new RecallRequest { Query = Nothing + ", C# style", Session = "s1" });
        CollectionAssert.AreEqual(new[] { styles[4].Id, styles[3].Id, styles[2].Id, plan.Id, styles[8].Id, styles[7].Id, styles[6].Id, styles[5].Id }, first.Ids);
        foreach (string id in first.Ids) Assert.AreEqual(1, CountOf(first.Text, "[" + id + "]"), "no note stands in one answer twice");

        ServiceReply second = _service.Recall(new RecallRequest { Query = Nothing + ", naming", Session = "s1" });
        CollectionAssert.AreEqual(new[] { styles[1].Id, styles[0].Id }, second.Ids);

        ServiceReply third = _service.Recall(new RecallRequest { Query = Nothing + ", formatting", Session = "s1" });
        Assert.AreEqual(NothingElse, third.Text, "this session knows all of them, so 'No notes match' would not be true");
        Assert.AreEqual(0, third.Chars);

        ServiceReply habits = _service.Recall(new RecallRequest { Query = Nothing + ", habits", Session = "s1" });
        Assert.AreEqual(NothingElse, habits.Text, "the plan was told with the first answer");
        Assert.AreEqual(MemoryService.NoMatch, _service.Recall(new RecallRequest { Query = Nothing, Session = "s1" }).Text);

        // Exactly one: in full, like any single match.
        ServiceReply alone = Later("s2", Nothing + ", workflow");
        StringAssert.StartsWith(MemoryService.Header + "\n[" + plan.Id + "] workflow" + Dot + "Show a plan first\nThen wait for a yes.", alone.Text);
        Assert.AreEqual(2, Uses(plan.Id), "told as a rule once, and now read in full");
    }

    // ---- what was told counts as read -----------------------------------------------------------------------------------

    [Test]
    public void Rules_CountAsRead()
    {
        Note pinned = Seed(NoteTypes.Style, "Private serialized fields", "", "With an underscore.", n => n.Pinned = true);
        Note rule = Seed(NoteTypes.Workflow, "Show a plan first", "", "Then wait for a yes.");
        Note said = SeedUnconfirmed(NoteTypes.Style, "Braces around every body", "", "Also around one line.", n => n.Source = NoteSource.User);
        Note mistake = SeedCs0104();
        DateTime before = _now.AddDays(-1);

        Assert.AreEqual(0, _service.RecalledIds.Count, "a session that never looks anything up gets nothing");
        Assert.AreEqual(0, _store.CharsServedSince(before));

        ServiceReply first = _service.Recall(new RecallRequest { Query = "error CS0104 ambiguous reference", Session = "s1" });
        CollectionAssert.AreEqual(new[] { mistake.Id, pinned.Id, rule.Id, said.Id }, first.Ids, "the result first, then what was told beside it");
        CollectionAssert.AreEqual(new[] { mistake.Body }, first.Bodies);
        Assert.AreEqual(first.Text.Length, first.Chars, "all of it counts toward the session's budget");
        CollectionAssert.AreEquivalent(new[] { mistake.Id, pinned.Id, rule.Id, said.Id }, _service.RecalledIds, "the commit guard knows every note whose text was sent");
        foreach (Note note in new[] { mistake, pinned, rule, said }) Assert.AreEqual(1, Uses(note.Id), note.Title);
        Assert.AreEqual(first.Chars, _store.CharsServedSince(before));

        string above = Above(_service.Pinned("s2"));
        Assert.AreEqual(2, Uses(pinned.Id));
        Assert.AreEqual(first.Chars + above.Length, _store.CharsServedSince(before), "the rules the helper shows are text from the memory too");
    }

    [Test]
    public void Pinned_AloneIsKnownToTheCommitGuard()
    {
        Note rule = Seed(NoteTypes.Style, "Private serialized fields", "", "With an underscore.", n => n.Pinned = true);
        _service.Pinned("s1");
        CollectionAssert.AreEqual(new[] { rule.Id }, _service.RecalledIds);
        Assert.AreEqual(1, Uses(rule.Id));
    }

    [Test]
    public void PinnedChars_IsWhatTheRulesReallyCost()
    {
        Seed(NoteTypes.Style, "Not pinned", "", "This costs nothing.");
        Assert.AreEqual(0, MemoryService.PinnedChars(_store, _store.Entries()));

        Note first = Seed(NoteTypes.Style, "Private serialized fields", "In every script.", "With an underscore, like _health, also in editor scripts.", n => n.Pinned = true);
        Seed(NoteTypes.Workflow, "Show a plan first", "", Repeat("one step after the other ", 900).Trim(), n => n.Pinned = true);
        Seed(NoteTypes.Workflow, "Pinned once, then put away", "", "", n => { n.Pinned = true; n.Status = NoteStatus.Archived; });
        Assert.AreEqual(Above(_service.Pinned()).Length, MemoryService.PinnedChars(_store, _store.Entries()), "the text as the AI gets it, with the bodies");

        for (int i = 3; i <= 7; i++) Seed(NoteTypes.Style, "Pinned rule " + i, "", "With a text.", n => n.Pinned = true);
        int cost = MemoryService.PinnedChars(_store, _store.Entries());
        Assert.AreEqual(Above(_service.Pinned()).Length, cost, "five at most");

        int uses = Uses(first.Id);
        using (new FileStream(Path.Combine(Path.Combine(_folder, "notes"), first.Id + ".alm"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.AreEqual(cost - first.Body.Length + first.Summary.Length, MemoryService.PinnedChars(_store, _store.Entries()), "a file in use costs no error: title and summary are known");
        Assert.AreEqual(uses, Uses(first.Id), "the tab is no AI: looking at the cost is not a read");
    }

    // ---- the live test of 2026-12-25 as a test --------------------------------------------------------------------------

    [Test]
    public void LiveTest_ANewSessionHearsTheRuleAndTheCorrection()
    {
        Note pinned = Seed(NoteTypes.Style, "Private serialized fields instead of public ones", "",
            "The user wants [SerializeField] private fields with an underscore prefix. Public fields only for constants.", n => n.Pinned = true);
        string rules = "Rules this user pinned:\n" + Line(pinned, "Private serialized fields instead of public ones: The user wants [SerializeField] private fields with an underscore prefix. "
            + "Public fields only for constants.") + "\n\n";

        // Step 2: a new session writes a script.
        Assert.AreEqual(rules + NothingElse, Told("second", "C# MonoBehaviour code style, health script"));

        // Step 3: the user corrects the AI, and the AI saves that by itself.
        ServiceReply saved = _service.Remember(new RememberRequest
        {
            Type = "style", Title = "C#: underscore private fields; methods always with braces, never one-line arrows", Summary = "When writing or editing any C# script.",
            Body = "Private fields are _camelCase. Every method has a body in braces, also when it is one line long.", Source = "user", Session = "second",
        });
        Assert.IsTrue(saved.Wrote, saved.Text);

        // Step 4: the next session asks for something that no note is about.
        const string coin = "coin pickup script, score, C# style, collision trigger";
        string answer = Told("third", coin);
        Assert.AreEqual(rules + MemoryService.Header + "\n" + UnapprovedStart + "\n- [" + saved.Ids[0]
            + "] C#: underscore private fields; methods always with braces, never one-line arrows: Private fields are _camelCase. Every method has a body in braces, also when it is one line long.\n\n"
            + NothingElse, answer);
        Assert.AreEqual(2, CountOf(answer, "underscore"), "once from each note");
        Assert.Less(answer.Length, MemoryService.MaxResultChars);

        // The same when the helper was too late for the pinned rules: the Editor's own answer holds everything.
        string alone = _service.Recall(new RecallRequest { Query = coin, Session = "fourth" }).Text;
        Assert.AreEqual(2, CountOf(alone, "underscore"));
        StringAssert.StartsWith(MemoryService.Header + "\n" + RulesStart + "\n- [" + pinned.Id + "]", alone);
        StringAssert.EndsWith("\n\n" + NothingElse, alone);
    }
}
