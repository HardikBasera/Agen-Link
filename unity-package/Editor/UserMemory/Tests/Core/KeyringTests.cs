using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>
/// The key file (keyring.alk): making it, reading it back, and every way it can be unusable. Most tests use a
/// stand-in for Windows data protection, so they behave the same everywhere; two use the real one. Every test works
/// in its own folder inside the system's temp folder. No key in here is a real one: all are random and thrown away.
/// </summary>
public class KeyringTests
{
    private const string MadeElsewhere = "This memory was made by another Windows account or on another PC.";

    private string _dir;
    private string _path;
    private Action<int> _realSleep;
    private StandIn _protector;
    private readonly List<Keyring> _opened = new List<Keyring>();

    /// <summary>A reversible stand-in for Windows data protection: a mark, then the key backwards with every bit turned over.</summary>
    private sealed class StandIn : IKeyProtector
    {
        public string ProtectorName = "stand-in";
        /// <summary>The key that was wrapped last.</summary>
        public byte[] LastKeyCopy;
        /// <summary>The very array that was handed in, to see that it is wiped afterwards.</summary>
        public byte[] LastKeyArray;
        /// <summary>The very array that was handed back, to see that it is wiped afterwards.</summary>
        public byte[] LastUnwrappedArray;
        public Action OnProtect;
        public bool GivesBackAnotherKey;
        public Exception FailsWith;

        public string Name { get { return ProtectorName; } }

        public bool Available { get { return true; } }

        public static byte[] Wrap(byte[] key)
        {
            var wrapped = new byte[key.Length + 2];
            wrapped[0] = (byte)'S';
            wrapped[1] = (byte)'I';
            for (int i = 0; i < key.Length; i++) wrapped[2 + i] = (byte)~key[key.Length - 1 - i];
            return wrapped;
        }

        public byte[] Protect(byte[] key)
        {
            if (FailsWith != null) throw FailsWith;
            LastKeyArray = key;
            LastKeyCopy = (byte[])key.Clone();
            if (OnProtect != null) OnProtect();
            return Wrap(key);
        }

        public byte[] Unprotect(byte[] wrapped)
        {
            if (FailsWith != null) throw FailsWith;
            if (wrapped == null || wrapped.Length < 3 || wrapped[0] != 'S' || wrapped[1] != 'I')
                throw new KeyProtectorException("The stand-in did not make this block.");
            var key = new byte[wrapped.Length - 2];
            for (int i = 0; i < key.Length; i++) key[i] = (byte)~wrapped[wrapped.Length - 1 - i];
            if (GivesBackAnotherKey) key[0] ^= 1;
            LastUnwrappedArray = key;
            return key;
        }
    }

    private sealed class Loaded
    {
        public KeyringState State;
        public Keyring Keyring;
        public string Problem;
    }

    [SetUp]
    public void MakeFolder()
    {
        _realSleep = MemoryFiles.Sleep;
        MemoryFiles.Sleep = ms => { };   // these tests are not about waiting
        _dir = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _path = Path.Combine(_dir, "keyring.alk");
        _protector = new StandIn();
    }

    [TearDown]
    public void RemoveFolder()
    {
        MemoryFiles.Sleep = _realSleep;
        foreach (Keyring keyring in _opened) keyring.Dispose();
        _opened.Clear();
        for (int attempt = 0; Directory.Exists(_dir); attempt++)
        {
            try
            {
                Directory.Delete(_dir, true);
            }
            catch (Exception e) when (attempt < 5 && (e is IOException || e is UnauthorizedAccessException))
            {
                // A virus scanner may still be looking at a file. Or a test failed and left a file open:
                // collecting closes it, so that a failing test does not also leave its folder behind.
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(50);
            }
        }
    }

    private static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", "").ToLowerInvariant(); }

    private Keyring Create(IKeyProtector protector = null)
    {
        Keyring keyring = Keyring.Create(_path, protector ?? _protector);
        _opened.Add(keyring);
        return keyring;
    }

    private Loaded Load(IKeyProtector protector = null)
    {
        var loaded = new Loaded();
        loaded.State = Keyring.TryLoad(_path, protector ?? _protector, out loaded.Keyring, out loaded.Problem);
        if (loaded.Keyring != null) _opened.Add(loaded.Keyring);
        return loaded;
    }

    private JObject ReadFile()
    {
        return MemoryJson.ParseObject(File.ReadAllText(_path));
    }

    private void WriteFile(JObject file)
    {
        File.WriteAllText(_path, file.ToString(Formatting.None));
    }

    /// <summary>Loads the key file as it would be after one change to an intact one.</summary>
    private Loaded LoadAfter(string intact, Action<JObject> change)
    {
        JObject file = MemoryJson.ParseObject(intact);
        change(file);
        WriteFile(file);
        return Load();
    }

    private static JObject Key(JObject file, int index = 0)
    {
        return (JObject)((JArray)file["keys"])[index];
    }

    private static string FlipOneBit(string base64, int at)
    {
        byte[] bytes = Convert.FromBase64String(base64);
        bytes[at] ^= 0x04;
        return Convert.ToBase64String(bytes);
    }

    private static string CutOneByte(string base64)
    {
        byte[] bytes = Convert.FromBase64String(base64);
        return Convert.ToBase64String(bytes, 0, bytes.Length - 1);
    }

    /// <summary>One short sentence that can be shown to the user as it is.</summary>
    private void AssertPlainSentence(string problem)
    {
        Assert.IsNotNull(problem, "there is a sentence for the user");
        Assert.IsTrue(problem.Length > 15 && problem.Length < 160, problem);
        Assert.IsTrue(problem.EndsWith(".") && problem.Count(c => c == '.') == 1, "one sentence: " + problem);
        Assert.IsFalse(problem.Any(char.IsControl), "safe to show in Unity's Console");
        StringAssert.DoesNotContain(_dir, problem);
        Assert.IsFalse(problem.Contains("\\") || problem.Contains("/"), "no path in: " + problem);
    }

    private void AssertNotReady(Loaded loaded, KeyringState expected, string why)
    {
        Assert.AreEqual(expected, loaded.State, why);
        Assert.IsNull(loaded.Keyring, why);
        AssertPlainSentence(loaded.Problem);
    }

    // ---- making and reading back -------------------------------------------------------------------------------

    [Test]
    public void Create_ThenLoad_GivesTheSameKeysBack()
    {
        Keyring created = Create();
        Assert.AreEqual(Keyring.CurrentFormat, created.Format);
        Assert.IsTrue(created.WriteAllowed);
        Assert.AreEqual(16, created.StoreId.Length);

        Loaded loaded = Load();
        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        Assert.IsNull(loaded.Problem, "nothing to tell the user");
        Assert.AreNotSame(created, loaded.Keyring);
        CollectionAssert.AreEqual(created.StoreId, loaded.Keyring.StoreId);
        CollectionAssert.AreEqual(created.Keys.Enc, loaded.Keyring.Keys.Enc);
        CollectionAssert.AreEqual(created.Keys.Mac, loaded.Keyring.Keys.Mac);
        Assert.AreEqual(1U, loaded.Keyring.Keys.KeyId);
        Assert.AreEqual(Keyring.CurrentFormat, loaded.Keyring.Format);
        Assert.IsTrue(loaded.Keyring.WriteAllowed);
    }

    [Test]
    public void Load_KeysOpenARecordThatWasSealedWithTheCreatedKeys()
    {
        byte[] note = Encoding.UTF8.GetBytes("Pool bullets, never Instantiate in Update.");
        byte[] file = MemoryCrypto.Seal(Create().Keys, RecordType.Note, "k7m2q9x4bt", 3, note);

        Loaded loaded = Load();
        SealedHeader header;
        CollectionAssert.AreEqual(note, MemoryCrypto.Open(loaded.Keyring.Keys, file, RecordType.Note, "k7m2q9x4bt", out header));
        Assert.AreEqual(3UL, header.Revision);

        // And the other way round: what the loaded keys seal, the created keys open.
        byte[] second = MemoryCrypto.Seal(loaded.Keyring.Keys, RecordType.Index, "index", 1, note);
        CollectionAssert.AreEqual(note, MemoryCrypto.Open(_opened[0].Keys, second, RecordType.Index, "index", out header));
    }

    [Test]
    public void Create_ThenLoad_WithWindowsOwnProtection()
    {
        IKeyProtector windows = KeyProtector.ForThisSystem();
        if (!windows.Available) Assert.Ignore("Windows only");

        Keyring created = Create(windows);
        Assert.AreEqual("dpapi", (string)Key(ReadFile())["protector"]);

        Loaded loaded = Load(windows);
        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        CollectionAssert.AreEqual(created.StoreId, loaded.Keyring.StoreId);
        CollectionAssert.AreEqual(created.Keys.Enc, loaded.Keyring.Keys.Enc);
        CollectionAssert.AreEqual(created.Keys.Mac, loaded.Keyring.Keys.Mac);

        byte[] note = Encoding.UTF8.GetBytes("sealed before, opened after");
        SealedHeader header;
        byte[] file = MemoryCrypto.Seal(created.Keys, RecordType.Note, "k7m2q9x4bt", 1, note);
        CollectionAssert.AreEqual(note, MemoryCrypto.Open(loaded.Keyring.Keys, file, RecordType.Note, "k7m2q9x4bt", out header));
    }

    [Test]
    public void Load_AKeyThatWindowsWillNotUnwrapHere_IsLocked()
    {
        // A second Windows account cannot be had in a test. A block wrapped under another label fails the same way:
        // Windows refuses to unwrap it.
        if (!KeyProtector.ForThisSystem().Available) Assert.Ignore("Windows only");
        Create(new DpapiKeyProtector(Encoding.ASCII.GetBytes("some.other.label")));

        Loaded loaded = Load(new DpapiKeyProtector());

        AssertNotReady(loaded, KeyringState.Locked, "wrapped for somebody else");
        Assert.AreEqual(MadeElsewhere, loaded.Problem);
    }

    [Test]
    public void Create_WritesTheDocumentedFile()
    {
        Keyring created = Create();
        byte[] bytes = File.ReadAllBytes(_path);
        string text = Encoding.UTF8.GetString(bytes);
        JObject file = MemoryJson.ParseObject(text);

        Assert.AreEqual((byte)'{', bytes[0], "plain UTF-8 with no mark in front");
        Assert.IsFalse(text.Contains("\n"), "one line");
        CollectionAssert.AreEqual(new[] { "magic", "format", "minReader", "minWriter", "storeId", "created", "keys" }, file.Properties().Select(p => p.Name).ToArray());
        Assert.AreEqual("ALK1", (string)file["magic"]);
        Assert.AreEqual(1, (int)file["format"]);
        Assert.AreEqual(1, (int)file["minReader"]);
        Assert.AreEqual(1, (int)file["minWriter"]);
        Assert.IsTrue(Regex.IsMatch((string)file["storeId"], "^[0-9a-f]{32}$"), "32 lower-case hex digits");
        Assert.AreEqual(Hex(created.StoreId), (string)file["storeId"]);
        Assert.IsTrue(Regex.IsMatch((string)file["created"], "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$"), "a UTC time: " + file["created"]);

        Assert.AreEqual(1, ((JArray)file["keys"]).Count);
        JObject key = Key(file);
        CollectionAssert.AreEqual(new[] { "id", "protector", "wrapped", "check" }, key.Properties().Select(p => p.Name).ToArray());
        Assert.AreEqual(1, (int)key["id"]);
        Assert.AreEqual("stand-in", (string)key["protector"]);
        Assert.AreEqual(32, _protector.LastKeyCopy.Length, "a 32-byte master key");
        CollectionAssert.AreEqual(StandIn.Wrap(_protector.LastKeyCopy), Convert.FromBase64String((string)key["wrapped"]), "the master key as the protector wrapped it");
        CollectionAssert.AreEqual(created.Keys.Check(), Convert.FromBase64String((string)key["check"]));

        using (MemoryKeys expected = MemoryCrypto.DeriveKeys(_protector.LastKeyCopy, created.StoreId, 1))
        {
            CollectionAssert.AreEqual(expected.Enc, created.Keys.Enc, "the working keys come from the master key and the store id");
            CollectionAssert.AreEqual(expected.Mac, created.Keys.Mac);
            CollectionAssert.AreEqual(expected.Check(), Convert.FromBase64String((string)key["check"]));
        }
    }

    [Test]
    public void Create_MakesTheFolder_AndLeavesNoTempFile()
    {
        _path = Path.Combine(_dir, "AgenLink", "memory", "keyring.alk");

        Create();

        CollectionAssert.AreEqual(new[] { _path }, Directory.GetFiles(Path.GetDirectoryName(_path)));
        Assert.AreEqual(KeyringState.Ready, Load().State);
    }

    [Test]
    public void Create_TwiceGivesAnotherStoreAndOtherKeys()
    {
        Keyring first = Create();
        _path = Path.Combine(_dir, "second.alk");
        Keyring second = Create();

        CollectionAssert.AreNotEqual(first.StoreId, second.StoreId);
        CollectionAssert.AreNotEqual(first.Keys.Enc, second.Keys.Enc);
        CollectionAssert.AreNotEqual(first.Keys.Mac, second.Keys.Mac);
        Assert.IsFalse(first.StoreId.All(b => b == 0) || first.Keys.Enc.All(b => b == 0));
    }

    [Test]
    public void Create_RefusesAnExistingFile_AndLeavesItUnchanged()
    {
        Create();
        byte[] before = File.ReadAllBytes(_path);
        DateTime writtenAt = File.GetLastWriteTimeUtc(_path);

        IOException error = Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));

        StringAssert.Contains("keyring.alk", error.Message);
        StringAssert.DoesNotContain(_dir, error.Message);
        CollectionAssert.AreEqual(before, File.ReadAllBytes(_path));
        Assert.AreEqual(writtenAt, File.GetLastWriteTimeUtc(_path));
        CollectionAssert.AreEqual(new[] { _path }, Directory.GetFiles(_dir), "no temp file is left");
        Assert.AreEqual(KeyringState.Ready, Load().State, "the first key file still works");

        // Also when the file that is in the way is not a key file at all: it may be all that is left of one.
        File.WriteAllText(_path, "something else");
        Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));
        Assert.AreEqual("something else", File.ReadAllText(_path));
    }

    [Test]
    public void Create_WhenAnotherWindowWasFaster_LeavesItsFileAlone()
    {
        // The file appears after Create has looked for it and before Create puts its own in place.
        _protector.OnProtect = () => File.WriteAllText(_path, "made by the other window");

        Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));

        Assert.AreEqual("made by the other window", File.ReadAllText(_path));
        CollectionAssert.AreEqual(new[] { _path }, Directory.GetFiles(_dir), "the temp file was removed");
    }

    [Test]
    public void Create_SaysTheSame_WhetherTheFileWasThereBeforeOrTurnedUpMeanwhile()
    {
        // The caller's answer to both is the same: load the file that is there. So both have to look the same.
        File.WriteAllText(_path, "there before");
        IOException before = Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));
        File.Delete(_path);

        _protector.OnProtect = () => File.WriteAllText(_path, "turned up meanwhile");
        IOException meanwhile = Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));

        Assert.AreEqual(before.Message, meanwhile.Message, "one sentence for both");
        Assert.AreEqual("The file keyring.alk is already there. It was left unchanged.", before.Message);
        Assert.AreEqual(MemoryFiles.AlreadyThereHResult, before.HResult);
        Assert.AreEqual(MemoryFiles.AlreadyThereHResult, meanwhile.HResult);
        Assert.AreEqual(unchecked((int)0x800700B7), MemoryFiles.AlreadyThereHResult, "Windows' own number for 'already exists'");
        Assert.AreEqual("turned up meanwhile", File.ReadAllText(_path));
    }

    [Test]
    public void Create_WhenItsFolderCannotBeMade_DoesNotSayThatTheKeyFileIsThere()
    {
        // A file stands where the memory's folder should be. Windows calls that "already exists" as well, but there is
        // no key file to load.
        File.WriteAllText(Path.Combine(_dir, "memory"), "a file, not a folder");
        _path = Path.Combine(_dir, "memory", "keyring.alk");

        IOException error = Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));

        Assert.AreNotEqual(MemoryFiles.AlreadyThereHResult, error.HResult);
        StringAssert.DoesNotContain("already there", error.Message);
        StringAssert.Contains("keyring.alk", error.Message);
        StringAssert.DoesNotContain(_dir, error.Message);
        Assert.IsFalse(error.Message.Contains("\\") || error.Message.Contains("/"), "no path in: " + error.Message);
        Assert.AreEqual("a file, not a folder", File.ReadAllText(Path.Combine(_dir, "memory")));
        CollectionAssert.AreEqual(new[] { Path.Combine(_dir, "memory") }, Directory.GetFileSystemEntries(_dir));

        // The same for a folder that has taken the key file's name.
        _path = Path.Combine(_dir, "keyring.alk");
        Directory.CreateDirectory(_path);
        error = Assert.Throws<IOException>(() => Keyring.Create(_path, _protector));
        Assert.AreNotEqual(MemoryFiles.AlreadyThereHResult, error.HResult);
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_path).Length);
    }

    [Test]
    public void Create_NeedsAFullPath_SoThatNoKeyFileLandsInTheCurrentFolder()
    {
        // Inside Unity the current folder is the project. Each spelling here leads into this test's own folder.
        List<string> spellings = MemoryFilesTests.SpellingsThatAreNotFullPaths(_dir);
        if (spellings.Count == 0) Assert.Ignore("From the current folder there is no relative way to write the test's folder.");

        foreach (string folder in spellings)
        {
            ArgumentException error = Assert.Throws<ArgumentException>(() => Keyring.Create(folder + "\\keyring.alk", _protector), folder);
            StringAssert.Contains("full path", error.Message);
        }

        Assert.AreEqual(0, Directory.GetFileSystemEntries(_dir).Length, "nothing was written");
        Assert.IsNull(_protector.LastKeyCopy, "and no key was made for it");
    }

    [Test]
    public void Create_FromSeveralThreadsAtOnce_MakesOneKeyFile_AndTheOthersAreToldSo()
    {
        // Two Unity Editors make their first save in the same moment. A second key file over the first would lock
        // every note that was sealed with the first key.
        const int makers = 6;
        for (int round = 0; round < 4; round++)
        {
            string folder = Path.Combine(_dir, "round" + round);
            _path = Path.Combine(folder, "keyring.alk");
            var made = new List<Keyring>();
            var refused = new List<string>();
            using (var start = new ManualResetEventSlim())
            {
                var threads = new List<Thread>();
                for (int i = 0; i < makers; i++)
                {
                    threads.Add(new Thread(() =>
                    {
                        start.Wait(10000);
                        try
                        {
                            Keyring keyring = Keyring.Create(_path, new StandIn());
                            lock (made) made.Add(keyring);
                        }
                        catch (Exception e)
                        {
                            lock (refused) refused.Add(e.GetType().Name + (e.HResult == MemoryFiles.AlreadyThereHResult ? "" : ", but not as 'already there'"));
                        }
                    }));
                }
                foreach (Thread thread in threads) thread.Start();
                start.Set();
                foreach (Thread thread in threads) thread.Join();
            }
            _opened.AddRange(made);

            Assert.AreEqual(1, made.Count, "exactly one of them made the key file");
            Assert.AreEqual(makers - 1, refused.Count);
            Assert.IsTrue(refused.All(name => name == "IOException"), string.Join(", ", refused.ToArray()));
            CollectionAssert.AreEqual(new[] { _path }, Directory.GetFiles(folder), "one key file and no temp files");

            Loaded loaded = Load();
            Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
            CollectionAssert.AreEqual(made[0].StoreId, loaded.Keyring.StoreId, "the file is the winner's, whole");
            CollectionAssert.AreEqual(made[0].Keys.Enc, loaded.Keyring.Keys.Enc);
        }
    }

    [Test]
    public void Create_WipesTheMasterKey_AndPutsNoKeyIntoTheFile()
    {
        Keyring created = Create();

        Assert.IsFalse(_protector.LastKeyCopy.All(b => b == 0), "there was a real key");
        Assert.IsTrue(_protector.LastKeyArray.All(b => b == 0), "the master key was wiped from memory");
        Assert.IsTrue(_protector.LastUnwrappedArray.All(b => b == 0), "and so was the copy that was unwrapped to check it");

        byte[] file = File.ReadAllBytes(_path);
        string text = Encoding.UTF8.GetString(file);
        foreach (byte[] secret in new[] { _protector.LastKeyCopy, created.Keys.Enc, created.Keys.Mac })
        {
            Assert.IsFalse(Holds(file, secret), "not as raw bytes");
            StringAssert.DoesNotContain(Convert.ToBase64String(secret), text, "not as base64");
            StringAssert.DoesNotContain(Hex(secret), text.ToLowerInvariant(), "not as hex");
        }
        Assert.IsTrue(Holds(file, Encoding.ASCII.GetBytes("ALK1")), "the search itself works");
    }

    private static bool Holds(byte[] file, byte[] part)
    {
        for (int start = 0; start + part.Length <= file.Length; start++)
        {
            int same = 0;
            while (same < part.Length && file[start + same] == part[same]) same++;
            if (same == part.Length) return true;
        }
        return false;
    }

    [Test]
    public void Create_WritesNothing_WhenTheKeyCannotBeProtected()
    {
        _path = Path.Combine(_dir, "memory", "keyring.alk");

        Assert.Throws<KeyProtectorException>(() => Keyring.Create(_path, new UnavailableKeyProtector()));
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(_path)), "not even the folder");

        // A protector that does not give the same key back would make a memory nobody can open again.
        _protector.GivesBackAnotherKey = true;
        Assert.Throws<KeyProtectorException>(() => Keyring.Create(_path, _protector));
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(_path)));
    }

    [Test]
    public void Create_RefusesMissingArguments()
    {
        Assert.Throws<ArgumentNullException>(() => Keyring.Create(_path, null));
        Assert.Throws<ArgumentException>(() => Keyring.Create(null, _protector));
        Assert.Throws<ArgumentException>(() => Keyring.Create("", _protector));
        Assert.AreEqual(0, Directory.GetFiles(_dir).Length);
    }

    [Test]
    public void Dispose_WipesTheKeys()
    {
        Keyring keyring = Create();
        byte[] enc = keyring.Keys.Enc, mac = keyring.Keys.Mac;

        keyring.Dispose();

        Assert.IsTrue(enc.All(b => b == 0) && mac.All(b => b == 0));
        Assert.Throws<ObjectDisposedException>(() => keyring.Keys.Check());
        keyring.Dispose();   // a second time does nothing
    }

    [Test]
    public void Load_WipesTheUnwrappedMasterKey()
    {
        Create();
        _protector.LastUnwrappedArray = null;

        Assert.AreEqual(KeyringState.Ready, Load().State);

        Assert.IsNotNull(_protector.LastUnwrappedArray);
        Assert.IsTrue(_protector.LastUnwrappedArray.All(b => b == 0));
    }

    // ---- states ------------------------------------------------------------------------------------------------

    [Test]
    public void Load_WithNoFile_IsMissing()
    {
        AssertNotReady(Load(), KeyringState.Missing, "no file");

        _path = Path.Combine(_dir, "no-such-folder", "keyring.alk");
        AssertNotReady(Load(), KeyringState.Missing, "no folder");
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(_path)), "looking makes nothing");
    }

    [Test]
    public void Load_AFileThatIsNotOurJson_IsDamaged()
    {
        Create();
        string intact = File.ReadAllText(_path);
        var texts = new Dictionary<string, string>
        {
            { "an empty file", "" },
            { "plain words", "this is not a key file" },
            { "a list", "[]" },
            { "an empty object", "{}" },
            { "a cut-off file", intact.Substring(0, intact.Length / 2) },
            { "text after the end", intact + "{}" },
            { "another kind of file", "ALM1" + intact },
        };
        foreach (KeyValuePair<string, string> text in texts)
        {
            File.WriteAllText(_path, text.Value);
            AssertNotReady(Load(), KeyringState.Damaged, text.Key);
        }

        File.WriteAllBytes(_path, new byte[] { 0xFF, 0xFE, 0x00, 0xC3, 0x28, 0x80, 0x7B, 0x7D });
        AssertNotReady(Load(), KeyringState.Damaged, "bytes that are no text at all");
    }

    [Test]
    public void Load_MissingOrMalformedFields_AreDamaged()
    {
        Create();
        string intact = File.ReadAllText(_path);
        var changes = new Dictionary<string, Action<JObject>>
        {
            { "no magic", o => o.Remove("magic") },
            { "another magic", o => o["magic"] = "ALK2" },
            { "magic in lower case", o => o["magic"] = "alk1" },
            { "magic as a number", o => o["magic"] = 1 },
            { "no format", o => o.Remove("format") },
            { "format as text", o => o["format"] = "1" },
            { "format zero", o => o["format"] = 0 },
            { "format below zero", o => o["format"] = -1 },
            { "format with a fraction", o => o["format"] = 1.5 },
            { "minReader as text", o => o["minReader"] = "1" },
            { "minReader zero", o => o["minReader"] = 0 },
            { "minReader null", o => o["minReader"] = JValue.CreateNull() },
            { "minWriter as text", o => o["minWriter"] = "1" },
            { "minWriter below zero", o => o["minWriter"] = -3 },
            { "no storeId", o => o.Remove("storeId") },
            { "storeId too short", o => o["storeId"] = ((string)o["storeId"]).Substring(2) },
            { "storeId too long", o => o["storeId"] = (string)o["storeId"] + "00" },
            { "storeId not hex", o => o["storeId"] = "g" + ((string)o["storeId"]).Substring(1) },
            { "storeId as a number", o => o["storeId"] = 12345 },
            { "no keys", o => o.Remove("keys") },
            { "keys as an object", o => o["keys"] = new JObject() },
            { "keys as text", o => o["keys"] = "none" },
            { "key without id", o => Key(o).Remove("id") },
            { "key id zero", o => Key(o)["id"] = 0 },
            { "key id as text", o => Key(o)["id"] = "1" },
            { "key id too large", o => Key(o)["id"] = 4294967296L },
            { "key without wrapped", o => Key(o).Remove("wrapped") },
            { "wrapped empty", o => Key(o)["wrapped"] = "" },
            { "wrapped not base64", o => Key(o)["wrapped"] = "not base64 !!" },
            { "wrapped as a number", o => Key(o)["wrapped"] = 7 },
            { "key without check", o => Key(o).Remove("check") },
            { "check empty", o => Key(o)["check"] = "" },
            { "check not base64", o => Key(o)["check"] = "***" },
        };
        foreach (KeyValuePair<string, Action<JObject>> change in changes)
            AssertNotReady(LoadAfter(intact, change.Value), KeyringState.Damaged, change.Key);

        File.WriteAllText(_path, intact);
        Assert.AreEqual(KeyringState.Ready, Load().State, "and the unchanged text still loads, so each change above was the reason");
    }

    [Test]
    public void Load_AStoreThatNeedsANewerReader_IsNewer()
    {
        Create();
        string intact = File.ReadAllText(_path);

        AssertNotReady(LoadAfter(intact, o => o["minReader"] = Keyring.CurrentFormat + 1), KeyringState.Newer, "minReader above this version");
        AssertNotReady(LoadAfter(intact, o => { o["format"] = 5; o["minReader"] = 5; o["minWriter"] = 5; }), KeyringState.Newer, "everything newer");
        AssertNotReady(LoadAfter(intact, o => { o["format"] = 2; o.Remove("minReader"); o.Remove("minWriter"); }), KeyringState.Newer,
            "without minReader the format number counts");
        AssertNotReady(LoadAfter(intact, o => o["minReader"] = 99999999999L), KeyringState.Newer, "a very large number");

        // A newer version may keep the rest in another shape. That is "newer", not "damaged".
        AssertNotReady(LoadAfter(intact, o => { o["minReader"] = 2; o["storeId"] = new JArray(1, 2, 3); o.Remove("keys"); }), KeyringState.Newer,
            "newer, with fields this version cannot read");
    }

    [Test]
    public void Load_AStoreThatNeedsANewerWriter_IsReadyButReadOnly()
    {
        Create();
        string intact = File.ReadAllText(_path);

        Loaded loaded = LoadAfter(intact, o => o["minWriter"] = Keyring.CurrentFormat + 1);
        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        Assert.IsFalse(loaded.Keyring.WriteAllowed, "a newer Agen-Link wrote it: this version may read, not write");
        Assert.AreEqual(1, loaded.Keyring.Format);
        CollectionAssert.AreEqual(_opened[0].Keys.Enc, loaded.Keyring.Keys.Enc, "the keys still open the notes");

        loaded = LoadAfter(intact, o => { o["format"] = 2; o["minReader"] = 1; o["minWriter"] = 2; });
        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        Assert.IsFalse(loaded.Keyring.WriteAllowed);
        Assert.AreEqual(2, loaded.Keyring.Format);

        loaded = LoadAfter(intact, o => { o["format"] = 2; o["minReader"] = 1; o.Remove("minWriter"); });
        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        Assert.IsFalse(loaded.Keyring.WriteAllowed, "without minWriter the format number counts");

        loaded = LoadAfter(intact, o => { o["format"] = 2; o["minReader"] = 1; o["minWriter"] = 1; });
        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        Assert.IsTrue(loaded.Keyring.WriteAllowed, "a newer format that old versions may still write");
        Assert.AreEqual(2, loaded.Keyring.Format);
    }

    [Test]
    public void Load_WithoutTheTwoMinimumNumbers_UsesTheFormatNumber()
    {
        Create();
        string intact = File.ReadAllText(_path);

        Loaded loaded = LoadAfter(intact, o => { o.Remove("minReader"); o.Remove("minWriter"); });

        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        Assert.IsTrue(loaded.Keyring.WriteAllowed);
        Assert.AreEqual(1, loaded.Keyring.Format);
    }

    [Test]
    public void Load_WithNoKeyForThisProtector_IsLocked()
    {
        Create();
        string intact = File.ReadAllText(_path);

        AssertNotReady(LoadAfter(intact, o => Key(o)["protector"] = "passphrase"), KeyringState.Locked, "the only key is for another protector");
        AssertNotReady(LoadAfter(intact, o => Key(o)["protector"] = "STAND-IN"), KeyringState.Locked, "the name must match exactly");
        AssertNotReady(LoadAfter(intact, o => Key(o).Remove("protector")), KeyringState.Locked, "a key that names no protector");
        AssertNotReady(LoadAfter(intact, o => o["keys"] = new JArray()), KeyringState.Locked, "no keys at all");
        AssertNotReady(LoadAfter(intact, o => o["keys"] = new JArray(1, "two", JValue.CreateNull())), KeyringState.Locked, "nothing in the list is a key");

        File.WriteAllText(_path, intact);
        AssertNotReady(Load(new StandIn { ProtectorName = "another" }), KeyringState.Locked, "this system protects keys in another way");
        AssertNotReady(Load(new UnavailableKeyProtector()), KeyringState.Locked, "a system that cannot protect keys");
    }

    [Test]
    public void Load_WhenTheProtectorCannotUnwrap_IsLocked()
    {
        Create();
        string intact = File.ReadAllText(_path);

        // The stand-in refuses a block that does not start with its mark, as Windows refuses another account's block.
        Loaded loaded = LoadAfter(intact, o => Key(o)["wrapped"] = FlipOneBit((string)Key(o)["wrapped"], 0));
        AssertNotReady(loaded, KeyringState.Locked, "the protector refused");
        Assert.AreEqual(MadeElsewhere, loaded.Problem);

        File.WriteAllText(_path, intact);
        _protector.FailsWith = new InvalidOperationException("something unforeseen with SECRET-DETAIL inside");
        loaded = Load();
        AssertNotReady(loaded, KeyringState.Locked, "the protector failed in a way nobody planned for");
        StringAssert.DoesNotContain("SECRET-DETAIL", loaded.Problem);
    }

    [Test]
    public void Load_WhenTheKeyDoesNotPassItsCheck_IsDamaged()
    {
        Create();
        string intact = File.ReadAllText(_path);

        AssertNotReady(LoadAfter(intact, o => Key(o)["check"] = FlipOneBit((string)Key(o)["check"], 5)), KeyringState.Damaged, "the check value was changed");
        AssertNotReady(LoadAfter(intact, o => Key(o)["check"] = CutOneByte((string)Key(o)["check"])), KeyringState.Damaged, "the check value is too short");
        AssertNotReady(LoadAfter(intact, o => Key(o)["wrapped"] = FlipOneBit((string)Key(o)["wrapped"], 9)), KeyringState.Damaged, "the wrapped key unwraps to another key");
        AssertNotReady(LoadAfter(intact, o => Key(o)["wrapped"] = CutOneByte((string)Key(o)["wrapped"])), KeyringState.Damaged, "the wrapped key unwraps to a key of the wrong size");

        _protector.GivesBackAnotherKey = true;
        File.WriteAllText(_path, intact);
        AssertNotReady(Load(), KeyringState.Damaged, "the protector gives back another key");
    }

    [Test]
    public void Load_AfterAChangeToStoreIdWrappedOrCheck_IsNeverReady()
    {
        Create();
        string intact = File.ReadAllText(_path);
        JObject original = MemoryJson.ParseObject(intact);

        // Every single hex digit of the store id, and every byte of the wrapped key and of the check value.
        string storeId = (string)original["storeId"];
        for (int i = 0; i < storeId.Length; i++)
        {
            string changed = storeId.Substring(0, i) + (storeId[i] == '0' ? '1' : '0') + storeId.Substring(i + 1);
            AssertLockedOrDamaged(LoadAfter(intact, o => o["storeId"] = changed), "store id, digit " + i);
        }
        foreach (string field in new[] { "wrapped", "check" })
        {
            int length = Convert.FromBase64String((string)Key(original)[field]).Length;
            for (int i = 0; i < length; i++)
            {
                int at = i;
                AssertLockedOrDamaged(LoadAfter(intact, o => Key(o)[field] = FlipOneBit((string)Key(o)[field], at)), field + ", byte " + i);
            }
        }

        // Swapping in the same fields of another, perfectly good key file does not work either.
        _path = Path.Combine(_dir, "other.alk");
        Create();
        JObject other = ReadFile();
        _path = Path.Combine(_dir, "keyring.alk");
        AssertLockedOrDamaged(LoadAfter(intact, o => o["storeId"] = (string)other["storeId"]), "another store's id");
        AssertLockedOrDamaged(LoadAfter(intact, o => Key(o)["wrapped"] = (string)Key(other)["wrapped"]), "another store's key");
        AssertLockedOrDamaged(LoadAfter(intact, o => Key(o)["check"] = (string)Key(other)["check"]), "another store's check value");
        AssertLockedOrDamaged(LoadAfter(intact, o => o["keys"] = other["keys"].DeepClone()), "another store's whole key entry");
    }

    private static void AssertLockedOrDamaged(Loaded loaded, string change)
    {
        Assert.IsTrue(loaded.State == KeyringState.Locked || loaded.State == KeyringState.Damaged, "a change to the " + change + " gave " + loaded.State);
        Assert.IsNull(loaded.Keyring, "no keys after a change to the " + change);
    }

    [Test]
    public void Load_IgnoresFieldsItDoesNotKnow()
    {
        Keyring created = Create();
        string intact = File.ReadAllText(_path);

        Loaded loaded = LoadAfter(intact, o =>
        {
            o["writtenBy"] = "9.9.9";
            o["recovery"] = new JObject { ["salt"] = "AAAA", ["rounds"] = 210000 };
            Key(o)["label"] = "this PC";
            Key(o)["added"] = "2027-01-01T00:00:00Z";
            o["storeId"] = ((string)o["storeId"]).ToUpperInvariant();   // the same bytes, written differently
        });

        Assert.AreEqual(KeyringState.Ready, loaded.State, loaded.Problem);
        CollectionAssert.AreEqual(created.Keys.Enc, loaded.Keyring.Keys.Enc);
        CollectionAssert.AreEqual(created.StoreId, loaded.Keyring.StoreId);
    }

    [Test]
    public void Load_DoesNotNeedTheDateTheFileWasMade()
    {
        // The date is there for people to read. Nobody should lose a memory over it.
        Create();
        string intact = File.ReadAllText(_path);

        Assert.AreEqual(KeyringState.Ready, LoadAfter(intact, o => o.Remove("created")).State, "no date");
        Assert.AreEqual(KeyringState.Ready, LoadAfter(intact, o => o["created"] = "last Tuesday").State, "a date nobody can read");
        Assert.AreEqual(KeyringState.Ready, LoadAfter(intact, o => o["created"] = 20261224).State, "a date as a number");
    }

    [Test]
    public void Load_ToleratesAByteOrderMarkInFront()
    {
        // Some programs put one there when a text file is saved again. The content is the same.
        Create();
        byte[] intact = File.ReadAllBytes(_path);
        File.WriteAllBytes(_path, new byte[] { 0xEF, 0xBB, 0xBF }.Concat(intact).ToArray());

        Assert.AreEqual(KeyringState.Ready, Load().State);
    }

    [Test]
    public void Load_UsesTheLastKeyThatIsForThisProtector()
    {
        Keyring created = Create();
        string intact = File.ReadAllText(_path);
        Func<JObject, JObject> useless = o =>
        {
            var copy = (JObject)Key(o).DeepClone();
            copy["wrapped"] = Convert.ToBase64String(Encoding.ASCII.GetBytes("XX-not-made-by-the-stand-in"));
            return copy;
        };
        Func<JObject> forAnotherProtector = () => new JObject { ["id"] = 7, ["protector"] = "passphrase", ["salt"] = "AAAA", ["wrapped"] = 12345 };

        Loaded loaded = LoadAfter(intact, o => o["keys"] = new JArray(useless(o), Key(o).DeepClone()));
        Assert.AreEqual(KeyringState.Ready, loaded.State, "an older key that no longer opens, then the current one");
        CollectionAssert.AreEqual(created.Keys.Enc, loaded.Keyring.Keys.Enc);

        loaded = LoadAfter(intact, o => o["keys"] = new JArray(Key(o).DeepClone(), useless(o)));
        AssertNotReady(loaded, KeyringState.Locked, "the last one counts, also when an earlier one would open");

        loaded = LoadAfter(intact, o => { JObject broken = (JObject)Key(o).DeepClone(); broken.Remove("wrapped"); o["keys"] = new JArray(Key(o).DeepClone(), broken); });
        AssertNotReady(loaded, KeyringState.Damaged, "and also when the last one is broken");

        loaded = LoadAfter(intact, o => o["keys"] = new JArray(Key(o).DeepClone(), forAnotherProtector()));
        Assert.AreEqual(KeyringState.Ready, loaded.State, "a key for another protector, in a shape of its own, is passed over");

        loaded = LoadAfter(intact, o => { JObject second = (JObject)Key(o).DeepClone(); second["id"] = 2; o["keys"] = new JArray(useless(o), second); });
        Assert.AreEqual(KeyringState.Ready, loaded.State);
        Assert.AreEqual(2U, loaded.Keyring.Keys.KeyId, "the key's own number is used for what it seals");
    }

    [Test]
    public void Load_ProblemTextHoldsNoKeyMaterial_AndNoPath()
    {
        Keyring created = Create();
        string intact = File.ReadAllText(_path);
        JObject file = MemoryJson.ParseObject(intact);
        var secrets = new List<string>
        {
            (string)Key(file)["wrapped"], (string)Key(file)["check"], (string)file["storeId"],
            Convert.ToBase64String(_protector.LastKeyCopy), Hex(_protector.LastKeyCopy),
            Convert.ToBase64String(created.Keys.Enc), Convert.ToBase64String(created.Keys.Mac),
        };
        var problems = new List<string>
        {
            LoadAfter(intact, o => o["magic"] = "nope").Problem,                                             // damaged
            LoadAfter(intact, o => o["storeId"] = (string)o["storeId"] + "zz").Problem,                      // damaged
            LoadAfter(intact, o => Key(o)["wrapped"] = (string)Key(o)["wrapped"] + "*").Problem,             // damaged
            LoadAfter(intact, o => o["minReader"] = 2).Problem,                                              // newer
            LoadAfter(intact, o => Key(o)["protector"] = "passphrase").Problem,                              // locked
            LoadAfter(intact, o => Key(o)["wrapped"] = FlipOneBit((string)Key(o)["wrapped"], 0)).Problem,    // locked
            LoadAfter(intact, o => Key(o)["check"] = FlipOneBit((string)Key(o)["check"], 0)).Problem,        // locked
        };
        File.Delete(_path);
        problems.Add(Load().Problem);                                                                       // missing

        foreach (string problem in problems)
        {
            AssertPlainSentence(problem);
            foreach (string secret in secrets) StringAssert.DoesNotContain(secret, problem);
            Assert.IsFalse(Regex.IsMatch(problem, "[0-9A-Za-z+/=]{16,}"), "nothing that looks like encoded bytes: " + problem);
        }
        Assert.AreEqual(6, problems.Distinct().Count(), "missing, damaged, newer and the three kinds of locked each have their own sentence");
    }

    [Test]
    public void Load_NeverWritesOrMovesAnything()
    {
        Create();
        string intact = File.ReadAllText(_path);
        var states = new Dictionary<string, Action<JObject>>
        {
            { "ready", o => { } },
            { "damaged", o => o.Remove("magic") },
            { "newer", o => o["minReader"] = 2 },
            { "locked", o => Key(o)["check"] = FlipOneBit((string)Key(o)["check"], 1) },
            { "read-only", o => o["minWriter"] = 2 },
        };
        foreach (KeyValuePair<string, Action<JObject>> state in states)
        {
            JObject file = MemoryJson.ParseObject(intact);
            state.Value(file);
            WriteFile(file);
            File.SetLastWriteTimeUtc(_path, new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            byte[] before = File.ReadAllBytes(_path);

            Load();

            CollectionAssert.AreEqual(before, File.ReadAllBytes(_path), state.Key);
            Assert.AreEqual(new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(_path), state.Key);
            CollectionAssert.AreEqual(new[] { _path }, Directory.GetFileSystemEntries(_dir), state.Key);
        }
    }

    // ---- the spare copy ------------------------------------------------------------------------------------------------

    [Test]
    public void SpareNeedsWriting_SaysWhenTheSpareIsNoGoodCopy()
    {
        Create();
        string spare = Path.Combine(_dir, "keyring.bak");
        string intact = File.ReadAllText(_path);
        Func<bool> needed = () => Keyring.SpareNeedsWriting(_path, spare, _protector);
        Func<Action<JObject>, bool> neededAfter = change =>
        {
            JObject file = MemoryJson.ParseObject(intact);
            change(file);
            File.WriteAllText(spare, file.ToString(Formatting.None));
            return needed();
        };

        Assert.IsTrue(needed(), "there is none");
        File.Copy(_path, spare);
        Assert.IsFalse(needed(), "it is the same");
        Assert.IsTrue(neededAfter(o => o.Remove("magic")), "it is damaged");
        Assert.IsTrue(neededAfter(o => Key(o)["check"] = FlipOneBit((string)Key(o)["check"], 5)), "it does not pass its check");
        Assert.IsTrue(neededAfter(o => o["created"] = "2020-01-02T03:04:05Z"), "it opens but is not the same");
        Assert.IsFalse(neededAfter(o => o["minReader"] = 2), "a newer version made it: hands off");
        Assert.IsFalse(neededAfter(o => o["minWriter"] = 2), "a newer version says that this one may not write");
        File.Delete(_path);
        Assert.IsFalse(needed(), "nothing to copy from");
    }

    [Test]
    public void Copy_WritesTheSameBytes_AndOnlyFromAKeyFileOfThatMemory()
    {
        Keyring made = Create();
        byte[] key = File.ReadAllBytes(_path);
        string spare = Path.Combine(_dir, "keyring.bak");
        string aside = Path.Combine(_dir, "quarantine");
        Keyring.Copy(_path, spare, _protector, made.StoreId, null);
        CollectionAssert.AreEqual(key, File.ReadAllBytes(spare));

        // The way back: what is in the way is set aside.
        File.WriteAllText(_path, "damaged");
        Keyring.Copy(spare, _path, _protector, made.StoreId, aside);
        CollectionAssert.AreEqual(key, File.ReadAllBytes(_path));
        Assert.AreEqual("damaged", File.ReadAllText(Path.Combine(aside, "keyring.alk")));

        // A source that is not this memory's key changes nothing at all.
        File.WriteAllText(_path, "damaged again");
        Assert.Throws<IOException>(() => Keyring.Copy(spare, _path, _protector, new byte[16], aside), "another memory's id");
        File.WriteAllText(spare, "damaged too");
        Assert.Throws<IOException>(() => Keyring.Copy(spare, _path, _protector, made.StoreId, aside));
        File.Delete(spare);
        IOException missing = Assert.Throws<IOException>(() => Keyring.Copy(spare, _path, _protector, made.StoreId, aside));
        AssertPlainSentence(missing.Message);
        Assert.AreEqual("damaged again", File.ReadAllText(_path));
        Assert.AreEqual(1, Directory.GetFiles(aside).Length);
        Assert.AreEqual(0, Directory.GetFiles(_dir, "*.tmp").Length);
    }

    [Test]
    public void Load_NeverThrows()
    {
        Keyring keyring;
        string problem;
        Assert.AreEqual(KeyringState.Missing, Keyring.TryLoad(null, _protector, out keyring, out problem));
        AssertPlainSentence(problem);
        Assert.AreEqual(KeyringState.Missing, Keyring.TryLoad("", _protector, out keyring, out problem));
        Assert.AreNotEqual(KeyringState.Ready, Keyring.TryLoad(_dir + "\\a|b<c>.alk", _protector, out keyring, out problem), "a name no file can have");
        Assert.IsNull(keyring);
        AssertPlainSentence(problem);

        Create();
        Assert.AreEqual(KeyringState.Locked, Keyring.TryLoad(_path, null, out keyring, out problem), "nothing to unwrap the key with");
        Assert.IsNull(keyring);
        AssertPlainSentence(problem);

        Directory.CreateDirectory(Path.Combine(_dir, "folder.alk"));
        _path = Path.Combine(_dir, "folder.alk");
        AssertNotReady(Load(), KeyringState.Locked, "a folder where the key file should be");
    }

    [Test]
    public void Load_AFileThatAnotherProgramHolds_IsLockedForNow_AndFineAfterwards()
    {
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) Assert.Ignore("Windows only");
        Create();

        Loaded loaded;
        using (new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            loaded = Load();
        AssertNotReady(loaded, KeyringState.Locked, "it is there but cannot be read right now: that is neither missing nor damaged");

        Assert.AreEqual(KeyringState.Ready, Load().State, "nothing was harmed");
    }
}
