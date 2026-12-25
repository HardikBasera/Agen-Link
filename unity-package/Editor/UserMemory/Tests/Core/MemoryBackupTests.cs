using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>
/// Back up, restore and the readable export. Every test builds real stores and real folders in its own temporary
/// folder. The stores use a stand-in for Windows key protection, so the real memory is never touched.
/// The key is made with 1,000 rounds here instead of 210,000; one test uses the real number once.
/// </summary>
public class MemoryBackupTests
{
    private const string Passphrase = "nine green kites";
    private const string KeyFileName = "keyring.alk";

    // Ids as the memory makes them: 10 characters, none that is easy to misread.
    private const string IdK = "k7m2q9x4bt", IdB = "b3d5f7h9k2", IdC = "c4e6g8j2m3", IdD = "d5f7h9k2n4", IdE = "e6g8j2m3p5";

    private static readonly DateTime Day1 = new DateTime(2026, 12, 24, 18, 30, 5, DateTimeKind.Utc);
    private static readonly DateTime Day2 = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);

    private string _root;
    private DateTime _now;
    private Func<DateTime> _clock;
    private Func<string> _user, _machine, _home, _users;
    private Func<string[]> _reset;
    private readonly List<MemoryStore> _stores = new List<MemoryStore>();

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _now = Day1;
        MemoryBackup.IterationsForTests = 1000;
        _clock = MemoryBackup.Clock;
        MemoryBackup.Clock = () => _now;
        // The tests work in the temp folder, which a real backup refuses. Here Windows "resets" two folders of the test.
        _reset = MemoryBackup.ResetFolders;
        MemoryBackup.ResetFolders = () => new[] { At("Profile", "AppData"), At("Profile", "Temp") };
        _users = MemoryBackup.UsersFolder;
        MemoryBackup.UsersFolder = () => At("Users");
        _user = SecretScrubber.UserName; _machine = SecretScrubber.MachineName; _home = SecretScrubber.HomePath;
        SecretScrubber.UserName = () => "devuser";
        SecretScrubber.MachineName = () => "BUILDBOX7";
        SecretScrubber.HomePath = () => "C:\\Users\\devuser";
    }

    [TearDown]
    public void TearDown()
    {
        MemoryBackup.IterationsForTests = 0;
        MemoryBackup.Clock = _clock;
        MemoryBackup.ResetFolders = _reset;
        MemoryBackup.UsersFolder = _users;
        SecretScrubber.UserName = _user; SecretScrubber.MachineName = _machine; SecretScrubber.HomePath = _home;
        foreach (MemoryStore store in _stores)
        {
            try { store.Dispose(); }
            catch (Exception) { }
        }
        _stores.Clear();
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ---- helpers -------------------------------------------------------------------------------------------------------

    /// <summary>Stands in for Windows key protection. Every "account" wraps a key differently.</summary>
    private sealed class StandInProtector : IKeyProtector
    {
        private readonly byte _account;

        public StandInProtector(byte account) { _account = account; }

        public string Name { get { return "test"; } }

        public bool Available { get { return true; } }

        public byte[] Protect(byte[] key) { return Mix(key); }

        public byte[] Unprotect(byte[] wrapped) { return Mix(wrapped); }

        private byte[] Mix(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) throw new KeyProtectorException("There is nothing to wrap.");
            var mixed = new byte[bytes.Length];
            for (int i = 0; i < bytes.Length; i++) mixed[i] = (byte)(bytes[i] ^ _account);
            return mixed;
        }
    }

    private string At(params string[] parts)
    {
        string path = _root;
        foreach (string part in parts) path = Path.Combine(path, part);
        return path;
    }

    private string Folder(params string[] parts)
    {
        string path = At(parts);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static string ReadText(string path)
    {
        return new UTF8Encoding(false).GetString(File.ReadAllBytes(path));
    }

    /// <summary>A store in this test's folder. Every store makes its own key, so two stores never share one.</summary>
    private MemoryStore Open(string name, byte account = 1)
    {
        var store = new MemoryStore(At(name), new StandInProtector(account), () => _now);
        _stores.Add(store);
        return store;
    }

    private static Note Draft(string type, string title, string summary = "", string body = "")
    {
        return new Note { Type = type, Title = title, Summary = summary, Body = body, Source = NoteSource.User, Status = NoteStatus.Active };
    }

    /// <summary>A note with a fixed id, revision and dates, as a restore or a test needs it.</summary>
    private static Note Fixed(string id, string type, string title, string summary = "", string body = "")
    {
        Note note = Draft(type, title, summary, body);
        note.Id = id;
        note.Rev = 1;
        note.Created = Day1;
        note.Updated = Day1;
        return note;
    }

    /// <summary>Prepares a note the way the memory's own writers do: the note rules first, then the scrubber.</summary>
    private static Note Checked(Note note)
    {
        RuleResult rules = NoteRules.Normalize(note);
        Assert.IsTrue(rules.Ok, rules.Problem);
        Assert.IsFalse(SecretScrubber.ScrubNote(note).Refuse, "The test note must pass the scrubber.");
        return note;
    }

    private static Note Keep(MemoryStore store, Note note)
    {
        return store.Save(Checked(note), "tester");
    }

    /// <summary>Puts a note into a store exactly as given: id, revision and dates stay.</summary>
    private static Note Put(MemoryStore store, Note note)
    {
        return store.Import(Checked(note), "tester");
    }

    private string BackupOf(MemoryStore store, string name = "memory.backup")
    {
        string file = At("backups", name);
        MemoryBackup.Write(store, file, Passphrase);
        return file;
    }

    /// <summary>Builds a backup file by hand from the documented format, so a test can put anything into it.</summary>
    private string Craft(string name, string json, int iterations = 1000, byte version = 1, string passphrase = Passphrase)
    {
        byte[] salt = MemoryCrypto.RandomBytes(16);
        byte[] master = MemoryCrypto.Pbkdf2(passphrase, salt, iterations, 32);
        byte[] record;
        using (MemoryKeys keys = MemoryCrypto.DeriveKeys(master, salt, 0))
            record = MemoryCrypto.Seal(keys, RecordType.Backup, "backup", 1, Encoding.UTF8.GetBytes(json));

        var file = new byte[25 + record.Length];
        Encoding.ASCII.GetBytes("ALB1").CopyTo(file, 0);
        file[4] = version;
        WriteInt(file, 5, iterations);
        salt.CopyTo(file, 9);
        record.CopyTo(file, 25);
        string path = At("backups", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, file);
        return path;
    }

    private string CraftNotes(string name, params string[] notes)
    {
        return Craft(name, "{\"schema\":1,\"made\":\"2026-12-24T18:30:05Z\",\"notes\":[" + string.Join(",", notes) + "]}");
    }

    private static void WriteInt(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private static int ReadInt(byte[] buffer, int offset)
    {
        return buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24);
    }

    /// <summary>Every folder and every file below a folder, with a fingerprint of each file's content.</summary>
    private static List<string> Snapshot(string folder)
    {
        var lines = new List<string>();
        if (!Directory.Exists(folder)) return lines;
        foreach (string dir in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories)) lines.Add("folder " + dir.Substring(folder.Length));
        using (SHA256 sha = SHA256.Create())
        {
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                lines.Add("file " + file.Substring(folder.Length) + " " + Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(file))));
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    private static bool Holds(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
        {
            int j = 0;
            while (j < needle.Length && haystack[i + j] == needle[j]) j++;
            if (j == needle.Length) return true;
        }
        return false;
    }

    private static string Refusal(TestDelegate action)
    {
        return Assert.Throws<MemoryBackupException>(action).Message;
    }

    private static void AssertReport(RestoreReport report, int added, int updated, int skipped, int refused)
    {
        Assert.IsNotNull(report, "A restore always reports what it did.");
        Assert.AreEqual("added " + added + ", updated " + updated + ", skipped " + skipped + ", refused " + refused,
            "added " + report.Added + ", updated " + report.Updated + ", skipped " + report.Skipped + ", refused " + report.Refused);
    }

    private static string ExportedFile(string folder, string type, string name)
    {
        return Path.Combine(Path.Combine(folder, type), name + ".md");
    }

    // ---- back up and restore: the round trip -----------------------------------------------------------------------------

    [Test]
    public void RoundTrip_EveryNoteArrivesUnchangedInAStoreWithAnotherKey()
    {
        MemoryStore first = Open("first", 0x11);
        Note full = Draft(NoteTypes.Mistake, "Qualify UnityEngine.Debug next to System.Diagnostics",
            "Two namespaces define Debug, so the bare name is ambiguous.", "Write UnityEngine.Debug.Log in such files.\nIt compiles again.");
        full.Tags = new List<string> { "scripting", "errors/compile" };
        full.Triggers = new List<string> { "CS0104" };
        full.Scope = new List<string> { "unity6" };
        full.Links = new List<string> { IdB };
        full.Pinned = true;
        full.Helped = 3;
        full.Wrong = 1;
        full.Recurrences = 2;
        full.Confirmed = Day1.AddMinutes(5);
        full.OriginProject = "0123456789abcdef";
        full.OriginLabel = "SpaceGame";
        full.OriginAi = "claude";
        full.OriginUnity = "6000.3.25f1";
        full.ConfirmSessions = new List<string> { "session-one" };
        full.Extra = new JObject { ["mood"] = "calm", ["later"] = new JObject { ["a"] = 1, ["when"] = "2027-01-01T00:00:00Z" } };
        full = Keep(first, full);
        _now = Day2;
        full.Summary = "Two namespaces define Debug, so the bare name does not compile.";
        full = Keep(first, full);

        Note unconfirmed = Draft(NoteTypes.Technique, "Pool bullets instead of instantiating them", "Frame drops when many bullets spawn.");
        unconfirmed.Source = NoteSource.Agent;
        unconfirmed.Status = NoteStatus.Candidate;
        unconfirmed = Keep(first, unconfirmed);

        Note archived = Keep(first, Draft(NoteTypes.Workflow, "Show a plan before changing three files"));
        Assert.IsTrue(first.SetStatus(archived.Id, NoteStatus.Archived, "tester"));

        Note deleted = Keep(first, Draft(NoteTypes.Plain, "A note that was thrown away"));
        Assert.IsTrue(first.Delete(deleted.Id, "tester"));

        string file = At("backups", "memory.backup");
        Assert.AreEqual(3, MemoryBackup.Write(first, file, Passphrase), "Active, unconfirmed and archived notes go in. A note in the trash does not.");

        MemoryStore second = Open("second", 0x22);
        Assert.AreEqual(StoreState.Empty, second.State, "The second memory starts with no key and no notes.");
        RestoreReport report = MemoryBackup.Restore(second, file, Passphrase, true);
        AssertReport(report, 3, 0, 0, 0);
        Assert.AreEqual("unconfirmed 0, set aside 0, proven False", "unconfirmed " + report.Unconfirmed + ", set aside " + report.SetAside + ", proven " + report.OriginProven,
            "Another memory made this file. The notes keep their state because the user says it is their own backup.");

        Assert.AreEqual(StoreState.Ready, second.State, "Restoring into an empty memory starts it.");
        Assert.AreEqual(3, second.Entries().Count);
        foreach (string id in new[] { full.Id, unconfirmed.Id, archived.Id })
        {
            Note before = first.Read(id), after = second.Read(id);
            Assert.IsNotNull(after, "Every note of the backup must be in the second memory.");
            Assert.AreEqual(before.ToJson(), after.ToJson(), "Every field must arrive as it was, unknown fields included.");
        }
        Assert.IsNull(second.Read(deleted.Id), "A note that was in the trash is not in the backup.");

        Note restored = second.Read(full.Id);
        Assert.AreEqual(2, restored.Rev, "The revision is kept.");
        Assert.AreEqual(Day1, restored.Created, "The day it was made is kept.");
        Assert.AreEqual(Day2, restored.Updated, "The day it was last changed is kept.");
        Assert.AreEqual(NoteStatus.Archived, second.Read(archived.Id).Status);
        Assert.AreEqual(NoteSource.Agent, second.Read(unconfirmed.Id).Source, "Who said it is kept.");
        Assert.AreEqual(NoteStatus.Candidate, second.Read(unconfirmed.Id).Status, "An unconfirmed note stays unconfirmed.");
    }

    [Test]
    public void Write_FileFollowsTheDocumentedFormat()
    {
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Mistake, "Qualify UnityEngine.Debug next to System.Diagnostics"));
        Put(store, Fixed(IdB, NoteTypes.Style, "Keep one namespace import per file"));
        _now = Day2;

        byte[] file = File.ReadAllBytes(BackupOf(store));
        Assert.AreEqual("ALB1", Encoding.ASCII.GetString(file, 0, 4), "The file starts with its own mark.");
        Assert.AreEqual(MemoryBackup.FileVersion, file[4], "Then the format number.");
        Assert.AreEqual(1000, ReadInt(file, 5), "Then the number of rounds, lowest byte first.");

        // Then 16 bytes of salt and one sealed record. Open it here with nothing but the documented steps.
        byte[] salt = file.Skip(9).Take(16).ToArray();
        byte[] record = file.Skip(25).ToArray();
        byte[] master = MemoryCrypto.Pbkdf2(Passphrase, salt, 1000, 32);
        using (MemoryKeys keys = MemoryCrypto.DeriveKeys(master, salt, 0))
        {
            SealedHeader header;
            byte[] plain = MemoryCrypto.Open(keys, record, RecordType.Backup, "backup", out header);
            Assert.AreEqual(1UL, header.Revision);
            Assert.AreEqual(0u, header.KeyId);

            JObject content = MemoryJson.ParseObject(Encoding.UTF8.GetString(plain));
            Assert.AreEqual(1, (int)content["schema"]);
            Assert.AreEqual("2026-12-25T09:00:00Z", (string)content["made"], "The time the backup was made.");
            Assert.AreEqual(store.StoreId, (string)content["store"], "The memory that made it.");
            const string start = ",\"proof\":\"";
            string text = Encoding.UTF8.GetString(plain);
            int proof = text.LastIndexOf(start, StringComparison.Ordinal);
            string expected = string.Concat(store.OriginProof(Encoding.UTF8.GetBytes(text.Substring(0, proof))).Select(b => b.ToString("x2")).ToArray());
            Assert.AreEqual(expected + "\"}", text.Substring(proof + start.Length), "The proof comes last and covers every byte in front of it.");
            var notes = (JArray)content["notes"];
            Assert.AreEqual(2, notes.Count);
            var byId = notes.Cast<JObject>().ToDictionary(n => (string)n["id"], n => n.ToString(Formatting.None));
            Assert.AreEqual(store.Read(IdK).ToJson(), byId[IdK], "Each note is in the file as its own JSON object.");
            Assert.AreEqual(store.Read(IdB).ToJson(), byId[IdB]);
        }
    }

    [Test]
    public void Write_TwoBackupsOfTheSameNotesShareNoBytesOfSaltOrContent()
    {
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Plain, "URP 17 moved renderer features to Render Graph"));
        byte[] one = File.ReadAllBytes(BackupOf(store, "one.backup"));
        byte[] two = File.ReadAllBytes(BackupOf(store, "two.backup"));
        Assert.AreEqual(one.Length, two.Length);
        CollectionAssert.AreNotEqual(one.Skip(9).Take(16).ToArray(), two.Skip(9).Take(16).ToArray(), "Every backup gets a new salt.");
        CollectionAssert.AreNotEqual(one.Skip(25 + 56).ToArray(), two.Skip(25 + 56).ToArray(), "So the encrypted content differs too.");
    }

    [Test]
    public void Write_LeavesNoReadableNoteTextInTheFile()
    {
        MemoryStore store = Open("first");
        Note note = Fixed(IdK, NoteTypes.Technique, "Zeppelin docking uses a spring joint", "Marmalade harbour scene", "The purple walrus pattern keeps the rope stable.");
        note.Tags = new List<string> { "quokka" };
        note.Triggers = new List<string> { "XYLOPHONE9001" };
        Put(store, note);

        byte[] file = File.ReadAllBytes(BackupOf(store));
        foreach (string phrase in new[] { "Zeppelin", "Marmalade", "purple walrus", "quokka", "XYLOPHONE9001", IdK, "notes", "title" })
        {
            Assert.IsFalse(Holds(file, Encoding.UTF8.GetBytes(phrase)), "The backup file must not hold readable text: " + phrase);
            Assert.IsFalse(Holds(file, Encoding.Unicode.GetBytes(phrase)), "The backup file must not hold readable text in any encoding: " + phrase);
        }
    }

    [Test]
    public void Write_OverAnOlderBackupReplacesIt()
    {
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Plain, "The first note"));
        string file = BackupOf(store);
        Put(store, Fixed(IdB, NoteTypes.Plain, "The second note"));
        Assert.AreEqual(2, MemoryBackup.Write(store, file, Passphrase));

        AssertReport(MemoryBackup.Restore(Open("second", 2), file, Passphrase), 2, 0, 0, 0);
        CollectionAssert.AreEqual(new[] { "memory.backup" }, Directory.GetFiles(At("backups")).Select(Path.GetFileName).ToArray(), "No temporary file is left beside the backup.");
    }

    [Test]
    public void Write_UsesTheRealNumberOfRoundsWhenNoTestNumberIsSet()
    {
        MemoryBackup.IterationsForTests = 0;
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Plain, "A note behind the real number of rounds"));

        byte[] file = File.ReadAllBytes(BackupOf(store));
        Assert.AreEqual(210000, MemoryBackup.Iterations);
        Assert.AreEqual(MemoryBackup.Iterations, ReadInt(file, 5), "Outside the tests a backup is made with the full number of rounds.");
    }

    // ---- passphrase ----------------------------------------------------------------------------------------------------

    [TestCase(null)]
    [TestCase("")]
    [TestCase("1234567")]
    [TestCase("       ")]
    public void Write_ShortPassphraseIsRefusedAndNothingIsWritten(string passphrase)
    {
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Plain, "A note that wants a good passphrase"));
        string file = At("backups", "memory.backup");
        Assert.AreEqual("Choose a passphrase of at least 8 characters.", Refusal(() => MemoryBackup.Write(store, file, passphrase)));
        Assert.IsFalse(File.Exists(file), "A refused backup writes no file.");
    }

    [Test]
    public void Write_PassphraseOfEightCharactersIsEnough()
    {
        Assert.AreEqual(8, MemoryBackup.MinPassphrase);
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Plain, "A note behind eight characters"));
        string file = At("backups", "memory.backup");
        Assert.AreEqual(1, MemoryBackup.Write(store, file, "12345678"));
        AssertReport(MemoryBackup.Restore(Open("second", 2), file, "12345678"), 1, 0, 0, 0);
    }

    [TestCase("nine green kitez")]
    [TestCase("Nine green kites")]
    [TestCase("nine green kites ")]
    [TestCase("")]
    [TestCase(null)]
    public void Restore_WrongPassphraseIsRefusedAndNothingIsRestored(string wrong)
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note behind the right passphrase"));
        string file = BackupOf(first);

        MemoryStore second = Open("second", 2);
        Assert.AreEqual("That passphrase does not open this backup, or the file is damaged.", Refusal(() => MemoryBackup.Restore(second, file, wrong)));
        Assert.AreEqual(StoreState.Empty, second.State, "Nothing may be restored with a wrong passphrase.");
        Assert.IsFalse(Directory.Exists(second.Folder), "The empty memory must not even be started.");
    }

    // ---- damaged and foreign files -------------------------------------------------------------------------------------

    [Test]
    public void Restore_OneFlippedBitAnywhereInTheFileIsNoticed()
    {
        MemoryBackup.IterationsForTests = 10;   // hundreds of tries: keep every one of them short
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note in a file that gets damaged", "", "One bit is enough to refuse the whole file."));
        byte[] good = File.ReadAllBytes(BackupOf(first));
        Assert.AreEqual(1, MemoryBackup.OpenBackup(good, Passphrase).Count, "The undamaged bytes open.");

        // Every position, without a file: a new file for each of them would spend seconds in the virus scanner.
        for (int i = 0; i < good.Length; i++)
        {
            byte[] bytes = (byte[])good.Clone();
            bytes[i] ^= (byte)(1 << (i % 8));
            Assert.AreEqual(SaidAboutDamageAt(i), Refusal(() => MemoryBackup.OpenBackup(bytes, Passphrase)),
                "A changed byte at position " + i + " of " + good.Length + " must be refused in plain words.");
        }

        // The same through real files, with a position in every part of the file.
        MemoryStore second = Open("second", 2);
        string damaged = At("backups", "damaged.backup");
        foreach (int i in new[] { 0, 3, 4, 5, 9, 24, 25, 28, 37, 80, 81, good.Length / 2, good.Length - 33, good.Length - 32, good.Length - 1 })
        {
            byte[] bytes = (byte[])good.Clone();
            bytes[i] ^= 0x10;
            File.WriteAllBytes(damaged, bytes);
            Assert.AreEqual(SaidAboutDamageAt(i), Refusal(() => MemoryBackup.Restore(second, damaged, Passphrase)),
                "A file with a changed byte at position " + i + " of " + good.Length + " must be refused in plain words.");
        }
        Assert.AreEqual(StoreState.Empty, second.State, "No damaged file may bring a note in.");

        File.WriteAllBytes(damaged, good);
        AssertReport(MemoryBackup.Restore(second, damaged, Passphrase), 1, 0, 0, 0);
    }

    /// <summary>The mark says what the file is, the next byte which Agen-Link made it. Any other change looks like a wrong passphrase.</summary>
    private static string SaidAboutDamageAt(int position)
    {
        return position < 4 ? "This is not an Agen-Link memory backup."
            : position == 4 ? "This backup was made by a newer Agen-Link."
            : "That passphrase does not open this backup, or the file is damaged.";
    }

    [Test]
    public void Restore_CutOffOrLengthenedFileIsRefused()
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note in a file that gets cut off"));
        byte[] good = File.ReadAllBytes(BackupOf(first));
        MemoryStore second = Open("second", 2);
        string cut = At("backups", "cut.backup");

        foreach (int length in new[] { 0, 1, 3, 4, 5, 9, 24, 25, 26, 80, 81, 120, good.Length - 33, good.Length - 16, good.Length - 1 })
        {
            File.WriteAllBytes(cut, good.Take(length).ToArray());
            string expected = length < 4 ? "This is not an Agen-Link memory backup." : "That passphrase does not open this backup, or the file is damaged.";
            Assert.AreEqual(expected, Refusal(() => MemoryBackup.Restore(second, cut, Passphrase)), "A file cut to " + length + " bytes must be refused.");
        }

        File.WriteAllBytes(cut, good.Concat(new byte[16]).ToArray());
        Assert.AreEqual("That passphrase does not open this backup, or the file is damaged.", Refusal(() => MemoryBackup.Restore(second, cut, Passphrase)), "Bytes added at the end must be refused.");
        Assert.AreEqual(StoreState.Empty, second.State);
    }

    [Test]
    public void Restore_FileThatIsNotABackupIsRefused()
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note in a real backup"));
        MemoryStore second = Open("second", 2);
        const string notOurs = "This is not an Agen-Link memory backup.";

        string zeros = At("backups", "zeros.backup");
        Directory.CreateDirectory(Path.GetDirectoryName(zeros));
        File.WriteAllBytes(zeros, new byte[4096]);
        Assert.AreEqual(notOurs, Refusal(() => MemoryBackup.Restore(second, zeros, Passphrase)), "A file of zeros.");

        string text = At("backups", "notes.txt");
        WriteText(text, "Just some text that somebody picked by mistake. It is long enough to look like a file with content.");
        Assert.AreEqual(notOurs, Refusal(() => MemoryBackup.Restore(second, text, Passphrase)), "A text file.");

        // A file of the memory itself (a sealed note) is not a backup either.
        using (MemoryKeys keys = MemoryCrypto.DeriveKeys(new byte[32], new byte[16], 1))
            File.WriteAllBytes(zeros, MemoryCrypto.Seal(keys, RecordType.Note, IdK, 1, new byte[64]));
        Assert.AreEqual(notOurs, Refusal(() => MemoryBackup.Restore(second, zeros, Passphrase)), "A note file of the memory.");

        Assert.AreEqual("The backup file was not found.", Refusal(() => MemoryBackup.Restore(second, At("backups", "missing.backup"), Passphrase)));
        Assert.AreEqual("Choose a backup file, not a folder.", Refusal(() => MemoryBackup.Restore(second, At("backups"), Passphrase)));
        Assert.AreEqual("Choose the backup file to restore.", Refusal(() => MemoryBackup.Restore(second, "  ", Passphrase)));
        Assert.AreEqual(StoreState.Empty, second.State);
    }

    [Test]
    public void Restore_BackupWithAHigherFormatNumberIsRefused()
    {
        MemoryStore second = Open("second", 2);
        string note = Fixed(IdK, NoteTypes.Plain, "A note from the future").ToJson();
        const string json = "{\"schema\":1,\"made\":\"2026-12-24T18:30:05Z\",\"notes\":[";

        foreach (byte version in new byte[] { 2, 3, 200, 255 })
            Assert.AreEqual("This backup was made by a newer Agen-Link.", Refusal(() => MemoryBackup.Restore(second, Craft("newer.backup", json + note + "]}", 1000, version), Passphrase)), "Format number " + version);

        Assert.AreEqual("That passphrase does not open this backup, or the file is damaged.", Refusal(() => MemoryBackup.Restore(second, Craft("zero.backup", json + note + "]}", 1000, 0), Passphrase)),
            "There never was a format number 0.");

        // The content has a format number of its own.
        string newerContent = Craft("content.backup", "{\"schema\":2,\"made\":\"2026-12-24T18:30:05Z\",\"notes\":[" + note + "]}");
        Assert.AreEqual("This backup was made by a newer Agen-Link.", Refusal(() => MemoryBackup.Restore(second, newerContent, Passphrase)));
        Assert.AreEqual(StoreState.Empty, second.State);
    }

    [Test]
    public void Restore_ContentThatIsNotAListOfNotesIsRefused()
    {
        MemoryStore second = Open("second", 2);
        const string damaged = "That passphrase does not open this backup, or the file is damaged.";
        foreach (string json in new[] { "", "not json at all", "[1,2,3]", "{\"schema\":1}", "{\"schema\":1,\"notes\":{}}", "{\"notes\":[]}", "{\"schema\":\"1\",\"notes\":[]}", "{\"schema\":1,\"notes\":[]} trailing" })
            Assert.AreEqual(damaged, Refusal(() => MemoryBackup.Restore(second, Craft("odd.backup", json), Passphrase)), "Content: " + json);
        Assert.AreEqual(StoreState.Empty, second.State);
    }

    [Test]
    public void Restore_AbsurdNumbersOfRoundsAreRefusedAtOnce()
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note behind a hostile number"));
        byte[] good = File.ReadAllBytes(BackupOf(first));
        MemoryStore second = Open("second", 2);
        string hostile = At("backups", "hostile.backup");

        MemoryBackup.IterationsForTests = 0;   // the limits of real use
        Assert.AreEqual(10000, MemoryBackup.MinIterations);
        Assert.AreEqual(1000000, MemoryBackup.MaxIterations);
        Stopwatch watch = Stopwatch.StartNew();
        foreach (int rounds in new[] { 0, 1, 1000, 9999, 1000001, 5000000,100000000, int.MaxValue, -1, int.MinValue })
        {
            byte[] bytes = (byte[])good.Clone();
            WriteInt(bytes, 5, rounds);
            File.WriteAllBytes(hostile, bytes);
            Assert.AreEqual("That passphrase does not open this backup, or the file is damaged.", Refusal(() => MemoryBackup.Restore(second, hostile, Passphrase)), rounds + " rounds must be refused.");
        }
        // The work for these files together would take many minutes, so this limit holds on a busy machine too.
        Assert.Less(watch.ElapsedMilliseconds, 5000, "A hostile number of rounds must be refused without doing the work.");
        Assert.AreEqual(StoreState.Empty, second.State);
    }

    [Test]
    public void Restore_LowestAllowedNumberOfRoundsIsAccepted_AndTheTestNumberIsNotInRealUse()
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note behind ten thousand rounds"));
        string testFile = BackupOf(first, "thousand.backup");
        MemoryBackup.IterationsForTests = 10000;
        string lowest = BackupOf(first, "lowest.backup");
        Assert.AreEqual(10000, ReadInt(File.ReadAllBytes(lowest), 5));

        MemoryBackup.IterationsForTests = 0;
        MemoryStore second = Open("second", 2);
        Assert.AreEqual("That passphrase does not open this backup, or the file is damaged.", Refusal(() => MemoryBackup.Restore(second, testFile, Passphrase)),
            "A file with 1,000 rounds is only accepted while the tests ask for it.");
        AssertReport(MemoryBackup.Restore(second, lowest, Passphrase), 1, 0, 0, 0);
    }

    // ---- restore: merging ------------------------------------------------------------------------------------------------

    [Test]
    public void Restore_AddsWhatIsMissingAndLeavesOtherNotesAlone()
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note from the old PC"));
        Put(first, Fixed(IdB, NoteTypes.Style, "Another note from the old PC"));
        string file = BackupOf(first);

        MemoryStore second = Open("second", 2);
        Put(second, Fixed(IdC, NoteTypes.Workflow, "A note that only the new PC has"));
        string mine = second.Read(IdC).ToJson();

        AssertReport(MemoryBackup.Restore(second, file, Passphrase), 2, 0, 0, 0);
        Assert.AreEqual(3, second.Entries().Count, "A restore adds to the memory. It never empties it first.");
        Assert.AreEqual(mine, second.Read(IdC).ToJson(), "A note that is not in the backup stays as it is.");
        Assert.AreEqual(0, second.History(IdC).Count);
    }

    [Test]
    public void Restore_NewerNoteInTheFileWins_AndTheOldVersionGoesToHistory()
    {
        MemoryStore first = Open("first");
        Note note = Keep(first, Draft(NoteTypes.Plain, "Version one"));
        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, BackupOf(first, "one.backup"), Passphrase), 1, 0, 0, 0);

        // The new PC changes the note; later the old PC changes it twice more.
        _now = Day1.AddHours(1);
        Note here = second.Read(note.Id);
        here.Title = "Version two, changed on the new PC";
        Keep(second, here);
        _now = Day1.AddHours(2);
        note.Title = "Version two, changed on the old PC";
        note = Keep(first, note);
        _now = Day1.AddHours(3);
        note.Title = "Version three, changed on the old PC";
        note = Keep(first, note);
        Assert.AreEqual(3, note.Rev);

        RestoreReport report = MemoryBackup.Restore(second, BackupOf(first, "three.backup"), Passphrase, true);
        AssertReport(report, 0, 1, 0, 0);
        Note now = second.Read(note.Id);
        Assert.AreEqual("Version three, changed on the old PC", now.Title, "The version that was changed last wins.");
        Assert.AreEqual(0, report.Unconfirmed);
        Assert.AreEqual(NoteStatus.Active, now.Status, "The user says it is their own backup, so the note keeps its state.");
        Assert.AreEqual(NoteSource.User, now.Source);
        Assert.AreEqual(3, now.Rev);
        Assert.AreEqual(Day1.AddHours(3), now.Updated);

        List<string> earlier = second.History(note.Id).Select(h => second.ReadHistory(note.Id, h.Rev).Title).ToList();
        CollectionAssert.Contains(earlier, "Version two, changed on the new PC", "The version that lost must be kept in the note's history.");
    }

    [Test]
    public void Restore_OlderOrEqualNoteInTheFileIsSkipped()
    {
        MemoryStore first = Open("first");
        Note note = Keep(first, Draft(NoteTypes.Plain, "Version one"));
        string file = BackupOf(first);
        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, file, Passphrase), 1, 0, 0, 0);

        _now = Day1.AddHours(1);
        Note here = second.Read(note.Id);
        here.Title = "Version two, changed on the new PC";
        Keep(second, here);
        string mine = second.Read(note.Id).ToJson();
        int history = second.History(note.Id).Count;

        AssertReport(MemoryBackup.Restore(second, file, Passphrase, true), 0, 0, 1, 0);
        Assert.AreEqual(mine, second.Read(note.Id).ToJson(), "An older version in the backup must not replace a newer note.");
        Assert.AreEqual(history, second.History(note.Id).Count, "Nothing was written, so nothing went to history.");
    }

    [Test]
    public void Restore_NoteInThisPcsTrashStaysDeleted()
    {
        MemoryStore first = Open("first");
        Note thrownAway = Keep(first, Draft(NoteTypes.Plain, "A note the user deletes on the new PC"));
        Note kept = Keep(first, Draft(NoteTypes.Plain, "A note the user keeps"));
        string file = BackupOf(first);
        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, file, Passphrase), 2, 0, 0, 0);

        Assert.IsTrue(second.Delete(thrownAway.Id, "tester"));
        _now = Day2;   // even a backup made later must not bring it back
        Note changed = first.Read(thrownAway.Id);
        changed.Summary = "Changed on the old PC after the backup.";
        Keep(first, changed);

        // The kept note came in unconfirmed and gets its approval back, now that the user says whose backup it is.
        RestoreReport later = MemoryBackup.Restore(second, BackupOf(first, "later.backup"), Passphrase, true);
        AssertReport(later, 0, 1, 0, 0);
        Assert.AreEqual(1, later.InTrash);
        Assert.IsNull(second.Read(thrownAway.Id), "A note in this PC's trash stays deleted.");
        CollectionAssert.AreEqual(new[] { kept.Id }, second.Entries().Select(e => e.Id).ToArray());
        CollectionAssert.AreEqual(new[] { thrownAway.Id }, second.Trash().Select(t => t.Id).ToArray(), "It is still in the trash, where the user can bring it back.");
    }

    [Test]
    public void Restore_TheSameFileTwiceChangesNothingTheSecondTime()
    {
        MemoryStore first = Open("first");
        Note a = Keep(first, Draft(NoteTypes.Plain, "The first of three notes"));
        Note b = Keep(first, Draft(NoteTypes.Style, "The second of three notes"));
        // This one is saved without the scrubber, so the restore has to clean it.
        Note c = first.Save(Draft(NoteTypes.Plain, "The third of three notes", "", "For the store build the keystore password is hunter2."), "tester");
        string file = BackupOf(first);

        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, file, Passphrase, true), 3, 0, 0, 0);
        var ids = new[] { a.Id, b.Id, c.Id };
        List<string> before = ids.Select(id => second.Read(id).ToJson() + " history " + second.History(id).Count).ToList();
        List<string> notesBefore = Snapshot(Path.Combine(second.Folder, "notes"));

        _now = Day2;
        AssertReport(MemoryBackup.Restore(second, file, Passphrase, true), 0, 0, 3, 0);
        CollectionAssert.AreEqual(before, ids.Select(id => second.Read(id).ToJson() + " history " + second.History(id).Count).ToList(), "The second restore must change no note.");
        CollectionAssert.AreEqual(notesBefore, Snapshot(Path.Combine(second.Folder, "notes")), "The note files must be untouched.");
        Assert.AreEqual(3, second.Entries().Count);
    }

    [Test]
    public void Restore_SameNoteTwiceInOneFile_TheNewerOneStays()
    {
        Note older = Fixed(IdK, NoteTypes.Plain, "The older copy");
        Note newer = Fixed(IdK, NoteTypes.Plain, "The newer copy");
        newer.Rev = 2;
        newer.Updated = Day2;
        _now = Day2;
        MemoryStore second = Open("second", 2);

        AssertReport(MemoryBackup.Restore(second, CraftNotes("twice.backup", Checked(older).ToJson(), Checked(newer).ToJson(), Checked(older).ToJson()), Passphrase, true), 1, 1, 1, 0);
        Assert.AreEqual("The newer copy", second.Read(IdK).Title);
        Assert.AreEqual(1, second.Entries().Count);
    }

    // ---- restore: rules and secrets ----------------------------------------------------------------------------------------

    [Test]
    public void Restore_NoteHoldingAPasswordComesInWithoutIt()
    {
        MemoryStore first = Open("first");
        // Saved straight into the store, as an older version without this scrubber rule could have done.
        Note leaky = first.Save(Draft(NoteTypes.Workflow, "Sign the Android build with the release keystore", "", "Point Player Settings at the release keystore. The keystore password is hunter2."), "tester");
        Assert.IsTrue(first.Read(leaky.Id).Body.Contains("hunter2"), "The test needs a note that really holds the password.");
        string file = BackupOf(first);

        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, file, Passphrase), 1, 0, 0, 0);
        Note clean = second.Read(leaky.Id);
        Assert.AreEqual("Point Player Settings at the release keystore. The keystore password is [removed: password].", clean.Body);
        Assert.IsFalse(clean.ToJson().Contains("hunter2"), "No field of the restored note may hold the password.");
        Assert.AreEqual(SecretScrubber.Version, clean.Scrub, "The note is marked as checked by this scrubber.");
        Assert.AreEqual(leaky.Rev, clean.Rev);
        Assert.AreEqual(leaky.Updated, clean.Updated);
    }

    [Test]
    public void Restore_NoteTheScrubberOrTheRulesRefuseIsCountedAndLeftOut()
    {
        MemoryStore first = Open("first");
        string filler = " This sentence only makes the note long enough, so the secrets stay a small part of it.";
        Note threeSecrets = first.Save(Draft(NoteTypes.Plain, "Three secrets in one note", "",
            "wifi pw is Summer2026! and the keystore password is hunter2 and the admin password is Tr0ub4dor." + filler + filler), "tester");
        Note keyBlock = first.Save(Draft(NoteTypes.Plain, "A pasted key", "", string.Concat("-----BEGIN RSA ", "PRIVATE", " KEY-----") + " and then many letters"), "tester");
        Note tooLong = first.Save(Draft(NoteTypes.Plain, new string('t', NoteRules.MaxTitle + 1)), "tester");
        Note fine = Keep(first, Draft(NoteTypes.Plain, "A note with nothing wrong"));
        string file = BackupOf(first);

        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, file, Passphrase), 1, 0, 0, 3);
        CollectionAssert.AreEqual(new[] { fine.Id }, second.Entries().Select(e => e.Id).ToArray(), "Only the clean note comes in.");
        foreach (Note refused in new[] { threeSecrets, keyBlock, tooLong })
            Assert.IsNull(second.Read(refused.Id), "A refused note must not be stored.");
    }

    [Test]
    public void Restore_EntriesThatAreNotNotesAreRefused_TheRestStillComesIn()
    {
        string good = Checked(Fixed(IdK, NoteTypes.Plain, "A real note between odd entries")).ToJson();
        string noId = "{\"schema\":1,\"type\":\"note\",\"title\":\"No id\"}";
        string badId = "{\"schema\":1,\"id\":\"../../evil\",\"type\":\"note\",\"title\":\"A path as id\"}";
        string badType = "{\"schema\":1,\"id\":\"" + IdB + "\",\"type\":\"recipe\",\"title\":\"A type nobody knows\"}";
        MemoryStore second = Open("second", 2);

        AssertReport(MemoryBackup.Restore(second, CraftNotes("odd.backup", "42", "\"text\"", "null", "[]", noId, good, badId, badType), Passphrase), 1, 0, 0, 7);
        CollectionAssert.AreEqual(new[] { IdK }, second.Entries().Select(e => e.Id).ToArray());
    }

    [Test]
    public void Restore_CleansANoteTheWayEveryWriteDoes()
    {
        Note untidy = Fixed(IdK, NoteTypes.Plain, "  A   title with\ttoo much   space  ");
        untidy.Tags = new List<string> { "Rendering", "rendering", "URP Lighting" };
        MemoryStore second = Open("second", 2);

        AssertReport(MemoryBackup.Restore(second, CraftNotes("untidy.backup", untidy.ToJson()), Passphrase), 1, 0, 0, 0);
        Note clean = second.Read(IdK);
        Assert.AreEqual("A title with too much space", clean.Title);
        CollectionAssert.AreEqual(new[] { "rendering", "urp-lighting" }, clean.Tags);
    }

    [Test]
    public void Restore_NoteOfANewerAgenLink_IsTakenOnlyFromTheUsersOwnBackup_AndNeverPinned()
    {
        // A note of a newer version that passes every check of this one is taken whole, with two exceptions: this version
        // could not take a pin away again, and a number of scrubber rules it does not know would let the note skip checks.
        JObject o = MemoryJson.ParseObject(Checked(Fixed(IdK, NoteTypes.Style, "A note with a field of tomorrow")).ToJson());
        o["schema"] = Note.CurrentSchema + 1;
        o["scrub"] = SecretScrubber.Version;
        o["mood"] = "calm";
        string calm = o.ToString(Formatting.None);
        o["scrub"] = int.MaxValue;
        o["pinned"] = true;
        o["id"] = IdB;
        string pinned = o.ToString(Formatting.None);
        string file = CraftNotes("newer-note.backup", calm, pinned);

        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, file, Passphrase), 0, 0, 0, 2);
        Assert.AreEqual(StoreState.Empty, second.State, "Nobody said whose file this is, and an empty memory does not say it either.");

        AssertReport(MemoryBackup.Restore(second, file, Passphrase, true), 2, 0, 0, 0);
        Note stored = second.Read(IdK);
        Assert.IsTrue(stored.IsNewer);
        Assert.AreEqual(Note.FromJson(calm).ToJson(), stored.ToJson(), "Nothing else in a newer note is changed.");
        Note rule = second.Read(IdB);
        Assert.IsFalse(rule.Pinned, "A pin that this version cannot take away must not come in.");
        Assert.AreEqual(0, rule.Scrub, "A rule number this version does not know must not stand for a check.");
        Assert.AreEqual("calm", (string)rule.Extra["mood"]);
    }

    [Test]
    public void Restore_BackupThatDoesNotFitIsRefusedBeforeAnyNoteComesIn()
    {
        var notes = new List<string>();
        var ids = new HashSet<string>();
        while (notes.Count < MemoryStore.MaxNotes + 1)
        {
            string id = Note.NewId();
            if (ids.Add(id)) notes.Add(Fixed(id, NoteTypes.Plain, "Note number " + notes.Count).ToJson());
        }
        MemoryStore second = Open("second", 2);

        StringAssert.Contains("3,000 notes", Refusal(() => MemoryBackup.Restore(second, CraftNotes("huge.backup", notes.ToArray()), Passphrase)));
        Assert.AreEqual(StoreState.Empty, second.State, "A backup that does not fit must not be restored in part.");

        // As many as fit into an empty memory do not fit into one that already holds a note, unless it is one of them.
        notes.RemoveAt(notes.Count - 1);
        Put(second, Fixed(IdK, NoteTypes.Plain, "A note that was here first"));
        StringAssert.Contains("3,000 notes", Refusal(() => MemoryBackup.Restore(second, CraftNotes("full.backup", notes.ToArray()), Passphrase)));
        Assert.AreEqual(1, second.Entries().Count);
    }

    [Test]
    public void Restore_CountsTheNotesOfAHugeFileBeforeItChecksThem()
    {
        // The scrubber asks for the name of the PC whenever it checks a note, so this counts the checks.
        int asked = 0;
        SecretScrubber.MachineName = () => { asked++; return "BUILDBOX7"; };
        string note = Fixed(IdK, NoteTypes.Plain, "One note, written many times").ToJson();
        MemoryStore second = Open("second", 2);
        AssertReport(MemoryBackup.Restore(second, CraftNotes("one.backup", note), Passphrase), 1, 0, 0, 0);
        Assert.Greater(asked, 0, "The test needs to see the checks.");

        asked = 0;
        string file = CraftNotes("huge.backup", Enumerable.Repeat(note, 20000).ToArray());
        StringAssert.Contains("3,000 notes", Refusal(() => MemoryBackup.Restore(second, file, Passphrase)));
        Assert.AreEqual(0, asked, "A file with too many notes must be refused before one of them is checked.");
    }

    // ---- states of the memory ----------------------------------------------------------------------------------------------

    /// <summary>A memory whose notes are there but whose key file is gone: it cannot be opened.</summary>
    private MemoryStore Locked(string name)
    {
        MemoryStore healthy = Open(name, 7);
        Put(healthy, Fixed(IdE, NoteTypes.Plain, "A note nobody can open any more"));
        healthy.Dispose();
        File.Delete(Path.Combine(healthy.Folder, KeyFileName));
        File.Delete(Path.Combine(healthy.Folder, "keyring.bak"));
        MemoryStore locked = Open(name, 7);
        Assert.AreEqual(StoreState.Locked, locked.State, "The test needs a locked memory.");
        return locked;
    }

    [Test]
    public void Restore_IntoALockedMemoryIsRefusedAndChangesNothing()
    {
        MemoryStore first = Open("first");
        Put(first, Fixed(IdK, NoteTypes.Plain, "A note in a good backup"));
        string file = BackupOf(first);

        MemoryStore locked = Locked("locked");
        List<string> before = Snapshot(locked.Folder);
        Assert.AreEqual("Start a new memory first, then restore.", Refusal(() => MemoryBackup.Restore(locked, file, Passphrase)));
        Assert.AreEqual("Start a new memory first, then restore.", Refusal(() => MemoryBackup.Restore(locked, At("backups", "missing.backup"), "wrong")),
            "The state of the memory is checked before the file is even looked at.");
        CollectionAssert.AreEqual(before, Snapshot(locked.Folder), "A locked memory must stay byte for byte as it was.");
        Assert.AreEqual(StoreState.Locked, locked.State);
    }

    [Test]
    public void Write_AndExport_FromALockedMemoryAreRefusedAndChangeNothing()
    {
        MemoryStore locked = Locked("locked");
        List<string> before = Snapshot(locked.Folder);
        string file = At("backups", "memory.backup");
        string folder = At("readable");

        StringAssert.Contains("locked", Refusal(() => MemoryBackup.Write(locked, file, Passphrase)));
        StringAssert.Contains("locked", Refusal(() => MemoryBackup.ExportReadable(locked, folder, null)));
        Assert.IsFalse(File.Exists(file));
        Assert.IsFalse(Directory.Exists(folder));
        CollectionAssert.AreEqual(before, Snapshot(locked.Folder));
    }

    [Test]
    public void Write_AndExport_WithNoNotesAreRefused()
    {
        MemoryStore empty = Open("empty");
        string file = At("backups", "memory.backup");
        string folder = At("readable");
        Assert.AreEqual("There are no notes to back up yet.", Refusal(() => MemoryBackup.Write(empty, file, Passphrase)));
        Assert.AreEqual("There are no notes to export yet.", Refusal(() => MemoryBackup.ExportReadable(empty, folder, null)));

        // A started memory whose only note is in the trash has nothing to copy either.
        Note only = Keep(empty, Draft(NoteTypes.Plain, "The only note, soon in the trash"));
        Assert.IsTrue(empty.Delete(only.Id, "tester"));
        Assert.AreEqual("There are no notes to back up yet.", Refusal(() => MemoryBackup.Write(empty, file, Passphrase)));
        Assert.AreEqual("There are no notes to export yet.", Refusal(() => MemoryBackup.ExportReadable(empty, folder, null)));
        Assert.IsFalse(File.Exists(file), "An empty backup could replace a good one, so none is written.");
        Assert.IsFalse(Directory.Exists(folder));
    }

    // ---- where a backup may go -----------------------------------------------------------------------------------------------

    /// <summary>A folder that looks like a Unity project.</summary>
    private string UnityProject(string name)
    {
        Folder(name, "Assets");
        Folder(name, "ProjectSettings");
        return At(name);
    }

    [Test]
    public void CheckDestination_RefusesAPlaceInsideAProjectOrARepository()
    {
        string game = UnityProject("Game");
        string other = UnityProject("Other");
        Folder("Repo", ".git");
        WriteText(At("Tree", ".git"), "gitdir: ../elsewhere/worktrees/tree\n");
        Folder("Free");

        Assert.AreEqual(MemoryBackup.InsideThisProject, MemoryBackup.CheckDestination(Path.Combine(game, "memory.backup"), game).Problem, "The open project itself.");
        Assert.AreEqual(MemoryBackup.InsideThisProject, MemoryBackup.CheckDestination(Path.Combine(game, "Assets", "Docs", "memory.backup"), game).Problem, "Deep inside the open project.");
        Assert.AreEqual(MemoryBackup.InsideThisProject, MemoryBackup.CheckDestination(At("Plain", "sub", "memory.backup"), At("Plain")).Problem, "A project folder that does not look like one yet.");
        Assert.AreEqual(MemoryBackup.InsideAUnityProject, MemoryBackup.CheckDestination(Path.Combine(other, "Library", "x", "memory.backup"), game).Problem, "Another Unity project.");
        Assert.AreEqual(MemoryBackup.InsideAUnityProject, MemoryBackup.CheckDestination(Path.Combine(game, "memory.backup"), null).Problem, "A Unity project is known by its folders.");
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, MemoryBackup.CheckDestination(At("Repo", "memory.backup"), game).Problem, "The top of a repository.");
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, MemoryBackup.CheckDestination(At("Repo", "1", "2", "3", "4", "5", "6", "7", "8", "9", "memory.backup"), game).Problem, "However deep inside a repository.");
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, MemoryBackup.CheckDestination(At("Tree", "docs", "memory.backup"), game).Problem, "A work tree, where .git is a file.");

        foreach (string bad in new[] { null, "", "   " })
            Assert.IsFalse(MemoryBackup.CheckDestination(bad, game).Ok, "No place at all is not a good place.");

        RuleResult free = MemoryBackup.CheckDestination(At("Free", "memory.backup"), game);
        Assert.IsTrue(free.Ok, free.Problem);
        Assert.IsNull(free.Problem);
        Assert.IsTrue(MemoryBackup.CheckDestination(At("Free", "new folder", "memory.backup"), null).Ok, "A folder that does not exist yet is fine.");
        Assert.IsTrue(MemoryBackup.CheckDestination(At("Game2", "memory.backup"), game).Ok, "A folder that only starts with the project's name is another folder.");
    }

    [Test]
    public void Write_RefusesAPlaceInsideTheMemoryAProjectOrARepository()
    {
        MemoryStore store = Open("first");
        Put(store, Fixed(IdK, NoteTypes.Plain, "A note that must not be backed up into the wrong place"));
        string game = UnityProject("Game");
        Folder("Repo", ".git");
        List<string> memoryBefore = Snapshot(store.Folder);

        Assert.AreEqual(MemoryBackup.InsideTheMemory, Refusal(() => MemoryBackup.Write(store, Path.Combine(store.Folder, "memory.backup"), Passphrase)));
        Assert.AreEqual(MemoryBackup.InsideTheMemory, Refusal(() => MemoryBackup.Write(store, Path.Combine(store.Folder, "notes", "deeper", "memory.backup"), Passphrase)));
        Assert.AreEqual(MemoryBackup.InsideAUnityProject, Refusal(() => MemoryBackup.Write(store, Path.Combine(game, "Assets", "memory.backup"), Passphrase)));
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, Refusal(() => MemoryBackup.Write(store, At("Repo", "docs", "memory.backup"), Passphrase)));
        Assert.AreEqual("Choose a file name for the backup, not a folder.", Refusal(() => MemoryBackup.Write(store, Folder("Free"), Passphrase)));
        Assert.AreEqual("Choose where to save the backup.", Refusal(() => MemoryBackup.Write(store, " ", Passphrase)));

        CollectionAssert.AreEqual(memoryBefore, Snapshot(store.Folder), "A refused backup must not touch the memory's folder.");
        CollectionAssert.AreEqual(new[] { "folder \\Assets", "folder \\ProjectSettings" }, Snapshot(game), "Nothing may be written into the project.");
        CollectionAssert.AreEqual(new[] { "folder \\.git" }, Snapshot(At("Repo")), "Nothing may be written into the repository.");
    }

    // ---- the readable export ---------------------------------------------------------------------------------------------

    /// <summary>A store with one note of every kind, one of them in the trash.</summary>
    private MemoryStore Library()
    {
        MemoryStore store = Open("library");
        Note k = Fixed(IdK, NoteTypes.Mistake, "Qualify UnityEngine.Debug next to System.Diagnostics",
            "Two namespaces define Debug, so the bare name is ambiguous.", "Write UnityEngine.Debug.Log in such files.\nIt compiles again.");
        k.Tags = new List<string> { "scripting", "errors/compile" };
        k.Triggers = new List<string> { "CS0104" };
        k.Scope = new List<string> { "unity6" };
        k.Links = new List<string> { IdB, IdE, "zzzzzzzzz9" };   // an exported note, a note in the trash, a note nobody has
        k.Helped = 3;
        k.Updated = Day2;
        k.Rev = 2;
        Put(store, k);
        Put(store, Fixed(IdB, NoteTypes.Style, "Keep one namespace import per file"));
        Note archived = Fixed(IdC, NoteTypes.Workflow, "Show a plan before changing three files");
        archived.Status = NoteStatus.Archived;
        Put(store, archived);
        Note unconfirmed = Fixed(IdD, NoteTypes.Technique, "Pool bullets instead of instantiating them");
        unconfirmed.Status = NoteStatus.Candidate;
        unconfirmed.Source = NoteSource.Agent;
        Put(store, unconfirmed);
        Put(store, Fixed(IdE, NoteTypes.Plain, "A note that ends in the trash"));
        Assert.IsTrue(store.Delete(IdE, "tester"));
        return store;
    }

    [Test]
    public void Export_WritesOneFilePerNoteInAFolderPerType()
    {
        MemoryStore store = Library();
        string folder = At("readable");
        _now = Day2;

        ExportReport report = MemoryBackup.ExportReadable(store, folder, null);
        Assert.AreEqual(4, report.Written, "Every note that is not in the trash is written, archived and unconfirmed ones too.");
        Assert.AreEqual(Path.GetFullPath(folder), report.Folder);

        var expected = new List<string>
        {
            "file \\agen-link-memory-export.txt",
            "file \\mistake\\Qualify UnityEngine.Debug next to System.Diagnostics - " + IdK + ".md",
            "file \\style\\Keep one namespace import per file - " + IdB + ".md",
            "file \\technique\\Pool bullets instead of instantiating them - " + IdD + ".md",
            "file \\workflow\\Show a plan before changing three files - " + IdC + ".md",
            "folder \\mistake", "folder \\style", "folder \\technique", "folder \\workflow",
        };
        expected.Sort(StringComparer.Ordinal);
        List<string> found = Snapshot(folder).Select(line => line.StartsWith("file ") ? line.Substring(0, line.LastIndexOf(' ')) : line).ToList();
        found.Sort(StringComparer.Ordinal);
        CollectionAssert.AreEqual(expected, found, "Nothing else may be written: no temporary file and no empty folder.");

        string marker = ReadText(Path.Combine(folder, MemoryBackup.MarkerFile));
        StringAssert.Contains("Agen-Link", marker, "The marker file says in plain words what the folder is.");
        StringAssert.Contains("2026-12-25T09:00:00Z", marker);
    }

    [Test]
    public void Export_FileHasTheDocumentedLayout()
    {
        MemoryStore store = Library();
        string folder = At("readable");
        MemoryBackup.ExportReadable(store, folder, null);

        string expected =
            "---\n" +
            "id: \"k7m2q9x4bt\"\n" +
            "type: \"mistake\"\n" +
            "status: \"active\"\n" +
            "tags: [\"scripting\", \"errors/compile\"]\n" +
            "triggers: [\"CS0104\"]\n" +
            "scope: [\"unity6\"]\n" +
            "source: \"user\"\n" +
            "created: 2026-12-24T18:30:05Z\n" +
            "updated: 2026-12-25T09:00:00Z\n" +
            "helped: 3\n" +
            "wrong: 0\n" +
            "---\n" +
            "# Qualify UnityEngine\\.Debug next to System\\.Diagnostics\n" +
            "\n" +
            "Two namespaces define Debug\\, so the bare name is ambiguous\\.\n" +
            "\n" +
            "Write UnityEngine\\.Debug\\.Log in such files\\.\n" +
            "It compiles again\\.\n" +
            "\n" +
            "Related: [[Keep one namespace import per file - b3d5f7h9k2|Keep one namespace import per file]]\n";
        Assert.AreEqual(expected, ReadText(ExportedFile(folder, "mistake", "Qualify UnityEngine.Debug next to System.Diagnostics - " + IdK)),
            "Links use the file name of the other note and show its title. A link to a note that is not exported is left out.");

        // A note with nothing but a title has no empty parts.
        string bare =
            "---\n" +
            "id: \"d5f7h9k2n4\"\n" +
            "type: \"technique\"\n" +
            "status: \"candidate\"\n" +
            "tags: []\n" +
            "triggers: []\n" +
            "scope: []\n" +
            "source: \"agent\"\n" +
            "created: 2026-12-24T18:30:05Z\n" +
            "updated: 2026-12-24T18:30:05Z\n" +
            "helped: 0\n" +
            "wrong: 0\n" +
            "---\n" +
            "# Pool bullets instead of instantiating them\n";
        Assert.AreEqual(bare, ReadText(ExportedFile(folder, "technique", "Pool bullets instead of instantiating them - " + IdD)));

        byte[] raw = File.ReadAllBytes(ExportedFile(folder, "technique", "Pool bullets instead of instantiating them - " + IdD));
        Assert.AreEqual((byte)'-', raw[0], "The file is UTF-8 without a mark at the start, so the first line is the --- that opens the properties.");
    }

    [Test]
    public void Export_QuotesPropertyValuesThatWouldBeMisread()
    {
        MemoryStore store = Open("library");
        Note note = Fixed(IdK, NoteTypes.Mistake, "Values that need quotes");
        note.Tags = new List<string> { "true", "2d", "errors/compile" };
        note.Triggers = new List<string> { "error CS0104: 'Debug' is an ambiguous reference", "say \"hi\" \\ now", "[SerializeField]", "Vector3(0, 1, 0)", "404", "CS0104" };
        note.Scope = new List<string> { "2022.3", "unity6", "3d" };
        Put(store, note);
        string folder = At("readable");
        MemoryBackup.ExportReadable(store, folder, null);

        string[] lines = ReadText(ExportedFile(folder, "mistake", "Values that need quotes - " + IdK)).Split('\n');
        Assert.AreEqual("tags: [\"true\", \"2d\", \"errors/compile\"]", lines[4]);
        Assert.AreEqual("triggers: [\"error CS0104: 'Debug' is an ambiguous reference\", \"say \\\"hi\\\" \\\\ now\", \"[SerializeField]\", \"Vector3(0, 1, 0)\", \"404\", \"CS0104\"]", lines[5]);
        Assert.AreEqual("scope: [\"2022.3\", \"unity6\", \"3d\"]", lines[6]);
    }

    [TestCase("CS0104", ExpectedResult = "\"CS0104\"")]
    [TestCase("errors/compile", ExpectedResult = "\"errors/compile\"")]
    [TestCase("keystore was tampered with", ExpectedResult = "\"keystore was tampered with\"")]
    [TestCase("6000.3.25f1", ExpectedResult = "\"6000.3.25f1\"")]
    [TestCase("Vector3(0, 1, 0)", ExpectedResult = "\"Vector3(0, 1, 0)\"")]
    [TestCase("a: b", ExpectedResult = "\"a: b\"")]
    [TestCase("C# 9", ExpectedResult = "\"C# 9\"")]
    [TestCase("it's", ExpectedResult = "\"it's\"")]
    [TestCase("say \"hi\"", ExpectedResult = "\"say \\\"hi\\\"\"")]
    [TestCase("C:\\Temp says \"no\"", ExpectedResult = "\"C:\\\\Temp says \\\"no\\\"\"")]
    [TestCase("[SerializeField]", ExpectedResult = "\"[SerializeField]\"")]
    [TestCase("{0} is null", ExpectedResult = "\"{0} is null\"")]
    [TestCase("-batchmode", ExpectedResult = "\"-batchmode\"")]
    [TestCase("*.meta", ExpectedResult = "\"*.meta\"")]
    [TestCase("&anchor", ExpectedResult = "\"&anchor\"")]
    [TestCase("!important", ExpectedResult = "\"!important\"")]
    [TestCase("|pipe", ExpectedResult = "\"|pipe\"")]
    [TestCase(">folded", ExpectedResult = "\">folded\"")]
    [TestCase("%TEMP%", ExpectedResult = "\"%TEMP%\"")]
    [TestCase("@Entity", ExpectedResult = "\"@Entity\"")]
    [TestCase("`code`", ExpectedResult = "\"`code`\"")]
    [TestCase("? maybe", ExpectedResult = "\"? maybe\"")]
    [TestCase("", ExpectedResult = "\"\"")]
    [TestCase(null, ExpectedResult = "\"\"")]
    [TestCase("true", ExpectedResult = "\"true\"")]
    [TestCase("No", ExpectedResult = "\"No\"")]
    [TestCase("null", ExpectedResult = "\"null\"")]
    [TestCase("~", ExpectedResult = "\"~\"")]
    [TestCase("404", ExpectedResult = "\"404\"")]
    [TestCase("2022.3", ExpectedResult = "\"2022.3\"")]
    [TestCase("1e3", ExpectedResult = "\"1e3\"")]
    [TestCase("0x1F", ExpectedResult = "\"0x1F\"")]
    [TestCase("1_000", ExpectedResult = "\"1_000\"")]
    [TestCase("2026-12-24", ExpectedResult = "\"2026-12-24\"")]
    [TestCase(".5", ExpectedResult = "\".5\"")]
    [TestCase("+1", ExpectedResult = "\"+1\"")]
    [TestCase(".inf", ExpectedResult = "\".inf\"")]
    [TestCase("two\nlines\tand a tab", ExpectedResult = "\"two lines and a tab\"")]
    public string Export_PropertyTextIsAlwaysAQuotedString(string text)
    {
        return MemoryBackup.YamlText(text);
    }

    [Test]
    public void Export_TitlesWithForbiddenCharactersGiveSafeFileNames()
    {
        MemoryStore store = Open("library");
        const string title = "Fix: \"Input/Output\" <T> | #1 ^ [x] * ? \\ done";
        Put(store, Fixed(IdK, NoteTypes.Plain, title));
        Put(store, Fixed(IdB, NoteTypes.Plain, "???"));
        Put(store, Fixed(IdC, NoteTypes.Plain, "...hidden.name. "));
        Put(store, Fixed(IdE, NoteTypes.Plain, "aux.h is missing after the import"));
        Note linker = Fixed(IdD, NoteTypes.Plain, "Links to the odd ones");
        linker.Links = new List<string> { IdK, IdB };
        Put(store, linker);
        string folder = At("readable");
        Assert.AreEqual(5, MemoryBackup.ExportReadable(store, folder, null).Written);

        string[] names = Directory.GetFiles(Path.Combine(folder, "note")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(new[]
        {
            "Fix Input Output T 1 x done - " + IdK + ".md",
            "Links to the odd ones - " + IdD + ".md",
            "Untitled - " + IdB + ".md",
            "_aux.h is missing after the import - " + IdE + ".md",
            "hidden.name - " + IdC + ".md",
        }, names, "No file name may hold \\ / : * ? \" < > | # ^ [ ], none may start with a dot, and none may start like a Windows device.");
        StringAssert.Contains("\n# aux\\.h is missing after the import\n",ReadText(ExportedFile(folder, "note", "_aux.h is missing after the import - " + IdE)));

        string page = ReadText(ExportedFile(folder, "note", "Fix Input Output T 1 x done - " + IdK));
        StringAssert.Contains("\n# Fix\\: \\\"Input\\/Output\\\" \\<T\\> \\| \\#1 \\^ \\[x\\] \\* \\? \\\\ done\n", page, "Inside the file a Markdown app shows the title as it is.");
        StringAssert.Contains("Related: [[Fix Input Output T 1 x done - " + IdK + "|Fix: \"Input/Output\" (T) / #1 ^ (x) * ? / done]], [[Untitled - " + IdB + "|???]]\n",
            ReadText(ExportedFile(folder, "note", "Links to the odd ones - " + IdD)), "The shown text of a link must not hold [ ] or |, which would end the link early.");
    }

    [TestCase("Plain title", ExpectedResult = "Plain title")]
    [TestCase("a\\b/c:d*e?f\"g<h>i|j#k^l[m]n", ExpectedResult = "a b c d e f g h i j k l m n")]
    [TestCase("  spaces   and\ttabs  ", ExpectedResult = "spaces and tabs")]
    [TestCase("100%% sure", ExpectedResult = "100% sure")]
    [TestCase("ask me@example.com or WWW.example.com `now`", ExpectedResult = "ask me example.com or WWW example.com now")]
    [TestCase("..\\..\\up", ExpectedResult = "up")]
    [TestCase("", ExpectedResult = "Untitled")]
    [TestCase(null, ExpectedResult = "Untitled")]
    [TestCase("[]", ExpectedResult = "Untitled")]
    // Windows keeps these names for devices, with anything after their first dot.
    [TestCase("aux.h is missing after the import", ExpectedResult = "_aux.h is missing after the import")]
    [TestCase("NUL .meta files", ExpectedResult = "_NUL .meta files")]
    [TestCase("COM3.log grows", ExpectedResult = "_COM3.log grows")]
    [TestCase("con", ExpectedResult = "con")]
    [TestCase("console.log is empty", ExpectedResult = "console.log is empty")]
    [TestCase("auxiliary.cs and com10.txt", ExpectedResult = "auxiliary.cs and com10.txt")]
    public string Export_SafeTitle(string title)
    {
        return MemoryBackup.SafeTitle(title);
    }

    [Test]
    public void Export_LongTitleIsCutToSixtyCharacters()
    {
        string longTitle = "Qualify UnityEngine.Debug in files that import System.Diagnostics too";
        Assert.AreEqual("Qualify UnityEngine.Debug in files that import System.Diagno", MemoryBackup.SafeTitle(longTitle));
        Assert.AreEqual(60, MemoryBackup.SafeTitle(new string('x', 100)).Length);
        Assert.AreEqual("word " + new string('y', 54), MemoryBackup.SafeTitle("word " + new string('y', 54) + " cut here"), "A space at the cut is dropped.");
        // A character made of two halves is never cut in the middle.
        string pairs = new string('a', 59) + "\uD83D\uDE00 after";
        Assert.AreEqual(new string('a', 59), MemoryBackup.SafeTitle(pairs));

        MemoryStore store = Open("library");
        Put(store, Fixed(IdK, NoteTypes.Style, longTitle));
        string folder = At("readable");
        MemoryBackup.ExportReadable(store, folder, null);
        Assert.IsTrue(File.Exists(ExportedFile(folder, "style", "Qualify UnityEngine.Debug in files that import System.Diagno - " + IdK)));
    }

    [Test]
    public void Export_TwoNotesWithTheSameTitleGetTwoFiles()
    {
        MemoryStore store = Open("library");
        Put(store, Fixed(IdK, NoteTypes.Technique, "Pool bullets instead of instantiating them", "The first note."));
        Put(store, Fixed(IdB, NoteTypes.Technique, "Pool bullets instead of instantiating them", "The second note."));
        string folder = At("readable");

        Assert.AreEqual(2, MemoryBackup.ExportReadable(store, folder, null).Written);
        StringAssert.Contains("The first note\\.",ReadText(ExportedFile(folder, "technique", "Pool bullets instead of instantiating them - " + IdK)));
        StringAssert.Contains("The second note\\.",ReadText(ExportedFile(folder, "technique", "Pool bullets instead of instantiating them - " + IdB)));
    }

    [Test]
    public void Export_ScrubsEveryNoteAgain()
    {
        MemoryStore store = Open("library");
        Note leaky = Fixed(IdK, NoteTypes.Workflow, "Sign the Android build with the release keystore", "", "Point Player Settings at the release keystore. The keystore password is hunter2.");
        store.Import(leaky, "tester");   // straight into the store, without the scrubber
        string filler = " This sentence only makes the note long enough, so the secrets stay a small part of it.";
        store.Import(Fixed(IdB, NoteTypes.Plain, "Three secrets in one note", "",
            "wifi pw is Summer2026! and the keystore password is hunter2 and the admin password is Tr0ub4dor." + filler + filler), "tester");
        string before = store.Read(IdK).ToJson();
        string folder = At("readable");

        Assert.AreEqual(1, MemoryBackup.ExportReadable(store, folder, null).Written, "A note the scrubber refuses is not exported at all.");
        string page = ReadText(ExportedFile(folder, "workflow", "Sign the Android build with the release keystore - " + IdK));
        StringAssert.Contains("The keystore password is \\[removed\\: password\\]\\.", page);
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            Assert.IsFalse(ReadText(file).Contains("hunter2"), "No exported file may hold the password: " + Path.GetFileName(file));
        Assert.IsFalse(Directory.Exists(Path.Combine(folder, "note")), "Nothing of the refused note is written, not even its title as a file name.");
        Assert.AreEqual(before, store.Read(IdK).ToJson(), "An export only reads the memory. The stored note is not changed.");
    }

    [Test]
    public void Export_NoteOfANewerAgenLinkWithAnUnknownTypeGoesToItsOwnFolder()
    {
        JObject o = MemoryJson.ParseObject(Fixed(IdK, NoteTypes.Plain, "A recipe from the future").ToJson());
        o["schema"] = Note.CurrentSchema + 1;
        o["type"] = "..\\..\\recipe: new";
        MemoryStore store = Open("library");
        // Straight into the store: a restore refuses a note whose type this version does not know.
        store.Import(Note.FromJson(o.ToString(Formatting.None)), "tester");
        string folder = At("out", "readable");

        Assert.AreEqual(1, MemoryBackup.ExportReadable(store, folder, null).Written);
        string page = ReadText(ExportedFile(folder, "other", "A recipe from the future - " + IdK));
        StringAssert.Contains("\ntype: \"..\\\\..\\\\recipe: new\"\n", page, "The unknown type is shown, in quotes.");
        CollectionAssert.AreEqual(new[] { "readable" }, Directory.GetDirectories(At("out")).Select(Path.GetFileName).ToArray(), "A type is never used as a path.");
    }

    // ---- where an export may go ----------------------------------------------------------------------------------------------

    [Test]
    public void Export_RefusesEveryPlaceWhereNotesCouldBeShared()
    {
        MemoryStore store = Library();
        string game = UnityProject("Game");
        string other = UnityProject("Other");
        Folder("Repo", ".git");
        WriteText(At("Tree", ".git"), "gitdir: ../elsewhere/worktrees/tree\n");
        WriteText(At("Documents", "letter.txt"), "Somebody's own file.");
        Folder("Holder", "sub");
        WriteText(At("a-file"), "A file where a folder is expected.");
        List<string> everything = Snapshot(_root);

        Assert.AreEqual(MemoryBackup.InsideThisProject, Refusal(() => MemoryBackup.ExportReadable(store, game, game)), "The open project itself.");
        Assert.AreEqual(MemoryBackup.InsideThisProject, Refusal(() => MemoryBackup.ExportReadable(store, Path.Combine(game, "Assets", "Notes"), game)), "Inside the open project.");
        Assert.AreEqual(MemoryBackup.InsideThisProject, Refusal(() => MemoryBackup.ExportReadable(store, At("Plain", "notes"), At("Plain"))), "A project folder that does not look like one yet.");
        Assert.AreEqual(MemoryBackup.InsideAUnityProject, Refusal(() => MemoryBackup.ExportReadable(store, Path.Combine(other, "Exports", "notes"), game)), "Another Unity project.");
        Assert.AreEqual(MemoryBackup.InsideAUnityProject, Refusal(() => MemoryBackup.ExportReadable(store, Path.Combine(game, "Library", "notes"), null)), "A Unity project, when no project is open.");
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, Refusal(() => MemoryBackup.ExportReadable(store, At("Repo", "docs"), game)), "A repository.");
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, Refusal(() => MemoryBackup.ExportReadable(store, At("Repo", "1", "2", "3", "4", "5", "6", "7", "8", "9"), game)), "Deep inside a repository.");
        Assert.AreEqual(MemoryBackup.InsideAGitRepository, Refusal(() => MemoryBackup.ExportReadable(store, At("Tree", "notes"), game)), "A work tree, where .git is a file.");
        Assert.AreEqual(MemoryBackup.InsideTheMemory, Refusal(() => MemoryBackup.ExportReadable(store, store.Folder, game)), "The memory's own folder.");
        Assert.AreEqual(MemoryBackup.InsideTheMemory, Refusal(() => MemoryBackup.ExportReadable(store, Path.Combine(store.Folder, "readable"), game)), "Inside the memory's own folder.");
        Assert.AreEqual(MemoryBackup.HoldsOtherFiles, Refusal(() => MemoryBackup.ExportReadable(store, At("Documents"), game)), "A folder with somebody's files.");
        Assert.AreEqual(MemoryBackup.HoldsOtherFiles, Refusal(() => MemoryBackup.ExportReadable(store, At("Holder"), game)), "A folder with only a folder in it is not empty either.");
        Assert.AreEqual("Choose a folder, not a file.", Refusal(() => MemoryBackup.ExportReadable(store, At("a-file"), game)));
        Assert.AreEqual("Choose a folder for the readable copy.", Refusal(() => MemoryBackup.ExportReadable(store, "", game)));
        Assert.AreEqual("Choose a folder for the readable copy.", Refusal(() => MemoryBackup.ExportReadable(store, null, game)));

        CollectionAssert.AreEqual(everything, Snapshot(_root), "A refused export must not create or change a single file or folder.");
    }

    [Test]
    public void Export_AcceptsANewFolderAndAnEmptyFolder()
    {
        MemoryStore store = Library();
        string game = UnityProject("Game");

        Assert.AreEqual(4, MemoryBackup.ExportReadable(store, At("new", "deeper", "readable"), game).Written, "Folders that do not exist yet are made.");
        Assert.AreEqual(4, MemoryBackup.ExportReadable(store, Folder("empty"), game).Written);
        Assert.AreEqual(4, MemoryBackup.ExportReadable(store, At("Game2"), game).Written, "A folder that only starts with the project's name is another folder.");
        Assert.IsTrue(File.Exists(Path.Combine(At("empty"), MemoryBackup.MarkerFile)));
    }

    [Test]
    public void Export_AgainIntoTheSameFolderBringsItUpToDate()
    {
        MemoryStore store = Library();
        string folder = At("readable");
        Assert.AreEqual(4, MemoryBackup.ExportReadable(store, folder, null).Written);

        // What a user does between two exports: adds files of their own, renames a note, moves one to another kind, deletes one.
        WriteText(Path.Combine(folder, "my own.md"), "Something the user wrote here.");
        WriteText(Path.Combine(folder, ".obsidian", "app.json"), "{}");
        WriteText(Path.Combine(folder, "style", "From another memory - zzzzzzzzz9.md"), "A note this memory does not know.");
        WriteText(Path.Combine(folder, "style", "handwritten.md"), "Another file of the user.");
        _now = Day2.AddHours(1);
        Note renamed = store.Read(IdB);
        renamed.Title = "Keep exactly one namespace import per file";
        Keep(store, renamed);
        Note moved = store.Read(IdD);
        moved.Type = NoteTypes.Mistake;
        Keep(store, moved);
        Assert.IsTrue(store.Delete(IdC, "tester"));

        ExportReport report = MemoryBackup.ExportReadable(store, folder, null);
        Assert.AreEqual(3, report.Written);
        var expected = new List<string>
        {
            "\\.obsidian\\app.json",
            "\\agen-link-memory-export.txt",
            "\\mistake\\Pool bullets instead of instantiating them - " + IdD + ".md",
            "\\mistake\\Qualify UnityEngine.Debug next to System.Diagnostics - " + IdK + ".md",
            "\\my own.md",
            "\\style\\From another memory - zzzzzzzzz9.md",
            "\\style\\Keep exactly one namespace import per file - " + IdB + ".md",
            "\\style\\handwritten.md",
        };
        expected.Sort(StringComparer.Ordinal);
        List<string> files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => f.Substring(folder.Length)).OrderBy(f => f, StringComparer.Ordinal).ToList();
        CollectionAssert.AreEqual(expected, files,
            "The old file of a renamed or moved note goes, and so does the file of a note the user deleted. Files of the user and notes this memory does not know stay.");
        StringAssert.Contains("Related: [[Keep exactly one namespace import per file - " + IdB + "|Keep exactly one namespace import per file]]",
            ReadText(ExportedFile(folder, "mistake", "Qualify UnityEngine.Debug next to System.Diagnostics - " + IdK)), "Links follow the new file name.");
        Assert.AreEqual("Something the user wrote here.", ReadText(Path.Combine(folder, "my own.md")));
        Assert.IsFalse(Directory.Exists(Path.Combine(folder, "technique")), "A folder of a kind that has no notes left is removed.");
        Assert.IsFalse(Directory.Exists(Path.Combine(folder, "workflow")));
        Assert.IsTrue(Directory.Exists(Path.Combine(folder, ".obsidian")), "Folders the export did not make are never touched.");
    }
}
