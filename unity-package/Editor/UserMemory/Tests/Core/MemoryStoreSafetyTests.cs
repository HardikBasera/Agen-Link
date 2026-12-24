using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>
/// What the store does when things go wrong: files that were changed, renamed, swapped or deleted behind its back, a
/// missing or foreign key, a memory written by a newer Agen-Link, a writer that died half-way, and two Unity Editors
/// that use the one folder at the same time. The rule behind all of it: the note files are the truth, the index can
/// always be made again, and a memory that cannot be opened is never touched.
/// </summary>
public class MemoryStoreSafetyTests
{
    private const string OtherId = "abcdefghjk";

    private MemoryStoreTests.Bed _bed;

    [SetUp]
    public void MakeFolder()
    {
        _bed = new MemoryStoreTests.Bed();
    }

    [TearDown]
    public void RemoveFolder()
    {
        _bed.Dispose();
        Assert.IsFalse(Directory.Exists(_bed.Dir), "the test's folder is removed, with everything a store made in it");
    }

    private static Note NewNote(string title, string body = null)
    {
        return MemoryStoreTests.Bed.NewNote(title, body);
    }

    private static List<string> Ids(MemoryStore store)
    {
        return store.Entries().Select(e => e.Id).ToList();
    }

    private static List<string> Actions(MemoryStore store)
    {
        return store.Activity(1000).Select(e => e.Action).ToList();
    }

    /// <summary>The index as the store wrote it, opened by hand.</summary>
    private string IndexText()
    {
        SealedHeader header;
        return Encoding.UTF8.GetString(MemoryCrypto.Open(_bed.Keys(), File.ReadAllBytes(_bed.PathOf("index.alm")), RecordType.Index, "index", out header));
    }

    /// <summary>A memory with a bit of everything in it: two notes, an earlier version, a deleted note, counters.</summary>
    private void Fill(out Note first, out Note second, out Note deleted)
    {
        MemoryStore store = _bed.Open();
        first = store.Save(NewNote("First note"), "tester");
        first.Title = "First note, edited";
        first = store.Save(first, "tester");
        second = store.Save(NewNote("Second note"), "claude");
        deleted = store.Save(NewNote("Deleted note"), "tester");
        store.Delete(deleted.Id, "tester");
        store.CountUse(new[] { first.Id }, 300);
        store.Dispose();
    }

    /// <summary>
    /// Calls everything a store offers. A store that may not write has to refuse every change with a plain sentence,
    /// and reading must not fail.
    /// </summary>
    private static void TryEverything(MemoryStore store, string knownId, string deletedId)
    {
        store.Entries();
        store.Read(knownId);
        store.Trash();
        store.History(knownId);
        store.ReadHistory(knownId, 1);
        store.Activity();
        store.Usage(knownId);
        store.CountUse(new[] { knownId }, 10);
        store.CountRecurrence(knownId);
        store.CharsServedSince(DateTime.MinValue);
        store.Flush();
        store.Refresh();

        Note known = NewNote("Must not be saved either");
        known.Id = knownId;
        var refusals = new List<MemoryStateException>
        {
            Assert.Throws<MemoryStateException>(() => store.Save(NewNote("Must not be saved"), "tester")),
            Assert.Throws<MemoryStateException>(() => store.Save(known, "tester", 1)),
            Assert.Throws<MemoryStateException>(() => store.Import(known, "restore")),
            Assert.Throws<MemoryStateException>(() => store.SetStatus(knownId, NoteStatus.Archived, "tester")),
            Assert.Throws<MemoryStateException>(() => store.Delete(knownId, "tester")),
            Assert.Throws<MemoryStateException>(() => store.RestoreFromTrash(deletedId, "tester")),
            Assert.Throws<MemoryStateException>(() => store.DeleteForever(deletedId)),
            Assert.Throws<MemoryStateException>(() => store.PurgeTrash()),
            Assert.Throws<MemoryStateException>(() => store.CheckAll()),
        };
        foreach (MemoryStateException refusal in refusals)
        {
            Assert.IsFalse(string.IsNullOrEmpty(refusal.Message), "a refusal says why");
            Assert.IsFalse(refusal.Message.Any(char.IsControl));
            StringAssert.DoesNotContain("agenlink-memory-", refusal.Message, "no folder in a message");
        }
    }

    // ---- files changed behind the store's back ------------------------------------------------------------------------

    [Test]
    public void Tamper_AFlippedByteSetsTheFileAside()
    {
        MemoryStore store = _bed.Open();
        Note bad = store.Save(NewNote("Will be damaged"), "tester");
        Note good = store.Save(NewNote("Stays fine"), "tester");
        MemoryStoreTests.Bed.FlipOneByte(_bed.NoteFile(bad.Id));

        MemoryStore later = _bed.Open();
        Assert.IsNull(later.Read(bad.Id), "a changed file is not a note any more");
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(later));
        CollectionAssert.AreEqual(new[] { bad.Id + ".alm" }, _bed.Quarantined(), "it is kept for the user, out of the way");
        Assert.IsFalse(File.Exists(_bed.NoteFile(bad.Id)));

        ActivityEvent found = later.Activity().First();
        Assert.AreEqual("quarantined", found.Action);
        Assert.AreEqual(bad.Id, found.NoteId);
        Assert.AreEqual("Will be damaged", found.Title, "the index still knew what it was");

        Assert.AreEqual("Stays fine", later.Read(good.Id).Title, "the other notes still work");
        Assert.AreEqual(1, later.Save(NewNote("And new ones can be saved"), "tester").Rev);
        Assert.AreEqual(2, store.Entries().Count, "the window that was open all along sees the same");
        Assert.IsNull(store.Read(bad.Id));
        Assert.AreEqual(1, _bed.Quarantined().Length, "and nothing is set aside twice");
    }

    [Test]
    public void Tamper_AReadNoticesAChangeThatKeptSizeAndTime()
    {
        MemoryStore store = _bed.Open();
        Note bad = store.Save(NewNote("Will be damaged"), "tester");
        Note good = store.Save(NewNote("Stays fine"), "tester");
        MemoryStoreTests.Bed.FlipOneByte(_bed.NoteFile(bad.Id), true);

        Assert.AreEqual(2, store.Entries().Count, "from the outside the file looks as before");
        Assert.IsNull(store.Read(bad.Id), "but its tag does not fit any more");
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(store));
        CollectionAssert.AreEqual(new[] { bad.Id + ".alm" }, _bed.Quarantined());
        Assert.AreEqual("quarantined", store.Activity().First().Action);
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(_bed.Open()), "the index was corrected on the disk too");
    }

    [Test]
    public void Tamper_EveryPartOfAFileIsCovered()
    {
        MemoryStore store = _bed.Open();
        // Where in the file one bit is turned over: kind, key number, id, revision, IV, length, text, tag.
        var places = new Dictionary<string, int> { { "kind", 6 }, { "key number", 8 }, { "id", 13 }, { "revision", 28 }, { "IV", 40 }, { "length", 52 }, { "text", 80 }, { "tag", -1 } };
        var notes = new Dictionary<string, Note>();
        foreach (string place in places.Keys) notes[place] = store.Save(NewNote("Damaged in its " + place), "tester");
        Note good = store.Save(NewNote("Stays fine"), "tester");

        foreach (KeyValuePair<string, int> place in places)
        {
            string path = _bed.NoteFile(notes[place.Key].Id);
            byte[] bytes = File.ReadAllBytes(path);
            bytes[place.Value < 0 ? bytes.Length - 1 : place.Value] ^= 0x04;
            File.WriteAllBytes(path, bytes);
        }

        MemoryStore later = _bed.Open();
        foreach (KeyValuePair<string, Note> pair in notes) Assert.IsNull(later.Read(pair.Value.Id), "a change in the " + pair.Key + " is noticed");
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(later));
        Assert.AreEqual(places.Count, _bed.Quarantined().Length);
        Assert.AreEqual(places.Count, Actions(later).Count(a => a == "quarantined"));
    }

    [Test]
    public void Tamper_ARenamedNoteFileIsRefused()
    {
        MemoryStore store = _bed.Open();
        Note moved = store.Save(NewNote("Renamed behind our back"), "tester");
        Note good = store.Save(NewNote("Stays fine"), "tester");
        File.Move(_bed.NoteFile(moved.Id), _bed.NoteFile(OtherId));

        MemoryStore later = _bed.Open();
        Assert.IsNull(later.Read(OtherId), "a genuine file under another note's name is not that note");
        Assert.IsNull(later.Read(moved.Id), "and under its own name there is nothing any more");
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(later));
        CollectionAssert.AreEqual(new[] { OtherId + ".alm" }, _bed.Quarantined());
        CollectionAssert.AreEquivalent(new[] { "quarantined", "missing", "saved", "saved" }, Actions(later));
    }

    [Test]
    public void Tamper_ANoteCopiedOverAnotherIsRefused()
    {
        MemoryStore store = _bed.Open();
        Note source = store.Save(NewNote("The copy's source"), "tester");
        Note target = store.Save(NewNote("Overwritten by a copy"), "tester");
        File.Copy(_bed.NoteFile(source.Id), _bed.NoteFile(target.Id), true);

        MemoryStore later = _bed.Open();
        Assert.IsNull(later.Read(target.Id), "one note cannot stand in for another");
        Assert.AreEqual("The copy's source", later.Read(source.Id).Title);
        CollectionAssert.AreEqual(new[] { source.Id }, Ids(later));
        CollectionAssert.AreEqual(new[] { target.Id + ".alm" }, _bed.Quarantined());
    }

    [Test]
    public void Tamper_AFileWithANameThatIsNoIdIsSetAside()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("Has a copy"), "tester");
        File.Copy(_bed.NoteFile(note.Id), _bed.PathOf("notes", note.Id + " - Copy.alm"));
        File.WriteAllText(_bed.PathOf("notes", "desktop.ini"), "[.ShellClassInfo]");

        MemoryStore later = _bed.Open();
        CollectionAssert.AreEqual(new[] { note.Id }, Ids(later));
        CollectionAssert.AreEqual(new[] { note.Id + " - Copy.alm" }, _bed.Quarantined());
        Assert.IsTrue(File.Exists(_bed.PathOf("notes", "desktop.ini")), "what is no memory file at all is left alone");
    }

    [Test]
    public void Tamper_ADeletedNoteFile_TheEntryGoesAtTheNextLook()
    {
        MemoryStore store = _bed.Open();
        Note gone = store.Save(NewNote("Deleted behind our back"), "tester");
        Note good = store.Save(NewNote("Stays fine"), "tester");
        File.Delete(_bed.NoteFile(gone.Id));

        MemoryStore later = _bed.Open();
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(later));
        Assert.IsNull(later.Read(gone.Id));
        ActivityEvent missing = later.Activity().First();
        Assert.AreEqual("missing", missing.Action);
        Assert.AreEqual(gone.Id, missing.NoteId);
        Assert.AreEqual("Deleted behind our back", missing.Title);
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    [Test]
    public void Tamper_ADeletedNoteFile_AReadInTheSameWindowFindsOut()
    {
        MemoryStore store = _bed.Open();
        Note gone = store.Save(NewNote("Deleted behind our back"), "tester");
        Note good = store.Save(NewNote("Stays fine"), "tester");
        File.Delete(_bed.NoteFile(gone.Id));

        Assert.IsNull(store.Read(gone.Id), "no crash, just no note");
        CollectionAssert.AreEqual(new[] { good.Id }, Ids(store));
        Assert.AreEqual("missing", store.Activity().First().Action);
        Assert.IsFalse(store.Delete(gone.Id, "tester"));
        Assert.IsFalse(store.SetStatus(gone.Id, NoteStatus.Archived, "tester"));
        Assert.AreEqual(1, Actions(store).Count(a => a == "missing"), "said once");
    }

    [Test]
    public void Tamper_AnOlderGenuineFileIsAccepted()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("First text"), "tester");
        byte[] older = File.ReadAllBytes(_bed.NoteFile(note.Id));
        note.Title = "Second text";
        store.Save(note, "tester");
        File.WriteAllBytes(_bed.NoteFile(note.Id), older);   // somebody put an old copy back

        MemoryStore later = _bed.Open();
        Assert.AreEqual("First text", later.Read(note.Id).Title, "the file is the truth, also when the index remembered more");
        Assert.AreEqual(1, later.Entries().Single().Rev);
        Assert.AreEqual("First text", later.Entries().Single().Title);
        Assert.AreEqual("external", later.Activity().First().Action);
        Assert.AreEqual(0, _bed.Quarantined().Length);

        Note again = later.Read(note.Id);
        again.Title = "Third text";
        Assert.AreEqual(2, later.Save(again, "tester", 1).Rev, "and it can be changed as usual");
    }

    // ---- the index is a cache -----------------------------------------------------------------------------------------

    [Test]
    public void Index_DeletedIsRebuiltWithEveryNote()
    {
        MemoryStore store = _bed.Open();
        Note a = store.Save(NewNote("Alpha"), "tester");
        Note b = store.Save(NewNote("Beta", "Another body about shaders."), "tester");
        Note c = store.Save(NewNote("Gamma"), "tester");
        store.SetStatus(b.Id, NoteStatus.Archived, "tester");
        c.Pinned = true;
        store.Save(c, "tester");
        List<string> before = store.Entries().Select(e => e.ToJson().ToString(Formatting.None)).ToList();

        File.Delete(_bed.PathOf("index.alm"));
        MemoryStore later = _bed.Open();
        CollectionAssert.AreEqual(before, later.Entries().Select(e => e.ToJson().ToString(Formatting.None)).ToList(), "rebuilt from the note files, the same as before");
        Assert.IsTrue(File.Exists(_bed.PathOf("index.alm")), "and written again at once");
        StringAssert.Contains(a.Id, IndexText());
        Assert.AreEqual(0, _bed.Quarantined().Length);

        File.Delete(_bed.PathOf("index.alm"));
        Assert.AreEqual(3, store.Entries().Count, "a missing index never means an empty memory, also for a window that is open");
        Assert.IsTrue(File.Exists(_bed.PathOf("index.alm")));
    }

    [TestCase("a flipped byte")]
    [TestCase("cut short")]
    [TestCase("only zeros")]
    [TestCase("some text")]
    [TestCase("empty")]
    public void Index_DamagedIsRebuilt(string damage)
    {
        MemoryStore store = _bed.Open();
        for (int i = 0; i < 3; i++) store.Save(NewNote("Note " + i), "tester");
        List<string> before = store.Entries().Select(e => e.ToJson().ToString(Formatting.None)).ToList();
        store.Dispose();

        string path = _bed.PathOf("index.alm");
        byte[] bytes = File.ReadAllBytes(path);
        switch (damage)
        {
            case "a flipped byte": bytes[bytes.Length / 2] ^= 0x01; break;
            case "cut short": Array.Resize(ref bytes, bytes.Length / 2); break;
            case "only zeros": bytes = new byte[bytes.Length]; break;
            case "some text": bytes = Encoding.UTF8.GetBytes("this is not an index at all"); break;
            default: bytes = new byte[0]; break;
        }
        File.WriteAllBytes(path, bytes);

        MemoryStore later = _bed.Open();
        CollectionAssert.AreEqual(before, later.Entries().Select(e => e.ToJson().ToString(Formatting.None)).ToList());
        StringAssert.Contains("\"generation\"", IndexText(), "the index on the disk is a good one again");
        Assert.AreEqual(0, _bed.Quarantined().Length, "the index is only a cache: nothing is set aside for it");
        Assert.AreEqual(3, _bed.Open().Entries().Count);
    }

    [Test]
    public void Index_AnOldCopyIsCorrectedFromTheNoteFiles()
    {
        MemoryStore store = _bed.Open();
        Note a = store.Save(NewNote("Alpha"), "tester");
        Note gone = store.Save(NewNote("Deleted later"), "tester");
        byte[] oldIndex = File.ReadAllBytes(_bed.PathOf("index.alm"));
        a.Title = "Alpha, edited";
        store.Save(a, "tester");
        Note b = store.Save(NewNote("Beta"), "tester");
        store.Delete(gone.Id, "tester");
        store.Dispose();
        File.WriteAllBytes(_bed.PathOf("index.alm"), oldIndex);   // an index from before all that

        MemoryStore later = _bed.Open();
        CollectionAssert.AreEquivalent(new[] { a.Id, b.Id }, Ids(later));
        Assert.AreEqual("Alpha, edited", later.Entries().First(e => e.Id == a.Id).Title);
        Assert.AreEqual(2, later.Entries().First(e => e.Id == a.Id).Rev);
        Assert.AreEqual(1, later.Trash().Count, "the deleted note is still in the trash, not lost");
    }

    // ---- the key file -------------------------------------------------------------------------------------------------

    [Test]
    public void Key_DeletedWhileNotesExist_IsLocked_AndNothingIsTouched()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        _bed.DeleteBothKeyFiles();
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore locked = _bed.Open();
        Assert.AreEqual(StoreState.Locked, locked.State);
        Assert.IsFalse(locked.CanWrite);
        StringAssert.Contains("key file is missing", locked.StateDetail);
        Assert.AreEqual(0, locked.Entries().Count);
        Assert.IsNull(locked.Read(first.Id));
        Assert.AreEqual(0, locked.Trash().Count);
        Assert.AreEqual(0, locked.Activity().Count);
        TryEverything(locked, first.Id, deleted.Id);
        Assert.AreEqual(StoreState.Locked, locked.State);
        locked.Dispose();

        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a locked memory");
        Assert.IsFalse(File.Exists(_bed.PathOf("keyring.alk")), "above all, no new key was made over notes that exist");
    }

    [TestCase("notes")]
    [TestCase("history")]
    [TestCase("trash")]
    public void Key_MissingWithAnyNoteFileLeft_IsLocked(string folderWithAFile)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        _bed.DeleteBothKeyFiles();
        foreach (string folder in new[] { "notes", "history", "trash" })
            if (folder != folderWithAFile) Directory.Delete(_bed.PathOf(folder), true);
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore locked = _bed.Open();
        Assert.AreEqual(StoreState.Locked, locked.State, "a file in " + folderWithAFile + " is a note that a new key could never open");
        Assert.Throws<MemoryStateException>(() => locked.Save(NewNote("Must not be saved"), "tester"));
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a locked memory");
    }

    [Test]
    public void Key_MissingWithNoNoteFileLeft_IsAnEmptyMemory()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        _bed.DeleteBothKeyFiles();
        foreach (string folder in new[] { "notes", "history", "trash" }) Directory.Delete(_bed.PathOf(folder), true);

        MemoryStore empty = _bed.Open();
        Assert.AreEqual(StoreState.Empty, empty.State);
        Note fresh = empty.Save(NewNote("A fresh start"), "tester");
        Assert.AreEqual(StoreState.Ready, empty.State);
        CollectionAssert.AreEqual(new[] { fresh.Id }, Ids(_bed.Open()), "the old index was for another key and is made again");
        Assert.AreEqual("saved", _bed.Open().Activity().First().Action);
    }

    [Test]
    public void Key_FromAnotherMemory_IsLocked_AndNothingIsTouched()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        string otherFolder = Path.Combine(_bed.Dir, "other");
        _bed.Open(null, otherFolder).Save(NewNote("A note in another memory"), "tester");
        File.Copy(Path.Combine(otherFolder, "keyring.alk"), _bed.PathOf("keyring.alk"), true);
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore locked = _bed.Open();
        Assert.AreEqual(StoreState.Locked, locked.State, "the key opens, but not these notes");
        StringAssert.Contains("key file", locked.StateDetail);
        TryEverything(locked, first.Id, deleted.Id);
        locked.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory with a foreign key");
        Assert.AreEqual(0, _bed.Quarantined().Length, "not one note was set aside because of the wrong key");

        // The same with no index to try the key on: the notes themselves say that it is not theirs.
        File.Delete(_bed.PathOf("index.alm"));
        File.Delete(_bed.PathOf("activity.alm"));
        File.Delete(_bed.PathOf("usage.alm"));
        before = _bed.Snapshot();
        MemoryStore again = _bed.Open();
        Assert.AreEqual(StoreState.Locked, again.State);
        Assert.AreEqual(0, again.Entries().Count);
        again.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory with a foreign key and no index");
    }

    [Test]
    public void Key_FromAnotherAccount_IsLocked()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore locked = _bed.Open(new MemoryStoreTests.StandIn(2));
        Assert.AreEqual(StoreState.Locked, locked.State);
        StringAssert.Contains("another Windows account", locked.StateDetail);
        TryEverything(locked, first.Id, deleted.Id);
        locked.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "another account's memory");

        Assert.AreEqual(StoreState.Ready, _bed.Open().State, "its owner still opens it");
    }

    [Test]
    public void Key_Damaged_IsLocked()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        File.WriteAllText(_bed.KeyFile, "{ this is not a key file");
        File.WriteAllText(_bed.SpareFile, "{ and neither is this");
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore locked = _bed.Open();
        Assert.AreEqual(StoreState.Locked, locked.State);
        Assert.IsFalse(string.IsNullOrEmpty(locked.StateDetail));
        TryEverything(locked, first.Id, deleted.Id);
        locked.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory with a damaged key file");
    }

    [Test]
    public void Key_ComesBack_AndTheMemoryOpensAgain()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        string aside = Path.Combine(_bed.Dir, "keyring.kept");
        File.Move(_bed.PathOf("keyring.alk"), aside);
        File.Delete(_bed.SpareFile);

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Locked, store.State);
        File.Move(aside, _bed.PathOf("keyring.alk"));
        Assert.AreEqual(StoreState.Ready, store.State, "the next call looks at the key file again");
        Assert.AreEqual(2, store.Entries().Count);
        Assert.AreEqual("First note, edited", store.Read(first.Id).Title);
    }

    [Test]
    public void Key_GoneUnderAnOpenWindow_NothingIsWrittenWithoutIt()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("Saved while all was well"), "tester");
        _bed.DeleteBothKeyFiles();
        Dictionary<string, string> before = _bed.Snapshot();

        // The window still holds the keys in memory. It must not go on writing notes that nobody could open later.
        Assert.Throws<MemoryStateException>(() => store.Save(NewNote("Must not be saved"), "tester"));
        Assert.AreEqual(StoreState.Locked, store.State);
        Dictionary<string, string> after = _bed.Snapshot();
        after.Remove(Path.DirectorySeparatorChar + "store.lock");
        before.Remove(Path.DirectorySeparatorChar + "store.lock");
        MemoryStoreTests.Bed.AssertSame(before, after, "a memory whose key went missing");
        Assert.IsNull(store.Read(note.Id));
    }

    [Test]
    public void Key_GoneUnderAnOpenWindow_WaitingCountsDoNotTouchTheFolder()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("Saved while all was well"), "tester");
        store.CountUse(new[] { note.Id }, 100);
        _bed.DeleteBothKeyFiles();
        File.Delete(_bed.PathOf("store.lock"));
        Dictionary<string, string> before = _bed.Snapshot();

        // Counts wait to be written. Without the key they stay unwritten, and not even the lock file is made.
        store.Flush();
        store.Entries();
        store.Dispose();
        Assert.IsFalse(File.Exists(_bed.PathOf("store.lock")), "the lock file is not made in a memory that is locked");
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory whose key went missing while counts waited");
    }

    // ---- the spare copy of the key file -------------------------------------------------------------------------------

    private const string NotAKeyFile = "{ this is not a key file";

    /// <summary>Changes one number or text in a key file, with everything else as it was.</summary>
    private static void ChangeKeyFile(string path, Action<JObject> change)
    {
        JObject file = MemoryJson.ParseObject(File.ReadAllText(path));
        change(file);
        File.WriteAllText(path, file.ToString(Formatting.None));
    }

    /// <summary>Puts a key into a key file that this account cannot unwrap. A damaged one looks the same: Windows only says no.</summary>
    private static void WrapForAnotherAccount(string path)
    {
        ChangeKeyFile(path, o => ((JObject)((JArray)o["keys"])[0])["wrapped"] = Convert.ToBase64String(new MemoryStoreTests.StandIn(2).Protect(new byte[32])));
    }

    /// <summary>Opens a file so that nobody else can even read it meanwhile.</summary>
    private static FileStream HoldAlone(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
    }

    /// <summary>Opens a file so that everybody can read it, but nobody can move, replace or delete it.</summary>
    private static FileStream HoldInPlace(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    }

    /// <summary>Runs something and gives the milliseconds that the file code would have waited in it. Nobody really waits.</summary>
    private static long Waited(Action action)
    {
        Action<int> realSleep = MemoryFiles.Sleep;
        long waited = 0;
        MemoryFiles.Sleep = ms => waited += ms;
        try
        {
            action();
        }
        finally
        {
            MemoryFiles.Sleep = realSleep;
        }
        return waited;
    }

    /// <summary>The key file of another memory of the same Windows account.</summary>
    private byte[] ForeignKey()
    {
        string folder = Path.Combine(_bed.Dir, "other");
        _bed.Open(null, folder).Save(NewNote("A note in another memory"), "tester");
        return File.ReadAllBytes(Path.Combine(folder, "keyring.alk"));
    }

    [TestCase("deleted")]
    [TestCase("text")]
    [TestCase("empty")]
    [TestCase("zeros")]
    [TestCase("cut short")]
    [TestCase("check value")]
    [TestCase("wrapped key")]
    [TestCase("protector name")]
    public void Spare_TheKeyFileIsLost_TheSpareOpensTheMemoryAndPutsItBack(string damage)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        byte[] key = File.ReadAllBytes(_bed.KeyFile);
        switch (damage)
        {
            case "deleted": File.Delete(_bed.KeyFile); break;
            case "text": File.WriteAllText(_bed.KeyFile, NotAKeyFile); break;
            case "empty": File.WriteAllBytes(_bed.KeyFile, new byte[0]); break;
            case "zeros": File.WriteAllBytes(_bed.KeyFile, new byte[key.Length]); break;
            case "cut short": File.WriteAllBytes(_bed.KeyFile, key.Take(key.Length / 2).ToArray()); break;
            case "wrapped key": WrapForAnotherAccount(_bed.KeyFile); break;
            case "protector name": ChangeKeyFile(_bed.KeyFile, o => ((JObject)((JArray)o["keys"])[0])["protector"] = "stand-im"); break;
            default: ChangeKeyFile(_bed.KeyFile, o => ((JObject)((JArray)o["keys"])[0])["check"] = Convert.ToBase64String(new byte[32])); break;
        }
        byte[] damaged = damage == "deleted" ? null : File.ReadAllBytes(_bed.KeyFile);

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Ready, store.State);
        Assert.IsTrue(store.CanWrite);
        Assert.AreEqual("", store.StateDetail);
        Assert.AreEqual("First note, edited", store.Read(first.Id).Title);
        Assert.AreEqual(2, store.Entries().Count);
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.KeyFile), "the key file is back, byte for byte");
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.SpareFile));
        if (damaged == null)
        {
            Assert.AreEqual(0, _bed.Quarantined().Length);
        }
        else
        {
            CollectionAssert.AreEqual(new[] { "keyring.alk" }, _bed.Quarantined(), "the damaged file is set aside, not deleted");
            CollectionAssert.AreEqual(damaged, File.ReadAllBytes(_bed.PathOf("quarantine", "keyring.alk")));
        }
        Assert.AreEqual(1, store.Save(NewNote("Saved with the same key"), "tester").Rev);
        Assert.AreEqual(3, _bed.Open().Entries().Count);
        Assert.AreEqual(0, _bed.Temps().Length);
    }

    [Test]
    public void Spare_OneChangedByteAnywhereInTheKeyFile_IsRepaired_WithWindowsOwnProtection()
    {
        if (!KeyProtector.ForThisSystem().Available) Assert.Ignore("Windows only");
        MemoryStore store = _bed.Open(new DpapiKeyProtector());
        Note note = store.Save(NewNote("Saved while all was well"), "tester");
        store.Dispose();
        byte[] key = File.ReadAllBytes(_bed.KeyFile);

        // Most of the file is the wrapped key, and Windows says the same about a damaged one as about another account's.
        for (int at = 0; at < key.Length; at += 13)
        {
            byte[] damaged = (byte[])key.Clone();
            damaged[at] ^= 0x01;
            File.WriteAllBytes(_bed.KeyFile, damaged);
            File.WriteAllBytes(_bed.SpareFile, key);

            MemoryStore later = _bed.Open(new DpapiKeyProtector());
            Assert.AreEqual(StoreState.Ready, later.State, "byte " + at + ": " + later.StateDetail);
            Assert.AreEqual("Saved while all was well", later.Read(note.Id).Title, "byte " + at);
            later.Dispose();
            CollectionAssert.AreEqual(File.ReadAllBytes(_bed.KeyFile), File.ReadAllBytes(_bed.SpareFile), "byte " + at + ": both are good again");
        }
    }

    [TestCase("the key file")]
    [TestCase("the spare, and the key file is missing")]
    [TestCase("the spare, and the key file is damaged")]
    [TestCase("the only note, and nothing else tells whose key the spare is")]
    public void Spare_AFileThatAnotherProgramHolds_LocksTheMemoryOnlyForThatLong(string held)
    {
        MemoryStore first = _bed.Open();
        Note note = first.Save(NewNote("Saved while all was well"), "tester");
        first.Dispose();
        string path = held == "the key file" ? _bed.KeyFile : held.StartsWith("the spare", StringComparison.Ordinal) ? _bed.SpareFile : _bed.NoteFile(note.Id);
        if (held.EndsWith("damaged", StringComparison.Ordinal)) File.WriteAllText(_bed.KeyFile, NotAKeyFile);
        else if (path != _bed.KeyFile) File.Delete(_bed.KeyFile);
        if (path == _bed.NoteFile(note.Id))
            foreach (string name in new[] { "index.alm", "activity.alm" }) File.Delete(_bed.PathOf(name));

        MemoryStore store = _bed.Open();
        MemoryStore other = _bed.Open();
        using (HoldAlone(path))
        {
            Waited(() => Assert.AreEqual(StoreState.Locked, store.State));
            Waited(() => Assert.AreEqual(0, other.Entries().Count));
            StringAssert.Contains(path == _bed.NoteFile(note.Id) ? "in use" : "could not be read", store.StateDetail);
            StringAssert.DoesNotContain("start a new memory", store.StateDetail, "nothing is lost, so nobody is told to start again");
            Assert.AreEqual(0, Waited(() => Assert.AreEqual(StoreState.Locked, store.State)), "while it is held, a look costs nothing");
        }
        Assert.AreEqual(StoreState.Ready, store.State, "the next call finds it free");
        Assert.AreEqual("Saved while all was well", store.Read(note.Id).Title);
        Assert.AreEqual(1, other.Entries().Count, "also a call that does not ask for the state");
        Assert.AreEqual(1, store.Save(NewNote("And one more"), "tester").Rev);
        CollectionAssert.AreEqual(File.ReadAllBytes(_bed.KeyFile), File.ReadAllBytes(_bed.SpareFile));
    }

    [Test]
    public void Key_OfAnotherMemory_WhileTheOnlyNoteIsHeld_IsFoundOutWhenItIsFree()
    {
        MemoryStore first = _bed.Open();
        Note note = first.Save(NewNote("Saved while all was well"), "tester");
        first.Dispose();
        foreach (string name in new[] { "index.alm", "activity.alm", "keyring.bak", "store.lock" }) File.Delete(_bed.PathOf(name));
        File.WriteAllBytes(_bed.KeyFile, ForeignKey());

        MemoryStore store = _bed.Open();
        using (HoldAlone(_bed.NoteFile(note.Id)))
        {
            Waited(() =>
            {
                store.Entries();
                Assert.IsFalse(File.Exists(_bed.PathOf("store.lock")), "nothing is written while nobody can say whose key it is");
                Assert.Throws<IOException>(() => store.Save(NewNote("Must not be saved with this key"), "tester"));
            });
            Assert.AreEqual(1, Directory.GetFiles(_bed.PathOf("notes")).Length);
            Assert.IsFalse(File.Exists(_bed.PathOf("index.alm")));
        }
        store.Entries();
        Assert.AreEqual(StoreState.Locked, store.State, "the key opens, but not this note");
        Assert.AreEqual(0, _bed.Quarantined().Length, "the note is not set aside because of the wrong key");
        Assert.IsFalse(File.Exists(_bed.SpareFile), "and the wrong key gets no spare copy here");
    }

    [TestCase("key file")]
    [TestCase("spare")]
    public void Spare_ADamagedCopyThatCannotBeReplacedNow_DoesNotKeepAReaderWaiting(string damaged)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        byte[] key = File.ReadAllBytes(_bed.KeyFile);
        string path = damaged == "spare" ? _bed.SpareFile : _bed.KeyFile;
        File.WriteAllText(path, NotAKeyFile);

        MemoryStore store = _bed.Open();
        using (HoldInPlace(path))
        {
            long waited = Waited(() => Assert.AreEqual(2, store.Entries().Count));
            Assert.Less(waited, 200, "a repair that nobody asked for is tried once");
            waited = Waited(() =>
            {
                if (damaged == "spare") store.Save(NewNote("Saved beside a damaged spare"), "tester");
                else Assert.Throws<IOException>(() => store.Save(NewNote("Must not be saved with one key file"), "tester"));
            });
            Assert.Greater(waited, 2000, "a save gives the other program time to let go");
        }
        store.Save(NewNote("Saved afterwards"), "tester");
        store.Dispose();
        _bed.Open().Entries();
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.KeyFile));
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.SpareFile));
    }

    /// <summary>Counts how often a key is unwrapped: every try to repair a key file does that again.</summary>
    private sealed class Counting : IKeyProtector
    {
        private readonly IKeyProtector _inner = new MemoryStoreTests.StandIn(1);
        public int Unwrapped;

        public string Name { get { return _inner.Name; } }
        public bool Available { get { return true; } }
        public byte[] Protect(byte[] key) { return _inner.Protect(key); }
        public byte[] Unprotect(byte[] wrapped) { Unwrapped++; return _inner.Unprotect(wrapped); }
    }

    [TestCase("key file")]
    [TestCase("spare")]
    public void Spare_ARepairThatKeepsFailing_IsTriedLessAndLessOften(string damaged)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        string path = damaged == "spare" ? _bed.SpareFile : _bed.KeyFile;
        File.WriteAllText(path, NotAKeyFile);

        var protector = new Counting();
        MemoryStore store = _bed.Open(protector);
        store.RepairPauseMs = 40;
        using (HoldInPlace(path))
        {
            store.Entries();
            int before = protector.Unwrapped, tries = 0;
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 1000)
            {
                store.Entries();
                if (protector.Unwrapped != before) tries++;
                before = protector.Unwrapped;
                Thread.Sleep(2);
            }
            // Pauses of 40, 80, 160, 320 and 640 ms: the fifth try would come after 600 ms, the sixth after 1240 ms.
            Assert.LessOrEqual(tries, 4);
            Assert.GreaterOrEqual(tries, 1, "it does not give up");
        }
        store.Save(NewNote("A real save does not wait for the pause to end"), "tester");
        CollectionAssert.AreEqual(File.ReadAllBytes(_bed.KeyFile), File.ReadAllBytes(_bed.SpareFile));
    }

    [Test]
    public void Spare_TheKeyFileIsLostUnderAnOpenWindow_TheNextSavePutsItBack()
    {
        MemoryStore store = _bed.Open();
        store.Save(NewNote("Saved while all was well"), "tester");
        byte[] key = File.ReadAllBytes(_bed.KeyFile);
        File.Delete(_bed.KeyFile);

        store.Save(NewNote("Saved after the key file was lost"), "tester");
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.KeyFile));
        Assert.AreEqual(2, _bed.Open().Entries().Count);
    }

    [TestCase("missing")]
    [TestCase("damaged")]
    [TestCase("foreign")]
    public void Spare_IsWrittenAgainFromAGoodKeyFile(string what)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        byte[] key = File.ReadAllBytes(_bed.KeyFile);
        if (what == "missing") File.Delete(_bed.SpareFile);
        else if (what == "damaged") File.WriteAllText(_bed.SpareFile, NotAKeyFile);
        else File.WriteAllBytes(_bed.SpareFile, ForeignKey());

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Ready, store.State);
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.SpareFile));
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.KeyFile));
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    [Test]
    public void Spare_ThatIsNewer_IsNotWrittenOver()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        foreach (string field in new[] { "minReader", "minWriter" })
        {
            File.Copy(_bed.KeyFile, _bed.SpareFile, true);
            ChangeKeyFile(_bed.SpareFile, o => o[field] = Keyring.CurrentFormat + 1);
            byte[] spare = File.ReadAllBytes(_bed.SpareFile);
            MemoryStore store = _bed.Open();
            Assert.AreEqual(StoreState.Ready, store.State);
            store.Save(NewNote("Saved beside a newer spare"), "tester");
            CollectionAssert.AreEqual(spare, File.ReadAllBytes(_bed.SpareFile), field);
        }
    }

    [Test]
    public void Spare_ThatCannotBeWritten_DoesNotStopASave()
    {
        // A folder in its place is the plainest way to make every write of the spare fail.
        MemoryStore store = _bed.Open();
        Directory.CreateDirectory(_bed.SpareFile);
        store.Save(NewNote("Saved without a spare"), "tester");
        store.Save(NewNote("And one more"), "tester");
        Assert.AreEqual(2, _bed.Open().Entries().Count);
        Directory.Delete(_bed.SpareFile);
        Assert.AreEqual(2, _bed.Open().Entries().Count);
        CollectionAssert.AreEqual(File.ReadAllBytes(_bed.KeyFile), File.ReadAllBytes(_bed.SpareFile), "the next window makes it");
    }

    [TestCase("missing")]
    [TestCase("damaged")]
    public void Spare_OfAnotherMemory_IsNeverUsed(string mainFile)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        if (mainFile == "missing") File.Delete(_bed.KeyFile);
        else File.WriteAllText(_bed.KeyFile, NotAKeyFile);
        File.WriteAllBytes(_bed.SpareFile, ForeignKey());
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore locked = _bed.Open();
        Assert.AreEqual(StoreState.Locked, locked.State);
        StringAssert.Contains(mainFile, locked.StateDetail);
        TryEverything(locked, first.Id, deleted.Id);
        locked.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory with the spare of another one");
    }

    [Test]
    public void Spare_AKeyFileThatIsNewerOrOfAnotherAccount_IsNotRepaired()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        byte[] key = File.ReadAllBytes(_bed.KeyFile);
        var cases = new Dictionary<string, StoreState>
        {
            { "newer", StoreState.Newer }, { "another account", StoreState.Locked }, { "another memory", StoreState.Locked },
            { "another account's other memory", StoreState.Locked }, { "another account, newer writer", StoreState.Locked },
        };
        foreach (KeyValuePair<string, StoreState> one in cases)
        {
            File.WriteAllBytes(_bed.KeyFile, key);
            File.WriteAllBytes(_bed.SpareFile, key);
            if (one.Key == "newer") ChangeKeyFile(_bed.KeyFile, o => o["minReader"] = Keyring.CurrentFormat + 1);
            else if (one.Key == "another memory") File.WriteAllBytes(_bed.KeyFile, ForeignKey());
            else WrapForAnotherAccount(_bed.KeyFile);
            // A memory of another account has a spare of that account too. With a spare that opens here, the key file
            // still has to be the same memory's, and one this version may write.
            if (one.Key == "another account") File.Copy(_bed.KeyFile, _bed.SpareFile, true);
            else if (one.Key == "another account's other memory") ChangeKeyFile(_bed.KeyFile, o => o["storeId"] = new string('0', 32));
            else if (one.Key == "another account, newer writer") ChangeKeyFile(_bed.KeyFile, o => o["minWriter"] = Keyring.CurrentFormat + 1);
            Dictionary<string, string> before = _bed.Snapshot();

            MemoryStore store = _bed.Open();
            Assert.AreEqual(one.Value, store.State, one.Key);
            TryEverything(store, first.Id, deleted.Id);
            store.Dispose();
            MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), one.Key);
        }
    }

    [Test]
    public void Spare_ThatIsNewer_CountsLikeANewerKeyFile()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        File.Delete(_bed.KeyFile);
        ChangeKeyFile(_bed.SpareFile, o => o["minReader"] = Keyring.CurrentFormat + 1);
        Dictionary<string, string> before = _bed.Snapshot();
        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Newer, store.State);
        TryEverything(store, first.Id, deleted.Id);
        store.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory with only a newer spare");
    }

    [TestCase("key file lost")]
    [TestCase("spare lost")]
    public void Spare_AReadOnlyMemoryRepairsNothing(string what)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        ChangeKeyFile(_bed.KeyFile, o => o["minWriter"] = Keyring.CurrentFormat + 1);
        File.Copy(_bed.KeyFile, _bed.SpareFile, true);
        File.Delete(what == "key file lost" ? _bed.KeyFile : _bed.SpareFile);
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Ready, store.State);
        Assert.IsFalse(store.CanWrite);
        Assert.AreEqual("First note, edited", store.Read(first.Id).Title, "reading works");
        TryEverything(store, first.Id, deleted.Id);
        store.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory this version may only read");
    }

    [Test]
    public void Spare_WhileSomebodyElseIsWriting_ReadingWorksAndTheRepairWaits()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        File.Delete(_bed.KeyFile);
        MemoryStore store = _bed.Open();
        using (MemoryFiles.Lock(_bed.PathOf("store.lock")))
        {
            Assert.AreEqual(StoreState.Ready, store.State);
            Assert.AreEqual("First note, edited", store.Read(first.Id).Title);
            Assert.IsFalse(File.Exists(_bed.KeyFile), "the repair needs the lock");
        }
        Assert.AreEqual(2, store.Entries().Count);
        Assert.IsTrue(File.Exists(_bed.KeyFile), "and is done at the next call after that");

        // With the repair still waiting, the spare is all there is: when it goes too, nothing more may be written.
        File.Delete(_bed.KeyFile);
        MemoryStore other = _bed.Open();
        using (MemoryFiles.Lock(_bed.PathOf("store.lock"))) Assert.AreEqual(StoreState.Ready, other.State);
        File.Delete(_bed.SpareFile);
        Assert.Throws<MemoryStateException>(() => other.Save(NewNote("Must not be saved"), "tester"));
        Assert.AreEqual(StoreState.Locked, other.State);
    }

    [TestCase("deleted")]
    [TestCase("damaged")]
    public void Spare_SeveralWindowsRepairAtOnce_TheKeyIsPutBackOnce(string what)
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        byte[] key = File.ReadAllBytes(_bed.KeyFile);
        for (int round = 0; round < 5; round++)
        {
            if (what == "deleted") File.Delete(_bed.KeyFile);
            else File.WriteAllText(_bed.KeyFile, NotAKeyFile);

            var problems = new List<string>();
            var start = new ManualResetEvent(false);
            var threads = new List<Thread>();
            for (int t = 0; t < 6; t++)
            {
                MemoryStore store = _bed.Open();
                store.LockTimeoutMs = 60000;
                string title = "Round " + round + ", window " + t;
                var thread = new Thread(() =>
                {
                    try
                    {
                        start.WaitOne();
                        if (store.State != StoreState.Ready) lock (problems) problems.Add("a window found the memory " + store.State);
                        store.Save(NewNote(title), "tester");
                    }
                    catch (Exception e)
                    {
                        lock (problems) problems.Add(e.ToString());
                    }
                });
                thread.IsBackground = true;
                threads.Add(thread);
                thread.Start();
            }
            start.Set();
            foreach (Thread thread in threads) Assert.IsTrue(thread.Join(60000), "a window hangs");
            Assert.AreEqual(0, problems.Count, problems.Count > 0 ? problems[0] : "");
            CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.KeyFile));
            CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.SpareFile));
            Assert.AreEqual(what == "deleted" ? 0 : round + 1, _bed.Quarantined().Length, "the damaged file is set aside once, and never a good one");
        }
        Assert.AreEqual(2 + 5 * 6, _bed.Open().Entries().Count, "no note was lost");
    }

    [Test]
    public void Spare_StartNewMovesItAwayWithTheOldMemory()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        File.WriteAllText(_bed.KeyFile, NotAKeyFile);
        File.WriteAllText(_bed.SpareFile, NotAKeyFile);
        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Locked, store.State);
        store.StartNew();
        Assert.AreEqual(StoreState.Empty, store.State);
        Assert.IsFalse(File.Exists(_bed.SpareFile));
        Assert.IsTrue(File.Exists(Path.Combine(Directory.GetDirectories(_bed.Dir, "memory.locked-*").Single(), "keyring.bak")));
        store.Save(NewNote("A new start"), "tester");
        CollectionAssert.AreEqual(File.ReadAllBytes(_bed.KeyFile), File.ReadAllBytes(_bed.SpareFile), "the new memory has a spare of its own");
    }

    [Test]
    public void Spare_PutBackWhileLocked_IsNoticedAtTheNextCall()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        byte[] spare = File.ReadAllBytes(_bed.SpareFile);
        _bed.DeleteBothKeyFiles();
        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Locked, store.State);
        File.WriteAllBytes(_bed.SpareFile, spare);
        Assert.AreEqual(StoreState.Ready, store.State);
        Assert.AreEqual(2, store.Entries().Count);
    }

    // ---- starting again -----------------------------------------------------------------------------------------------

    [Test]
    public void StartNew_KeepsTheOldFolderUnderANewName()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        _bed.DeleteBothKeyFiles();
        Dictionary<string, string> before = _bed.Contents(_bed.Folder);

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Locked, store.State);
        _bed.Now = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        store.StartNew();

        string kept = _bed.Folder + ".locked-20270102-030405";
        Assert.AreEqual(StoreState.Empty, store.State);
        Assert.IsFalse(Directory.Exists(_bed.Folder), "the memory's folder is free again");
        Assert.IsTrue(Directory.Exists(kept), "the old memory is kept beside it");
        MemoryStoreTests.Bed.AssertSame(before, _bed.Contents(kept), "the old memory");
        Assert.Throws<MemoryStateException>(() => store.StartNew(), "an empty memory needs no new start");

        Note fresh = store.Save(NewNote("A new start"), "tester");
        Assert.AreEqual(StoreState.Ready, store.State);
        CollectionAssert.AreEqual(new[] { fresh.Id }, Ids(_bed.Open()));
        Assert.Throws<MemoryStateException>(() => store.StartNew(), "a memory that works is never set aside");
        MemoryStoreTests.Bed.AssertSame(before, _bed.Contents(kept), "the old memory, after the new one was used");

        // A second new start in the same second gets a name of its own.
        _bed.DeleteBothKeyFiles();
        Assert.AreEqual(StoreState.Locked, store.State);
        store.StartNew();
        Assert.IsTrue(Directory.Exists(kept + "-2"));
        Assert.IsTrue(File.Exists(Path.Combine(kept + "-2", "notes", fresh.Id + ".alm")));
        Assert.AreEqual(StoreState.Empty, store.State);
    }

    // ---- written by a newer Agen-Link ---------------------------------------------------------------------------------

    private void RaiseInKeyFile(string field)
    {
        string path = _bed.PathOf("keyring.alk");
        JObject file = MemoryJson.ParseObject(File.ReadAllText(path));
        file["format"] = Keyring.CurrentFormat + 1;
        file[field] = Keyring.CurrentFormat + 1;
        File.WriteAllText(path, file.ToString(Formatting.None));
    }

    [Test]
    public void Newer_AMemoryThatANewerVersionChanged_CanBeReadButNotWritten()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        RaiseInKeyFile("minWriter");
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Ready, store.State);
        Assert.IsFalse(store.CanWrite);
        StringAssert.Contains("newer", store.StateDetail);

        Assert.AreEqual(2, store.Entries().Count, "reading works");
        Assert.AreEqual("First note, edited", store.Read(first.Id).Title);
        Assert.AreEqual("First note", store.ReadHistory(first.Id, 1).Title);
        Assert.AreEqual(1, store.History(first.Id).Count);
        Assert.AreEqual(deleted.Id, store.Trash().Single().Id);
        Assert.AreEqual("deleted", store.Activity().First().Action);
        Assert.AreEqual(1, store.Usage(first.Id).Uses);
        Assert.AreEqual(1, SearchEngine.Search(store.Entries(), "second note", null, 5, null).Count);

        TryEverything(store, first.Id, deleted.Id);
        Assert.AreEqual(2, store.Usage(first.Id).Uses, "counted for this window only");
        store.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory this version may only read");
    }

    [Test]
    public void Newer_AReadOnlyMemoryIsNotRepairedEither()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        RaiseInKeyFile("minWriter");
        MemoryStoreTests.Bed.FlipOneByte(_bed.NoteFile(second.Id));
        File.Delete(_bed.PathOf("index.alm"));
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore store = _bed.Open();
        CollectionAssert.AreEqual(new[] { first.Id }, Ids(store), "the notes that can be read are listed, from the files");
        Assert.IsNull(store.Read(second.Id));
        Assert.AreEqual("First note, edited", store.Read(first.Id).Title);
        store.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory this version may only read");
    }

    [Test]
    public void Newer_AMemoryThisVersionCannotRead_IsLeftAlone()
    {
        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        RaiseInKeyFile("minReader");
        Dictionary<string, string> before = _bed.Snapshot();

        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Newer, store.State);
        Assert.IsFalse(store.CanWrite);
        StringAssert.Contains("newer", store.StateDetail);
        Assert.AreEqual(0, store.Entries().Count);
        Assert.IsNull(store.Read(first.Id));
        TryEverything(store, first.Id, deleted.Id);
        Assert.Throws<MemoryStateException>(() => store.StartNew(), "it is not locked: a newer Agen-Link opens it");
        store.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory from a newer Agen-Link");
    }

    [Test]
    public void NewerNote_IsListedAndReadableButNeverChanged()
    {
        MemoryStore store = _bed.Open();
        Note plain = store.Save(NewNote("An ordinary note"), "tester");

        // A note as a newer Agen-Link in another project would write it: a higher format, words and fields unknown here.
        JObject o = MemoryJson.ParseObject(NewNote("From the future").ToJson());
        o["schema"] = Note.CurrentSchema + 1;
        o["id"] = OtherId;
        o["type"] = "playbook";
        o["status"] = "blessed";
        o["mood"] = "calm";
        o["rev"] = 3;
        o["created"] = "2026-12-01T10:00:00Z";
        o["updated"] = "2026-12-02T10:00:00Z";
        Note newer = Note.FromJson(o.ToString(Formatting.None));
        Assert.IsTrue(newer.IsNewer);
        _bed.WriteNoteFileByHand(newer);
        byte[] bytes = File.ReadAllBytes(_bed.NoteFile(OtherId));
        DateTime time = File.GetLastWriteTimeUtc(_bed.NoteFile(OtherId));

        MemoryStore later = _bed.Open();
        CollectionAssert.AreEquivalent(new[] { plain.Id, OtherId }, Ids(later));
        IndexEntry entry = later.Entries().First(e => e.Id == OtherId);
        Assert.IsTrue(entry.Newer);
        Assert.AreEqual("playbook", entry.Type);
        Assert.AreEqual("From the future", entry.Title);

        Note read = later.Read(OtherId);
        Assert.IsTrue(read.IsNewer);
        Assert.AreEqual("calm", (string)read.Extra["mood"]);

        read.Title = "Changed by an old version";
        var refusals = new List<MemoryStateException>
        {
            Assert.Throws<MemoryStateException>(() => later.Save(read, "tester")),
            Assert.Throws<MemoryStateException>(() => later.Save(read, "tester", 3)),
            Assert.Throws<MemoryStateException>(() => later.SetStatus(OtherId, NoteStatus.Archived, "tester")),
            Assert.Throws<MemoryStateException>(() => later.Delete(OtherId, "tester")),
        };
        foreach (MemoryStateException refusal in refusals) StringAssert.Contains("newer", refusal.Message);

        Note known = NewNote("An old version pretends to know this note");
        known.Id = OtherId;
        Assert.Throws<MemoryStateException>(() => later.Save(known, "tester"), "also when the caller's copy looks like an old note");
        known.Updated = _bed.Now.AddYears(1);
        Assert.Throws<MemoryStateException>(() => later.Import(known, "restore"));

        CheckReport report = later.CheckAll();
        Assert.AreEqual(2, report.Notes, "a full check keeps it");
        Assert.AreEqual(0, report.Quarantined);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(_bed.NoteFile(OtherId)), "its bytes are as the newer version wrote them");
        Assert.AreEqual(time, File.GetLastWriteTimeUtc(_bed.NoteFile(OtherId)));
        Assert.AreEqual(0, later.History(OtherId).Count);

        Assert.AreEqual(2, later.Save(later.Read(plain.Id), "tester").Rev, "the ordinary note beside it is changed as usual");
    }

    [Test]
    public void Unavailable_WhereAKeyCannotBeProtected_NothingIsMade()
    {
        MemoryStore store = _bed.Open(new UnavailableKeyProtector());
        Assert.AreEqual(StoreState.Unavailable, store.State);
        Assert.IsFalse(store.CanWrite);
        StringAssert.Contains("Windows", store.StateDetail);
        Assert.AreEqual(0, store.Entries().Count);
        Assert.Throws<MemoryStateException>(() => store.Save(NewNote("Must not be saved"), "tester"));
        Assert.Throws<MemoryStateException>(() => store.StartNew());
        store.Dispose();
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_bed.Dir).Length, "nothing was made");

        Note first, second, deleted;
        Fill(out first, out second, out deleted);
        Dictionary<string, string> before = _bed.Snapshot();
        MemoryStore overAStore = _bed.Open(new UnavailableKeyProtector());
        Assert.AreEqual(StoreState.Unavailable, overAStore.State);
        TryEverything(overAStore, first.Id, deleted.Id);
        overAStore.Dispose();
        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory on a system that cannot open it");
    }

    // ---- a writer that died half-way ----------------------------------------------------------------------------------

    [Test]
    public void Crash_ALeftoverMarkerAndTempFilesAreCleanedByTheNextWrite()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("Saved before the crash"), "tester");
        note.Title = "Saved before the crash, edited";
        store.Save(note, "tester");
        store.Dispose();

        // What a writer leaves behind when it dies: its marker and the temp files it was writing.
        string pending = _bed.PathOf("pending");
        File.WriteAllBytes(pending, new byte[0]);
        string inNotes = _bed.PathOf("notes", OtherId + ".alm.4242.0a1b2c3d.tmp");
        string inHistory = _bed.PathOf("history", OtherId + ".1.alm.4242.0a1b2c3d.tmp");
        string ofTheIndex = _bed.PathOf("index.alm.4242.0a1b2c3d.tmp");
        foreach (string temp in new[] { inNotes, inHistory, ofTheIndex }) File.WriteAllBytes(temp, new byte[] { 1, 2, 3 });
        File.SetLastWriteTimeUtc(ofTheIndex, DateTime.UtcNow.AddMinutes(-5));
        // A young temp file in the main folder may belong to a settings file that is being written right now.
        string young = _bed.PathOf("off.flag.4242.0a1b2c3d.tmp");
        File.WriteAllBytes(young, new byte[] { 1 });

        MemoryStore later = _bed.Open();
        Assert.AreEqual(1, later.Entries().Count, "reading works as it is");
        Assert.AreEqual("Saved before the crash, edited", later.Read(note.Id).Title);

        later.Save(NewNote("Saved after the crash"), "tester");
        Assert.IsFalse(File.Exists(pending), "the next writer takes the marker away");
        Assert.IsFalse(File.Exists(inNotes), "and the dead writer's temp files");
        Assert.IsFalse(File.Exists(inHistory));
        Assert.IsFalse(File.Exists(ofTheIndex));
        Assert.IsTrue(File.Exists(young), "but not one that may be in use");
        Assert.AreEqual(2, later.Entries().Count);
        Assert.AreEqual(2, _bed.Open().Entries().Count);
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    [Test]
    public void Crash_ANoteWrittenWithoutItsIndexEntryIsFoundOnTheNextLoad()
    {
        MemoryStore store = _bed.Open();
        Note known = store.Save(NewNote("In the index"), "tester");
        store.Dispose();

        // The writer died after the note file and before the index: the file is there, the index knows nothing, the marker stayed.
        Note orphan = NewNote("Written just before the crash", "Only the file knows about pooling.");
        orphan.Id = OtherId;
        orphan.Rev = 1;
        orphan.Created = orphan.Updated = _bed.Now;
        _bed.WriteNoteFileByHand(orphan);
        File.WriteAllBytes(_bed.PathOf("pending"), new byte[0]);
        StringAssert.DoesNotContain(OtherId, IndexText());

        MemoryStore later = _bed.Open();
        CollectionAssert.AreEquivalent(new[] { known.Id, OtherId }, Ids(later));
        Assert.AreEqual("Written just before the crash", later.Read(OtherId).Title);
        CollectionAssert.AreEquivalent(Tokenizer.TermCounts(orphan.Body), later.Entries().First(e => e.Id == OtherId).BodyTerms, "its words are in the index too");
        StringAssert.Contains(OtherId, IndexText(), "the index on the disk was corrected at once, because nobody else was writing");
        Assert.IsFalse(File.Exists(_bed.PathOf("pending")));
        CollectionAssert.AreEqual(new[] { "saved" }, Actions(later), "a note that only missed its index entry is no event");
    }

    [Test]
    public void Crash_ANewerNoteFileThanTheIndexKnowsIsReadAgain()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("Before"), "tester");
        store.Dispose();

        Note changed = _bed.Open().Read(note.Id);
        changed.Title = "After";
        changed.Rev = 2;
        _bed.WriteNoteFileByHand(changed);

        MemoryStore later = _bed.Open();
        Assert.AreEqual("After", later.Entries().Single().Title);
        Assert.AreEqual(2, later.Entries().Single().Rev);
        Assert.AreEqual(3, later.Save(later.Read(note.Id), "tester", 2).Rev);
    }

    // ---- two Unity Editors, one folder --------------------------------------------------------------------------------

    [Test]
    public void TwoStores_WhatOneSavesTheOtherSeesOnItsNextCall()
    {
        MemoryStore a = _bed.Open();
        MemoryStore b = _bed.Open();
        Assert.AreEqual(StoreState.Empty, b.State);

        Note one = a.Save(NewNote("Saved in the first window"), "claude");
        Assert.AreEqual(StoreState.Ready, b.State, "the other window notices the new memory");
        Assert.AreEqual("Saved in the first window", b.Entries().Single().Title);
        Assert.AreEqual("Saved in the first window", b.Read(one.Id).Title);

        Note two = b.Save(NewNote("Saved in the second window"), "gemini");
        CollectionAssert.AreEquivalent(new[] { one.Id, two.Id }, Ids(a));

        IndexEntry untouched = a.Entries().First(e => e.Id == two.Id);
        Note edit = b.Read(one.Id);
        edit.Title = "Edited in the second window";
        b.Save(edit, "gemini", 1);
        Assert.AreEqual("Edited in the second window", a.Entries().First(e => e.Id == one.Id).Title);
        Assert.AreEqual("Edited in the second window", a.Read(one.Id).Title);
        Assert.AreEqual("Saved in the first window", a.ReadHistory(one.Id, 1).Title);
        Assert.AreSame(untouched, a.Entries().First(e => e.Id == two.Id), "an entry that did not change stays the same object, so the search keeps what it prepared");

        // Both windows have the note open; the second save must not wipe the first.
        Note inA = a.Read(one.Id);
        Note inB = b.Read(one.Id);
        inA.Summary = "from the first window";
        a.Save(inA, "claude", inA.Rev);
        inB.Summary = "from the second window";
        Assert.Throws<MemoryConflictException>(() => b.Save(inB, "gemini", inB.Rev));
        Assert.AreEqual("from the first window", b.Read(one.Id).Summary);

        Assert.IsTrue(a.Delete(two.Id, "tester"));
        CollectionAssert.AreEqual(new[] { one.Id }, Ids(b));
        Assert.IsNull(b.Read(two.Id));
        Assert.AreEqual(two.Id, b.Trash().Single().Id);
        Assert.IsTrue(b.RestoreFromTrash(two.Id, "tester"));
        Assert.AreEqual(2, a.Entries().Count);

        CollectionAssert.AreEqual(Actions(a), Actions(b), "one activity list for both");
        Assert.AreEqual(6, Actions(a).Count);
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    [Test]
    public void TwoStores_BothStartEmpty_OnlyOneKeyIsMade()
    {
        MemoryStore a = _bed.Open();
        MemoryStore b = _bed.Open();
        Assert.AreEqual(StoreState.Empty, a.State);
        Assert.AreEqual(StoreState.Empty, b.State);

        Note one = a.Save(NewNote("The first window was faster"), "tester");
        byte[] key = File.ReadAllBytes(_bed.PathOf("keyring.alk"));
        Note two = b.Save(NewNote("The second window uses the same key"), "tester");
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_bed.PathOf("keyring.alk")), "the key file is made once and never replaced");

        MemoryStore c = _bed.Open();
        CollectionAssert.AreEquivalent(new[] { one.Id, two.Id }, Ids(c));
        Assert.IsNotNull(c.Read(one.Id));
        Assert.IsNotNull(c.Read(two.Id));
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    [Test]
    public void TwoStores_EightThreadsSaveAtOnce_NothingIsLost()
    {
        const int Threads = 8, Each = 25;
        // Two stores on one folder, as two Unity Editors are; both start with no memory at all.
        MemoryStore a = _bed.Open();
        MemoryStore b = _bed.Open();
        a.LockTimeoutMs = b.LockTimeoutMs = 120000;   // waiting for the lock is not fair; nobody may give up in this test

        var ids = new List<string>();
        var errors = new List<Exception>();
        var start = new ManualResetEvent(false);
        var threads = new List<Thread>();
        for (int t = 0; t < Threads; t++)
        {
            MemoryStore store = t % 2 == 0 ? a : b;
            int number = t;
            var thread = new Thread(() =>
            {
                try
                {
                    start.WaitOne();
                    for (int i = 0; i < Each; i++)
                    {
                        Note saved = store.Save(NewNote("Thread " + number + ", note " + i, "Body " + number + " " + i + " about pooling."), "thread-" + number);
                        lock (ids) ids.Add(saved.Id);
                    }
                }
                catch (Exception e)
                {
                    lock (errors) errors.Add(e);
                }
            });
            thread.IsBackground = true;
            threads.Add(thread);
            thread.Start();
        }
        var watch = Stopwatch.StartNew();
        start.Set();
        foreach (Thread thread in threads) Assert.IsTrue(thread.Join(120000), "a writer hangs");
        Console.WriteLine("store: " + (Threads * Each) + " saves from " + Threads + " threads through two stores took " + watch.ElapsedMilliseconds + " ms");

        Assert.AreEqual(0, errors.Count, errors.Count > 0 ? errors[0].ToString() : "");
        Assert.AreEqual(Threads * Each, ids.Distinct().Count(), "every save got an id of its own");
        Assert.AreEqual(Threads * Each, a.Entries().Count);
        Assert.AreEqual(Threads * Each, b.Entries().Count);

        CheckReport report = a.CheckAll();
        Assert.AreEqual(Threads * Each, report.Notes);
        Assert.AreEqual(0, report.Quarantined);
        Assert.AreEqual(0, report.Missing);
        Assert.AreEqual(0, report.Repaired, "the index already said exactly what the note files say");

        MemoryStore c = _bed.Open();
        CollectionAssert.AreEquivalent(ids, Ids(c));
        foreach (string id in ids) Assert.AreEqual(1, c.Read(id).Rev);
        Assert.AreEqual(Threads * Each, Actions(c).Count(x => x == "saved"), "and no event was lost either");
        Assert.AreEqual(0, _bed.Temps().Length);
        Assert.IsFalse(File.Exists(_bed.PathOf("pending")));
        Assert.AreEqual(0, _bed.Quarantined().Length);
        Assert.AreEqual(1, Directory.GetFiles(_bed.Folder, "keyring.alk*").Length, "one key for all of them");
    }

    [Test]
    public void TwoStores_AReaderNeverSeesAHalfWrittenNote()
    {
        MemoryStore writer = _bed.Open();
        MemoryStore reader = _bed.Open();
        Note note = writer.Save(NewNote("Version 1", "Body of version 1."), "tester");

        var problems = new List<string>();
        bool done = false;
        int reads = 0;
        var thread = new Thread(() =>
        {
            try
            {
                while (!Volatile.Read(ref done))
                {
                    Note read = reader.Read(note.Id);
                    if (read == null) lock (problems) problems.Add("a read found no note");
                    else if (read.Body != "Body of version " + read.Rev + ".") lock (problems) problems.Add("revision " + read.Rev + " came with another version's text");
                    IndexEntry entry = reader.Entries().FirstOrDefault(e => e.Id == note.Id);
                    if (entry == null) lock (problems) problems.Add("the list lost the note");
                    reads++;
                }
            }
            catch (Exception e)
            {
                lock (problems) problems.Add(e.ToString());
            }
        });
        thread.IsBackground = true;
        thread.Start();

        for (int rev = 2; rev <= 40; rev++)
        {
            note.Title = "Version " + rev;
            note.Body = "Body of version " + rev + ".";
            note = writer.Save(note, "tester", rev - 1, false);
        }
        Volatile.Write(ref done, true);
        Assert.IsTrue(thread.Join(30000));

        Assert.AreEqual(0, problems.Count, problems.Count > 0 ? problems[0] : "");
        Assert.Greater(reads, 0);
        Assert.AreEqual(0, _bed.Quarantined().Length, "a reader never mistakes a note that is being replaced for a damaged one");
        Assert.AreEqual(40, reader.Read(note.Id).Rev);
        Assert.AreEqual(40, reader.Entries().Single().Rev);
    }

    [Test]
    public void TwoStores_UseCountsAddUp()
    {
        MemoryStore a = _bed.Open();
        MemoryStore b = _bed.Open();
        Note note = a.Save(NewNote("Read in both windows"), "tester");

        for (int i = 0; i < 3; i++) a.CountUse(new[] { note.Id }, 100);
        _bed.Now = _bed.Now.AddMinutes(1).AddSeconds(-30);
        for (int i = 0; i < 2; i++) b.CountUse(new[] { note.Id }, 50);
        b.CountRecurrence(note.Id);
        a.CountRecurrence(note.Id);
        a.Flush();
        b.Flush();

        MemoryStore c = _bed.Open();
        Assert.AreEqual(5, c.Usage(note.Id).Uses, "3 and 2, not the last writer's count");
        Assert.AreEqual(2, c.Usage(note.Id).Recurrences);
        Assert.AreEqual(_bed.Now, c.Usage(note.Id).LastUsed, "the later of the two");
        Assert.AreEqual(400, c.CharsServedSince(_bed.Now.AddDays(-1)));

        Assert.AreEqual(400, a.CharsServedSince(_bed.Now.AddDays(-1)), "the first window sees the second one's counts when it asks");
        Assert.AreEqual(5, a.Usage(note.Id).Uses);
        Assert.AreEqual(5, b.Usage(note.Id).Uses);
    }

    [Test]
    public void TwoStores_AFileNeverGetsAnEarlierTimeThanTheOneItReplaces()
    {
        // Size and time are how another Editor notices a change. Two writes can fall into one tick of the system
        // clock and the clock can be set back, so the time of a file of the memory only ever goes forward.
        MemoryStore a = _bed.Open();
        MemoryStore b = _bed.Open();
        Note note = a.Save(NewNote("Alpha"), "tester");
        string[] files = { _bed.NoteFile(note.Id), _bed.PathOf("index.alm"), _bed.PathOf("activity.alm") };
        DateTime ahead = DateTime.UtcNow.AddHours(1);
        foreach (string file in files) File.SetLastWriteTimeUtc(file, ahead);
        Assert.AreEqual("Alpha", b.Entries().Single().Title);

        note.Title = "Alphb";   // as long as before, so only the time can tell the two files apart
        a.Save(note, "tester");
        foreach (string file in files)
            Assert.Greater(File.GetLastWriteTimeUtc(file), ahead, Path.GetFileName(file) + " got a time that is not later than the one it replaced");
        Assert.AreEqual("Alphb", b.Entries().Single().Title, "the other window notices the change");
        Assert.AreEqual("Alphb", b.Read(note.Id).Title);
        Assert.AreEqual("updated", b.Activity().First().Action);
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    // ---- the writer lock ----------------------------------------------------------------------------------------------

    [Test]
    public void Lock_HeldBySomebodyElse_SaveGivesUpWithAPlainSentence()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("Saved before"), "tester");
        store.LockTimeoutMs = 150;
        Dictionary<string, string> before = _bed.Snapshot();

        using (MemoryFiles.Lock(_bed.PathOf("store.lock")))
        {
            var watch = Stopwatch.StartNew();
            var busy = Assert.Throws<MemoryBusyException>(() => store.Save(NewNote("Has to wait"), "tester"));
            Assert.GreaterOrEqual(watch.ElapsedMilliseconds, 100, "it waited for the lock first");
            Assert.Less(watch.ElapsedMilliseconds, 2500, "but not for long");
            StringAssert.Contains("busy", busy.Message);
            StringAssert.DoesNotContain("agenlink-memory-", busy.Message);

            Assert.Throws<MemoryBusyException>(() => store.Delete(note.Id, "tester"));
            Assert.Throws<MemoryBusyException>(() => store.SetStatus(note.Id, NoteStatus.Archived, "tester"));
            Assert.Throws<MemoryBusyException>(() => store.CheckAll());

            Assert.AreEqual(1, store.Entries().Count, "reading takes no lock");
            Assert.AreEqual("Saved before", store.Read(note.Id).Title);
            Assert.AreEqual(1, store.Activity().Count);
            store.CountUse(new[] { note.Id }, 10);
            store.Flush();   // cannot write now; the count waits and nothing is thrown
        }

        MemoryStoreTests.Bed.AssertSame(before, _bed.Snapshot(), "a memory whose writer had to give up");
        Assert.AreEqual(1, store.Usage(note.Id).Uses);
        store.Flush();
        Assert.AreEqual(1, _bed.Open().Usage(note.Id).Uses, "the count went out with the next flush");
        Assert.AreEqual(1, store.Save(NewNote("The lock is free again"), "tester").Rev);
    }

    // ---- the full check -----------------------------------------------------------------------------------------------

    [Test]
    public void CheckAll_FindsWhatIsWrongAndRepairsTheIndex()
    {
        MemoryStore store = _bed.Open();
        Note damaged = store.Save(NewNote("Damaged, same size and time"), "tester");
        Note gone = store.Save(NewNote("Deleted behind our back"), "tester");
        Note fine = store.Save(NewNote("Fine"), "tester");
        Note old = store.Save(NewNote("In the trash for too long"), "tester");
        store.Delete(old.Id, "tester");

        MemoryStoreTests.Bed.FlipOneByte(_bed.NoteFile(damaged.Id), true);
        File.Delete(_bed.NoteFile(gone.Id));
        Note unknown = NewNote("Never reached the index");
        unknown.Id = OtherId;
        unknown.Rev = 1;
        unknown.Created = unknown.Updated = _bed.Now;
        _bed.WriteNoteFileByHand(unknown);
        string oldTemp = _bed.PathOf("notes", "left.alm.1.0a0a0a0a.tmp");
        string youngTemp = _bed.PathOf("notes", "busy.alm.1.0b0b0b0b.tmp");
        File.WriteAllBytes(oldTemp, new byte[] { 1 });
        File.WriteAllBytes(youngTemp, new byte[] { 1 });
        File.SetLastWriteTimeUtc(oldTemp, DateTime.UtcNow.AddHours(-2));
        File.Delete(_bed.PathOf("READ ME.txt"));
        _bed.Now = _bed.Now.AddDays(31);

        CheckReport report = store.CheckAll();
        Assert.AreEqual(2, report.Notes, "the fine one and the one the index did not know");
        Assert.AreEqual(1, report.Quarantined);
        Assert.AreEqual(1, report.Missing);
        Assert.AreEqual(1, report.Repaired);
        CollectionAssert.AreEquivalent(new[] { fine.Id, OtherId }, Ids(store));
        CollectionAssert.AreEqual(new[] { damaged.Id + ".alm" }, _bed.Quarantined());
        CollectionAssert.IsSubsetOf(new[] { "quarantined", "missing" }, Actions(store));
        Assert.IsFalse(File.Exists(oldTemp), "a temp file older than an hour is deleted");
        Assert.IsTrue(File.Exists(youngTemp), "a young one may be in use");
        Assert.AreEqual(0, store.Trash().Count, "old trash is purged");
        Assert.IsTrue(File.Exists(_bed.PathOf("READ ME.txt")), "the explanation is put back");
        CollectionAssert.AreEquivalent(new[] { fine.Id, OtherId }, Ids(_bed.Open()));

        CheckReport again = store.CheckAll();
        Assert.AreEqual(2, again.Notes);
        Assert.AreEqual(0, again.Quarantined + again.Missing + again.Repaired, "a second check finds nothing more");
    }

    // ---- deleting for good --------------------------------------------------------------------------------------------

    private const string ThirdId = "bcdefghjkm";

    /// <summary>A note that was changed <paramref name="edits"/> times, so that it has as many earlier versions.</summary>
    private static Note WithHistory(MemoryStore store, string title, int edits = 1)
    {
        Note note = store.Save(NewNote(title), "tester");
        for (int i = 0; i < edits; i++)
        {
            note.Title = title + ", edit " + (i + 1);
            note = store.Save(note, "tester");
        }
        return note;
    }

    /// <summary>Every file in history/ whose name starts with the note's id: its earlier versions and anything left beside them.</summary>
    private string[] HistoryFiles(string id)
    {
        string folder = _bed.PathOf("history");
        if (!Directory.Exists(folder)) return new string[0];
        return Directory.GetFiles(folder).Select(Path.GetFileName).Where(n => n.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Opens a file the way a program does that does not let anybody delete it meanwhile.</summary>
    private static FileStream Hold(string path)
    {
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    [Test]
    public void DeleteForever_AnEarlierVersionThatCannotBeDeleted_FailsAndTheNoteStaysInTheTrash()
    {
        MemoryStore store = _bed.Open();
        Note note = WithHistory(store, "Has to go completely", 2);
        Assert.IsTrue(store.Delete(note.Id, "tester"));
        string trash = _bed.PathOf("trash", note.Id + ".alm");
        string held = _bed.PathOf("history", note.Id + ".1.alm");

        using (Hold(held))
        {
            var failure = Assert.Throws<IOException>(() => store.DeleteForever(note.Id), "an earlier version that is left behind is a failure, and it is said");
            StringAssert.Contains("in use", failure.Message);
            StringAssert.DoesNotContain("agenlink-memory-", failure.Message, "no folder in a message");
            StringAssert.DoesNotContain(note.Id, failure.Message);
            Assert.IsTrue(File.Exists(trash), "the note stays in the trash, where deleting it can be asked for again");
            Assert.IsTrue(File.Exists(held));
            Assert.AreEqual(note.Id, store.Trash().Single().Id, "and the user still sees it there");
            Assert.IsFalse(File.Exists(_bed.PathOf("pending")), "nothing is half-done that a repair would have to mend");
        }

        Assert.IsTrue(store.DeleteForever(note.Id), "once the other program let go, asking again removes everything");
        Assert.IsFalse(File.Exists(trash));
        Assert.AreEqual(0, HistoryFiles(note.Id).Length, "no earlier version of a note that was deleted for good is left");
        Assert.AreEqual(0, store.Trash().Count);
        Assert.IsFalse(store.DeleteForever(note.Id), "it is not there a second time");
        Assert.AreEqual(1, store.Save(NewNote("The memory still works"), "tester").Rev);
    }

    [Test]
    public void DeleteForever_ATrashFileThatCannotBeDeleted_FailsAndCanBeRepeated()
    {
        MemoryStore store = _bed.Open();
        Note note = WithHistory(store, "Has to go completely");
        Assert.IsTrue(store.Delete(note.Id, "tester"));
        string trash = _bed.PathOf("trash", note.Id + ".alm");

        using (Hold(trash))
        {
            Assert.Throws<IOException>(() => store.DeleteForever(note.Id));
            Assert.IsTrue(File.Exists(trash));
            Assert.AreEqual(0, HistoryFiles(note.Id).Length, "the earlier versions go first");
        }
        Assert.IsTrue(store.DeleteForever(note.Id));
        Assert.IsFalse(File.Exists(trash));
    }

    [Test]
    public void DeleteForever_RemovesEveryFileOfTheNoteInHistory_AndNoOtherNotes()
    {
        MemoryStore store = _bed.Open();
        Note other = WithHistory(store, "Stays");
        Note note = WithHistory(store, "Has to go completely", 2);
        Assert.IsTrue(store.Delete(note.Id, "tester"));

        // What a writer that died, or a copy made by hand, can leave beside the earlier versions.
        string history = _bed.PathOf("history");
        File.Copy(Path.Combine(history, note.Id + ".1.alm"), Path.Combine(history, note.Id + ".1 - Copy.alm"));
        File.Copy(Path.Combine(history, note.Id + ".1.alm"), Path.Combine(history, note.Id + ".01.alm"));
        File.Copy(Path.Combine(history, note.Id + ".2.alm"), Path.Combine(history, note.Id + ".2.alm.4242.0a1b2c3d.tmp"));
        Assert.AreEqual(5, HistoryFiles(note.Id).Length);

        Assert.IsTrue(store.DeleteForever(note.Id));
        Assert.AreEqual(0, HistoryFiles(note.Id).Length, "not one copy of an earlier version is left");
        CollectionAssert.AreEqual(new[] { other.Id + ".1.alm" }, Directory.GetFiles(history).Select(Path.GetFileName).ToArray(), "another note's versions are not touched");
        Assert.AreEqual("Stays", store.ReadHistory(other.Id, 1).Title);
    }

    [Test]
    public void PurgeTrash_AnEarlierVersionThatCannotBeDeleted_KeepsThatNoteForTheNextPurge()
    {
        MemoryStore store = _bed.Open();
        Note stuck = WithHistory(store, "Stuck", 2);
        Note free = WithHistory(store, "Free", 2);
        store.Delete(stuck.Id, "tester");
        store.Delete(free.Id, "tester");
        _bed.Now = _bed.Now.AddDays(31);
        string stuckTrash = _bed.PathOf("trash", stuck.Id + ".alm");

        using (Hold(_bed.PathOf("history", stuck.Id + ".2.alm")))
        {
            Assert.AreEqual(1, store.PurgeTrash(), "only a note that is gone completely counts as purged");
            Assert.IsTrue(File.Exists(stuckTrash), "a note of which an earlier version is left stays in the trash");
            Assert.IsFalse(File.Exists(_bed.PathOf("trash", free.Id + ".alm")));
            Assert.AreEqual(0, HistoryFiles(free.Id).Length);

            store.CheckAll();   // the full check purges too; one file in use does not make it fail
            Assert.IsTrue(File.Exists(stuckTrash));
            Assert.AreEqual(stuck.Id, store.Trash().Single().Id);
        }

        Assert.AreEqual(1, store.PurgeTrash(), "the next purge finishes it");
        Assert.IsFalse(File.Exists(stuckTrash));
        Assert.AreEqual(0, Directory.GetFiles(_bed.PathOf("history")).Length);
        Assert.AreEqual(0, store.PurgeTrash());
    }

    /// <summary>The use counters as they are on the disk, opened by hand.</summary>
    private string UsageText()
    {
        SealedHeader header;
        return Encoding.UTF8.GetString(MemoryCrypto.Open(_bed.Keys(), File.ReadAllBytes(_bed.PathOf("usage.alm")), RecordType.Usage, "usage", out header));
    }

    private string ActivityText()
    {
        SealedHeader header;
        return Encoding.UTF8.GetString(MemoryCrypto.Open(_bed.Keys(), File.ReadAllBytes(_bed.PathOf("activity.alm")), RecordType.Activity, "activity", out header));
    }

    /// <summary>
    /// Two notes with everything a note can leave behind: earlier versions, events, counters and copies in
    /// quarantine/. The first one is in the trash.
    /// </summary>
    private void FillWithTraces(MemoryStore store, out Note gone, out Note stays)
    {
        gone = WithHistory(store, "Private words", 2);
        stays = WithHistory(store, "Stays");
        store.CountUse(new[] { gone.Id, stays.Id }, 100);
        store.CountRecurrence(gone.Id);
        store.Flush();
        store.CountUse(new[] { gone.Id, stays.Id }, 100);   // counted, not written yet
        Directory.CreateDirectory(_bed.PathOf("quarantine"));
        foreach (string name in new[] { gone.Id + ".alm", gone.Id + ".alm.1", gone.Id + " - Copy.alm", stays.Id + ".alm" })
            File.Copy(_bed.NoteFile(name.Substring(0, Note.IdLength)), _bed.PathOf("quarantine", name));
        store.Delete(gone.Id, "tester");
    }

    private void AssertNoTrace(MemoryStore store, Note gone, Note stays)
    {
        Assert.AreEqual(0, HistoryFiles(gone.Id).Length);
        Assert.IsFalse(File.Exists(_bed.PathOf("trash", gone.Id + ".alm")));
        CollectionAssert.AreEqual(new[] { stays.Id + ".alm" }, _bed.Quarantined(), "copies set aside earlier are gone too, another note's are not");

        List<ActivityEvent> events = store.Activity(1000).Where(e => e.NoteId == gone.Id).ToList();
        CollectionAssert.AreEqual(new[] { "deleted", "updated", "updated", "saved" }, events.Select(e => e.Action).ToArray(), "the events stay");
        Assert.IsTrue(events.All(e => e.Title == ""), "without the title");
        Assert.IsTrue(events.All(e => e.Actor == "tester" && e.Project == "MyGame"), "and otherwise as they were");
        StringAssert.DoesNotContain("Private words", ActivityText(), "on the disk as well");
        Assert.AreEqual("Stays", store.Activity(1000).Last(e => e.NoteId == stays.Id).Title);

        Assert.AreEqual(0, store.Usage(gone.Id).Uses);
        Assert.AreEqual(0, store.Usage(gone.Id).Recurrences);
        StringAssert.DoesNotContain(gone.Id, UsageText());
        Assert.AreEqual(2, store.Usage(stays.Id).Uses, "another note's counters stay, also those not written before");
        Assert.AreEqual(200, store.CharsServedSince(DateTime.MinValue), "and so do the characters per day");
    }

    [Test]
    public void DeleteForever_LeavesNoTitleNoCountersAndNoCopies()
    {
        MemoryStore store = _bed.Open();
        Note gone, stays;
        FillWithTraces(store, out gone, out stays);
        Assert.IsTrue(store.DeleteForever(gone.Id));
        AssertNoTrace(store, gone, stays);
        store.Dispose();
        AssertNoTrace(_bed.Open(), gone, stays);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PurgeTrash_LeavesNoTitleNoCountersAndNoCopies(bool byTheFullCheck)
    {
        MemoryStore store = _bed.Open();
        Note gone, stays;
        FillWithTraces(store, out gone, out stays);
        _bed.Now = _bed.Now.AddDays(TrashDaysPlusOne);
        if (byTheFullCheck) store.CheckAll();
        else Assert.AreEqual(1, store.PurgeTrash());
        AssertNoTrace(store, gone, stays);
    }

    private const int TrashDaysPlusOne = MemoryStore.TrashDays + 1;

    [TestCase("quarantine")]
    [TestCase("activity.alm")]
    [TestCase("usage.alm")]
    public void DeleteForever_ATraceThatCannotBeRemoved_FailsAndCanBeRepeated(string held)
    {
        MemoryStore store = _bed.Open();
        Note gone, stays;
        FillWithTraces(store, out gone, out stays);
        Action<int> realSleep = MemoryFiles.Sleep;
        MemoryFiles.Sleep = ms => { };   // this test is not about waiting
        try
        {
            using (Hold(held == "quarantine" ? _bed.PathOf("quarantine", gone.Id + ".alm.1") : _bed.PathOf(held)))
            {
                var failure = Assert.Throws<IOException>(() => store.DeleteForever(gone.Id));
                StringAssert.Contains("in use", failure.Message);
                Assert.IsTrue(File.Exists(_bed.PathOf("trash", gone.Id + ".alm")), "the note stays in the trash");
            }
        }
        finally
        {
            MemoryFiles.Sleep = realSleep;
        }
        Assert.IsTrue(store.DeleteForever(gone.Id));
        AssertNoTrace(store, gone, stays);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DeleteForever_AnIndexThatCannotBeWritten_FailsAndTheTitleNeverComesBack(bool byThePurge)
    {
        MemoryStore store = _bed.Open();
        Note stays = store.Save(NewNote("Stays"), "tester");
        Note gone = store.Save(NewNote("Private words"), "tester");
        string trash = _bed.PathOf("trash", gone.Id + ".alm");
        using (HoldInPlace(_bed.PathOf("index.alm")))
        {
            Waited(() =>
            {
                Assert.IsTrue(store.Delete(gone.Id, "tester"));
                if (byThePurge)
                {
                    _bed.Now = _bed.Now.AddDays(TrashDaysPlusOne);
                    Assert.AreEqual(0, store.PurgeTrash());
                }
                else
                {
                    var failure = Assert.Throws<IOException>(() => store.DeleteForever(gone.Id));
                    StringAssert.Contains("in use", failure.Message);
                }
            });
            StringAssert.Contains("Private words", IndexText(), "the index still says it");
            Assert.IsTrue(File.Exists(trash), "so the note stays in the trash, where deleting it can be asked for again");
        }
        if (byThePurge) Assert.AreEqual(1, store.PurgeTrash());
        else Assert.IsTrue(store.DeleteForever(gone.Id));
        Assert.IsFalse(File.Exists(trash));
        StringAssert.DoesNotContain("Private words", IndexText());

        store.Save(NewNote("One more"), "tester");
        StringAssert.DoesNotContain("Private words", IndexText());
        StringAssert.DoesNotContain("Private words", ActivityText());
        Assert.IsFalse(Actions(store).Contains("missing"));
        Assert.AreEqual("Stays", store.Read(stays.Id).Title);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DeleteForever_AnOldTrashFileOfANoteThatIsThere_TakesNothingFromTheNote(bool byThePurge)
    {
        MemoryStore store = _bed.Open();
        Note note = WithHistory(store, "Put back from a file backup");
        store.CountUse(new[] { note.Id }, 100);
        store.Flush();
        byte[] file = File.ReadAllBytes(_bed.NoteFile(note.Id));
        Directory.CreateDirectory(_bed.PathOf("quarantine"));
        File.WriteAllBytes(_bed.PathOf("quarantine", note.Id + ".alm"), file);
        store.Delete(note.Id, "tester");
        File.WriteAllBytes(_bed.NoteFile(note.Id), file);
        store.Refresh();
        Assert.AreEqual(1, store.Trash().Count);

        if (byThePurge)
        {
            _bed.Now = _bed.Now.AddDays(TrashDaysPlusOne);
            Assert.AreEqual(1, store.PurgeTrash());
        }
        else
        {
            Assert.IsTrue(store.DeleteForever(note.Id));
        }
        Assert.AreEqual(0, store.Trash().Count, "the old file is gone from the trash");
        Assert.AreEqual(note.Title, store.Read(note.Id).Title);
        Assert.AreEqual(1, store.History(note.Id).Count, "the note keeps its earlier version");
        Assert.AreEqual(1, store.Usage(note.Id).Uses, "its counters");
        Assert.AreEqual(1, _bed.Quarantined().Length, "its copy that was set aside");
        Assert.IsTrue(store.Activity(1000).Where(e => e.NoteId == note.Id).All(e => e.Title.Length > 0), "and its titles");
    }

    [Test]
    public void DeleteForever_CountsWaitingInAnotherWindowDoNotBringTheNoteBack()
    {
        MemoryStore a = _bed.Open();
        MemoryStore b = _bed.Open();
        Note gone, stays;
        FillWithTraces(a, out gone, out stays);
        b.CountUse(new[] { gone.Id, stays.Id }, 0);
        Assert.IsTrue(a.DeleteForever(gone.Id));
        b.Flush();
        StringAssert.DoesNotContain(gone.Id, UsageText());
        Assert.AreEqual(3, _bed.Open().Usage(stays.Id).Uses);
        Assert.IsTrue(b.Activity(1000).Where(e => e.NoteId == gone.Id).All(e => e.Title == ""), "the other window forgets the title too");
    }

    [Test]
    public void CheckAll_RemovesEarlierVersionsOfNotesThatAreGone_AndKeepsAllOthers()
    {
        MemoryStore store = _bed.Open();
        Note live = WithHistory(store, "Live");
        Note trashed = WithHistory(store, "In the trash", 2);
        Note damaged = WithHistory(store, "Damaged");
        Note renamed = WithHistory(store, "Renamed");
        Note vanished = WithHistory(store, "Vanished", 2);
        store.Delete(trashed.Id, "tester");
        MemoryStoreTests.Bed.FlipOneByte(_bed.NoteFile(damaged.Id));
        File.Move(_bed.NoteFile(renamed.Id), _bed.NoteFile(ThirdId));
        File.Delete(_bed.NoteFile(vanished.Id));
        // What deleting a note for good left behind when it removed the trash file first and then failed.
        string leftover = _bed.PathOf("history", OtherId + ".4.alm");
        File.Copy(_bed.PathOf("history", live.Id + ".1.alm"), leftover);

        CheckReport report;
        using (Hold(leftover))
        {
            report = store.CheckAll();
            Assert.IsTrue(File.Exists(leftover), "a leftover that is in use waits for the next check, and the check does not fail for it");
        }
        Assert.AreEqual(1, report.Notes);
        Assert.AreEqual(2, report.Quarantined, "the damaged file and the renamed one");
        Assert.AreEqual(0, HistoryFiles(vanished.Id).Length, "a note that is nowhere any more keeps no earlier versions");

        store.CheckAll();
        Assert.IsFalse(File.Exists(leftover), "the next check removes it");
        Assert.AreEqual(1, HistoryFiles(live.Id).Length, "a note that is there keeps its earlier versions");
        Assert.AreEqual(2, HistoryFiles(trashed.Id).Length, "a note in the trash can come back, with its earlier versions");
        Assert.AreEqual(1, HistoryFiles(damaged.Id).Length, "a note that was set aside keeps them for whoever looks into it");
        Assert.AreEqual(1, HistoryFiles(renamed.Id).Length, "also when it was set aside under another note's name");
        Assert.AreEqual("Live", store.ReadHistory(live.Id, 1).Title);
        Assert.IsTrue(store.RestoreFromTrash(trashed.Id, "tester"));
        Assert.AreEqual(2, store.History(trashed.Id).Count);
    }

    // ---- what messages may say ----------------------------------------------------------------------------------------

    [Test]
    public void Messages_HoldNoNoteTextAndNoFolder()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(NewNote("PRIVATE-TITLE", "PRIVATE-BODY"), "tester");
        var messages = new List<string>();

        messages.Add(Assert.Throws<MemoryConflictException>(() => store.Save(note, "tester", 99)).Message);
        store.LockTimeoutMs = 50;
        using (MemoryFiles.Lock(_bed.PathOf("store.lock")))
            messages.Add(Assert.Throws<MemoryBusyException>(() => store.Save(note, "tester")).Message);
        Note bad = NewNote("PRIVATE-TITLE");
        bad.Type = "PRIVATE-TYPE";
        messages.Add(Assert.Throws<ArgumentException>(() => store.Save(bad, "tester")).Message);
        _bed.DeleteBothKeyFiles();
        messages.Add(Assert.Throws<MemoryStateException>(() => store.Save(note, "tester")).Message);
        messages.Add(store.StateDetail);

        foreach (string message in messages)
        {
            Assert.IsFalse(string.IsNullOrEmpty(message));
            StringAssert.DoesNotContain("PRIVATE", message);
            StringAssert.DoesNotContain("agenlink-memory-", message, "the folder holds the user's name");
            StringAssert.DoesNotContain(note.Id, message);
            Assert.IsFalse(message.Any(char.IsControl), "Unity's Console cuts a message at the first control character");
        }
    }
}
