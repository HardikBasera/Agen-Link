using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// Promises that several parts of the memory keep together: personal data stays out of tags, every note text an AI saw
/// is looked for in a commit, a correction does not go in circles, and a memory that cannot be read right now is never
/// taken for an empty or a lost one. Samples that look like a secret are put together when the test runs.
/// </summary>
public class MemorySafeguardTests
{
    private sealed class StandIn : IKeyProtector
    {
        public string Name { get { return "test"; } }
        public bool Available { get { return true; } }
        public byte[] Protect(byte[] key) { return Turned(key); }
        public byte[] Unprotect(byte[] wrapped) { return Turned(wrapped); }

        private static byte[] Turned(byte[] bytes)
        {
            var copy = (byte[])bytes.Clone();
            Array.Reverse(copy);
            return copy;
        }
    }

    private string _root;
    private DateTime _now;
    private MemoryStore _store;
    private MemoryContext _context;
    private MemoryService _service;
    private readonly List<MemoryStore> _stores = new List<MemoryStore>();
    private Func<string> _user, _machine, _home;
    private Func<string[]> _reset;
    private Func<DateTime> _clock;

    private string Folder { get { return Path.Combine(_root, "memory"); } }

    private Func<string> _users;

    [SetUp]
    public void SetUp()
    {
        _user = SecretScrubber.UserName; _machine = SecretScrubber.MachineName; _home = SecretScrubber.HomePath;
        SecretScrubber.UserName = () => "devuser";
        SecretScrubber.MachineName = () => "BUILDBOX7";
        SecretScrubber.HomePath = () => "C:\\Users\\devuser";
        _root = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _now = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        MemoryBackup.IterationsForTests = 1000;
        _clock = MemoryBackup.Clock;
        MemoryBackup.Clock = () => _now;
        _users = MemoryBackup.UsersFolder;
        MemoryBackup.UsersFolder = () => Path.Combine(_root, "Users");
        _reset = MemoryBackup.ResetFolders;
        // The tests work in the temp folder, which a real backup refuses.
        MemoryBackup.ResetFolders = () => new[] { Path.Combine(_root, "AppDataOfTheTest"), Path.Combine(_root, "TempOfTheTest") };
        _store = Open(Folder);
        _context = new MemoryContext
        {
            ProjectFolder = "D:/Games/SpaceMiner", ProjectKey = ProjectKey.Of("D:/Games/SpaceMiner"), ProjectLabel = "SpaceMiner",
            UnityVersion = "6000.3.25f1", UnityMajor = "6000", Pipeline = "urp", Platform = "pc", Ai = "Claude", Mode = "learn",
        };
        _service = new MemoryService(_store, () => _context, () => _now);
    }

    [TearDown]
    public void TearDown()
    {
        SecretScrubber.UserName = _user; SecretScrubber.MachineName = _machine; SecretScrubber.HomePath = _home;
        MemoryBackup.IterationsForTests = 0;
        MemoryBackup.Clock = _clock;
        MemoryBackup.ResetFolders = _reset;
        MemoryBackup.UsersFolder = _users;
        foreach (MemoryStore store in _stores)
        {
            try { store.Dispose(); }
            catch (Exception) { }
        }
        _stores.Clear();
        try { Directory.Delete(_root, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private MemoryStore Open(string folder)
    {
        var store = new MemoryStore(folder, new StandIn(), () => _now);
        _stores.Add(store);
        return store;
    }

    private static List<string> L(params string[] items)
    {
        return new List<string>(items);
    }

    private Note Seed(string type, string title, string summary, string body = "", Action<Note> more = null)
    {
        var note = new Note { Type = type, Title = title, Summary = summary, Body = body, Status = NoteStatus.Active, Source = NoteSource.User, Scrub = SecretScrubber.Version };
        if (more != null) more(note);
        _now = _now.AddSeconds(1);
        return _store.Save(note, "test");
    }

    // ---- personal data in tags and scope words -------------------------------------------------------------------------

    private static IEnumerable<string> Personal()
    {
        yield return "C:/Users/devuser/Games";
        yield return "C:\\Users\\devuser";
        yield return "devuser@" + "mail-server.com";
        yield return "pass" + "word: hunter" + "2x9";
        yield return "AK" + "IA" + "QX7RT2MNPL4VW5ZB";
    }

    /// <summary>What is left of a sample once its signs are gone, in small letters: the form it must not be found in.</summary>
    private static string Bare(string text)
    {
        var letters = new System.Text.StringBuilder();
        foreach (char c in text ?? "")
            if (char.IsLetterOrDigit(c)) letters.Append(char.ToLowerInvariant(c));
        return letters.ToString();
    }

    private static void HoldsNothingOf(string sample, Note note)
    {
        CollectionAssert.AreEqual(new[] { "pooling" }, note.Tags, "only the ordinary tag is left");
        CollectionAssert.AreEqual(new[] { "urp" }, note.Scope, "only the ordinary scope word is left");
        StringAssert.DoesNotContain(Bare(sample), Bare(note.ToJson()));
    }

    [TestCaseSource("Personal")]
    public void Words_PersonalDataInATagOrAScopeWordIsNotSaved(string sample)
    {
        ServiceReply reply = _service.Remember(new RememberRequest
        {
            Type = NoteTypes.Technique, Title = "Pool the bullets", Body = "Creating them every frame costs too much.",
            Tags = L("pooling", sample), Scope = L("urp", sample), Session = "s1",
        });
        Assert.IsTrue(reply.Wrote, reply.Text);
        HoldsNothingOf(sample, _store.Read(reply.Ids[0]));
    }

    [TestCaseSource("Personal")]
    public void Words_PersonalDataInAnUpdateIsNotSaved(string sample)
    {
        Note note = Seed(NoteTypes.Technique, "Pool the bullets", "", "", n => n.Status = NoteStatus.Candidate);
        ServiceReply reply = _service.Remember(new RememberRequest { Action = "update", Id = note.Id, Tags = L("pooling", sample), Scope = L("urp", sample), Session = "s1" });
        Assert.IsTrue(reply.Wrote, reply.Text);
        HoldsNothingOf(sample, _store.Read(note.Id));
    }

    [TestCaseSource("Personal")]
    public void Words_PersonalDataTypedInTheTabIsNotSaved(string sample)
    {
        Note original = MemoryListModel.NewNote("", "", "");
        var edit = new MemoryEdit { Title = "Pool the bullets", When = "", Body = "", Type = NoteTypes.Technique, Tags = "pooling, " + sample, Triggers = "", AppliesTo = "urp, " + sample };
        MemoryEditResult ready = MemoryListModel.Prepare(original, edit, _now);
        Assert.IsTrue(ready.Ok, ready.Problem);
        Assert.IsNotEmpty(ready.Notice, "the user is told that something was left out");
        HoldsNothingOf(sample, ready.Note);
    }

    [TestCaseSource("Personal")]
    public void Words_PersonalDataInABackupIsNotRestored(string sample)
    {
        // The store itself takes what it is given, so a note of another program can hold such a word.
        Seed(NoteTypes.Technique, "Pool the bullets", "", "", n => { n.Tags = L("pooling", sample); n.Scope = L("urp", sample); });
        string file = Path.Combine(_root, "notes.agenlinkmemory");
        MemoryBackup.Write(_store, file, "correct horse battery");

        MemoryStore other = Open(Path.Combine(_root, "other"));
        RestoreReport report = MemoryBackup.Restore(other, file, "correct horse battery");
        Assert.AreEqual(1, report.Added);
        HoldsNothingOf(sample, other.Read(other.Entries()[0].Id));
    }

    [Test]
    public void Words_OrdinaryTagsAndScopeWordsStay()
    {
        ServiceReply reply = _service.Remember(new RememberRequest
        {
            Type = NoteTypes.Technique, Title = "Pool the bullets", Body = "Creating them every frame costs too much.", Session = "s1",
            Tags = L("#Object Pooling", "errors/compile", "C#"), Scope = L("Unity 6000.3", "URP", "android"),
        });
        Assert.IsTrue(reply.Wrote, reply.Text);
        Note note = _store.Read(reply.Ids[0]);
        CollectionAssert.AreEqual(new[] { "object-pooling", "errors/compile", "c" }, note.Tags);
        CollectionAssert.AreEqual(new[] { "unity6000.3", "urp", "android" }, note.Scope);
    }

    // ---- what a commit is checked for ----------------------------------------------------------------------------------

    [Test]
    public void Commit_CardsCountAsHandedOut()
    {
        Note first = Seed(NoteTypes.Technique, "Pool the enemies", "Use one pool for all enemies of a wave and warm it before the wave starts");
        Note second = Seed(NoteTypes.Technique, "Pool size for enemies", "Measure the largest wave first");
        int told = 0;
        _service.NewlyHanded = () => told++;
        ServiceReply reply = _service.Recall(new RecallRequest { Query = "enemies pool", Session = "s1" });
        StringAssert.Contains("warm it before the wave starts", reply.Text);
        CollectionAssert.AreEquivalent(new[] { first.Id, second.Id }, _service.RecalledIds);
        Assert.AreEqual(1, told, "whoever keeps the ids learns it at once");
        _service.Recall(new RecallRequest { Query = "enemies pool", Session = "s2" });
        Assert.AreEqual(1, told, "nothing new");
        Assert.AreEqual(0, _store.Usage(first.Id).Uses, "a card is not a use of the note");
    }

    [Test]
    public void Commit_ListsRulesHintsAndSimilarNotesCountAsHandedOut()
    {
        Note pinned = Seed(NoteTypes.Workflow, "Ask before adding a package", "", "", n => n.Pinned = true);
        _service.Pinned("a");
        CollectionAssert.Contains(_service.RecalledIds, pinned.Id, "a pinned rule");

        Note style = Seed(NoteTypes.Style, "Private fields with SerializeField", "");
        _service.Recall(new RecallRequest { Query = "nothing that any note is about", Session = "b" });
        CollectionAssert.Contains(_service.RecalledIds, style.Id, "a standing rule");

        Note technique = Seed(NoteTypes.Technique, "Bake the light probes last", "");
        _service.Recall(new RecallRequest { Type = NoteTypes.Technique, Session = "b" });
        CollectionAssert.Contains(_service.RecalledIds, technique.Id, "a list of one type");

        Note mistake = Seed(NoteTypes.Mistake, "Qualify Debug", "", "", n => n.Triggers = L("ambiguous reference between Debug"));
        Assert.AreEqual(1, _service.Hints(L("error CS0104: ambiguous reference between Debug and Debug"), L(), 2).Lines.Count);
        CollectionAssert.Contains(_service.RecalledIds, mistake.Id, "a hint");

        Note alike = Seed(NoteTypes.Technique, "Compress the ambient sounds", "");
        _service.Remember(new RememberRequest { Type = NoteTypes.Technique, Title = "Compress the ambient sounds", Body = "Vorbis.", Session = "b" });
        CollectionAssert.Contains(_service.RecalledIds, alike.Id, "the answer that names similar notes");
    }

    private static readonly string[] Unspaced =
    {
        // Chinese, Japanese and Thai: about pools of enemies that are made before a wave starts.
        "\u6240\u6709\u654c\u4eba\u5171\u7528\u4e00\u4e2a\u5bf9\u8c61\u6c60\uff0c\u6bcf\u4e00\u6ce2\u5f00\u59cb\u4e4b\u524d\u5148\u521b\u5efa\u597d\u5168\u90e8\u5bf9\u8c61\uff0c\u4e0d\u8981\u8fb9\u8dd1\u8fb9\u5efa",
        "\u6575\u306f\u3059\u3079\u3066\u4e00\u3064\u306e\u30d7\u30fc\u30eb\u3092\u4f7f\u3044\u3001\u30a6\u30a7\u30fc\u30d6\u304c\u59cb\u307e\u308b\u524d\u306b\u5168\u90e8\u4f5c\u3063\u3066\u304a\u304f",
        "\u0e28\u0e31\u0e15\u0e23\u0e39\u0e17\u0e38\u0e01\u0e15\u0e31\u0e27\u0e43\u0e0a\u0e49\u0e1e\u0e39\u0e25\u0e40\u0e14\u0e35\u0e22\u0e27\u0e01\u0e31\u0e19\u0e41\u0e25\u0e30\u0e2a\u0e23\u0e49\u0e32\u0e07\u0e01\u0e48\u0e2d\u0e19\u0e40\u0e23\u0e34\u0e48\u0e21",
    };

    private static List<LeakHit> Added(string note, string line)
    {
        string diff = "diff --git a/A.cs b/A.cs\n--- a/A.cs\n+++ b/A.cs\n@@ -1,0 +2,1 @@\n+// " + line + "\n";
        return LeakCheck.FindInDiff(diff, new[] { new KeyValuePair<string, string>("k7m2q9x4bt", note) });
    }

    /// <summary>A part of the text with this many letters. The marks above and below Thai letters and the commas do not count.</summary>
    private static string Part(string text, int start, int letters)
    {
        int end = start;
        for (int found = 0; found < letters; end++)
            if (char.IsLetterOrDigit(text[end])) found++;
        return text.Substring(start, end - start);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public void Commit_TextWithoutSpacesIsFoundWholeAndInPart(int which)
    {
        string note = Unspaced[which];
        Assert.AreEqual(1, Added(note, note).Count, "the whole text");
        Assert.AreEqual(1, Added(note, Part(note, 2, 24)).Count, "24 characters of it in a row");
        Assert.AreEqual(0, Added(note, Part(note, 2, 23)).Count, "one less");
        Assert.AreEqual(0, Added(note, note.Substring(2, 12)).Count, "a few characters are no copy");
        Assert.Greater(LeakCheck.Shingles(note).Count, 0);
    }

    [Test]
    public void Commit_TextWithoutSpacesMixedWithWordsIsFound()
    {
        string note = "ObjectPool " + Unspaced[0].Substring(0, 11) + " Unity WarmUp " + Unspaced[0].Substring(12, 12);
        Assert.AreEqual(1, Added(note, note).Count);
        Assert.AreEqual(0, Added(note, Unspaced[1]).Count, "another text");
    }

    // ---- correcting a note the user approved ---------------------------------------------------------------------------

    [Test]
    public void Correct_AnApprovedNoteIsSavedAnewOnTheSecondCall()
    {
        Note approved = Seed(NoteTypes.Style, "Use private fields with SerializeField", "");
        var request = new RememberRequest { Type = NoteTypes.Style, Title = approved.Title, Body = "Only for fields a designer sets.", Session = "s1" };
        ServiceReply first = _service.Remember(request);
        Assert.IsFalse(first.Wrote);
        Assert.AreEqual("The user approved a similar note: [" + approved.Id + "] " + approved.Title
            + ". If yours says something new, repeat with force; the user decides which one stays.", first.Text);
        request.Force = true;
        Assert.IsTrue(_service.Remember(request).Wrote);
    }

    [Test]
    public void Correct_OnlyAnUnconfirmedNoteIsOfferedForAnUpdate()
    {
        Note open = Seed(NoteTypes.Style, "Use private fields with SerializeField", "", "", n => n.Status = NoteStatus.Candidate);
        Note approved = Seed(NoteTypes.Style, "Use private fields with SerializeField always", "");
        ServiceReply reply = _service.Remember(new RememberRequest { Type = NoteTypes.Style, Title = open.Title, Body = "New.", Session = "s1" });
        Assert.IsFalse(reply.Wrote);
        StringAssert.Contains("[" + open.Id + "]", reply.Text);
        StringAssert.Contains("Update [" + open.Id + "] (action update with its id)", reply.Text);
        StringAssert.DoesNotContain("Update [" + approved.Id + "]", reply.Text);
        StringAssert.Contains("with force", MemoryService.ApprovedByUser);
    }

    // ---- a memory that cannot be read right now --------------------------------------------------------------------------

    /// <summary>Another program that lets nobody read a file for as long as this is held.</summary>
    private static FileStream Hold(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Test]
    public void StartNew_NeverSetsAsideAMemoryWhoseKeyFileCannotBeReadNow()
    {
        Seed(NoteTypes.Style, "Keep this", "");
        _store.Dispose();
        MemoryStore store = Open(Folder);
        using (Hold(Path.Combine(Folder, "keyring.alk")))
        {
            Assert.AreEqual(StoreState.Locked, store.State);
            var refused = Assert.Throws<MemoryStateException>(() => store.StartNew());
            StringAssert.StartsWith("The key file cannot be read right now. Your notes are still there.", refused.Message);
        }
        Assert.AreEqual(StoreState.Ready, store.State);
        Assert.AreEqual(1, store.Entries().Count);
        Assert.AreEqual(1, Directory.GetDirectories(_root).Length, "nothing was set aside");
    }

    [Test]
    public void Index_ANoteThatWasInUseWhileTheIndexWasMadeComesBack()
    {
        Note first = Seed(NoteTypes.Style, "The first", "");
        Note second = Seed(NoteTypes.Style, "The second", "");
        _store.Dispose();
        File.Delete(Path.Combine(Folder, "index.alm"));
        MemoryStore store = Open(Folder);
        store.RepairPauseMs = 100;
        using (Hold(Path.Combine(Path.Combine(Folder, "notes"), first.Id + ".alm")))
        {
            Assert.AreEqual(1, store.Entries().Count, "only one can be read");
            store.Save(new Note { Type = NoteTypes.Style, Title = "The third", Status = NoteStatus.Active, Source = NoteSource.User }, "test");
            Assert.AreEqual(2, store.Entries().Count);
            Assert.Throws<MemoryBackupException>(() => MemoryBackup.Write(store, Path.Combine(_root, "half.agenlinkmemory"), "correct horse battery"),
                "a backup without that note would look complete");
        }
        Thread.Sleep(300); // the store rests for a moment between its own repairs
        Assert.AreEqual(3, store.Entries().Count, "the file is free again");
        Assert.AreEqual(3, Open(Folder).Entries().Count, "and the index on disk knows it");
        CollectionAssert.Contains(new List<IndexEntry>(store.Entries()).ConvertAll(e => e.Id), second.Id);
    }

    [Test]
    public void Folder_ADriveThatIsNotThereIsNoEmptyMemory()
    {
        string missing = null;
        for (char letter = 'Z'; letter > 'D' && missing == null; letter--)
            if (!Directory.Exists(letter + ":\\")) missing = letter + ":\\AgenLink\\memory";
        if (missing == null) Assert.Ignore("Every drive letter is in use on this PC.");
        MemoryStore store = Open(missing);
        Assert.AreEqual(StoreState.Unavailable, store.State);
        Assert.AreEqual("The folder of the memory cannot be reached. Connect the drive or the network, then try again.", store.StateDetail);
        Assert.IsFalse(store.CanWrite);
    }

    [Test]
    public void Folder_ANewFolderOnADriveThatIsThereIsAnEmptyMemory()
    {
        MemoryStore store = Open(Path.Combine(Path.Combine(_root, "new"), "memory"));
        Assert.AreEqual(StoreState.Empty, store.State);
        Assert.IsTrue(store.CanWrite);
    }

    [Test]
    public void Closing_DoesNotWaitForAChangeThatWaitsForAnotherEditor()
    {
        Seed(NoteTypes.Style, "The first", "");
        using (MemoryFiles.Lock(Path.Combine(Folder, "store.lock")))
        {
            Task<Exception> save = Task.Run(() =>
            {
                try
                {
                    _store.Save(new Note { Type = NoteTypes.Style, Title = "The second", Status = NoteStatus.Active, Source = NoteSource.User }, "test");
                    return null;
                }
                catch (Exception e)
                {
                    return e;
                }
            });
            Thread.Sleep(200);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _store.LockTimeoutMs = 200;
            _store.Dispose();
            Assert.Less(watch.ElapsedMilliseconds, 1200, "Unity's main thread stands still for this long");
            Assert.IsNotNull(save.Result, "the change was given up");
        }
    }

    [Test]
    public void Saving_AFullOrProtectedDiskIsNamedInPlainWords()
    {
        StringAssert.Contains("The disk is full. Free some space, then save again.", MemoryFiles.WhySaveFailed(112));
        StringAssert.Contains("The disk is full. Free some space, then save again.", MemoryFiles.WhySaveFailed(39));
        StringAssert.Contains("Windows does not allow writing to the memory's folder.", MemoryFiles.WhySaveFailed(5));
        StringAssert.Contains("Windows does not allow writing to the memory's folder.", MemoryFiles.WhySaveFailed(19));
        Assert.IsNull(MemoryFiles.WhySaveFailed(87));
    }

    // ---- a damaged note --------------------------------------------------------------------------------------------------

    [Test]
    public void Damaged_AnEarlierVersionIsOfferedAndCanBeBroughtBack()
    {
        Note note = Seed(NoteTypes.Style, "Version one", "");
        for (int i = 2; i <= 4; i++)
        {
            note.Title = "Version " + i;
            note = _store.Save(note, "test", note.Rev);
        }
        string file = Path.Combine(Path.Combine(Folder, "notes"), note.Id + ".alm");
        byte[] bytes = File.ReadAllBytes(file);
        bytes[bytes.Length - 5] ^= 0x55;
        File.WriteAllBytes(file, bytes);
        File.SetLastWriteTimeUtc(file, _now.AddMinutes(1));

        Assert.IsNull(_store.Read(note.Id), "the damage is found when the note is opened");
        Assert.AreEqual(0, _store.Entries().Count);
        IReadOnlyList<TrashItem> damaged = _store.Damaged();
        Assert.AreEqual(1, damaged.Count);
        Assert.AreEqual(note.Id, damaged[0].Id);
        Assert.AreEqual("Version 3", damaged[0].Title, "the newest version that opens");

        Assert.IsTrue(_store.RestoreDamaged(note.Id, "user"));
        Assert.AreEqual("Version 3", _store.Read(note.Id).Title);
        Assert.Greater(_store.Read(note.Id).Rev, note.Rev - 1);
        Assert.AreEqual(0, _store.Damaged().Count, "it is back");
        Assert.IsFalse(_store.RestoreDamaged(note.Id, "user"));
    }

    // ---- restoring -------------------------------------------------------------------------------------------------------

    [Test]
    public void Restore_NotesInTheTrashAreCountedAsThatAndProgressIsTold()
    {
        for (int i = 0; i < 3; i++) Seed(NoteTypes.Style, "Note number " + i, "");
        string file = Path.Combine(_root, "notes.agenlinkmemory");
        MemoryBackup.Write(_store, file, "correct horse battery");
        foreach (IndexEntry entry in new List<IndexEntry>(_store.Entries())) _store.Delete(entry.Id, "user");

        var told = new List<string>();
        RestoreReport report = MemoryBackup.Restore(_store, file, "correct horse battery", true, (done, all) => told.Add(done + "/" + all));
        Assert.AreEqual(3, report.InTrash);
        Assert.AreEqual(0, report.Skipped);
        CollectionAssert.AreEqual(new[] { "0/3", "1/3", "2/3", "3/3" }, told);
        Assert.AreEqual("Nothing new: 3 are in the trash and stayed there. Open Trash to bring them back.",
            MemoryListModel.RestoreDone(0, 0, 0, 0, 0, 0, 3));
        Assert.AreEqual("1 note added. 1 is in the trash and stayed there. Open Trash to bring it back.",
            MemoryListModel.RestoreDone(1, 0, 0, 0, 0, 0, 1));
    }

    // ---- pinned rules: told only once the AI really got them ----------------------------------------------------------------

    [Test]
    public void Pinned_ARuleWhoseAnswerCameTooLateIsToldByTheFirstLookup()
    {
        Note pinned = Seed(NoteTypes.Workflow, "Ask before adding a package", "", "", n => n.Pinned = true);
        Seed(NoteTypes.Style, "Private fields with SerializeField", "");
        var ids = new List<string>();
        CollectionAssert.AreEqual(new[] { "[" + pinned.Id + "] " + pinned.Title }, _service.Pinned("s", ids));
        CollectionAssert.AreEqual(new[] { pinned.Id }, ids);
        // The AI's helper had given up waiting, so it does not say that the rule was shown.
        StringAssert.Contains(pinned.Title, _service.Recall(new RecallRequest { Query = "a cube", Session = "s" }).Text);
    }

    [Test]
    public void Pinned_ARuleThatWasShownIsNotToldAgainAlsoAfterAScriptReload()
    {
        Note pinned = Seed(NoteTypes.Workflow, "Ask before adding a package", "", "", n => n.Pinned = true);
        _service.Pinned("s");
        var afterReload = new MemoryService(_store, () => _context, () => _now);
        foreach (MemoryService service in new[] { _service, afterReload })
            StringAssert.DoesNotContain(pinned.Title, service.Recall(new RecallRequest { Query = "a cube", Session = "s", PinnedIds = L(pinned.Id) }).Text);
    }

    [Test]
    public void Pinned_TheRulesInFrontOfAnAnswerTakeTheirRoomFromIt()
    {
        var ids = new List<string>();
        for (int i = 0; i < 3; i++)
            ids.Add(Seed(NoteTypes.Technique, "Long note " + i, new string('s', 190), new string((char)('a' + i), 1490), n => n.Triggers = L("trigger one", "trigger two", "trigger three")).Id);
        ServiceReply reply = _service.Recall(new RecallRequest { Ids = ids, Session = "s", ReservedChars = 1000 });
        Assert.LessOrEqual(reply.Text.Length, MemoryService.MaxResultChars - 1000);
        reply = _service.Recall(new RecallRequest { Ids = ids, Session = "s", RuleChars = MemoryService.MaxSessionChars });
        StringAssert.Contains(MemoryService.BudgetUsedUp, reply.Text, "rules shown count against the session as well");
    }
}
