using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>
/// The store's everyday life: the first save, reading, changing, earlier versions, the trash, the activity list, the use
/// counters and the limits. Every test works in its own folder inside the system's temp folder, with a stand-in for
/// Windows data protection and a clock that only the test moves. Nothing here touches the real memory.
/// </summary>
public class MemoryStoreTests
{
    /// <summary>A reversible stand-in for Windows data protection. Two of them with different numbers are two Windows accounts.</summary>
    internal sealed class StandIn : IKeyProtector
    {
        private readonly byte _account;

        public StandIn(byte account)
        {
            _account = account;
        }

        public string Name { get { return "stand-in"; } }

        public bool Available { get { return true; } }

        public byte[] Protect(byte[] key)
        {
            var wrapped = new byte[key.Length + 2];
            wrapped[0] = (byte)'S';
            wrapped[1] = _account;
            for (int i = 0; i < key.Length; i++) wrapped[2 + i] = (byte)(key[i] ^ 0x5A);
            return wrapped;
        }

        public byte[] Unprotect(byte[] wrapped)
        {
            if (wrapped == null || wrapped.Length < 3 || wrapped[0] != 'S' || wrapped[1] != _account)
                throw new KeyProtectorException("The stand-in for another account made this block.");
            var key = new byte[wrapped.Length - 2];
            for (int i = 0; i < key.Length; i++) key[i] = (byte)(wrapped[2 + i] ^ 0x5A);
            return key;
        }
    }

    /// <summary>What every store test needs: a folder of its own, a clock to move by hand, a key protector and a look at the files.</summary>
    internal sealed class Bed : IDisposable
    {
        /// <summary>The test's own folder. Everything the test makes is in here.</summary>
        public readonly string Dir;
        /// <summary>The memory's folder. It does not exist until a store makes it.</summary>
        public readonly string Folder;
        public readonly StandIn Protector = new StandIn(1);
        public DateTime Now = new DateTime(2026, 12, 24, 18, 30, 5, DateTimeKind.Utc);

        private readonly List<MemoryStore> _stores = new List<MemoryStore>();
        private readonly List<Keyring> _keyrings = new List<Keyring>();

        public Bed()
        {
            Dir = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Folder = Path.Combine(Dir, "memory");
        }

        public MemoryStore Open(IKeyProtector protector = null, string folder = null)
        {
            var store = new MemoryStore(folder ?? Folder, protector ?? Protector, () => Now);
            _stores.Add(store);
            return store;
        }

        public string PathOf(params string[] parts)
        {
            string path = Folder;
            foreach (string part in parts) path = Path.Combine(path, part);
            return path;
        }

        public string KeyFile { get { return PathOf("keyring.alk"); } }

        /// <summary>The spare copy of the key file.</summary>
        public string SpareFile { get { return PathOf("keyring.bak"); } }

        /// <summary>Takes the key away for good: the key file and its spare copy.</summary>
        public void DeleteBothKeyFiles()
        {
            File.Delete(KeyFile);
            File.Delete(SpareFile);
        }

        public string NoteFile(string id)
        {
            return PathOf("notes", id + ".alm");
        }

        public static Note NewNote(string title, string body = null, string type = null)
        {
            return new Note
            {
                Type = type ?? NoteTypes.Mistake,
                Title = title,
                Summary = "CS0104 after adding a using System.* line",
                Body = body ?? "Two namespaces define Debug. Write UnityEngine.Debug or add an alias.",
                Tags = new List<string> { "scripting", "errors/compile" },
                Triggers = new List<string> { "CS0104" },
                Scope = new List<string> { "unity6" },
                Status = NoteStatus.Active,
                Source = NoteSource.User,
                OriginProject = "0123456789abcdef",
                OriginLabel = "MyGame",
                OriginAi = "claude",
                OriginUnity = "6000.3.25f1",
            };
        }

        /// <summary>The keys of the store in <see cref="Folder"/>, to make or open a file by hand the way a crash or a newer version would leave it.</summary>
        public MemoryKeys Keys(string folder = null)
        {
            Keyring keyring;
            string problem;
            KeyringState state = Keyring.TryLoad(Path.Combine(folder ?? Folder, "keyring.alk"), Protector, out keyring, out problem);
            Assert.AreEqual(KeyringState.Ready, state, problem);
            _keyrings.Add(keyring);
            return keyring.Keys;
        }

        /// <summary>Writes a note file the way the store would, without telling the index.</summary>
        public void WriteNoteFileByHand(Note note, string path = null)
        {
            byte[] file = MemoryCrypto.Seal(Keys(), RecordType.Note, note.Id, (ulong)note.Rev, new UTF8Encoding(false).GetBytes(note.ToJson()));
            string target = path ?? NoteFile(note.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.WriteAllBytes(target, file);
        }

        /// <summary>Every folder and file below <paramref name="root"/> with its content and its time, to see that nothing was touched.</summary>
        public Dictionary<string, string> Snapshot(string root = null)
        {
            root = root ?? Folder;
            var all = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!Directory.Exists(root)) return all;
            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories))
                all[dir.Substring(root.Length)] = "(folder)";
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                all[file.Substring(root.Length)] = File.GetLastWriteTimeUtc(file).Ticks.ToString(CultureInfo.InvariantCulture) + " " + Convert.ToBase64String(File.ReadAllBytes(file));
            return all;
        }

        /// <summary>The same, without the times: for a folder that was moved as a whole.</summary>
        public Dictionary<string, string> Contents(string root)
        {
            var all = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                all[file.Substring(root.Length)] = Convert.ToBase64String(File.ReadAllBytes(file));
            return all;
        }

        public static void AssertSame(Dictionary<string, string> before, Dictionary<string, string> after, string what)
        {
            foreach (string name in before.Keys)
            {
                Assert.IsTrue(after.ContainsKey(name), what + ": " + name + " is gone");
                Assert.AreEqual(before[name], after[name], what + ": " + name + " was changed");
            }
            foreach (string name in after.Keys)
                Assert.IsTrue(before.ContainsKey(name), what + ": " + name + " was added");
        }

        /// <summary>Temp files anywhere in the memory's folder. After a finished write there are none.</summary>
        public string[] Temps()
        {
            return Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.tmp", SearchOption.AllDirectories) : new string[0];
        }

        public string[] Quarantined()
        {
            string folder = PathOf("quarantine");
            return Directory.Exists(folder) ? Directory.GetFiles(folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray() : new string[0];
        }

        public static void FlipOneByte(string path, bool keepTime = false)
        {
            DateTime time = File.GetLastWriteTimeUtc(path);
            byte[] bytes = File.ReadAllBytes(path);
            bytes[bytes.Length / 2] ^= 0x01;
            File.WriteAllBytes(path, bytes);
            if (keepTime) File.SetLastWriteTimeUtc(path, time);
        }

        public void Dispose()
        {
            foreach (MemoryStore store in _stores) store.Dispose();
            _stores.Clear();
            foreach (Keyring keyring in _keyrings) keyring.Dispose();
            _keyrings.Clear();
            for (int attempt = 0; Directory.Exists(Dir); attempt++)
            {
                try
                {
                    Directory.Delete(Dir, true);
                }
                catch (Exception e) when (attempt < 8 && (e is IOException || e is UnauthorizedAccessException))
                {
                    Thread.Sleep(50);   // a virus scanner may still be looking at a file
                }
            }
        }
    }

    private const string Missing = "k7m2q9x4bt";

    private Bed _bed;

    [SetUp]
    public void MakeFolder()
    {
        _bed = new Bed();
    }

    [TearDown]
    public void RemoveFolder()
    {
        _bed.Dispose();
        Assert.IsFalse(Directory.Exists(_bed.Dir), "the test's folder is removed, with everything a store made in it");
    }

    private static List<string> Actions(MemoryStore store)
    {
        return store.Activity(1000).Select(e => e.Action).ToList();
    }

    // ---- an empty memory ----------------------------------------------------------------------------------------------

    [Test]
    public void New_EmptyStoreTouchesNoDisk()
    {
        MemoryStore store = _bed.Open();

        Assert.AreEqual(StoreState.Empty, store.State);
        Assert.IsTrue(store.CanWrite, "the first save makes the memory");
        Assert.AreEqual(_bed.Folder, store.Folder);
        Assert.AreEqual(0, store.Entries().Count);
        Assert.IsNull(store.Read(Missing));
        Assert.AreEqual(0, store.Trash().Count);
        Assert.AreEqual(0, store.History(Missing).Count);
        Assert.IsNull(store.ReadHistory(Missing, 1));
        Assert.AreEqual(0, store.Activity().Count);
        Assert.AreEqual(0, store.Usage(Missing).Uses);
        store.CountUse(new[] { Missing }, 120);
        store.CountRecurrence(Missing);
        Assert.AreEqual(120, store.CharsServedSince(_bed.Now.AddDays(-1)), "counted in memory");
        store.Flush();
        Assert.IsFalse(store.SetStatus(Missing, NoteStatus.Archived, "tester"));
        Assert.IsFalse(store.Delete(Missing, "tester"));
        Assert.IsFalse(store.RestoreFromTrash(Missing, "tester"));
        Assert.IsFalse(store.DeleteForever(Missing));
        Assert.AreEqual(0, store.PurgeTrash());
        CheckReport report = store.CheckAll();
        Assert.AreEqual(0, report.Notes + report.Quarantined + report.Missing + report.Repaired);
        store.Refresh();
        Assert.Throws<MemoryStateException>(() => store.StartNew(), "there is nothing to set aside");
        Assert.AreEqual(StoreState.Empty, store.State);
        store.Dispose();

        Assert.IsFalse(Directory.Exists(_bed.Folder), "no folder was made");
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_bed.Dir).Length, "and nothing beside it");
    }

    [Test]
    public void New_AnEmptyFolderStaysEmpty()
    {
        Directory.CreateDirectory(_bed.Folder);
        MemoryStore store = _bed.Open();
        Assert.AreEqual(StoreState.Empty, store.State);
        Assert.AreEqual(0, store.Entries().Count);
        store.CheckAll();
        store.Dispose();
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_bed.Folder).Length);
    }

    [Test]
    public void New_RefusesNoFolder()
    {
        Assert.Throws<ArgumentException>(() => new MemoryStore(null, _bed.Protector));
        Assert.Throws<ArgumentException>(() => new MemoryStore("", _bed.Protector));
    }

    // ---- the first save -----------------------------------------------------------------------------------------------

    [Test]
    public void Save_FirstNoteMakesTheFolderTheKeyAndTheReadMe()
    {
        MemoryStore store = _bed.Open();
        Note saved = store.Save(Bed.NewNote("Qualify UnityEngine.Debug"), "claude");

        Assert.AreEqual(StoreState.Ready, store.State);
        Assert.IsTrue(store.CanWrite);
        Assert.IsTrue(File.Exists(_bed.PathOf("keyring.alk")), "the key file");
        CollectionAssert.AreEqual(File.ReadAllBytes(_bed.KeyFile), File.ReadAllBytes(_bed.SpareFile), "its spare copy, byte for byte");
        Assert.IsTrue(File.Exists(_bed.PathOf("store.lock")), "the lock file stays");
        Assert.IsTrue(File.Exists(_bed.PathOf("index.alm")), "the index");
        Assert.IsTrue(File.Exists(_bed.PathOf("activity.alm")), "the activity list");
        Assert.IsTrue(File.Exists(_bed.NoteFile(saved.Id)), "the note");
        Assert.IsFalse(File.Exists(_bed.PathOf("pending")), "the marker of an unfinished write is gone");
        Assert.AreEqual(0, _bed.Temps().Length, "no temp file is left");

        string readMe = File.ReadAllText(_bed.PathOf("READ ME.txt"));
        StringAssert.Contains("Agen-Link", readMe);
        StringAssert.Contains("Memory tab", readMe);
        StringAssert.Contains("Back up", readMe);
        StringAssert.Contains("do not", readMe.ToLowerInvariant());

        SealedHeader header;
        Assert.IsTrue(MemoryCrypto.TryReadHeader(File.ReadAllBytes(_bed.NoteFile(saved.Id)), out header));
        Assert.AreEqual(RecordType.Note, header.Type);
        Assert.AreEqual(saved.Id, header.RecordId, "the file says which note it is");
        Assert.AreEqual(1UL, header.Revision);
    }

    [Test]
    public void StoreId_AndOriginProof_BelongToOneMemory()
    {
        byte[] data = { 1, 2, 3 };
        using (var bed = new Bed()) using (var elsewhere = new Bed())
        {
            MemoryStore store = bed.Open();
            Assert.AreEqual("", store.StoreId, "no memory yet");
            Assert.IsNull(store.OriginProof(data));
            Assert.IsFalse(Directory.Exists(bed.Folder), "asking makes nothing");

            store.Save(Bed.NewNote("First"), "user");
            StringAssert.IsMatch("^[0-9a-f]{32}$", store.StoreId);
            MemoryStore again = bed.Open();
            Assert.AreEqual(store.StoreId, again.StoreId, "the id stays with the memory");
            CollectionAssert.AreEqual(store.OriginProof(data), again.OriginProof(data));

            MemoryStore other = elsewhere.Open();
            other.Save(Bed.NewNote("First"), "user");
            Assert.AreNotEqual(store.StoreId, other.StoreId);
            CollectionAssert.AreNotEqual(store.OriginProof(data), other.OriginProof(data));

            MemoryStore locked = bed.Open(new StandIn(2));
            Assert.AreEqual(StoreState.Locked, locked.State);
            Assert.AreEqual("", locked.StoreId);
            Assert.IsNull(locked.OriginProof(data));
        }
    }

    [Test]
    public void Save_NoPlainTextReachesTheDisk()
    {
        MemoryStore store = _bed.Open();
        Note saved = store.Save(Bed.NewNote("Zebra crossing rule", "Never xylophone the quokka."), "claude");
        store.SetStatus(saved.Id, NoteStatus.Archived, "claude");
        store.CountUse(new[] { saved.Id }, 50);
        store.Flush();
        store.Delete(saved.Id, "claude");

        foreach (string file in Directory.GetFiles(_bed.Folder, "*", SearchOption.AllDirectories))
        {
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(file)) + Encoding.Unicode.GetString(File.ReadAllBytes(file));
            foreach (string secret in new[] { "Zebra", "xylophone", "quokka", "MyGame", "errors/compile", "claude" })
                Assert.AreEqual(-1, text.IndexOf(secret, StringComparison.OrdinalIgnoreCase), Path.GetFileName(file) + " holds '" + secret + "' in plain text");
            StringAssert.DoesNotContain("Zebra", Path.GetFileName(file), "no title in a file name");
        }
    }

    [Test]
    public void Save_NewNoteGetsItsIdRevAndDatesFromTheClock()
    {
        MemoryStore store = _bed.Open();
        Note given = Bed.NewNote("Qualify UnityEngine.Debug");
        Note saved = store.Save(given, "claude");

        Assert.IsNull(given.Id, "the note that was handed in is not changed");
        Assert.IsTrue(Note.IsValidId(saved.Id));
        Assert.AreEqual(1, saved.Rev);
        Assert.AreEqual(_bed.Now, saved.Created);
        Assert.AreEqual(_bed.Now, saved.Updated);
        Assert.AreEqual(Note.CurrentSchema, saved.Schema);

        Note read = store.Read(saved.Id);
        Assert.AreEqual(saved.ToJson(), read.ToJson(), "what Save gives back is what is on the disk");
        Assert.AreEqual("Qualify UnityEngine.Debug", read.Title);
        Assert.AreEqual(given.Body, read.Body);
        CollectionAssert.AreEqual(given.Tags, read.Tags);
        Assert.AreEqual("MyGame", read.OriginLabel);

        read.Title = "changed in memory only";
        Assert.AreEqual("Qualify UnityEngine.Debug", store.Read(saved.Id).Title, "every read gives a note of its own");
    }

    [Test]
    public void Save_ANoteWithAnIdOfItsOwnIsNew()
    {
        MemoryStore store = _bed.Open();
        Note given = Bed.NewNote("Brought its own id");
        given.Id = "abcdefghjk";
        given.Rev = 41;
        Note saved = store.Save(given, "tester");
        Assert.AreEqual("abcdefghjk", saved.Id);
        Assert.AreEqual(1, saved.Rev, "a new note starts at 1 whatever it said");
        Assert.AreEqual("saved", Actions(store)[0]);
    }

    [Test]
    public void Entries_HoldWhatASearchNeeds()
    {
        MemoryStore store = _bed.Open();
        Note saved = store.Save(Bed.NewNote("Qualify UnityEngine.Debug", "Two namespaces define Debug. Debug again."), "claude");

        IReadOnlyList<IndexEntry> entries = store.Entries();
        Assert.AreEqual(1, entries.Count);
        IndexEntry entry = entries[0];
        Assert.AreEqual(saved.Id, entry.Id);
        Assert.AreEqual(NoteTypes.Mistake, entry.Type);
        Assert.AreEqual("Qualify UnityEngine.Debug", entry.Title);
        Assert.AreEqual(saved.Summary, entry.Summary);
        Assert.AreEqual(NoteStatus.Active, entry.Status);
        Assert.AreEqual(1, entry.Rev);
        Assert.AreEqual(_bed.Now, entry.Updated);
        CollectionAssert.AreEqual(new[] { "CS0104" }, entry.Triggers);
        CollectionAssert.AreEquivalent(Tokenizer.TermCounts(saved.Body), entry.BodyTerms, "the words of the body, counted");
        var file = new FileInfo(_bed.NoteFile(saved.Id));
        Assert.AreEqual(file.Length, entry.FileLength, "the size of the note file, read back from the disk");
        Assert.AreEqual(file.LastWriteTimeUtc.Ticks, entry.FileTicks, "and its time");

        Assert.AreSame(entry, store.Entries()[0], "the entry objects are shared until the note changes");
        Assert.AreEqual(1, SearchEngine.Search(store.Entries(), "CS0104 Debug", null, 5, null).Count, "the search finds it");
    }

    [Test]
    public void Entries_ComeInTheSameOrderEveryTime()
    {
        MemoryStore store = _bed.Open();
        for (int i = 0; i < 6; i++) store.Save(Bed.NewNote("Note " + i), "tester");
        List<string> ids = store.Entries().Select(e => e.Id).ToList();
        CollectionAssert.AreEqual(ids.OrderBy(id => id, StringComparer.Ordinal).ToList(), ids);
        CollectionAssert.AreEqual(ids, _bed.Open().Entries().Select(e => e.Id).ToList(), "another window sees the same list");
    }

    // ---- changing a note ----------------------------------------------------------------------------------------------

    [Test]
    public void Save_UpdateRaisesTheRevKeepsCreatedAndKeepsTheOldVersion()
    {
        MemoryStore store = _bed.Open();
        Note first = store.Save(Bed.NewNote("First title", "First body."), "claude");
        DateTime made = _bed.Now;

        _bed.Now = _bed.Now.AddHours(2);
        Note change = store.Read(first.Id);
        change.Title = "Second title";
        change.Body = "Second body.";
        change.Created = new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc);   // nobody can move the day a note was made
        Note second = store.Save(change, "tester");

        Assert.AreEqual(first.Id, second.Id);
        Assert.AreEqual(2, second.Rev);
        Assert.AreEqual(made, second.Created);
        Assert.AreEqual(_bed.Now, second.Updated);
        Assert.AreEqual("Second title", store.Read(first.Id).Title);
        Assert.AreEqual("Second title", store.Entries().Single().Title);
        Assert.AreEqual(2, store.Entries().Single().Rev);

        Assert.IsTrue(File.Exists(_bed.PathOf("history", first.Id + ".1.alm")), "the earlier version is kept as a file");
        IReadOnlyList<HistoryItem> history = store.History(first.Id);
        Assert.AreEqual(1, history.Count);
        Assert.AreEqual(first.Id, history[0].Id);
        Assert.AreEqual(1, history[0].Rev);
        Assert.AreEqual("First title", history[0].Title);
        Assert.AreEqual(made, history[0].Updated);

        Note old = store.ReadHistory(first.Id, 1);
        Assert.AreEqual("First body.", old.Body);
        Assert.AreEqual(1, old.Rev);
        Assert.IsNull(store.ReadHistory(first.Id, 2), "the version in use is not an earlier one");
        Assert.IsNull(store.ReadHistory(first.Id, 99));
        Assert.IsNull(store.ReadHistory("not an id", 1));
        Assert.AreEqual(0, store.History(Missing).Count);

        CollectionAssert.AreEqual(new[] { "updated", "saved" }, Actions(store), "newest first");
    }

    [Test]
    public void Save_KeepsOnlyTheNewestFiveVersions()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Version 1"), "tester");
        for (int rev = 2; rev <= 8; rev++)
        {
            note.Title = "Version " + rev;
            note = store.Save(note, "tester");
        }

        Assert.AreEqual(8, note.Rev);
        CollectionAssert.AreEqual(new long[] { 7, 6, 5, 4, 3 }, store.History(note.Id).Select(h => h.Rev).ToArray(), "newest first, five kept");
        Assert.AreEqual(MemoryStore.HistoryKept, Directory.GetFiles(_bed.PathOf("history")).Length);
        Assert.AreEqual("Version 3", store.ReadHistory(note.Id, 3).Title);
        Assert.IsNull(store.ReadHistory(note.Id, 2));
    }

    [Test]
    public void Save_WithoutHistoryWritesNoHistoryFile()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Counted"), "tester");
        note.Helped++;
        Note again = store.Save(note, "claude", -1, false);

        Assert.AreEqual(2, again.Rev);
        Assert.AreEqual(1, store.Read(note.Id).Helped);
        Assert.AreEqual(0, store.History(note.Id).Count);
        Assert.IsFalse(Directory.Exists(_bed.PathOf("history")) && Directory.GetFiles(_bed.PathOf("history")).Length > 0, "no history file");
    }

    [Test]
    public void Save_ExpectedRevThatIsNoLongerTrueIsAConflict()
    {
        MemoryStore store = _bed.Open();
        Note first = store.Save(Bed.NewNote("Shared note"), "tester");

        // Two windows open the note; the first one saves.
        Note inTab = store.Read(first.Id);
        Note inChat = store.Read(first.Id);
        inChat.Summary = "changed by the AI";
        store.Save(inChat, "claude", inChat.Rev);

        inTab.Title = "changed by the user";
        var conflict = Assert.Throws<MemoryConflictException>(() => store.Save(inTab, "tester", inTab.Rev));
        Assert.AreEqual("This note was changed in the meantime. Open it again.", conflict.Message);

        Note now = store.Read(first.Id);
        Assert.AreEqual(2, now.Rev, "the refused save changed nothing");
        Assert.AreEqual("Shared note", now.Title);
        Assert.AreEqual(1, store.History(first.Id).Count);
        Assert.IsFalse(File.Exists(_bed.PathOf("pending")));

        now.Title = "changed by the user";
        Assert.AreEqual(3, store.Save(now, "tester", 2).Rev, "with the right revision it goes through");
        Assert.AreEqual(4, store.Save(store.Read(first.Id), "tester").Rev, "and without one it always does");
    }

    [Test]
    public void Save_ExpectedRevForANoteThatWasDeletedIsAConflict()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Soon gone"), "tester");
        store.Delete(note.Id, "tester");

        Assert.Throws<MemoryConflictException>(() => store.Save(note, "tester", note.Rev));
        Assert.Throws<MemoryConflictException>(() => store.Save(note, "tester"), "a note in the trash is not made a second time");
        Assert.AreEqual(0, store.Entries().Count);
        Assert.AreEqual(1, store.Trash().Count);
    }

    [Test]
    public void Save_RefusesWhatIsNotANote_AndMakesNothing()
    {
        MemoryStore store = _bed.Open();
        Assert.Throws<ArgumentNullException>(() => store.Save(null, "tester"));

        Note badId = Bed.NewNote("Bad id");
        badId.Id = "../../evil";
        Assert.Throws<ArgumentException>(() => store.Save(badId, "tester"));

        Note badType = Bed.NewNote("Bad type");
        badType.Type = "virus";
        Assert.Throws<ArgumentException>(() => store.Save(badType, "tester"));

        Note badStatus = Bed.NewNote("Bad status");
        badStatus.Status = "everywhere";
        Assert.Throws<ArgumentException>(() => store.Save(badStatus, "tester"));

        Assert.Throws<ArgumentException>(() => store.Save(Bed.NewNote(""), "tester"));
        Assert.Throws<ArgumentException>(() => store.Save(Bed.NewNote("   "), "tester"));
        Assert.Throws<ArgumentException>(() => store.Save(Bed.NewNote(null), "tester"));

        Assert.AreEqual(StoreState.Empty, store.State);
        Assert.IsFalse(Directory.Exists(_bed.Folder), "a refused first save makes no folder");
    }

    [Test]
    public void Save_DoesNotJudgeTheText()
    {
        // The note rules and the scrubber belong to the caller. The store keeps what it is given.
        MemoryStore store = _bed.Open();
        Note note = Bed.NewNote(new string('t', 400), new string('b', 5000));
        note.Tags = new List<string> { "UPPER", "a b" };
        Note saved = store.Save(note, "tester");
        Assert.AreEqual(400, store.Read(saved.Id).Title.Length);
        Assert.AreEqual(5000, store.Read(saved.Id).Body.Length);
    }

    [Test]
    public void Save_KeepsFieldsThisVersionDoesNotKnow()
    {
        MemoryStore store = _bed.Open();
        JObject o = JObject.Parse(Bed.NewNote("With extras").ToJson());
        o["id"] = "abcdefghjk";
        o["mood"] = "calm";
        o["later"] = new JObject { ["when"] = "2027-01-01T00:00:00Z" };
        Note saved = store.Save(Note.FromJson(o.ToString()), "tester");
        Assert.AreEqual("calm", (string)JObject.Parse(store.Read(saved.Id).ToJson())["mood"]);

        // A caller that builds the note anew, without the fields it never knew, does not wipe them.
        Note rebuilt = Bed.NewNote("With extras, edited");
        rebuilt.Id = saved.Id;
        store.Save(rebuilt, "tester");
        JObject after = MemoryJson.ParseObject(store.Read(saved.Id).ToJson());
        Assert.AreEqual("With extras, edited", (string)after["title"]);
        Assert.AreEqual("calm", (string)after["mood"]);
        Assert.AreEqual("2027-01-01T00:00:00Z", (string)after["later"]["when"]);
    }

    // ---- import -------------------------------------------------------------------------------------------------------

    [Test]
    public void Import_KeepsIdRevAndDates()
    {
        MemoryStore store = _bed.Open();
        Note backup = Bed.NewNote("From a backup");
        backup.Id = "abcdefghjk";
        backup.Rev = 7;
        backup.Created = new DateTime(2025, 3, 1, 8, 0, 0, DateTimeKind.Utc);
        backup.Updated = new DateTime(2025, 6, 2, 9, 30, 0, DateTimeKind.Utc);
        backup.Confirmed = new DateTime(2025, 6, 3, 0, 0, 0, DateTimeKind.Utc);
        backup.Helped = 4;
        backup.Status = NoteStatus.Archived;

        Note imported = store.Import(backup, "restore");
        Assert.AreEqual(backup.ToJson(), imported.ToJson(), "written as it was given");
        Note read = store.Read("abcdefghjk");
        Assert.AreEqual(7, read.Rev);
        Assert.AreEqual(backup.Created, read.Created);
        Assert.AreEqual(backup.Updated, read.Updated);
        Assert.AreEqual(backup.Confirmed, read.Confirmed);
        Assert.AreEqual(NoteStatus.Archived, read.Status);

        IndexEntry entry = store.Entries().Single();
        Assert.AreEqual(7, entry.Rev);
        Assert.AreEqual(backup.Updated, entry.Updated);
        ActivityEvent made = store.Activity().Single();
        Assert.AreEqual("imported", made.Action);
        Assert.AreEqual("restore", made.Actor);

        SealedHeader header;
        MemoryCrypto.TryReadHeader(File.ReadAllBytes(_bed.NoteFile("abcdefghjk")), out header);
        Assert.AreEqual(7UL, header.Revision);
    }

    [Test]
    public void Import_OverANoteKeepsTheOldVersionAndNeverGoesBackInRevs()
    {
        MemoryStore store = _bed.Open();
        Note mine = store.Save(Bed.NewNote("Mine"), "tester");
        mine.Title = "Mine, edited";
        mine = store.Save(mine, "tester");
        mine.Title = "Mine, edited twice";
        mine = store.Save(mine, "tester");
        Assert.AreEqual(3, mine.Rev);

        Note backup = store.Read(mine.Id);
        backup.Title = "From the backup";
        backup.Rev = 2;   // the backup knows fewer revisions, but it is the newer text
        backup.Updated = _bed.Now.AddDays(1);
        Note imported = store.Import(backup, "restore");

        Assert.AreEqual(4, imported.Rev, "a window that still shows revision 3 must notice the change");
        Assert.AreEqual(backup.Updated, imported.Updated);
        Assert.AreEqual("From the backup", store.Read(mine.Id).Title);
        Assert.AreEqual("Mine, edited twice", store.ReadHistory(mine.Id, 3).Title, "what was there before is an earlier version now");
        Assert.Throws<MemoryConflictException>(() => store.Save(mine, "tester", 3));

        Note ahead = store.Read(mine.Id);
        ahead.Rev = 20;
        Assert.AreEqual(20, store.Import(ahead, "restore").Rev, "a higher revision is kept as it is");
    }

    [Test]
    public void Import_RefusesWhatIsNotANote()
    {
        MemoryStore store = _bed.Open();
        Assert.Throws<ArgumentNullException>(() => store.Import(null, "restore"));
        Assert.Throws<ArgumentException>(() => store.Import(Bed.NewNote("No id"), "restore"));
        Note noTitle = Bed.NewNote("");
        noTitle.Id = "abcdefghjk";
        Assert.Throws<ArgumentException>(() => store.Import(noTitle, "restore"));
        Assert.IsFalse(Directory.Exists(_bed.Folder));
    }

    [TestCase(-1L)]
    [TestCase(long.MinValue)]
    [TestCase(1000000001L)]
    [TestCase(long.MaxValue)]
    public void Import_RefusesARevisionOutOfRange(long rev)
    {
        MemoryStore store = _bed.Open();
        Note note = Bed.NewNote("From a strange backup");
        note.Id = "abcdefghjk";
        note.Rev = rev;
        Assert.Throws<ArgumentException>(() => store.Import(note, "restore"));
        Assert.IsFalse(Directory.Exists(_bed.Folder), "refused before anything is made");
    }

    [Test]
    public void Rev_AtTheLastNumber_EveryChangeIsRefusedAndTheNoteStays()
    {
        MemoryStore store = _bed.Open();
        Note note = Bed.NewNote("Restored with the largest revision");
        note.Id = "abcdefghjk";
        note.Rev = MemoryStore.MaxRev - 1;
        store.Import(note, "restore");
        Note last = store.Read(note.Id);
        last.Title = "The last change";
        last = store.Save(last, "tester");
        Assert.AreEqual(1000000000L, last.Rev, "the last number can be used");

        Note edit = store.Read(note.Id);
        edit.Title = "One change too many";
        var refusals = new List<MemoryStateException>
        {
            Assert.Throws<MemoryStateException>(() => store.Save(edit, "tester")),
            Assert.Throws<MemoryStateException>(() => store.Save(edit, "tester", MemoryStore.MaxRev)),
            Assert.Throws<MemoryStateException>(() => store.Import(edit, "restore")),
            Assert.Throws<MemoryStateException>(() => store.SetStatus(note.Id, NoteStatus.Archived, "tester")),
        };
        foreach (MemoryStateException refusal in refusals) StringAssert.Contains("cannot be changed any more", refusal.Message);

        MemoryStore later = _bed.Open();
        Assert.AreEqual("The last change", later.Read(note.Id).Title, "the note is still there, as it was");
        Assert.AreEqual(MemoryStore.MaxRev, later.Read(note.Id).Rev);
        Assert.AreEqual(1, later.History(note.Id).Count, "a refused change leaves no earlier version behind");
        Assert.AreEqual(0, _bed.Quarantined().Length);
        Assert.IsTrue(later.Delete(note.Id, "tester"), "it can still be deleted");
        Assert.IsTrue(later.RestoreFromTrash(note.Id, "tester"));
    }

    [Test]
    public void Rev_AFileAboveTheLastNumber_IsNotLostByAChange()
    {
        // What a restore of an earlier test build could leave behind: the next revision would be a negative number.
        MemoryStore store = _bed.Open();
        store.Save(Bed.NewNote("Makes the memory"), "tester");
        Note note = Bed.NewNote("Has the largest number there is");
        note.Id = "abcdefghjk";
        note.Rev = long.MaxValue;
        note.Created = note.Updated = _bed.Now;
        _bed.WriteNoteFileByHand(note);

        MemoryStore later = _bed.Open();
        Note read = later.Read(note.Id);
        Assert.Throws<MemoryStateException>(() => later.Save(read, "tester"));
        Assert.Throws<MemoryStateException>(() => later.SetStatus(note.Id, NoteStatus.Archived, "tester"));
        Assert.AreEqual("Has the largest number there is", _bed.Open().Read(note.Id).Title);
        Assert.AreEqual(0, _bed.Quarantined().Length);
    }

    [Test]
    public void Import_ANoteInTheTrashStaysDeleted()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Deleted on purpose"), "tester");
        store.Delete(note.Id, "tester");
        Assert.Throws<MemoryStateException>(() => store.Import(note, "restore"));
        Assert.AreEqual(0, store.Entries().Count);
    }

    // ---- status -------------------------------------------------------------------------------------------------------

    [Test]
    public void WaitingForReview_CountsWhatTheUserHasNotApprovedAndNeverWaits()
    {
        MemoryStore store = _bed.Open();
        Assert.AreEqual(0, store.WaitingForReview(), "an empty memory");
        Note first = store.Save(Bed.NewNote("Saved by an AI"), "claude"), second = store.Save(Bed.NewNote("Another one"), "claude");
        store.Save(Bed.NewNote("Written by the user"), "user");
        store.SetStatus(first.Id, NoteStatus.Candidate, "claude");
        store.SetStatus(second.Id, NoteStatus.Candidate, "claude");
        Assert.AreEqual(2, store.WaitingForReview());
        store.SetStatus(first.Id, NoteStatus.Active, "user");
        store.Delete(second.Id, "user");
        Assert.AreEqual(0, store.WaitingForReview());

        object gate = typeof(MemoryStore).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(store);
        int whileBusy = 0;
        lock (gate)
        {
            var other = new Thread(() => whileBusy = store.WaitingForReview());
            other.Start();
            Assert.IsTrue(other.Join(5000), "a label must not wait for a long restore");
        }
        Assert.AreEqual(-1, whileBusy);
    }

    [TestCase(0, ExpectedResult = "Memory")]
    [TestCase(-1, ExpectedResult = "Memory")]
    [TestCase(3, ExpectedResult = "Memory (3)")]
    [TestCase(99, ExpectedResult = "Memory (99)")]
    [TestCase(907, ExpectedResult = "Memory (99+)")]
    public string TabTitle_SaysHowManyNotesWait(int waiting)
    {
        return MemoryTexts.TabTitle(waiting);
    }

    [Test]
    public void SetStatus_ArchivesAndBringsBack()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Put away"), "tester");
        _bed.Now = _bed.Now.AddMinutes(5);

        Assert.IsTrue(store.SetStatus(note.Id, NoteStatus.Archived, "claude"));
        Note archived = store.Read(note.Id);
        Assert.AreEqual(NoteStatus.Archived, archived.Status);
        Assert.AreEqual(2, archived.Rev);
        Assert.AreEqual(_bed.Now, archived.Updated);
        Assert.AreEqual(NoteStatus.Archived, store.Entries().Single().Status);
        Assert.AreEqual(0, store.History(note.Id).Count, "a status is not a version of the text");

        Assert.IsTrue(store.SetStatus(note.Id, NoteStatus.Archived, "claude"), "already so");
        Assert.AreEqual(2, store.Read(note.Id).Rev, "nothing was written for it");

        Assert.IsTrue(store.SetStatus(note.Id, NoteStatus.Active, "tester"));
        Assert.IsTrue(store.SetStatus(note.Id, NoteStatus.Candidate, "tester"));
        CollectionAssert.AreEqual(new[] { "updated", "restored", "archived", "saved" }, Actions(store));

        Assert.IsFalse(store.SetStatus(Missing, NoteStatus.Archived, "tester"), "no such note");
        Assert.IsFalse(store.SetStatus("not an id", NoteStatus.Archived, "tester"));
        Assert.Throws<ArgumentException>(() => store.SetStatus(note.Id, "everywhere", "tester"));
    }

    // ---- the trash ----------------------------------------------------------------------------------------------------

    [Test]
    public void Delete_MovesToTheTrash_AndRestoreBringsItBack()
    {
        MemoryStore store = _bed.Open();
        Note keep = store.Save(Bed.NewNote("Stays"), "tester");
        Note note = store.Save(Bed.NewNote("Goes", null, NoteTypes.Technique), "tester");
        _bed.Now = _bed.Now.AddDays(2);

        Assert.IsTrue(store.Delete(note.Id, "tester"));
        Assert.IsNull(store.Read(note.Id));
        CollectionAssert.AreEqual(new[] { keep.Id }, store.Entries().Select(e => e.Id).ToArray());
        Assert.IsFalse(File.Exists(_bed.NoteFile(note.Id)));
        Assert.IsTrue(File.Exists(_bed.PathOf("trash", note.Id + ".alm")));

        TrashItem item = store.Trash().Single();
        Assert.AreEqual(note.Id, item.Id);
        Assert.AreEqual("Goes", item.Title);
        Assert.AreEqual(NoteTypes.Technique, item.Type);
        Assert.AreEqual(_bed.Now, item.DeletedAt, "deleted now, by the store's clock");
        Assert.AreEqual("deleted", store.Activity().First().Action);
        Assert.AreEqual("Goes", store.Activity().First().Title);

        Assert.IsFalse(store.Delete(note.Id, "tester"), "it is not there a second time");
        Assert.IsFalse(store.Delete("not an id", "tester"));

        Assert.IsTrue(store.RestoreFromTrash(note.Id, "tester"));
        Note back = store.Read(note.Id);
        Assert.AreEqual("Goes", back.Title);
        Assert.AreEqual(1, back.Rev, "restoring changes nothing in the note");
        Assert.AreEqual(2, store.Entries().Count);
        Assert.AreEqual(0, store.Trash().Count);
        Assert.AreEqual("restored", store.Activity().First().Action);
        Assert.IsFalse(store.RestoreFromTrash(note.Id, "tester"));

        Assert.AreEqual(2, _bed.Open().Entries().Count, "another window agrees");
    }

    [Test]
    public void PurgeTrash_DeletesAfterThirtyDays_WithTheEarlierVersions()
    {
        MemoryStore store = _bed.Open();
        Note other = store.Save(Bed.NewNote("Other"), "tester");
        other.Title = "Other, edited";
        store.Save(other, "tester");
        Note note = store.Save(Bed.NewNote("Old"), "tester");
        note.Title = "Old, edited";
        store.Save(note, "tester");
        Assert.AreEqual(2, Directory.GetFiles(_bed.PathOf("history")).Length);

        store.Delete(note.Id, "tester");
        _bed.Now = _bed.Now.AddDays(29);
        Assert.AreEqual(0, store.PurgeTrash(), "29 days: still there");
        Assert.AreEqual(1, store.Trash().Count);
        Assert.AreEqual(1, store.History(note.Id).Count, "earlier versions wait with it");

        _bed.Now = _bed.Now.AddDays(2);
        Assert.AreEqual(1, store.PurgeTrash(), "31 days: gone");
        Assert.AreEqual(0, store.Trash().Count);
        Assert.IsFalse(File.Exists(_bed.PathOf("trash", note.Id + ".alm")));
        Assert.AreEqual(0, store.History(note.Id).Count);
        Assert.AreEqual(1, store.History(other.Id).Count, "another note's versions are not touched");
        Assert.AreEqual(0, store.PurgeTrash());
        Assert.IsFalse(store.RestoreFromTrash(note.Id, "tester"));
    }

    [Test]
    public void DeleteForever_RemovesTheNoteAndItsEarlierVersions()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Wrong from the start"), "tester");
        note.Title = "Still wrong";
        store.Save(note, "tester");

        Assert.IsFalse(store.DeleteForever(note.Id), "only what is in the trash");
        Assert.IsNotNull(store.Read(note.Id));

        store.Delete(note.Id, "tester");
        Assert.IsTrue(store.DeleteForever(note.Id));
        Assert.AreEqual(0, store.Trash().Count);
        Assert.AreEqual(0, store.History(note.Id).Count);
        Assert.AreEqual(0, Directory.GetFiles(_bed.PathOf("history")).Length);
        Assert.IsFalse(store.DeleteForever(note.Id));
        Assert.IsFalse(store.DeleteForever("not an id"));
    }

    // ---- the activity list --------------------------------------------------------------------------------------------

    [Test]
    public void Activity_SaysWhoDidWhatAndWhen()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Watched"), "claude");
        _bed.Now = _bed.Now.AddMinutes(1);
        store.SetStatus(note.Id, NoteStatus.Archived, "tester");

        IReadOnlyList<ActivityEvent> events = store.Activity();
        Assert.AreEqual(2, events.Count);
        Assert.AreEqual("archived", events[0].Action);
        Assert.AreEqual("tester", events[0].Actor);
        Assert.AreEqual(_bed.Now, events[0].Time);
        Assert.AreEqual("saved", events[1].Action);
        Assert.AreEqual("claude", events[1].Actor);
        Assert.AreEqual(note.Id, events[1].NoteId);
        Assert.AreEqual("Watched", events[1].Title);
        Assert.AreEqual("MyGame", events[1].Project);

        Assert.AreEqual(1, store.Activity(1).Count);
        Assert.AreEqual("archived", store.Activity(1)[0].Action, "the newest");
        Assert.AreEqual(0, store.Activity(0).Count);
        Assert.AreEqual(2, _bed.Open().Activity().Count, "it is on the disk");
    }

    [Test]
    public void Activity_KeepsTheLastThreeHundred()
    {
        MemoryStore store = _bed.Open();
        Note first = store.Save(Bed.NewNote("First"), "tester");

        // 300 older events, written the way the store writes them: one sealed list, the newest last.
        var events = new JArray();
        for (int i = 0; i < MemoryStore.ActivityKept; i++)
            events.Add(new JObject { ["time"] = "2026-01-01T00:00:00Z", ["action"] = "updated", ["id"] = first.Id, ["title"] = "old " + i, ["actor"] = "tester", ["project"] = "" });
        byte[] plain = new UTF8Encoding(false).GetBytes(new JObject { ["schema"] = 1, ["events"] = events }.ToString(Formatting.None));
        File.WriteAllBytes(_bed.PathOf("activity.alm"), MemoryCrypto.Seal(_bed.Keys(), RecordType.Activity, "activity", 1, plain));

        store.Refresh();
        Assert.AreEqual(MemoryStore.ActivityKept, store.Activity(1000).Count);
        Assert.AreEqual("old 299", store.Activity(1)[0].Title);

        store.Save(Bed.NewNote("One more"), "tester");
        IReadOnlyList<ActivityEvent> all = store.Activity(1000);
        Assert.AreEqual(MemoryStore.ActivityKept, all.Count, "cut to the last 300");
        Assert.AreEqual("One more", all[0].Title);
        Assert.AreEqual("old 1", all[all.Count - 1].Title, "the oldest one fell out");
    }

    // ---- how often a note is used -------------------------------------------------------------------------------------

    [Test]
    public void Usage_IsCountedInMemoryAndWrittenByFlush()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Used"), "tester");
        Note other = store.Save(Bed.NewNote("Unused"), "tester");

        store.CountUse(new[] { note.Id }, 120);
        _bed.Now = _bed.Now.AddSeconds(10);
        store.CountUse(new[] { note.Id, "not an id", null }, 80);
        store.CountUse(null, 5);
        store.CountRecurrence(note.Id);
        store.CountRecurrence(null);

        NoteUsage usage = store.Usage(note.Id);
        Assert.AreEqual(2, usage.Uses);
        Assert.AreEqual(_bed.Now, usage.LastUsed);
        Assert.AreEqual(1, usage.Recurrences);
        Assert.AreEqual(0, store.Usage(other.Id).Uses);
        Assert.AreEqual(DateTime.MinValue, store.Usage(other.Id).LastUsed);
        Assert.AreEqual(0, store.Usage("not an id").Uses);
        Assert.AreEqual(205, store.CharsServedSince(_bed.Now.AddDays(-7)));
        Assert.IsFalse(File.Exists(_bed.PathOf("usage.alm")), "counting alone writes nothing");
        Assert.AreEqual(1, store.Read(note.Id).Rev, "and never rewrites a note");

        store.Flush();
        Assert.IsTrue(File.Exists(_bed.PathOf("usage.alm")));
        Assert.AreEqual(0, _bed.Temps().Length);

        MemoryStore later = _bed.Open();
        Assert.AreEqual(2, later.Usage(note.Id).Uses);
        Assert.AreEqual(_bed.Now, later.Usage(note.Id).LastUsed);
        Assert.AreEqual(1, later.Usage(note.Id).Recurrences);
        Assert.AreEqual(205, later.CharsServedSince(_bed.Now.AddDays(-7)));
        Assert.AreEqual(0, later.CharsServedSince(_bed.Now.AddDays(1)), "nothing was sent after tomorrow");

        store.Flush();
        Assert.AreEqual(2, _bed.Open().Usage(note.Id).Uses, "a second flush with nothing new adds nothing");
    }

    [Test]
    public void Usage_FlushesByItselfAfterTwentyChanges()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Used a lot"), "tester");
        for (int i = 0; i < 19; i++) store.CountUse(new[] { note.Id }, 10);
        Assert.IsFalse(File.Exists(_bed.PathOf("usage.alm")), "19 changes wait");
        store.CountUse(new[] { note.Id }, 10);
        Assert.IsTrue(File.Exists(_bed.PathOf("usage.alm")), "the 20th writes them");
        Assert.AreEqual(20, _bed.Open().Usage(note.Id).Uses);
        Assert.AreEqual(20, store.Usage(note.Id).Uses, "and nothing is counted twice");
    }

    [Test]
    public void Usage_FlushesByItselfAfterAMinute()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Used once"), "tester");
        store.CountUse(new[] { note.Id }, 10);
        _bed.Now = _bed.Now.AddSeconds(59);
        store.Entries();
        Assert.IsFalse(File.Exists(_bed.PathOf("usage.alm")), "under a minute: still waiting");
        _bed.Now = _bed.Now.AddSeconds(2);
        store.Entries();
        Assert.IsTrue(File.Exists(_bed.PathOf("usage.alm")), "over a minute: the next call writes it, without any timer");
        Assert.AreEqual(1, _bed.Open().Usage(note.Id).Uses);
    }

    [Test]
    public void Usage_DisposeFlushes()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Used at the end"), "tester");
        store.CountUse(new[] { note.Id }, 40);
        store.Dispose();
        store.Dispose();
        Assert.AreEqual(1, _bed.Open().Usage(note.Id).Uses);
        Assert.Throws<ObjectDisposedException>(() => store.Entries());
    }

    [Test]
    public void Usage_KeepsSixtyDaysOfCharacters()
    {
        MemoryStore store = _bed.Open();
        Note note = store.Save(Bed.NewNote("Sent to the AI"), "tester");
        DateTime start = _bed.Now;
        store.CountUse(new[] { note.Id }, 1000);
        store.Flush();

        _bed.Now = start.AddDays(59);
        store.CountUse(new[] { note.Id }, 200);
        store.Flush();
        Assert.AreEqual(1200, _bed.Open().CharsServedSince(start.AddDays(-1)), "day 0 is still inside the 60 days");
        Assert.AreEqual(200, store.CharsServedSince(start.AddDays(30)));

        _bed.Now = start.AddDays(61);
        store.CountUse(new[] { note.Id }, 30);
        store.Flush();
        Assert.AreEqual(230, _bed.Open().CharsServedSince(start.AddDays(-1)), "day 0 fell out");
        Assert.AreEqual(3, store.Usage(note.Id).Uses, "the count per note never falls out");
    }

    // ---- limits and speed ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Opens the store cold at 200, 1,000 and 3,000 notes. A cold open is what happens after every script reload in
    /// Unity: read the key and the index and look at the list of note files. Then the limit: note 3,001 is refused.
    ///
    /// The notes are real sealed files, written by hand: 3,000 real saves would take half a minute. Up to 200 the
    /// store finds them itself and writes the index. For the larger counts this test writes the index too, after
    /// showing that its lines are exactly the store's own: reading thousands of new files back takes seconds on a PC
    /// whose virus scanner looks at each one.
    /// </summary>
    [Test]
    public void Limits_ColdOpenStaysFast_AndNote3001IsRefused()
    {
        MemoryStore first = _bed.Open();
        Note seed = first.Save(Bed.NewNote("Seed"), "tester");
        MemoryKeys keys = _bed.Keys();
        var ids = new HashSet<string>(StringComparer.Ordinal) { seed.Id };
        string[] words = SearchCorpusWords();
        var lines = new List<string>();
        string indexPath = _bed.PathOf("index.alm");
        MemoryStore full = null;

        int made = 1;
        foreach (int target in new[] { 200, 1000, MemoryStore.MaxNotes })
        {
            var batch = new List<Note>();
            for (; made < target; made++)
            {
                Note note = Bed.NewNote("Note " + made + " about " + words[made % words.Length] + " and " + words[(made * 7) % words.Length], Body(words, made));
                do note.Id = Note.NewId(); while (!ids.Add(note.Id));
                note.Rev = 1;
                note.Created = note.Updated = _bed.Now;
                batch.Add(note);
            }
            WriteNoteFiles(keys, batch);

            var watch = Stopwatch.StartNew();
            string found = "";
            if (lines.Count == 0)
            {
                Assert.AreEqual(target, _bed.Open().Entries().Count, "every note file is found");
                found = ", finding " + batch.Count + " new note files took " + watch.ElapsedMilliseconds + " ms";
                lines = StoreIndexLines(keys);
                Assert.AreEqual(target, lines.Count);
                foreach (Note note in batch) CollectionAssert.Contains(lines, IndexLine(note), "the store's index line for a note is the one this test would write");
            }
            else
            {
                foreach (Note note in batch) lines.Add(IndexLine(note));
                WriteIndexByHand(keys, lines, target);
            }
            byte[] index = File.ReadAllBytes(indexPath);

            long open = long.MaxValue;
            MemoryStore cold = null;
            for (int round = 0; round < 3; round++)   // the best of three: a busy PC must not fail the test
            {
                watch.Restart();
                cold = _bed.Open();
                int count = cold.Entries().Count;
                open = Math.Min(open, watch.ElapsedMilliseconds);
                Assert.AreEqual(target, count);
            }
            full = cold;
            CollectionAssert.AreEqual(index, File.ReadAllBytes(indexPath), "the index was right: the store had nothing to correct in it");

            watch.Restart();
            cold.Entries();
            cold.Entries();
            long again = watch.ElapsedMilliseconds;
            Console.WriteLine("store, " + target.ToString("N0", CultureInfo.InvariantCulture) + " notes: cold open " + open + " ms (index " + (index.Length / 1024) + " KB), two more calls " + again + " ms" + found);
            if (target == MemoryStore.MaxNotes) Assert.Less(open, 1500, "a cold open at 3,000 notes stays under 1.5 seconds");
            if (target == 1000) Assert.Less(open, 600, "a cold open at 1,000 notes");
        }

        var refused = Assert.Throws<MemoryStateException>(() => full.Save(Bed.NewNote("One too many"), "tester"));
        StringAssert.Contains("3,000", refused.Message);
        Note outside = Bed.NewNote("One too many, from a backup");
        outside.Id = "abcdefghjk";
        Assert.IsTrue(ids.Add(outside.Id));
        Assert.Throws<MemoryStateException>(() => full.Import(outside, "restore"));
        Assert.AreEqual(MemoryStore.MaxNotes, full.Entries().Count);

        var watchSave = Stopwatch.StartNew();
        seed.Title = "Seed, edited";
        Assert.AreEqual(2, full.Save(seed, "tester").Rev, "a note that is there can still be changed");
        Console.WriteLine("store, 3,000 notes: one save " + watchSave.ElapsedMilliseconds + " ms");

        Assert.IsTrue(full.Delete(seed.Id, "tester"));
        Assert.AreEqual(1, full.Save(Bed.NewNote("Room again"), "tester").Rev, "after a delete there is room for one");
        Assert.Throws<MemoryStateException>(() => full.RestoreFromTrash(seed.Id, "tester"), "but not for the deleted one too");
    }

    /// <summary>The lines of the index as the store wrote it, one per note, without the line about the index itself.</summary>
    private List<string> StoreIndexLines(MemoryKeys keys)
    {
        SealedHeader header;
        string text = Encoding.UTF8.GetString(MemoryCrypto.Open(keys, File.ReadAllBytes(_bed.PathOf("index.alm")), RecordType.Index, "index", out header));
        var lines = new List<string>(text.Split('\n'));
        StringAssert.Contains("\"generation\"", lines[0]);
        lines.RemoveAt(0);
        return lines;
    }

    /// <summary>The index line of a note whose file is on the disk: its id, a tab, and its entry as JSON.</summary>
    private string IndexLine(Note note)
    {
        var file = new FileInfo(_bed.NoteFile(note.Id));
        return note.Id + "\t" + IndexEntry.From(note, file.Length, file.LastWriteTimeUtc.Ticks, Tokenizer.TermCounts(note.Body)).ToJson().ToString(Formatting.None);
    }

    private void WriteIndexByHand(MemoryKeys keys, List<string> lines, long generation)
    {
        lines.Sort(StringComparer.Ordinal);   // by id: every line starts with one
        string text = new JObject { ["schema"] = 1, ["generation"] = generation, ["count"] = lines.Count }.ToString(Formatting.None) + "\n" + string.Join("\n", lines);
        File.WriteAllBytes(_bed.PathOf("index.alm"), MemoryCrypto.Seal(keys, RecordType.Index, "index", (ulong)generation, new UTF8Encoding(false).GetBytes(text)));
    }

    /// <summary>Writes note files the way the store seals them, on four threads: new files are slow where a virus scanner looks at each.</summary>
    private void WriteNoteFiles(MemoryKeys keys, List<Note> notes)
    {
        Directory.CreateDirectory(_bed.PathOf("notes"));
        var encoding = new UTF8Encoding(false);
        var errors = new List<Exception>();
        var threads = new List<Thread>();
        const int Threads = 4;
        for (int t = 0; t < Threads; t++)
        {
            int first = t;
            var thread = new Thread(() =>
            {
                try
                {
                    for (int i = first; i < notes.Count; i += Threads)
                        File.WriteAllBytes(_bed.NoteFile(notes[i].Id), MemoryCrypto.Seal(keys, RecordType.Note, notes[i].Id, 1, encoding.GetBytes(notes[i].ToJson())));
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
        foreach (Thread thread in threads) thread.Join();
        Assert.AreEqual(0, errors.Count, errors.Count > 0 ? errors[0].ToString() : "");
    }

    private static string[] SearchCorpusWords()
    {
        return ("shader material urp hdrp lighting bake probe camera cinemachine input action rebind controller rigidbody collider trigger raycast "
                + "navmesh agent animation animator blend tree timeline prefab variant addressable asset bundle scene additive loading coroutine "
                + "async await task serialize scriptable object inspector editor window gizmo handle profiler garbage allocation pooling batching "
                + "atlas sprite tilemap canvas layout anchor text mesh font localization audio mixer snapshot particle vfx graph compute buffer").Split(' ');
    }

    private static string Body(string[] words, int seed)
    {
        var body = new StringBuilder();
        for (int i = 0; i < 90; i++)
        {
            if (i > 0) body.Append(i % 12 == 0 ? ". " : " ");
            body.Append(words[(seed * 13 + i * (1 + seed % 5)) % words.Length]);
            if (i % 9 == 4) body.Append(seed % 400);
        }
        return body.Append('.').ToString();
    }
}
