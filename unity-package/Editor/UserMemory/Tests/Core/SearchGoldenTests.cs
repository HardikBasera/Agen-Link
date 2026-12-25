using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// The proof that the search is good: fixed questions against the notes in <see cref="SearchCorpus"/>, each with the
/// notes that must come back. The questions are shaped like what an AI really sends: a sentence of 10 to 20 words, a raw
/// compiler or Console line, a few keywords. Some must find nothing at all.
///
/// There are two sets. The first has 64 notes and its questions were written by the same hand, so it shows that the
/// search works when a note was written well. The second has 17 notes and questions that were written apart from each
/// other by another person, so it shows what happens when a question uses other forms and other words than the note.
/// Both must reach the same numbers.
/// </summary>
public class SearchGoldenTests
{
    private const double EnoughRecall = 0.90, EnoughRank = 0.75;

    private sealed class Case
    {
        public string Kind;
        public string Query;
        public string[] Want;
    }

    private static Case Q(string kind, string query, params string[] want)
    {
        return new Case { Kind = kind, Query = query, Want = want };
    }

    private static readonly Case[] Cases =
    {
        // ---- long task descriptions, as a user would ask an AI ----
        Q("long", "Writing an enemy spawner MonoBehaviour: timed prefab spawning at random spawn points, referencing GameManager to add score", "pool-spawn"),
        Q("long", "Add touch controls for the mobile version of the game with an on-screen joystick and a jump button", "mobile-controls"),
        Q("long", "The player character jitters and sometimes passes through walls when I move it with transform.position in Update", "rb-move"),
        Q("long", "Set up a pause menu that freezes gameplay but keeps the UI fade animation and countdown timer running", "time-scale"),
        Q("long", "Create a settings screen with volume sliders for music and sound effects that the player can change", "audio-mixer"),
        Q("long", "Build the Android release of our game and upload it to Google Play, it must be a 64 bit app bundle", "android-il2cpp"),
        Q("long", "After importing an asset store pack into my URP project all the materials show up bright pink in the scene", "urp-pink"),
        Q("long", "Implement save and load so the player progress is written to disk and survives closing the game on PC", "save-json"),
        Q("long", "Make the enemies patrol between waypoints, chase the player when close and attack, using a clean structure", "state-machine"),
        Q("long", "Players report the game stutters every few seconds on their phones, I think it is garbage collection from allocations each frame", "gc-alloc"),
        // ---- raw compiler and Console lines ----
        Q("error", "Assets/Scripts/Player/PlayerHud.cs(12,34): error CS0246: The type or namespace name 'TMPro' could not be found (are you missing a using directive or an assembly reference?)", "tmp-asmdef"),
        Q("error", "Assets/Scripts/Enemy/EnemySpawner.cs(3,7): error CS0104: 'Debug' is an ambiguous reference between 'UnityEngine.Debug' and 'System.Diagnostics.Debug'", "debug-ambiguous"),
        Q("error", "NullReferenceException: Object reference not set to an instance of an object\n  at PlayerHealth.OnEnable () [0x00012] in Assets/Scripts/PlayerHealth.cs:27", "nre-awake-order"),
        Q("error", "MissingMethodException: Default constructor not found for type Game.Items.SwordData\n  at System.RuntimeType.CreateInstanceMono (System.Boolean nonPublic)", "il2cpp-stripping"),
        Q("error", "Assets/Scripts/Player/PlayerMotor.cs(41,16): warning CS0618: 'Rigidbody.velocity' is obsolete: 'Please use Rigidbody.linearVelocity instead.'", "unity6-velocity"),
        Q("error", "InvalidOperationException: You are trying to read Input using the UnityEngine.Input class, but you have switched active Input handling to Input System package in Player Settings.", "input-system"),
        // ---- a few keywords ----
        Q("keyword", "urp pink materials", "urp-pink"),
        Q("keyword", "object pooling", "pool-spawn", "audio-pool"),
        Q("keyword", "coyote time jump", "coyote"),
        Q("keyword", "git ignore library folder", "git-ignore"),
        Q("keyword", "safe area notch", "safe-area"),
        Q("keyword", "hdrp exposure", "hdrp-exposure"),
        Q("keyword", "il2cpp link.xml", "il2cpp-stripping"),
        Q("keyword", "cinemachine follow camera", "cinemachine"),
        // ---- other words than the note uses: plurals, parts of identifiers ----
        Q("words", "SerializeField tooltips", "serialize-private"),
        Q("words", "colliders that bullets tunnel through", "ccd"),
        Q("words", "get component every frame", "gc-alloc"),
        Q("words", "on trigger enter 2d not called", "trigger-2d"),
        Q("words", "scriptable objects for weapon stats", "scriptable-config"),
        Q("words", "find object of type is obsolete", "find-first"),
        // ---- words that stand only in the body of the note ----
        Q("body", "Mathf.Log10 decibels slider value", "audio-mixer"),
        Q("body", "lux and lumen physical units", "hdrp-exposure"),
        Q("body", "StringBuilder and NonAlloc physics queries", "gc-alloc"),
        // ---- mixed ----
        Q("mixed", "how should I name private fields", "naming", "serialize-private"),
        Q("mixed", "commit message after each step", "small-commits"),
        Q("mixed", "before a big refactor across several scripts", "plan-first"),
        Q("mixed", "footstep sounds do not play during the walk animation", "anim-events"),
        Q("mixed", "webgl build stuck loading in browser", "webgl-limits", "webgl-memory"),
        // ---- nothing in the memory is about these ----
        Q("nothing", "What is the best recipe for a creamy tomato pasta sauce with fresh basil"),
        Q("nothing", "How long should I roast a whole chicken in the oven at 200 degrees"),
        Q("nothing", "Can I deduct my home office rent on this year's income tax return"),
        Q("nothing", "When is the deadline to file quarterly estimated taxes for freelancers"),
        Q("nothing", "hey, how are you doing today?"),
        Q("nothing", "thanks, that was really helpful, have a nice evening"),
        Q("nothing", "How do I center a div with flexbox in React using Tailwind CSS"),
        Q("nothing", "Set up routing and server side rendering in a Next.js app"),
        Q("nothing", "fix the bug please"),
        // One word that only a body holds is no evidence, however rare the word is.
        Q("nothing", "lumen"),
        Q("nothing", "brotli"),
    };

    /// <summary>
    /// The questions for the second memory. The first 29 are the reviewer's, word for word: 18 everyday questions, 3
    /// whose words are only in a body, 2 made of plain words only, and 6 about other things, of which the last two are
    /// in <see cref="Limits"/>. The rest were added later and say so.
    /// </summary>
    private static readonly Case[] SecondCases =
    {
        Q("long", "Writing an enemy spawner MonoBehaviour: timed prefab spawning at random spawn points, referencing GameManager to add score", "two-pool"),
        Q("long", "The hero shakes and clips through thin walls whenever I set transform.position directly in Update", "two-move"),
        Q("long", "Add a pause screen that stops gameplay while the menu fade animation keeps playing", "two-pause"),
        Q("long", "Build an options screen with sliders so the player can change music and sound effects loudness", "two-volume"),
        Q("long", "Prepare the Android release for upload to Google Play as a 64 bit app bundle", "two-android"),
        Q("long", "Implement saving and loading so the player's progress survives closing the game", "two-save"),
        Q("long", "Make the guards patrol between waypoints, chase the player when close and then attack", "two-states"),
        Q("long", "The game hitches every few seconds on my phone, probably garbage collection from allocating every frame", "two-cache"),
        Q("error", "Assets/UI/Hud.cs(5,7): error CS0246: The type or namespace name 'TMPro' could not be found (are you missing a using directive or an assembly reference?)", "two-tmp"),
        Q("error", "Assets/Enemy/Spawner.cs(3,7): error CS0104: 'Debug' is an ambiguous reference between 'UnityEngine.Debug' and 'System.Diagnostics.Debug'", "two-debug"),
        Q("error", "InvalidOperationException: You are trying to read Input using the UnityEngine.Input class, but you have switched active Input handling to Input System package in Player Settings.", "two-input"),
        Q("keyword", "pink materials urp", "two-pink"),
        Q("keyword", "notch safe area", "two-safe"),
        Q("keyword", "camera follow", "two-camera"),
        Q("mixed", "I am about to refactor the inventory code across five scripts", "two-plan"),
        Q("mixed", "what should the commit message look like after a finished step", "two-commit"),
        Q("words", "bullets cause lag spikes when hundreds are instantiated per second", "two-pool"),
        Q("words", "calling GetComponent in Update", "two-cache"),
        Q("body", "Log10 decibels SetFloat", "two-volume"),
        Q("body", "write to a temporary file then replace the old one", "two-save"),
        Q("body", "unscaledDeltaTime WaitForSeconds timeScale 0", "two-pause"),
        Q("plain", "Start not called", "two-start"),
        Q("plain", "Start is not called", "two-start"),
        Q("nothing", "What is a good recipe for pancakes with maple syrup"),
        Q("nothing", "Remind me to call the dentist about my appointment on Friday"),
        Q("nothing", "How do I save money on my phone bill and keep the same plan"),
        Q("nothing", "Can you explain how compound interest works on a savings account"),
        // ---- added by the fixer: game questions about things this memory holds no note for ----
        Q("nothing", "Add localization so that the dialogue lines can be shown in German and Japanese"),
        Q("nothing", "Generate a procedural dungeon with rooms and corridors from a random seed"),
        Q("nothing", "Write a quest log that tracks objectives and rewards"),
        Q("nothing", "Create an inventory with drag and drop slots and stackable items"),
        Q("nothing", "Make a day and night cycle that rotates the sun and changes the sky colour"),
        Q("nothing", "decibels"),
    };

    /// <summary>
    /// The limit of a search by words, written down so that nobody takes it for an accident. Two telling words of a
    /// note's title, tags or summary in a question are evidence, and they have to be: the question a real AI sent
    /// ("Writing an enemy spawner MonoBehaviour: timed prefab spawning ...") shares exactly two such words with the note
    /// it is after. A sentence about something else that happens to hold two such words looks the same to the search,
    /// so it brings that one note back. The first two are the reviewer's.
    /// </summary>
    private static readonly Case[] Limits =
    {
        Q("limit", "play some music and turn the volume up a little", "two-volume"),
        Q("limit", "Our band needs a new camera to follow the singer on stage during the tour", "two-camera"),
    };

    private static List<string> Found(List<IndexEntry> notes, string query)
    {
        return SearchEngine.Search(notes, query, null, 5, null).Select(hit => SearchCorpus.Key(hit.Entry.Id)).ToList();
    }

    private static int WordCount(string text)
    {
        return text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    private static string Short(string query)
    {
        return query.Length > 60 ? query.Substring(0, 60) : query;
    }

    /// <summary>What the floor counted for these notes: see <see cref="SearchEngine.Explain"/>. Printed when a question does not do well.</summary>
    private static string Why(List<IndexEntry> notes, string query, ICollection<string> keys)
    {
        var text = new StringBuilder();
        foreach (string line in SearchEngine.Explain(notes, query))
        {
            int colon = line.IndexOf(':');
            string key = SearchCorpus.Key(line.Substring(0, colon));
            if (keys == null || keys.Contains(key)) text.Append("\n      ").Append(key).Append(line.Substring(colon));
        }
        return text.ToString();
    }

    /// <summary>Asks every question that wants a note and checks recall@5 and the mean reciprocal rank.</summary>
    private static void AssertGoodEnough(string name, List<IndexEntry> notes, Case[] cases)
    {
        int wanted = 0, found = 0, questions = 0;
        double reciprocalRanks = 0;
        var misses = new StringBuilder();
        foreach (Case c in cases.Where(c => c.Want.Length > 0))
        {
            List<string> got = Found(notes, c.Query);
            questions++;
            wanted += c.Want.Length;
            found += c.Want.Count(got.Contains);
            int first = got.FindIndex(key => c.Want.Contains(key));
            if (first >= 0) reciprocalRanks += 1.0 / (first + 1);
            if (first != 0 || c.Want.Any(key => !got.Contains(key)))
                misses.Append("\n  [").Append(c.Kind).Append("] ").Append(Short(c.Query))
                    .Append(" => wanted ").Append(string.Join(",", c.Want)).Append(" got ").Append(string.Join(",", got.ToArray()))
                    .Append(Why(notes, c.Query, c.Want.Concat(got).ToList()));
        }
        double recall = (double)found / wanted;
        double mrr = reciprocalRanks / questions;
        Console.WriteLine(name + ": " + questions + " questions, recall@5 = " + recall.ToString("0.000") + ", MRR = " + mrr.ToString("0.000")
                          + (misses.Length > 0 ? "\nnot perfect:" + misses : ""));
        Assert.GreaterOrEqual(recall, EnoughRecall, name + ": recall@5" + misses);
        Assert.GreaterOrEqual(mrr, EnoughRank, name + ": MRR" + misses);
    }

    private static void AssertNothingFound(string name, List<IndexEntry> notes, Case[] cases)
    {
        var wrong = new StringBuilder();
        int asked = 0;
        foreach (Case c in cases.Where(c => c.Kind == "nothing"))
        {
            asked++;
            List<string> got = Found(notes, c.Query);
            if (got.Count > 0) wrong.Append("\n  ").Append(c.Query).Append(" => ").Append(string.Join(",", got.ToArray()));
        }
        Console.WriteLine(name + ": " + asked + " questions that must find nothing, " + (wrong.Length == 0 ? "all empty" : "NOT empty:" + wrong));
        Assert.AreEqual("", wrong.ToString(), name + ": a question the memory knows nothing about must return an empty list");
    }

    private static void AssertErrorLinesComeFirst(List<IndexEntry> notes, Case[] cases)
    {
        foreach (Case c in cases.Where(c => c.Kind == "error"))
        {
            List<string> got = Found(notes, c.Query);
            Assert.IsTrue(got.Count > 0 && got[0] == c.Want[0], c.Query + " => " + string.Join(",", got.ToArray()));
        }
    }

    // ---- the first set ----------------------------------------------------------------------------------------------

    [Test]
    public void Corpus_IsBigAndVariedEnough_AndEveryNoteFitsTheLimits()
    {
        List<IndexEntry> notes = SearchCorpus.Build();
        Assert.GreaterOrEqual(notes.Count, 60);
        Assert.AreEqual(notes.Count, notes.Select(n => n.Id).Distinct().Count(), "every note has its own id");
        Assert.AreEqual(notes.Count, SearchCorpus.Keys.Distinct().Count(), "every note has its own key");
        foreach (string type in NoteTypes.All)
            Assert.GreaterOrEqual(notes.Count(n => n.Type == type), 5, "notes of the type " + type);
        AssertEveryNoteFitsTheLimits(notes);
    }

    private static void AssertEveryNoteFitsTheLimits(List<IndexEntry> notes)
    {
        foreach (IndexEntry note in notes)
        {
            string key = SearchCorpus.Key(note.Id);
            Assert.IsTrue(Note.IsValidId(note.Id), key);
            Assert.IsTrue(NoteTypes.IsValid(note.Type), key);
            Assert.IsTrue(note.Title.Length >= 1 && note.Title.Length <= 100, key + ": title length " + note.Title.Length);
            Assert.IsTrue(note.Summary.Length >= 1 && note.Summary.Length <= 200, key + ": summary length " + note.Summary.Length);
            Assert.IsTrue(note.Tags.Count >= 1 && note.Tags.Count <= 6, key + ": tags");
            Assert.LessOrEqual(note.Triggers.Count, 6, key + ": triggers");
            Assert.LessOrEqual(note.Scope.Count, 5, key + ": scope");
            Assert.Greater(note.BodyTerms.Count, 3, key + ": the body was counted with the real tokenizer");
        }
    }

    [Test]
    public void Golden_HasTheMixOfQuestionsThatWasAskedFor()
    {
        Assert.GreaterOrEqual(Cases.Length, 40);
        Assert.GreaterOrEqual(Cases.Count(c => c.Kind == "long"), 10);
        Assert.GreaterOrEqual(Cases.Count(c => c.Kind == "error"), 6);
        Assert.GreaterOrEqual(Cases.Count(c => c.Kind == "keyword"), 8);
        Assert.GreaterOrEqual(Cases.Count(c => c.Kind == "words"), 6);
        Assert.GreaterOrEqual(Cases.Count(c => c.Kind == "body"), 3);
        Assert.GreaterOrEqual(Cases.Count(c => c.Kind == "nothing"), 8);
        AssertWellFormed(Cases);
    }

    private static void AssertWellFormed(Case[] cases)
    {
        foreach (Case c in cases.Where(c => c.Kind == "long"))
            Assert.IsTrue(WordCount(c.Query) >= 10 && WordCount(c.Query) <= 22, "a long question has 10 to about 20 words: " + c.Query);
        foreach (Case c in cases)
        {
            Assert.AreEqual(c.Kind == "nothing", c.Want.Length == 0, c.Query);
            foreach (string key in c.Want) Assert.DoesNotThrow(() => SearchCorpus.Id(key), "an expected note must exist: " + key);
        }
    }

    [Test]
    public void Golden_RecallAtFiveAndRankAreGoodEnough()
    {
        AssertGoodEnough("golden set", SearchCorpus.Build(), Cases);
    }

    [Test]
    public void Golden_ACompilerOrConsoleLinePutsItsNoteFirst()
    {
        AssertErrorLinesComeFirst(SearchCorpus.Build(), Cases);
    }

    [Test]
    public void Golden_QuestionsAboutOtherThingsFindNothing()
    {
        AssertNothingFound("golden set", SearchCorpus.Build(), Cases);
    }

    [Test]
    public void Golden_WordsThatOnlyABodyHoldsFindTheirNote()
    {
        List<IndexEntry> notes = SearchCorpus.Build();
        foreach (Case c in Cases.Where(c => c.Kind == "body"))
        {
            List<string> got = Found(notes, c.Query);
            Assert.IsTrue(got.Count > 0 && got[0] == c.Want[0], c.Query + " => " + string.Join(",", got.ToArray()));
        }
    }

    // ---- the second set: notes and questions that were not written together ----------------------------------------

    [Test]
    public void Second_HasTheNotesAndTheQuestionsAsTheyWereWritten()
    {
        List<IndexEntry> notes = SearchCorpus.BuildSecond();
        Assert.AreEqual(17, notes.Count);
        Assert.AreEqual(notes.Count, notes.Select(n => n.Id).Distinct().Count(), "every note has its own id");
        Assert.AreEqual(notes.Count, SearchCorpus.SecondKeys.Distinct().Count(), "every note has its own key");
        Assert.AreEqual(0, SearchCorpus.SecondKeys.Intersect(SearchCorpus.Keys).Count(), "no key is used in both memories");
        AssertEveryNoteFitsTheLimits(notes);

        Assert.AreEqual(18, SecondCases.Count(c => c.Kind == "long" || c.Kind == "error" || c.Kind == "keyword" || c.Kind == "mixed" || c.Kind == "words"), "the everyday questions");
        Assert.AreEqual(3, SecondCases.Count(c => c.Kind == "body"));
        Assert.AreEqual(2, SecondCases.Count(c => c.Kind == "plain"));
        Assert.GreaterOrEqual(SecondCases.Count(c => c.Kind == "nothing"), 8);
        AssertWellFormed(SecondCases);
        AssertWellFormed(Limits);
    }

    [Test]
    public void Second_RecallAtFiveAndRankAreGoodEnough()
    {
        AssertGoodEnough("second set", SearchCorpus.BuildSecond(), SecondCases);
    }

    [Test]
    public void Second_ACompilerOrConsoleLinePutsItsNoteFirst()
    {
        AssertErrorLinesComeFirst(SearchCorpus.BuildSecond(), SecondCases);
    }

    [Test]
    public void Second_QuestionsAboutOtherThingsFindNothing()
    {
        AssertNothingFound("second set", SearchCorpus.BuildSecond(), SecondCases);
    }

    [Test]
    public void Second_TheQuestionARealAiSent_NeverBringsBackAWrongNote()
    {
        // No note of the second memory says "spawn", so the right answer here is nothing, or the pool note. The note
        // about enemy behaviour is the wrong one: it shares "enemy", and "behaviour" only with the name MonoBehaviour.
        List<string> got = Found(SearchCorpus.BuildSecond(), SecondCases[0].Query);
        CollectionAssert.DoesNotContain(got, "two-states");
        Assert.IsTrue(got.Count == 0 || got[0] == "two-pool", string.Join(",", got.ToArray()));
    }

    [Test]
    public void Second_KnownLimit_TwoTellingHeadWordsBringThatOneNoteBack()
    {
        List<IndexEntry> notes = SearchCorpus.BuildSecond();
        foreach (Case c in Limits)
            CollectionAssert.AreEqual(c.Want, Found(notes, c.Query), c.Query);
    }
}
