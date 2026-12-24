using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// Ranking, the relevance floor and the three helpers around the search (similar notes, trigger matches, related
/// notes). Everything works on index entries in memory: no file, no clock, no randomness.
/// </summary>
public class SearchEngineTests
{
    private const string Lighting = "Bake lighting for static geometry";

    private static IndexEntry E(string id, string title, string summary = "", string type = NoteTypes.Technique, string tags = "",
        string triggers = "", string scope = "", string body = "", string status = NoteStatus.Active)
    {
        return new IndexEntry
        {
            Id = id, Type = type, Title = title, Summary = summary, Status = status, Source = NoteSource.User,
            Tags = SearchCorpus.Split(tags), Triggers = SearchCorpus.Split(triggers), Scope = SearchCorpus.Split(scope),
            BodyTerms = Tokenizer.TermCounts(body),
        };
    }

    /// <summary>Notes about other things, so that a word in a test is rare, as it would be in a real memory.</summary>
    private static List<IndexEntry> Others()
    {
        return new List<IndexEntry>
        {
            E("f1", "Route audio through a mixer", "Volume menu"), E("f2", "Save slots as json", "Persistence"),
            E("f3", "Commit often with git", "Version control"), E("f4", "Follow camera with damping", "Third person"),
            E("f5", "Blend tree for walking", "Locomotion"), E("f6", "Addressables for optional content", "Downloads"),
            E("f7", "Coyote time for jumps", "Platformer"), E("f8", "Profile on the device", "Performance"),
        };
    }

    private static List<IndexEntry> With(params IndexEntry[] notes)
    {
        List<IndexEntry> all = Others();
        all.AddRange(notes);
        return all;
    }

    private static string Ids(IEnumerable<SearchHit> hits) { return string.Join(",", hits.Select(h => h.Entry.Id).ToArray()); }

    private static string Ids(IEnumerable<IndexEntry> notes) { return string.Join(",", notes.Select(n => n.Id).ToArray()); }

    private static List<SearchHit> Find(List<IndexEntry> notes, string query, SearchContext context = null)
    {
        return SearchEngine.Search(notes, query, null, 5, context);
    }

    // ---- the user's own ways ----------------------------------------------------------------------------------------

    [TestCase("coin pickup script, score, C# style, collision trigger", "style")]
    [TestCase("Naming conventions for prefabs", "style")]
    [TestCase("any preferences for formatting?", "style")]
    [TestCase("build a menu HOW I LIKE it", "style")]
    [TestCase("my usual workflow", "workflow")]
    [TestCase("work habits and code styles", "style,workflow")]
    [TestCase("a preference, a convention", "style")]
    [TestCase("format a number in the score label", "")]
    [TestCase("the name of the scene is empty", "")]
    [TestCase("GUIStyle font size", "")]
    [TestCase("I like how it looks, how do I like it more", "")]
    [TestCase("coin pickup, collision trigger", "")]
    [TestCase("", "")]
    [TestCase(null, "")]
    public void Ways_AQuestionNamesTheKindOfNoteItWants(string question, string types)
    {
        Assert.AreEqual(types, string.Join(",", SearchEngine.WaysAskedFor(question).ToArray()));
    }

    [Test]
    public void Ways_AnItemOfTheQuestionThatIsATagIsEvidence()
    {
        List<IndexEntry> notes = With(
            E("style", "Braces around every body", type: NoteTypes.Style, tags: "csharp"),
            E("by-rule", "Methods stay short", type: NoteTypes.Style, tags: NoteRules.NormalizeTag("C#")),   // written as "c"
            E("async", "Prefer one long fade to many short ones", type: NoteTypes.Workflow, tags: "coroutines"),
            E("lesson", "Structs are copied", type: NoteTypes.Mistake, tags: "csharp"),
            E("common", "Ask before a new package", type: NoteTypes.Workflow, tags: "script|unity|game"));

        Assert.AreEqual("by-rule,style", Sorted(Find(notes, "coin pickup, score, C# script, collision trigger, unity game")),
            "a rule for all scripts shares nothing else with a task; a lesson needs more than one of six words, and a tag that fits any note is no evidence");
        Assert.AreEqual("async", Sorted(Find(notes, "enemy waves, coroutine, boss door, difficulty curve, lives")), "in another form of the word");
        Assert.AreEqual("", Sorted(Find(notes, "enemy waves, coroutine scheduler, boss door, difficulty curve, lives")), "the item says more than the tag");
        Assert.AreEqual("", Sorted(Find(notes, "Port a web server with five tables and a login page from Java to C#")), "a word inside a sentence may mean something else");
    }

    private static string Sorted(List<SearchHit> hits)
    {
        List<string> ids = hits.ConvertAll(hit => hit.Entry.Id);
        ids.Sort(string.CompareOrdinal);
        return string.Join(",", ids.ToArray());
    }

    // ---- ranking by field -------------------------------------------------------------------------------------------

    [Test]
    public void Search_RanksByTheFieldTheWordIsIn()
    {
        List<IndexEntry> notes = With(
            E("in-summary", "Delta four", "zebra"), E("in-tag", "Gamma three", tags: "zebra"), E("in-title", "Zebra two"),
            E("in-trigger", "Alpha one", triggers: "zebra"), E("in-body", "Epsilon five", body: "A zebra walks by."));
        Assert.AreEqual("in-trigger,in-title,in-tag,in-summary", Ids(Find(notes, "zebra")),
            "trigger, title, tag, summary; one ordinary word in a body alone is no evidence");
    }

    [Test]
    public void Search_ATitleMatchBeatsABodyMatch()
    {
        List<IndexEntry> notes = With(
            E("b1", "Sort hits by distance", tags: "layer|mask", body: "A raycast returns the first hit."),
            E("a1", "Raycast against the ground", tags: "layer|mask"));
        List<SearchHit> hits = Find(notes, "raycast layer mask");
        Assert.AreEqual("a1,b1", Ids(hits));
        Assert.Greater(hits[0].Score, hits[1].Score);
    }

    // ---- filters and limits -----------------------------------------------------------------------------------------

    [Test]
    public void Search_TypeFilter_KeepsOnlyThatType()
    {
        List<IndexEntry> notes = With(E("s1", "Shader naming", type: NoteTypes.Style), E("m1", "Shader compile mistake", type: NoteTypes.Mistake));
        Assert.AreEqual("m1", Ids(SearchEngine.Search(notes, "shader", NoteTypes.Mistake, 5, null)));
        Assert.AreEqual("s1", Ids(SearchEngine.Search(notes, "shader", NoteTypes.Style, 5, null)));
        Assert.AreEqual(2, SearchEngine.Search(notes, "shader", null, 5, null).Count);
        Assert.AreEqual(0, SearchEngine.Search(notes, "shader", "banana", 5, null).Count);
    }

    [Test]
    public void Search_TypeFilter_IgnoresCase_AndABlankTypeIsNoFilter()
    {
        List<IndexEntry> notes = With(E("s1", "Shader naming", type: NoteTypes.Style), E("m1", "Shader compile mistake", type: NoteTypes.Mistake));
        Assert.AreEqual(2, SearchEngine.Search(notes, "shader", "", 5, null).Count, "an empty type means every type, as null does");
        Assert.AreEqual(2, SearchEngine.Search(notes, "shader", "  ", 5, null).Count);
        Assert.AreEqual("m1", Ids(SearchEngine.Search(notes, "shader", "Mistake", 5, null)));
        Assert.AreEqual("m1", Ids(SearchEngine.Search(notes, "shader", " MISTAKE ", 5, null)));
    }

    [Test]
    public void Search_LimitIsKeptBetweenOneAndTwenty()
    {
        var notes = new List<IndexEntry>();
        for (int i = 0; i < 25; i++) notes.Add(E("n" + i.ToString("00"), "Shader tip"));
        Assert.AreEqual(1, SearchEngine.Search(notes, "shader", null, 0, null).Count);
        Assert.AreEqual(1, SearchEngine.Search(notes, "shader", null, -7, null).Count);
        Assert.AreEqual(3, SearchEngine.Search(notes, "shader", null, 3, null).Count);
        Assert.AreEqual(20, SearchEngine.Search(notes, "shader", null, 100, null).Count);
    }

    [Test]
    public void Search_ArchivedNotesAreNeverReturned()
    {
        List<IndexEntry> notes = With(E("old", "Zebra crossing", triggers: "zebra", status: NoteStatus.Archived), E("new", "Zebra stripes"));
        Assert.AreEqual("new", Ids(Find(notes, "zebra")));
        Assert.AreEqual(0, SearchEngine.Search(notes, "crossing", null, 5, null).Count);
    }

    [Test]
    public void Search_ArchivedNotesDoNotChangeHowRareAWordIs()
    {
        // How much a word counts depends on how many notes hold it. Notes that were put away must not be counted,
        // or a memory with many old notes about zebras would stop finding the one that is left.
        Func<List<IndexEntry>> few = () => With(E("z", "Zebra crossing rules", "Stripes"), E("y", "Crossing guard", "School"));
        List<IndexEntry> plain = few();
        List<IndexEntry> crowded = few();
        for (int i = 0; i < 40; i++) crowded.Add(E("old" + i.ToString("00"), "Zebra facts", "Zebra stripes", status: NoteStatus.Archived));

        foreach (string question in new[] { "zebra crossing", "crossing" })
        {
            List<SearchHit> one = Find(plain, question);
            List<SearchHit> two = Find(crowded, question);
            Assert.AreEqual(question == "crossing" ? "y,z" : "z", Ids(one), question);
            Assert.AreEqual(Ids(one), Ids(two), question);
            for (int i = 0; i < one.Count; i++) Assert.AreEqual(one[i].Score, two[i].Score, 1e-12, "the score of " + one[i].Entry.Id);
        }

        const string longQuestion = "a zebra crossing on the way to school near the bakery and the old library";
        Assert.AreEqual("y,z", Ids(Find(plain, longQuestion).OrderBy(h => h.Entry.Id)));
        Assert.AreEqual("y,z", Ids(Find(crowded, longQuestion).OrderBy(h => h.Entry.Id)), "and the same notes pass the floor");
    }

    [Test]
    public void Search_NullAndEmptyQuestionsFindNothing()
    {
        List<IndexEntry> notes = With(E("a", "Zebra"), null);
        Assert.AreEqual(0, SearchEngine.Search(notes, null, null, 5, null).Count);
        Assert.AreEqual(0, SearchEngine.Search(notes, "", null, 5, null).Count);
        Assert.AreEqual(0, SearchEngine.Search(notes, "   \n", null, 5, null).Count);
        Assert.AreEqual(0, SearchEngine.Search(notes, "the of and to", null, 5, null).Count, "only small words");
        Assert.AreEqual(0, SearchEngine.Search(null, "zebra", null, 5, null).Count);
        Assert.AreEqual(0, SearchEngine.Search(new List<IndexEntry>(), "zebra", null, 5, null).Count);
        Assert.AreEqual("a", Ids(Find(notes, "zebra")), "an empty place in the list is skipped");
    }

    // ---- order ------------------------------------------------------------------------------------------------------

    [Test]
    public void Search_OrderIsStable_TiesGoById()
    {
        var notes = new List<IndexEntry> { E("k3", Lighting), E("k1", Lighting), E("k2", Lighting) };
        Assert.AreEqual("k1,k2,k3", Ids(Find(notes, "bake lighting")));
        notes.Reverse();
        Assert.AreEqual("k1,k2,k3", Ids(Find(notes, "bake lighting")));
        Assert.AreEqual("k1,k2,k3", Ids(Find(notes, "bake lighting")), "and the same again");
    }

    [Test]
    public void Search_ANoteNobodyConfirmedRanksLower()
    {
        var notes = new List<IndexEntry> { E("p1", Lighting, status: NoteStatus.Candidate), E("p2", Lighting) };
        List<SearchHit> hits = Find(notes, "bake lighting");
        Assert.AreEqual("p2,p1", Ids(hits));
        Assert.AreEqual(0.8, hits[1].Score / hits[0].Score, 1e-9);
    }

    [Test]
    public void Search_ANoteThatWasMoreOftenWrongThanHelpfulRanksLower()
    {
        IndexEntry wrong = E("p1", Lighting);
        wrong.Wrong = 1;
        IndexEntry even = E("p3", Lighting);
        even.Wrong = 2;
        even.Helped = 2;
        var notes = new List<IndexEntry> { wrong, E("p2", Lighting), even };
        List<SearchHit> hits = Find(notes, "bake lighting");
        Assert.AreEqual("p3,p2,p1", Ids(hits), "as often right as wrong is not demoted");
        Assert.AreEqual(0.6, hits[2].Score / hits[1].Score, 1e-9);
    }

    private static double Factor(string scope, SearchContext context)
    {
        var notes = new List<IndexEntry> { E("x", Lighting, scope: scope), E("y", Lighting) };
        List<SearchHit> hits = Find(notes, "bake lighting", context);
        return hits.First(h => h.Entry.Id == "x").Score / hits.First(h => h.Entry.Id == "y").Score;
    }

    [Test]
    public void Search_ScopeThatFitsTheOpenProjectRanksHigher_AConflictLower()
    {
        var urpPhone = new SearchContext { Pipeline = "urp", Platform = "Android", UnityMajor = "6000" };
        var notes = new List<IndexEntry> { E("s3", Lighting, scope: "hdrp"), E("s2", Lighting), E("s1", Lighting, scope: "urp") };
        Assert.AreEqual("s1,s2,s3", Ids(Find(notes, "bake lighting", urpPhone)));

        Assert.AreEqual(1.2, Factor("urp", urpPhone), 1e-9);
        Assert.AreEqual(0.5, Factor("hdrp", urpPhone), 1e-9);
        Assert.AreEqual(0.5, Factor("builtin", urpPhone), 1e-9);
        Assert.AreEqual(1.2, Factor("unity6", urpPhone), 1e-9, "6000 is Unity 6");
        Assert.AreEqual(0.5, Factor("unity2022", urpPhone), 1e-9);
        Assert.AreEqual(1.2, Factor("unity2022", new SearchContext { UnityMajor = "2022" }), 1e-9);
        Assert.AreEqual(1.2, Factor("mobile", urpPhone), 1e-9, "mobile fits Android");
        Assert.AreEqual(1.2, Factor("mobile", new SearchContext { Platform = "iOS" }), 1e-9, "and iOS");
        Assert.AreEqual(0.5, Factor("mobile", new SearchContext { Platform = "StandaloneWindows64" }), 1e-9);
        Assert.AreEqual(0.5, Factor("ios", urpPhone), 1e-9);
        Assert.AreEqual(1.2, Factor("android|pc", new SearchContext { Platform = "StandaloneWindows64" }), 1e-9, "one fitting word is enough");
        Assert.AreEqual(0.5, Factor("webgl", new SearchContext { Platform = "PS5" }), 1e-9);
        Assert.AreEqual(1.2, Factor("hdrp", new SearchContext { Pipeline = "High Definition RP" }), 1e-9);
        Assert.AreEqual(0.5, Factor("urp|ios", urpPhone), 1e-9, "a conflict in one family counts more than a fit in another");
    }

    [Test]
    public void Search_Scope_KnowsTheNamesUnityGivesItsPipelines()
    {
        // The class names of the pipeline assets, as the Editor reports them.
        var hdrp = new SearchContext { Pipeline = "HDRenderPipelineAsset" };
        var urp = new SearchContext { Pipeline = "UniversalRenderPipelineAsset" };
        Assert.AreEqual(1.2, Factor("hdrp", hdrp), 1e-9);
        Assert.AreEqual(0.5, Factor("urp", hdrp), 1e-9);
        Assert.AreEqual(1.2, Factor("urp", urp), 1e-9);
        Assert.AreEqual(0.5, Factor("hdrp", urp), 1e-9);
    }

    [Test]
    public void Search_Scope_VrNeverConflictsWithThePlatformItRunsOn()
    {
        // A headset project is an Android project (or a PC one), so "vr" and "android" are not rivals.
        Assert.AreEqual(1.0, Factor("vr", new SearchContext { Platform = "Android" }), 1e-9, "a note for headsets in an Android project");
        Assert.AreEqual(1.0, Factor("vr", new SearchContext { Platform = "StandaloneWindows64" }), 1e-9);
        Assert.AreEqual(1.2, Factor("vr", new SearchContext { Platform = "vr" }), 1e-9);
        Assert.AreEqual(1.0, Factor("android", new SearchContext { Platform = "vr" }), 1e-9, "a note for Android in a headset project");
        Assert.AreEqual(1.2, Factor("vr|android", new SearchContext { Platform = "Android" }), 1e-9, "the other word still fits");
        Assert.AreEqual(0.5, Factor("vr|ios", new SearchContext { Platform = "Android" }), 1e-9, "and still conflicts");
    }

    [Test]
    public void Search_ScopeChangesNothing_WhenThereIsNothingToCompare()
    {
        var urpPhone = new SearchContext { Pipeline = "urp", Platform = "Android", UnityMajor = "6000" };
        Assert.AreEqual(1.0, Factor("2d", urpPhone), 1e-9, "a scope word of no family");
        Assert.AreEqual(1.0, Factor("", urpPhone), 1e-9, "no scope means everywhere");
        Assert.AreEqual(1.0, Factor("urp", null), 1e-9, "no open project");
        Assert.AreEqual(1.0, Factor("urp", new SearchContext()), 1e-9, "nothing known about the open project");
        Assert.AreEqual(1.0, Factor("urp|unity6", new SearchContext { Pipeline = "something new", UnityMajor = "7000", Platform = "Toaster" }), 1e-9);
    }

    [Test]
    public void Search_RecentUseAndHelpedGiveAMildBoost_WithACap()
    {
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var used = new Dictionary<string, NoteUsage>
        {
            { "today", new NoteUsage { Uses = 9, LastUsed = now } },
            { "autumn", new NoteUsage { Uses = 1, LastUsed = now.AddDays(-90) } },
        };
        var context = new SearchContext { Now = now, Usage = id => used.ContainsKey(id) ? used[id] : null };
        IndexEntry today = E("today", Lighting);
        today.Helped = 1000;
        var notes = new List<IndexEntry> { today, E("autumn", Lighting), E("never", Lighting) };
        Dictionary<string, double> score = Find(notes, "bake lighting", context).ToDictionary(h => h.Entry.Id, h => h.Score);
        Assert.AreEqual(1.15, score["today"] / score["never"], 1e-9, "the cap");
        Assert.AreEqual(1.05, score["autumn"] / score["never"], 1e-9, "used 90 days ago: half of the boost for use");
    }

    // ---- the floor --------------------------------------------------------------------------------------------------

    [Test]
    public void Search_AQuestionAboutSomethingElseFindsNothing()
    {
        List<IndexEntry> notes = With(E("z", "Zebra crossing rules", "Stripes"), E("p", "Fix the pink material bug", "Help with errors"));
        Assert.AreEqual(0, Find(notes, "banana bread recipe").Count);
        Assert.AreEqual(0, Find(notes, "how do I cook a zebra steak with pepper sauce and potatoes tonight").Count,
            "one shared word in a long question about something else is not enough");
        Assert.AreEqual(0, Find(notes, "fix the bug please").Count, "words that fit any note are no evidence");
        Assert.AreEqual(0, Find(notes, "please help me with this error").Count);
        Assert.AreEqual("z", Ids(Find(notes, "zebra crossing")));
    }

    [Test]
    public void Search_ATriggerInTheQuestionIsEnough()
    {
        List<IndexEntry> notes = With(E("d", "Qualify the class", type: NoteTypes.Mistake, triggers: "CS0104"));
        string line = "Assets/A.cs(1,2): error CS0104: something totally different here with many other unknown words around giraffe hippo";
        Assert.AreEqual("d", Ids(Find(notes, line)));
        Assert.AreEqual(0, Find(notes, line.Replace("CS0104", "CS0103")).Count);
    }

    [Test]
    public void Search_SeveralTellingWordsAreEnough_ForALongQuestion()
    {
        List<IndexEntry> notes = With(E("n", "Spawn enemies from a pool", tags: "spawning|pooling"));
        Assert.AreEqual("n", Ids(Find(notes, "Writing an enemy spawner that keeps spawning waves, timed, at random spawn points near the player")));
        Assert.AreEqual(0, Find(notes, "Writing a letter to my landlord about the enemy next door, timed for random days near the weekend").Count);
    }

    private static List<IndexEntry> WithBodies()
    {
        return With(
            E("mix", "Volume sliders drive the mixer", "Options menu", body: "Convert the slider value with Log10 times 20 to decibels and call SetFloat."),
            E("sav", "Keep games in json files", "Player progress", body: "Write to a temporary file first, then replace the old one. Keep a version number in the data."));
    }

    [Test]
    public void Search_SeveralTellingWordsInABodyAreEnough()
    {
        List<IndexEntry> notes = WithBodies();
        Assert.AreEqual("mix", Ids(Find(notes, "Log10 decibels SetFloat")));
        Assert.AreEqual("sav", Ids(Find(notes, "write to a temporary file then replace the old one")));
    }

    [Test]
    public void Search_OneOrTwoWordsInABodyAreNotEnough_NorThreeInALongQuestionAboutSomethingElse()
    {
        List<IndexEntry> notes = WithBodies();
        Assert.AreEqual(0, Find(notes, "decibels").Count, "one word");
        Assert.AreEqual(0, Find(notes, "replace temporary").Count, "two words");
        Assert.AreEqual(0, Find(notes, "I look for a temporary job to replace my old income while I study medicine in another city").Count,
            "three words of a body, but most of the question is about something else");
    }

    [Test]
    public void Search_OneRareWordInTheHeadAndOneInTheBodyAreEnough()
    {
        List<IndexEntry> notes = With(E("pool", "Reuse bullets with an object pool", "Frame drops", body: "Instantiate and Destroy allocate memory."));
        Assert.AreEqual("pool", Ids(Find(notes, "bullets cause lag spikes when hundreds are instantiated per second")));
        Assert.AreEqual(0, Find(notes, "my nephew collects toy bullets and stamps from every country he visits").Count, "one shared word");
    }

    [Test]
    public void Search_FindsANoteThroughOtherFormsOfItsWords()
    {
        List<IndexEntry> notes = With(E("ai", "Enemy behaviour as a state machine", "Patrolling, chasing and attacking enemies."));
        Assert.AreEqual("ai", Ids(Find(notes, "Make the guards patrol between waypoints, chase the player when close and then attack")));
        Assert.AreEqual("ai", Ids(Find(notes, "attacked while it patrolled")));
    }

    [Test]
    public void Search_TheNameMonoBehaviourIsNotTheWordBehaviour()
    {
        List<IndexEntry> notes = With(E("ai", "Enemy behaviour as a state machine", "Patrolling, chasing and attacking enemies."));
        Assert.AreEqual(0, Find(notes, "Writing an enemy spawner MonoBehaviour: timed prefab spawning at random spawn points, referencing GameManager to add score").Count,
            "only \"enemy\" is shared: the name of the base class of every script is no evidence");
        Assert.AreEqual("ai", Ids(Find(notes, "enemy behaviour")));
    }

    [Test]
    public void Search_TheNamesInEveryStackTraceAreNoEvidence()
    {
        List<IndexEntry> notes = With(E("dbg", "Qualify UnityEngine.Debug when System.Diagnostics is imported", "Debug is an ambiguous reference.", type: NoteTypes.Mistake));
        const string trace = "InvalidOperationException: You are trying to read Input using the UnityEngine.Input class\n"
                             + "  at UnityEngine.Input.GetAxis (System.String axisName)\n  at PlayerMove.Update () : MonoBehaviour";
        Assert.AreEqual(0, Find(notes, trace).Count, "UnityEngine stands in nearly every stack trace, so it says nothing about this note");
        Assert.AreEqual("dbg", Ids(Find(notes, "Debug is ambiguous between UnityEngine.Debug and System.Diagnostics.Debug")));
    }

    [Test]
    public void Explain_SaysWhichRuleLetANoteThrough_InNumbersOnly()
    {
        List<IndexEntry> notes = With(E("z", "Zebra crossing rules", "Stripes"), E("b", "Epsilon five", body: "A zebra walks by."));
        List<string> lines = SearchEngine.Explain(notes, "zebra crossing");
        Assert.AreEqual(2, lines.Count, "one line for each note that holds a word of the question");
        StringAssert.StartsWith("z: rule 2, head ", lines[0]);
        StringAssert.Contains(" in 2, body 0.00 in 0, question ", lines[0]);
        StringAssert.StartsWith("b: rule 0, head 0.00 in 0, body ", lines[1]);
        StringAssert.Contains(" in 1, question ", lines[1]);
        foreach (string line in lines)
            foreach (string word in new[] { "zebra", "crossing", "stripes", "epsilon", "walks" })
                StringAssert.DoesNotContain(word, line.ToLowerInvariant(), "a line holds an id and numbers, never the words of a note or of the question");

        Assert.AreEqual("z", Ids(Find(notes, "zebra crossing")), "the same notes pass as in the search itself");
        Assert.AreEqual(0, SearchEngine.Explain(notes, "banana bread").Count);
        Assert.AreEqual(0, SearchEngine.Explain(notes, null).Count);
        Assert.AreEqual(0, SearchEngine.Explain(null, "zebra").Count);
    }

    [Test]
    public void Search_AQuestionOfPlainWordsFindsTheNoteWhoseTitleHoldsThemAll()
    {
        List<IndexEntry> notes = With(
            E("start", "Start is not called on a disabled component", "Initialisation code never runs."),
            E("other", "Lifecycle order", "Start is not called before Awake", body: "start not called"));
        Assert.AreEqual("start", Ids(Find(notes, "Start not called")));
        Assert.AreEqual("start", Ids(Find(notes, "Start is not called")));
        Assert.AreEqual(0, Find(notes, "not called").Count, "two plain words are too few");
        Assert.AreEqual(0, Find(notes, "start the game now").Count, "the title must hold every word of the question");
    }

    [Test]
    public void Search_ATriggerThatFitsAnyTextIsNoEvidence()
    {
        List<IndexEntry> notes = With(E("c", "Build names for the language", triggers: "C#"), E("e", "Log reading", triggers: "error"), E("n", "Build targets", triggers: "not found"));
        Assert.AreEqual(0, Find(notes, "The build fails, the log is at C:\\Work\\Game\\Logs\\build.txt and an error says a giraffe was not found").Count,
            "a path is not the language C#, and the words error and not found stand in every message");
        Assert.AreEqual("c", Ids(Find(notes, "which C# version do the giraffes and hippos of this zoo speak")), "the real name of the language is a trigger");
    }

    [Test]
    public void Search_ReadsOnlyTheStartOfAVeryLongQuestion()
    {
        List<IndexEntry> notes = With(E("z", "Zebra crossing rules"), E("g", "Giraffe feeding times"));
        var question = new StringBuilder("zebra crossing ");
        while (question.Length < SearchEngine.MaxTextLength + 50) question.Append("filler ");
        question.Append("giraffe feeding");
        Assert.AreEqual("z", Ids(Find(notes, question.ToString())), "what comes after the first " + SearchEngine.MaxTextLength + " characters is not read");
    }

    [Test]
    public void Search_InASmallMemoryALongQuestionStillFindsItsNote()
    {
        var notes = new List<IndexEntry>
        {
            E("a", "Move the player with MovePosition in FixedUpdate", "The player jitters or passes through walls."),
            E("b", "Player input goes through the Input System", "Keyboard and gamepad."),
            E("c", "Save the player progress as json", "Between sessions."),
        };
        Assert.AreEqual("a", Ids(Find(notes, "The player character jitters and sometimes passes through walls when I move it in Update")));
        Assert.AreEqual(0, Find(notes, "What should the player eat before a long football match on a hot day").Count, "the word every note holds is no evidence");
    }

    [Test]
    public void Search_NothingLiftsANoteThatFailedTheFloor()
    {
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        IndexEntry weak = E("w", "Epsilon five", scope: "urp", body: "A zebra walks by.");
        weak.Helped = 50;
        var context = new SearchContext { Pipeline = "urp", Now = now, Usage = id => new NoteUsage { Uses = 99, LastUsed = now } };
        Assert.AreEqual(0, Find(With(weak), "zebra", context).Count);
    }

    [Test]
    public void Search_SeesANoteThatWasChanged()
    {
        IndexEntry note = E("c", "Zebra crossing");
        List<IndexEntry> notes = With(note);
        Assert.AreEqual("c", Ids(Find(notes, "zebra")));
        note.Title = "Giraffe crossing";
        Assert.AreEqual(0, Find(notes, "zebra").Count);
        Assert.AreEqual("c", Ids(Find(notes, "giraffe")));
        note.Tags = new List<string> { "hippo" };
        Assert.AreEqual("c", Ids(Find(notes, "hippo")));
    }

    [Test]
    public void Search_FromSeveralThreadsAtOnce_GivesTheSameAnswer()
    {
        string[] queries = { "urp pink materials", "object pooling", "The player character jitters and sometimes passes through walls when I move it", "error CS0104: 'Debug' is an ambiguous reference" };
        string[] expected = queries.Select(q => Ids(Find(SearchCorpus.Build(), q))).ToArray();
        Assert.IsTrue(expected.All(e => e.Length > 0));

        List<IndexEntry> shared = SearchCorpus.Build(); // nothing prepared yet: the threads prepare the same notes at once
        var problems = new List<string>();
        var threads = new List<Thread>();
        for (int t = 0; t < 8; t++)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    for (int round = 0; round < 25; round++)
                        for (int i = 0; i < queries.Length; i++)
                        {
                            string got = Ids(Find(shared, queries[i]));
                            if (got != expected[i]) lock (problems) problems.Add(queries[i] + " => " + got);
                        }
                }
                catch (Exception e)
                {
                    lock (problems) problems.Add(e.GetType().Name);
                }
            });
            threads.Add(thread);
            thread.Start();
        }
        foreach (Thread thread in threads) thread.Join();
        Assert.AreEqual(0, problems.Count, string.Join("; ", problems.Take(3).ToArray()));
    }

    // ---- similar notes ----------------------------------------------------------------------------------------------

    [Test]
    public void Similar_FindsTheSameTitle_HoweverItIsWritten()
    {
        var notes = new List<IndexEntry>
        {
            E("a1", "Use CompareTag, not tag ==", "When checking tags"), E("a2", "Pool audio sources", "For overlapping sounds"),
            E("a3", "use comparetag not tag", "An old one", status: NoteStatus.Archived),
        };
        Assert.AreEqual("a1", Ids(SearchEngine.Similar(notes, "use  comparetag: NOT Tag", "something else entirely")));
        Assert.AreEqual("", Ids(SearchEngine.Similar(notes, "Completely different", "nothing shared at all")));
        Assert.AreEqual("", Ids(SearchEngine.Similar(notes, "", "")));
        Assert.AreEqual("", Ids(SearchEngine.Similar(null, "Use CompareTag", "")));
    }

    [Test]
    public void Similar_FindsEnoughSharedWords_BestFirst()
    {
        var notes = new List<IndexEntry>
        {
            E("c3", "Pool audio sources", "For overlapping sounds"),
            E("c2", "Pool the bullets with an ObjectPool", "When many bullets spawn"),
            E("c1", "Pool bullets with ObjectPool!", "Other words about zebras and giraffes"),
            E("c4", "Pool bullets using ObjectPool", "When many bullets spawn each frame in a wave"),
        };
        Assert.AreEqual("c1,c2,c4", Ids(SearchEngine.Similar(notes, "Pool bullets with ObjectPool", "When many bullets spawn")),
            "the same title first, then by shared words; six of nine words shared is still enough");
        Assert.AreEqual("c1", Ids(SearchEngine.Similar(notes, "Pool bullets with ObjectPool", "When many bullets spawn", 1)));
        Assert.AreEqual("", Ids(SearchEngine.Similar(notes, "Pool bullets with ObjectPool", "When many bullets spawn", 0)));
    }

    /// <summary>One lesson, written down twice in different words. Title and summary share almost nothing.</summary>
    private static List<IndexEntry> OneLesson()
    {
        return new List<IndexEntry>
        {
            E("d1", "Qualify Debug in files that import System.Diagnostics", "Two namespaces define the same class", type: NoteTypes.Mistake,
                triggers: "CS0104|ambiguous reference|error"),
            E("d2", "Pool audio sources", "For overlapping sounds", type: NoteTypes.Mistake, triggers: "AudioSource|error|not found"),
        };
    }

    [Test]
    public void Similar_TwoSharedTriggersAreTheSameLesson_HoweverItIsWorded()
    {
        const string title = "Write UnityEngine in front of the logger", summary = "The compiler cannot choose between them";
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), title, summary)), "the words alone do not show it");
        Assert.AreEqual("d1", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, new[] { " cs0104 ", "Ambiguous  Reference" }, "Mistake")));
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, new[] { "CS0104", "ambiguous reference" }, NoteTypes.Technique)), "another type is another note");
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, new[] { "CS0104", "ambiguous reference" })), "without a type triggers say nothing");
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, new[] { "CS0104", "cs0104", null, "" }, NoteTypes.Mistake)), "one trigger written twice is one trigger");
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, new[] { "error", "not found" }, NoteTypes.Mistake)), "triggers that fit any text are no evidence");

        List<IndexEntry> archived = OneLesson();
        archived[0].Status = NoteStatus.Archived;
        Assert.AreEqual("", Ids(SearchEngine.Similar(archived, title, summary, 3, new[] { "CS0104", "ambiguous reference" }, NoteTypes.Mistake)));
    }

    [Test]
    public void Similar_OneSharedTriggerNeedsSomeSharedWordsToo()
    {
        // Half of the words are shared: too few by themselves, enough together with a trigger.
        const string title = "Qualify Debug when System.Diagnostics is there", summary = "Two namespaces hold one name";
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, null, NoteTypes.Mistake)));
        Assert.AreEqual("d1", Ids(SearchEngine.Similar(OneLesson(), title, summary, 3, new[] { "CS0104" }, NoteTypes.Mistake)));
        Assert.AreEqual("", Ids(SearchEngine.Similar(OneLesson(), "Shorten the build", "Strip unused shaders", 3, new[] { "CS0104" }, NoteTypes.Mistake)));
    }

    [Test]
    public void Similar_OneCodeWrittenTwiceIsOneSharedTrigger()
    {
        const string title = "Pick UnityEngine.Random over System.Random in spawners", summary = "Rolling loot tables";
        var notes = new List<IndexEntry>
        {
            E("d1", "Qualify Debug when System.Diagnostics is imported", "Compile error after a using line", type: NoteTypes.Mistake, triggers: "CS0104|error CS0104|CS0246|spawner prefab"),
        };
        Assert.AreEqual("", Ids(SearchEngine.Similar(notes, title, summary, 3, new[] { "CS0104", "error CS0104" }, NoteTypes.Mistake)), "one code, written twice");
        Assert.AreEqual("d1", Ids(SearchEngine.Similar(notes, title, summary, 3, new[] { "error CS0104", "CS0246" }, NoteTypes.Mistake)), "two codes are two triggers");
        Assert.AreEqual("d1", Ids(SearchEngine.Similar(notes, title, summary, 3, new[] { "error CS0104", "spawner prefab" }, NoteTypes.Mistake)), "a code and something else as well");
    }

    // ---- triggers ---------------------------------------------------------------------------------------------------

    [Test]
    public void MatchTriggers_WordsTheCompilerAlwaysPrintsAreNoEvidenceForACode()
    {
        const string random = "error CS0104: 'Random' is an ambiguous reference between 'UnityEngine.Random' and 'System.Random'";
        const string debug = "error CS0104: 'Debug' is an ambiguous reference between 'UnityEngine.Debug' and 'System.Diagnostics.Debug'";
        const string missing = "error CS0246: The type or namespace name 'Foo' could not be found (are you missing a using directive or an assembly reference?)";

        var note = new List<IndexEntry> { E("m1", "Qualify UnityEngine.Debug in files that import System.Diagnostics", triggers: "CS0104") };
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(note, new[] { random }, null, 5)), "System stands in both, and says nothing");
        Assert.AreEqual("m1", Ids(SearchEngine.MatchTriggers(note, new[] { debug }, null, 5)));

        var vague = new List<IndexEntry> { E("m2", "Missing assembly references: ambiguous namespaces, types and directives of the system", triggers: "CS0104|CS0246") };
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(vague, new[] { random, missing }, null, 5)));
        var foo = new List<IndexEntry> { E("m3", "Missing assembly reference for Foo", triggers: "CS0246") };
        Assert.AreEqual("m3", Ids(SearchEngine.MatchTriggers(foo, new[] { missing }, null, 5)));
    }

    [Test]
    public void MatchTriggers_ABareCompilerCodeAloneIsNoHint()
    {
        const string about = "error CS0104: 'Debug' is an ambiguous reference between 'UnityEngine.Debug' and 'System.Diagnostics.Debug'";
        const string other = "error CS0104: 'Image' is an ambiguous reference between 'UnityEngine.UI.Image' and 'UnityEngine.UIElements.Image'";

        var one = new List<IndexEntry> { E("m1", "Qualify Debug beside System.Diagnostics", "an ambiguous reference", triggers: "CS0104") };
        Assert.AreEqual("m1", Ids(SearchEngine.MatchTriggers(one, new[] { about }, null, 5)), "a word of the title stands in the error too");
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(one, new[] { other }, null, 5)), "the same code about something else");
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(one, new[] { other, "Debug session ended" }, null, 5)), "the title's word has to stand in the same text");

        var plain = new List<IndexEntry> { E("m2", "CS0104 is an error in the script", triggers: "CS0104|error CS0104") };
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(plain, new[] { "error CS0104 in a script" }, null, 5)),
            "neither the code in the title nor a word that fits any text is evidence, and \"error\" before a code adds nothing");

        var two = new List<IndexEntry> { E("m3", "Name the namespace", triggers: "CS0104|UIElements") };
        Assert.AreEqual("m3", Ids(SearchEngine.MatchTriggers(two, new[] { other }, null, 5)), "a second trigger in the same text");
        Assert.AreEqual("m3", Ids(SearchEngine.MatchTriggers(two, new[] { about, "UIElements loaded" }, null, 5)), "a trigger that is no code works alone, as before");
        var codes = new List<IndexEntry> { E("m4", "Name the namespace", triggers: "CS0104|CS0246") };
        Assert.AreEqual("m4", Ids(SearchEngine.MatchTriggers(codes, new[] { "CS0104 and CS0246" }, null, 5)));
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(codes, new[] { "CS0104", "CS0246" }, null, 5)), "two codes in two texts are two bare codes");

        // The code still finds the note when someone asks for it.
        Assert.AreEqual(1, SearchEngine.Search(one, "CS0104", null, 5, null).Count);
    }

    private static readonly string[] Errors =
    {
        "Assets/A.cs(1,2): error CS0104: 'Debug' is an ambiguous reference between 'UnityEngine.Debug' and 'System.Diagnostics.Debug'",
        "NullReferenceException: Object reference not set to an instance of an object",
    };

    [Test]
    public void MatchTriggers_MoreTriggersFirst_ThenTheLongerTrigger()
    {
        var notes = new List<IndexEntry>
        {
            E("m1", "Qualify Debug", type: NoteTypes.Mistake, triggers: "CS0104"),
            E("m2", "Ambiguous names", triggers: "CS0104|ambiguous reference"),
            E("m3", "Null in Awake", type: NoteTypes.Mistake, triggers: "NullReferenceException", status: NoteStatus.Candidate),
            E("m4", "Old note", type: NoteTypes.Mistake, triggers: "CS0104", status: NoteStatus.Archived),
            E("m5", "Another code", type: NoteTypes.Mistake, triggers: "CS0246"),
        };
        Assert.AreEqual("m2,m3,m1", Ids(SearchEngine.MatchTriggers(notes, Errors, null, 5)));
        Assert.AreEqual("m3,m1", Ids(SearchEngine.MatchTriggers(notes, Errors, new HashSet<string> { "m2" }, 5)));
        Assert.AreEqual("m2", Ids(SearchEngine.MatchTriggers(notes, Errors, null, 1)));
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(notes, Errors, null, 0)));
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(notes, null, null, 5)));
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(notes, new[] { "all fine here", null, "" }, null, 5)));
        Assert.AreEqual("", Ids(SearchEngine.MatchTriggers(null, Errors, null, 5)));
    }

    [Test]
    public void MatchTriggers_Ties_MistakesFirst_ThenConfirmedNotes_ThenById()
    {
        var notes = new List<IndexEntry>
        {
            E("a", "Debug one", triggers: "CS0104"), E("b", "Debug two", type: NoteTypes.Mistake, triggers: "CS0104", status: NoteStatus.Candidate),
            E("d", "Debug four", type: NoteTypes.Mistake, triggers: "cs0104"), E("c", "Debug three", type: NoteTypes.Mistake, triggers: "CS0104"),
        };
        Assert.AreEqual("c,d,b,a", Ids(SearchEngine.MatchTriggers(notes, Errors, null, 9)));
    }

    [Test]
    public void MatchTriggers_NeedsWholeWordsInARow()
    {
        var notes = new List<IndexEntry>
        {
            E("part", "A", triggers: "CS01"), E("run", "B", triggers: "Object  REFERENCE not"), E("swapped", "C", triggers: "not reference"),
            E("empty", "D", triggers: " | ?!"), E("name", "E", triggers: "NullReferenceException"), E("gap", "F", triggers: "reference set"),
        };
        Assert.AreEqual("name,run", Ids(SearchEngine.MatchTriggers(notes, Errors, null, 9)));
    }

    [Test]
    public void MatchTriggers_ATriggerThatFitsAnyTextNeverMatches()
    {
        var notes = new List<IndexEntry>
        {
            E("cs", "The language", triggers: "C#"), E("net", "The runtime", triggers: ".NET"), E("letter", "A letter", triggers: "C"),
            E("number", "A number", triggers: "12"), E("word", "A word", triggers: "error"), E("words", "Two words", triggers: "not found"),
            E("real", "A real one", triggers: "SocketException"),
        };
        string[] texts =
        {
            "NullReferenceException: Object reference not set\n  at Foo.Bar () in C:\\Work\\Game\\Assets\\Foo.cs:12",
            "SocketException at System.Net.Sockets.Socket.Connect",
            "error CS0246: The type or namespace name 'Foo' was not found",
        };
        Assert.AreEqual("real", Ids(SearchEngine.MatchTriggers(notes, texts, null, 9)),
            "a drive letter is not C#, System.Net is not .NET, and a letter, a line number, \"error\" and \"not found\" stand in every message");
        Assert.AreEqual("cs", Ids(SearchEngine.MatchTriggers(notes, new[] { "Feature 'records' is not available in C# 7.3" }, null, 9)), "the name of the language itself");
        Assert.AreEqual("net", Ids(SearchEngine.MatchTriggers(notes, new[] { "This call needs .NET Standard 2.1" }, null, 9)), "the name of the runtime itself");
    }

    [Test]
    public void MatchTriggers_ReadsTheStartOfEachText_AndTheFirstTextsOnly()
    {
        var notes = new List<IndexEntry> { E("a", "Debug", triggers: "CS0104"), E("b", "Spawner", triggers: "CS0246") };

        var longText = new StringBuilder("error CS0104 Debug Spawner ");
        while (longText.Length < SearchEngine.MaxTextLength + 50) longText.Append("filler ");
        longText.Append("error CS0246");
        Assert.AreEqual("a", Ids(SearchEngine.MatchTriggers(notes, new[] { longText.ToString() }, null, 9)),
            "what comes after the first " + SearchEngine.MaxTextLength + " characters of a text is not read");

        var many = new List<string>();
        for (int i = 0; i < SearchEngine.MaxErrorTexts - 1; i++) many.Add("warning number " + i);
        many.Add(null);
        many.Add("");
        many.Add("error CS0104 Debug");
        many.Add("error CS0246 Spawner");
        Assert.AreEqual("a", Ids(SearchEngine.MatchTriggers(notes, many, null, 9)),
            "the first " + SearchEngine.MaxErrorTexts + " texts that are not empty are read, the next one is not");
    }

    // ---- related notes ----------------------------------------------------------------------------------------------

    [Test]
    public void Related_LinksFirstInTheirOrder_ThenSharedTagsAndTriggers()
    {
        IndexEntry note = E("n0", "Pool bullets", tags: "pooling|performance", triggers: "ObjectPool");
        note.Links = new List<string> { "x2", "gone", "x9", "n0", "x1" };
        var notes = new List<IndexEntry>
        {
            E("s4", "Shouting", tags: "POOLING"), E("s3", "Audio", tags: "audio"), E("s2", "Pools", tags: "pooling|performance", triggers: "objectpool"),
            E("s1", "Speed", tags: "performance"), E("s5", "Put away", tags: "pooling", status: NoteStatus.Archived),
            note, E("x1", "Linked one"), E("x2", "Linked two", tags: "pooling"), E("x9", "Linked but put away", status: NoteStatus.Archived), null,
        };
        Assert.AreEqual("x2,x1,s2,s1,s4", Ids(SearchEngine.Related(notes, note, 10)));
        Assert.AreEqual("x2,x1,s2", Ids(SearchEngine.Related(notes, note)), "three unless asked otherwise");
        Assert.AreEqual("x2", Ids(SearchEngine.Related(notes, note, 1)));
        Assert.AreEqual("", Ids(SearchEngine.Related(notes, note, 0)));
        Assert.AreEqual("", Ids(SearchEngine.Related(notes, null)));
        Assert.AreEqual("", Ids(SearchEngine.Related(null, note)));
        Assert.AreEqual("", Ids(SearchEngine.Related(notes, E("alone", "Nothing shared", tags: "unique"))));
    }

    // ---- size -------------------------------------------------------------------------------------------------------

    private static List<IndexEntry> Synthetic(int count)
    {
        string[] real =
        {
            "player", "enemy", "rigidbody", "collider", "shader", "material", "urp", "hdrp", "canvas", "button", "animator", "audio", "mixer",
            "prefab", "scene", "build", "android", "ios", "webgl", "profiler", "garbage", "pool", "spawn", "camera", "input", "jump", "physics",
            "texture", "light", "shadow", "mesh", "save", "load", "json", "git", "commit", "editor", "inspector", "coroutine", "update", "frame",
        };
        uint state = 2463534242u; // a fixed start: the same notes on every run
        Func<int, int> next = limit =>
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (int)(state % (uint)limit);
        };
        Func<string> word = () => next(4) == 0 ? real[next(real.Length)] : "w" + next(900);
        Func<int, string> words = n =>
        {
            var text = new StringBuilder();
            for (int i = 0; i < n; i++) text.Append(word()).Append(' ');
            return text.ToString();
        };

        var notes = new List<IndexEntry>(count);
        for (int i = 0; i < count; i++)
        {
            var body = new Dictionary<string, int>();
            for (int k = 0; k < 90; k++)
            {
                string w = word();
                int seen;
                body.TryGetValue(w, out seen);
                body[w] = seen + 1;
            }
            notes.Add(new IndexEntry
            {
                Id = "s" + i.ToString("0000"), Type = NoteTypes.All[i % NoteTypes.All.Length], Status = NoteStatus.Active, Source = NoteSource.User,
                Title = words(6), Summary = words(14), Tags = new List<string> { word(), word(), word() },
                Triggers = new List<string> { "CS" + (1000 + next(700)) }, BodyTerms = body,
            });
        }
        return notes;
    }

    /// <summary>The limits are the ones for 3,000 notes. The two smaller memories are measured to show how the time grows.</summary>
    [TestCase(200)]
    [TestCase(1000)]
    [TestCase(3000)]
    public void Size_TheFirstSearchAndTheNextOnesAreFast(int count)
    {
        const string query = "The player rigidbody jitters on android when the enemy pool spawns many prefabs each frame w17 w230 CS9999";
        List<IndexEntry> notes = Synthetic(count);
        for (int i = 0; i < 6; i++) notes[i * (count / 6)].Triggers = new List<string> { "CS9999" }; // six notes that are surely about it

        var watch = System.Diagnostics.Stopwatch.StartNew();
        List<SearchHit> first = SearchEngine.Search(notes, query, null, 5, null);
        double coldMs = watch.Elapsed.TotalMilliseconds;

        double warmMs = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            watch.Restart();
            List<SearchHit> again = SearchEngine.Search(notes, query, null, 5, null);
            warmMs = Math.Min(warmMs, watch.Elapsed.TotalMilliseconds);
            Assert.AreEqual(Ids(first), Ids(again));
        }

        Console.WriteLine(count.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " notes: first search " + coldMs.ToString("0")
                          + " ms (everything prepared), next searches " + warmMs.ToString("0.0") + " ms");
        Assert.AreEqual(5, first.Count, "plenty of these notes are about the question");
        Assert.Less(coldMs, 1500, "the first search, which prepares every note");
        Assert.Less(warmMs, 150, "a search once the notes are prepared");
    }

    [Test]
    public void Size_AVeryLongTextTakesNoLongerThanAShortOne()
    {
        // 3,000 notes with six triggers each, and a text of 40,000 words: many compile errors at once, or a pasted log.
        List<IndexEntry> notes = Synthetic(3000);
        for (int i = 0; i < notes.Count; i++)
            notes[i].Triggers = new List<string>
            {
                "CS" + (1000 + i % 700), "w" + (i % 900) + " w" + (i * 7 % 900), "NullReferenceException", "missing reference w" + (i % 50),
                "IndexOutOfRangeException", "CS9999 w17",
            };
        var words = new StringBuilder();
        for (int i = 0; i < 40000; i++) words.Append(i % 9 == 0 ? "CS" + (1000 + i % 700) : "w" + (i * 31 % 900)).Append(i % 15 == 14 ? '\n' : ' ');
        string text = words.ToString();
        SearchEngine.Search(notes, "player", null, 5, null); // prepares every note

        var watch = new System.Diagnostics.Stopwatch();
        double searchMs = double.MaxValue, triggerMs = double.MaxValue;
        int found = 0, matched = 0;
        for (int i = 0; i < 3; i++)
        {
            watch.Restart();
            found = SearchEngine.Search(notes, text, null, 5, null).Count;
            searchMs = Math.Min(searchMs, watch.Elapsed.TotalMilliseconds);
            watch.Restart();
            matched = SearchEngine.MatchTriggers(notes, new[] { text }, null, 5).Count;
            triggerMs = Math.Min(triggerMs, watch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine("3,000 notes with 6 triggers each, a text of 40,000 words: search " + searchMs.ToString("0.0") + " ms, trigger matching " + triggerMs.ToString("0.0") + " ms");
        Assert.AreEqual(5, found, "the codes at the start of the text are triggers of many notes");
        Assert.AreEqual(5, matched);
        Assert.Less(searchMs, 150, "a search with a very long question");
        Assert.Less(triggerMs, 150, "trigger matching in a very long text");
    }
}
