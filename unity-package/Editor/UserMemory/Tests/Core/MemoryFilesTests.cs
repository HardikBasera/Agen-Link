using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// The memory's file handling: replacing a file while others read it, the writer lock, setting files aside and
/// cleaning up. Every test works in its own folder inside the system's temp folder and removes it afterwards.
/// Most tests replace the waiting (<see cref="MemoryFiles.Sleep"/>) with a list of the waits that were asked for,
/// so they take no time and do not depend on the clock.
/// </summary>
public class MemoryFilesTests
{
    private const string BusyMessage = "The memory is busy. Another Agen-Link window is saving. Try again in a moment.";

    /// <summary>Windows' own number for "already exists", as an exception carries it.</summary>
    private const int AlreadyExists = unchecked((int)0x800700B7);

    private string _dir;
    private Action<int> _realSleep;

    [SetUp]
    public void MakeFolder()
    {
        _realSleep = MemoryFiles.Sleep;
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) Assert.Ignore("The memory's file handling is for Windows.");
        _dir = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void RemoveFolder()
    {
        MemoryFiles.Sleep = _realSleep;
        MemoryFiles.MoveFileExMissing = false;
        if (_dir == null) return;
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

    private string In(params string[] parts)
    {
        string path = _dir;
        foreach (string part in parts) path = Path.Combine(path, part);
        return path;
    }

    private static byte[] Bytes(string text) { return Encoding.UTF8.GetBytes(text); }

    private static string Text(byte[] bytes) { return Encoding.UTF8.GetString(bytes); }

    private string[] Temps() { return Directory.GetFiles(_dir, "*.tmp"); }

    /// <summary>Replaces the waiting with a list of the waits asked for. The action gets the number of the wait (1, 2, ...).</summary>
    private static List<int> CountWaits(Action<int> onWait = null)
    {
        var waits = new List<int>();
        MemoryFiles.Sleep = ms =>
        {
            int number;
            lock (waits) { waits.Add(ms); number = waits.Count; }
            if (onWait != null) onWait(number);
        };
        return waits;
    }

    /// <summary>A message may name the file. It must not say where the file is: the folder holds the user's name.</summary>
    private void AssertNamesOnlyTheFile(string message, string fileName)
    {
        StringAssert.Contains(fileName, message);
        StringAssert.DoesNotContain(_dir, message);
        StringAssert.DoesNotContain(Path.GetFileName(_dir), message);
        Assert.IsFalse(message.Contains("\\") || message.Contains("/"), "no path in: " + message);
        Assert.IsFalse(message.Any(char.IsControl), "safe to show in Unity's Console");
    }

    /// <summary>The waits of a writer that finds the file in use: 20, 40, 80 ... ms, each with up to a quarter more.</summary>
    private static void AssertGrowingWaits(List<int> waits, int count)
    {
        Assert.AreEqual(count, waits.Count, "waits: " + string.Join(",", waits.Select(w => w.ToString()).ToArray()));
        for (int i = 0; i < count; i++)
        {
            int smallest = 20 << i;
            Assert.GreaterOrEqual(waits[i], smallest, "wait " + (i + 1));
            Assert.LessOrEqual(waits[i], smallest + smallest / 4, "wait " + (i + 1));
        }
    }

    // ---- WriteAtomic -------------------------------------------------------------------------------------------

    [Test]
    public void WriteAtomic_MakesANewFile_AlsoInAFolderThatIsNotThereYet()
    {
        string path = In("notes", "deeper", "k7m2q9x4bt.alm");
        byte[] bytes = { 1, 2, 3, 0, 255, 4 };

        MemoryFiles.WriteAtomic(path, bytes);

        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(In("notes", "deeper")), "the file and nothing else, no temp file");
    }

    [Test]
    public void WriteAtomic_ReplacesAFile_WithExactlyTheNewBytes()
    {
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Bytes("a long first version of the file"));

        MemoryFiles.WriteAtomic(path, Bytes("short"));
        Assert.AreEqual("short", Text(File.ReadAllBytes(path)), "nothing of the longer old file is left behind");

        MemoryFiles.WriteAtomic(path, new byte[0]);
        Assert.AreEqual(0, new FileInfo(path).Length, "an empty file is allowed");

        MemoryFiles.WriteAtomic(path, Bytes("third"));
        Assert.AreEqual("third", Text(File.ReadAllBytes(path)));
        CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(_dir), "no temp file is left");
    }

    [Test]
    public void WriteAtomic_WritesATempFileBesideTheTarget_NamedAfterItAndThisProcess()
    {
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Bytes("old"));
        var blocker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string[] seen = null;
        try
        {
            // While the target cannot be replaced, the finished temp file waits beside it. Look, then let go.
            CountWaits(number =>
            {
                if (number != 1) return;
                seen = Temps();
                blocker.Dispose();
            });
            MemoryFiles.WriteAtomic(path, Bytes("new"));
        }
        finally
        {
            blocker.Dispose();
        }

        Assert.IsNotNull(seen, "the writer had to wait once");
        Assert.AreEqual(1, seen.Length);
        Match name = Regex.Match(Path.GetFileName(seen[0]), "^index\\.alm\\.([0-9]+)\\.[0-9a-f]{8}\\.tmp$");
        Assert.IsTrue(name.Success, "temp file name: " + Path.GetFileName(seen[0]));
        using (System.Diagnostics.Process me = System.Diagnostics.Process.GetCurrentProcess())
            Assert.AreEqual(me.Id.ToString(), name.Groups[1].Value, "the process id is in the name");
        Assert.AreEqual("new", Text(File.ReadAllBytes(path)));
        Assert.AreEqual(0, Temps().Length);
    }

    [Test]
    public void WriteAtomic_WaitsAndTriesAgain_WhileAnotherProgramHasTheFile()
    {
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Bytes("old"));
        var blocker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        List<int> waits;
        try
        {
            waits = CountWaits(number => { if (number == 3) blocker.Dispose(); });
            MemoryFiles.WriteAtomic(path, Bytes("new"));
        }
        finally
        {
            blocker.Dispose();
        }

        AssertGrowingWaits(waits, 3);
        Assert.AreEqual("new", Text(File.ReadAllBytes(path)));
        Assert.AreEqual(0, Temps().Length);
    }

    [Test]
    public void WriteAtomic_GivesUpAfterEightMoreTries_KeepsTheOldFileAndCleansUp()
    {
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Bytes("old"));
        List<int> waits = CountWaits();

        IOException error;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            error = Assert.Throws<IOException>(() => MemoryFiles.WriteAtomic(path, Bytes("new")));

        AssertGrowingWaits(waits, 8);
        Assert.IsTrue(waits.Where((wait, i) => wait != 20 << i).Any(), "the waits get a little extra each, so that two waiting programs do not keep step");
        AssertNamesOnlyTheFile(error.Message, "index.alm");
        StringAssert.Contains("Another program is using the file", error.Message);
        Assert.AreEqual("old", Text(File.ReadAllBytes(path)), "the old file is untouched");
        Assert.AreEqual(0, Temps().Length, "the temp file was removed");
    }

    [Test]
    public void WriteAtomic_OntoAFolder_FailsWithAPlainMessage()
    {
        string path = In("index.alm");
        Directory.CreateDirectory(path);
        List<int> waits = CountWaits();

        IOException error = Assert.Throws<IOException>(() => MemoryFiles.WriteAtomic(path, Bytes("new")));

        AssertNamesOnlyTheFile(error.Message, "index.alm");
        Assert.AreEqual(0, waits.Count, "a folder in the way does not go away by waiting");
        Assert.IsTrue(Directory.Exists(path), "the folder is still there");
        Assert.AreEqual(0, Temps().Length);
    }

    [Test]
    public void WriteAtomic_OntoAReadOnlyFile_FailsAtOnce_AndLeavesIt()
    {
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Bytes("old"));
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            List<int> waits = CountWaits();

            IOException error = Assert.Throws<IOException>(() => MemoryFiles.WriteAtomic(path, Bytes("new")));

            AssertNamesOnlyTheFile(error.Message, "index.alm");
            StringAssert.Contains("read-only", error.Message);
            Assert.AreEqual(0, waits.Count, "Windows answers as for a file in use, but waiting does not make this one writable");
            Assert.AreEqual("old", Text(File.ReadAllBytes(path)));
            Assert.AreEqual(0, Temps().Length);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);   // or the folder cannot be removed
        }
    }

    [Test]
    public void WriteAtomic_WhileAReaderKeepsTheFileOpen_TheReaderStillGetsTheWholeOldFile()
    {
        string path = In("note.alm");
        byte[] old = Version(1), fresh = Version(2);
        MemoryFiles.WriteAtomic(path, old);

        // The reader opens the file the way ReadShared does and has read half of it when the writer comes.
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var seen = new byte[old.Length + 100];
        int got = 0;
        Action readTheRest = () =>
        {
            int n;
            while (got < seen.Length && (n = reader.Read(seen, got, seen.Length - got)) > 0) got += n;
            reader.Dispose();
        };
        try
        {
            got = reader.Read(seen, 0, old.Length / 2);
            // Windows keeps the writer waiting until the reader is done; a system that does not would replace at once.
            bool finished = false;
            CountWaits(number => { if (!finished) { finished = true; readTheRest(); } });

            MemoryFiles.WriteAtomic(path, fresh);

            if (!finished) readTheRest();
        }
        finally
        {
            reader.Dispose();
        }

        CollectionAssert.AreEqual(old, seen.Take(got).ToArray(), "the reader got the old file whole, not a mix of two versions");
        CollectionAssert.AreEqual(fresh, MemoryFiles.ReadShared(path));
        Assert.AreEqual(0, Temps().Length);
    }

    /// <summary>The bytes of version n: its number, then a length and a content that depend on it, so a mix of two versions shows.</summary>
    private static byte[] Version(int n)
    {
        var bytes = new byte[600 + (n * 977) % 9000];
        bytes[0] = (byte)n;
        bytes[1] = (byte)(n >> 8);
        for (int i = 2; i < bytes.Length; i++) bytes[i] = (byte)(n * 31 + i * 7);
        return bytes;
    }

    /// <summary>Null when the bytes are one whole version that is not older than the newest one this reader has seen.</summary>
    private static string WhatIsWrong(byte[] bytes, int lastVersion, ref int newest)
    {
        if (bytes == null || bytes.Length < 2) return "a read gave " + (bytes == null ? "nothing" : bytes.Length + " bytes");
        int version = bytes[0] | (bytes[1] << 8);
        if (version > lastVersion) return "a read gave version " + version + ", which was never written";
        byte[] whole = Version(version);
        if (whole.Length != bytes.Length) return "version " + version + " came back with " + bytes.Length + " bytes instead of " + whole.Length;
        for (int i = 0; i < whole.Length; i++)
            if (whole[i] != bytes[i]) return "version " + version + " came back with other content at byte " + i;
        if (version < newest) return "version " + version + " came back after version " + newest;
        newest = version;
        return null;
    }

    [Test]
    public void WriteAtomic_ReplacingAFileThreeHundredTimes_NeverShowsReadersAHalfWrittenFile()
    {
        const int versions = 300;
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Version(0));

        // Windows does not replace a file while somebody has it open, so the writer waits and tries again. Two readers
        // that never pause could keep it waiting for ever. Real readers read once per request; to be like them, the
        // readers here stand back as soon as the writer says it is waiting, and the writer waits only until they have.
        Thread writer = Thread.CurrentThread;
        int writerWaiting = 0, reading = 0, stop = 0, reads = 0;
        var problems = new List<string>();
        MemoryFiles.Sleep = ms =>
        {
            if (Thread.CurrentThread != writer) { Thread.Sleep(1); return; }
            Interlocked.Exchange(ref writerWaiting, 1);   // a reader that starts after this sees it; one that started before is waited for
            var patience = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref reading) != 0 && patience.ElapsedMilliseconds < 5000) Thread.Yield();
        };

        ThreadStart read = () =>
        {
            int newest = 0;
            while (Volatile.Read(ref stop) == 0)
            {
                Interlocked.Increment(ref reading);
                try
                {
                    if (Volatile.Read(ref writerWaiting) != 0) { Thread.Yield(); continue; }
                    byte[] bytes = MemoryFiles.ReadShared(path);
                    Interlocked.Increment(ref reads);
                    string wrong = WhatIsWrong(bytes, versions, ref newest);
                    if (wrong != null) lock (problems) problems.Add(wrong);
                }
                catch (Exception e)
                {
                    lock (problems) problems.Add("a read failed with " + e.GetType().Name);
                }
                finally
                {
                    Interlocked.Decrement(ref reading);
                }
            }
        };
        var readers = new[] { new Thread(read), new Thread(read) };
        foreach (Thread reader in readers) reader.Start();
        try
        {
            for (int version = 1; version <= versions; version++)
            {
                MemoryFiles.WriteAtomic(path, Version(version));
                Volatile.Write(ref writerWaiting, 0);
            }
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            foreach (Thread reader in readers) reader.Join();
        }

        Assert.AreEqual(0, problems.Count, string.Join("; ", problems.Take(5).ToArray()));
        Assert.Greater(reads, 100, "the readers were reading all the while");
        CollectionAssert.AreEqual(Version(versions), MemoryFiles.ReadShared(path), "the last version is in place");
        Assert.AreEqual(0, Temps().Length, "no temp file is left");
    }

    [Test]
    public void WriteAtomic_GetsThroughWhileTwoReadersKeepReading_WithTheRealWaiting()
    {
        // The test above takes the waiting out and lets the readers stand back. This one leaves everything as it is
        // in use: the writer really waits, and two readers read again a millisecond after each read without ever
        // being told that somebody wants to write.
        const int versions = 60;
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Version(0));

        int stop = 0, reads = 0, written = 0;
        var problems = new List<string>();
        ThreadStart read = () =>
        {
            int newest = 0;
            while (Volatile.Read(ref stop) == 0)
            {
                try
                {
                    byte[] bytes = MemoryFiles.ReadShared(path);
                    Interlocked.Increment(ref reads);
                    string wrong = WhatIsWrong(bytes, versions, ref newest);
                    if (wrong != null) lock (problems) problems.Add(wrong);
                }
                catch (Exception e)
                {
                    lock (problems) problems.Add("a read failed with " + e.GetType().Name);
                }

                // About a millisecond, measured here: Thread.Sleep(1) takes up to sixteen on some systems, and then
                // the writer would be done before the readers have read much.
                var pause = System.Diagnostics.Stopwatch.StartNew();
                while (pause.ElapsedTicks < System.Diagnostics.Stopwatch.Frequency / 1000) Thread.Yield();
            }
        };
        var readers = new[] { new Thread(read), new Thread(read) };
        foreach (Thread reader in readers) reader.Start();
        try
        {
            for (int version = 1; version <= versions; version++)
            {
                MemoryFiles.WriteAtomic(path, Version(version));   // gives up with an IOException after nine tries
                written++;
            }
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            foreach (Thread reader in readers) reader.Join();
        }

        Assert.AreEqual(versions, written, "every write got through");
        Assert.AreEqual(0, problems.Count, string.Join("; ", problems.Take(5).ToArray()));
        Assert.Greater(reads, versions / 2, "the readers were reading all the while");
        CollectionAssert.AreEqual(Version(versions), MemoryFiles.ReadShared(path), "the last version is in place");
        Assert.AreEqual(0, Temps().Length, "no temp file is left");
    }

    [Test]
    public void WriteAtomic_WaitsWhileSomebodyHasTheNewTempFileOpen()
    {
        // A virus scanner opens a file that has just been written. While it reads, Windows will not rename the file.
        string path = In("index.alm");
        MemoryFiles.WriteAtomic(path, Bytes("old"));

        // The temp file's name is not known beforehand. So the target is held first: at the first wait the finished
        // temp file is there to be opened, and from then on only the temp file is in use.
        var onTarget = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        FileStream onTemp = null;
        List<int> waits;
        try
        {
            waits = CountWaits(number =>
            {
                if (number == 1)
                {
                    onTemp = new FileStream(Temps().Single(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    onTarget.Dispose();
                }
                if (number == 3) onTemp.Dispose();
            });
            MemoryFiles.WriteAtomic(path, Bytes("new"));
        }
        finally
        {
            onTarget.Dispose();
            if (onTemp != null) onTemp.Dispose();
        }

        AssertGrowingWaits(waits, 3);
        Assert.AreEqual("new", Text(File.ReadAllBytes(path)));
        Assert.AreEqual(0, Temps().Length);
    }

    [Test]
    public void WriteAtomic_WhenAFileStandsWhereTheFolderShouldBe_SaysSo()
    {
        File.WriteAllBytes(In("notes"), Bytes("a file, not a folder"));
        List<int> waits = CountWaits();

        foreach (string path in new[] { In("notes", "k7m2q9x4bt.alm"), In("notes", "deeper", "k7m2q9x4bt.alm") })
        {
            IOException error = Assert.Throws<IOException>(() => MemoryFiles.WriteAtomic(path, Bytes("new")));
            AssertNamesOnlyTheFile(error.Message, "k7m2q9x4bt.alm");
            StringAssert.Contains("in the way of its folder", error.Message);
            Assert.AreNotEqual(AlreadyExists, error.HResult, "this must not read like 'the file is already there'");

            error = Assert.Throws<IOException>(() => MemoryFiles.WriteNew(path, Bytes("new")));
            StringAssert.Contains("in the way of its folder", error.Message);
            Assert.AreNotEqual(AlreadyExists, error.HResult);
        }

        Assert.AreEqual(0, waits.Count, "waiting does not turn a file into a folder");
        Assert.AreEqual("a file, not a folder", Text(File.ReadAllBytes(In("notes"))));
        CollectionAssert.AreEqual(new[] { In("notes") }, Directory.GetFileSystemEntries(_dir), "nothing else was made");
    }

    [Test]
    public void WriteAtomic_RefusesMissingArguments()
    {
        Assert.Throws<ArgumentNullException>(() => MemoryFiles.WriteAtomic(In("a.alm"), null));
        Assert.Throws<ArgumentException>(() => MemoryFiles.WriteAtomic(null, new byte[1]));
        Assert.Throws<ArgumentException>(() => MemoryFiles.WriteAtomic("", new byte[1]));
        Assert.AreEqual(0, Directory.GetFiles(_dir).Length);
    }

    // ---- full paths only ---------------------------------------------------------------------------------------

    /// <summary>
    /// Other ways to write a folder that is there, none of them a full path: Windows completes each one from the
    /// current folder or the current drive. Only spellings that lead to this very folder from where the tests run
    /// are given back, so that a function which wrongly accepts one still writes nowhere but into the test's folder.
    /// </summary>
    internal static List<string> SpellingsThatAreNotFullPaths(string folder)
    {
        string here = Directory.GetCurrentDirectory();
        string root = Path.GetPathRoot(folder);        // "C:\"
        string rest = folder.Substring(root.Length);   // "Users\...\agenlink-memory-..."
        var candidates = new List<string> { root.Substring(0, 2) + rest, "\\" + rest, "/" + rest.Replace('\\', '/') };
        if (string.Equals(Path.GetPathRoot(here), root, StringComparison.OrdinalIgnoreCase))
        {
            int depth = here.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries).Length;
            string up = string.Join("\\", Enumerable.Repeat("..", depth).ToArray());
            candidates.Add(depth == 0 ? rest : up + "\\" + rest);
        }

        var spellings = new List<string>();
        foreach (string candidate in candidates)
        {
            string full;
            try { full = Path.GetFullPath(candidate); }
            catch (Exception) { continue; }
            if (string.Equals(full.TrimEnd('\\'), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) spellings.Add(candidate);
        }
        return spellings;
    }

    private void AssertNeedsAFullPath(TestDelegate change, string spelling)
    {
        ArgumentException error = Assert.Throws<ArgumentException>(change, "not a full path: " + spelling);
        StringAssert.Contains("full path", error.Message);
        StringAssert.DoesNotContain(Path.GetFileName(_dir), error.Message, "the message does not repeat the path");
    }

    [Test]
    public void ChangingAFile_NeedsAFullPath_SoThatNothingLandsInTheCurrentFolder()
    {
        // Inside Unity the current folder is the project: the one place where nothing of the memory may be written.
        // A path that Windows would complete from the current folder or drive is refused before anything is touched.
        List<string> spellings = SpellingsThatAreNotFullPaths(_dir);
        if (spellings.Count == 0) Assert.Ignore("From the current folder there is no relative way to write the test's folder.");
        string oldTemp = Make("old.alm.1.00000000.tmp", true);
        string real = Make("real.alm", false);
        List<int> waits = CountWaits();

        foreach (string folder in spellings)
        {
            AssertNeedsAFullPath(() => MemoryFiles.WriteAtomic(folder + "\\written.alm", Bytes("x")), folder);
            AssertNeedsAFullPath(() => MemoryFiles.WriteNew(folder + "\\new.alm", Bytes("x")), folder);
            AssertNeedsAFullPath(() => { using (MemoryFiles.Lock(folder + "\\store.lock", 0)) { } }, folder);
            AssertNeedsAFullPath(() => MemoryFiles.MoveAside(folder + "\\real.alm", In("aside")), folder);
            AssertNeedsAFullPath(() => MemoryFiles.MoveAside(real, folder + "\\aside"), folder);
            Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps(folder, TimeSpan.FromMinutes(10)), "cleaning up leaves such a folder alone: " + folder);
        }

        CollectionAssert.AreEquivalent(new[] { oldTemp, real }, Directory.GetFileSystemEntries(_dir), "nothing was made, moved or deleted");
        Assert.AreEqual(0, waits.Count);
        Assert.AreEqual(1, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.FromMinutes(10)), "under its full path the same folder is cleaned");
    }

    [Test]
    public void ChangingAFile_RefusesAPathThatNamesNoFile_OrAStreamInsideAnotherFile()
    {
        string real = Make("real.alm", false);
        List<int> waits = CountWaits();

        // A path that ends in a slash names a folder. Making the folders on the way to it would leave one behind.
        string noFile = In("store.lock") + "\\";
        Assert.Throws<ArgumentException>(() => { using (MemoryFiles.Lock(noFile, 0)) { } });
        Assert.Throws<ArgumentException>(() => MemoryFiles.WriteAtomic(noFile, Bytes("x")));
        Assert.Throws<ArgumentException>(() => MemoryFiles.WriteNew(noFile, Bytes("x")));
        Assert.Throws<ArgumentException>(() => MemoryFiles.MoveAside(noFile, In("aside")));

        // After a colon comes the name of a second stream inside a file: content that no folder listing shows.
        foreach (string stream in new[] { In("notes") + ":hidden.alm", In("notes:hidden", "k7m2q9x4bt.alm") })
        {
            Assert.Throws<ArgumentException>(() => { using (MemoryFiles.Lock(stream, 0)) { } }, stream.Substring(_dir.Length));
            Assert.Throws<ArgumentException>(() => MemoryFiles.WriteAtomic(stream, Bytes("x")), stream.Substring(_dir.Length));
            Assert.Throws<ArgumentException>(() => MemoryFiles.WriteNew(stream, Bytes("x")), stream.Substring(_dir.Length));
            Assert.Throws<ArgumentException>(() => MemoryFiles.MoveAside(stream, In("aside")), stream.Substring(_dir.Length));
        }
        Assert.Throws<ArgumentException>(() => MemoryFiles.MoveAside(real, In("aside") + ":hidden"));

        CollectionAssert.AreEqual(new[] { real }, Directory.GetFileSystemEntries(_dir), "nothing was made, not even a folder");
        Assert.AreEqual(0, waits.Count);
    }

    // ---- WriteNew ----------------------------------------------------------------------------------------------

    [Test]
    public void WriteNew_MakesTheFile_ButNeverReplacesOne()
    {
        string path = In("store", "keyring.alk");

        MemoryFiles.WriteNew(path, Bytes("first"));
        Assert.AreEqual("first", Text(File.ReadAllBytes(path)));

        IOException error = Assert.Throws<IOException>(() => MemoryFiles.WriteNew(path, Bytes("second")));
        AssertNamesOnlyTheFile(error.Message, "keyring.alk");
        StringAssert.Contains("already there", error.Message);
        Assert.AreEqual(AlreadyExists, error.HResult, "a caller can tell 'already there' from every other failure by this number");
        Assert.AreEqual("first", Text(File.ReadAllBytes(path)), "the file that was there is unchanged");
        CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(In("store")), "no temp file is left");
    }

    [Test]
    public void WriteNew_OntoAFolder_IsNotCalledAlreadyThere()
    {
        // "Already there" tells the caller to load the file instead. A folder of that name cannot be loaded.
        string path = In("keyring.alk");
        Directory.CreateDirectory(path);

        IOException error = Assert.Throws<IOException>(() => MemoryFiles.WriteNew(path, Bytes("mine")));

        AssertNamesOnlyTheFile(error.Message, "keyring.alk");
        StringAssert.Contains("folder with that name", error.Message);
        Assert.AreNotEqual(AlreadyExists, error.HResult);
        Assert.AreEqual(0, Directory.GetFileSystemEntries(path).Length, "nothing was put into the folder");
        Assert.AreEqual(0, Temps().Length);
    }

    [Test]
    public void WriteNew_FromSeveralThreadsAtOnce_OnlyOneMakesTheFile()
    {
        // Two Unity Editors make their first save in the same moment. Each has written its temp file before the
        // other's file is in place, so only the last step can tell: the rename has to refuse, never replace.
        const int writers = 6;
        for (int round = 0; round < 5; round++)
        {
            string path = In("round" + round, "keyring.alk");
            var made = new List<int>();
            var refused = new List<string>();
            using (var start = new ManualResetEventSlim())
            {
                var threads = new List<Thread>();
                for (int i = 0; i < writers; i++)
                {
                    int me = i;
                    threads.Add(new Thread(() =>
                    {
                        start.Wait(10000);
                        try
                        {
                            MemoryFiles.WriteNew(path, Version(me + 1));
                            lock (made) made.Add(me);
                        }
                        catch (Exception e)
                        {
                            lock (refused) refused.Add(e.GetType().Name + (e.HResult == AlreadyExists ? ", already there" : ", something else"));
                        }
                    }));
                }
                foreach (Thread thread in threads) thread.Start();
                start.Set();
                foreach (Thread thread in threads) thread.Join();
            }

            Assert.AreEqual(1, made.Count, "exactly one writer made the file");
            Assert.AreEqual(writers - 1, refused.Count);
            Assert.IsTrue(refused.All(what => what == "IOException, already there"),
                "whether a writer found the file at its first look or only when it put its own in place: " + string.Join("; ", refused.ToArray()));
            CollectionAssert.AreEqual(Version(made[0] + 1), File.ReadAllBytes(path), "and the file is that writer's, whole");
            CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(In("round" + round)), "no temp file is left");
        }
    }

    // ---- ReadShared, TryReadShared -----------------------------------------------------------------------------

    [Test]
    public void ReadShared_GivesBackTheBytes()
    {
        byte[] bytes = Version(7);
        File.WriteAllBytes(In("note.alm"), bytes);
        File.WriteAllBytes(In("empty.alm"), new byte[0]);
        List<int> waits = CountWaits();

        CollectionAssert.AreEqual(bytes, MemoryFiles.ReadShared(In("note.alm")));
        Assert.AreEqual(0, MemoryFiles.ReadShared(In("empty.alm")).Length);
        Assert.AreEqual(0, waits.Count, "nothing to wait for");
    }

    [Test]
    public void ReadShared_WorksWhileAnotherHandleHasTheFileOpenForWriting()
    {
        string path = In("note.alm");
        File.WriteAllBytes(path, Bytes("as it is on disk"));
        List<int> waits = CountWaits();

        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Assert.AreEqual("as it is on disk", Text(MemoryFiles.ReadShared(path)));

            byte[] more = Bytes("AS");
            writer.Write(more, 0, more.Length);
            writer.Flush();
            Assert.AreEqual("AS it is on disk", Text(MemoryFiles.ReadShared(path)));
        }
        Assert.AreEqual(0, waits.Count, "a writer that lets others read is no reason to wait");
    }

    [Test]
    public void ReadShared_WaitsForAFileThatIsLockedForAMoment()
    {
        string path = In("note.alm");
        File.WriteAllBytes(path, Bytes("content"));
        var blocker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        List<int> waits;
        byte[] read;
        try
        {
            waits = CountWaits(number => { if (number == 2) blocker.Dispose(); });
            read = MemoryFiles.ReadShared(path);
        }
        finally
        {
            blocker.Dispose();
        }

        Assert.AreEqual("content", Text(read));
        CollectionAssert.AreEqual(new[] { 10, 20 }, waits);
    }

    [Test]
    public void ReadShared_GivesUpAfterSixWaits_WithAPlainMessage()
    {
        string path = In("note.alm");
        File.WriteAllBytes(path, Bytes("content"));
        List<int> waits = CountWaits();

        IOException error;
        byte[] bytes = null;
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            error = Assert.Throws<IOException>(() => MemoryFiles.ReadShared(path));
            Assert.Throws<IOException>(() => MemoryFiles.TryReadShared(path, out bytes), "in use is not the same as missing");
        }

        CollectionAssert.AreEqual(new[] { 10, 20, 40, 80, 160, 320, 10, 20, 40, 80, 160, 320 }, waits);
        AssertNamesOnlyTheFile(error.Message, "note.alm");
        StringAssert.Contains("Another program is using the file", error.Message);
        Assert.IsNull(bytes);
    }

    [Test]
    public void ReadShared_OfAMissingFile_SaysSoWithoutThePath()
    {
        CountWaits();
        FileNotFoundException error = Assert.Throws<FileNotFoundException>(() => MemoryFiles.ReadShared(In("gone.alm")));
        AssertNamesOnlyTheFile(error.Message, "gone.alm");

        error = Assert.Throws<FileNotFoundException>(() => MemoryFiles.ReadShared(In("no-such-folder", "gone.alm")));
        AssertNamesOnlyTheFile(error.Message, "gone.alm");
    }

    [Test]
    public void ReadShared_OfAFolder_FailsWithAPlainMessage()
    {
        Directory.CreateDirectory(In("notes"));
        CountWaits();
        IOException error = Assert.Throws<IOException>(() => MemoryFiles.ReadShared(In("notes")));
        AssertNamesOnlyTheFile(error.Message, "notes");
    }

    [Test]
    public void TryReadShared_ReadsAFileThatIsThere()
    {
        File.WriteAllBytes(In("note.alm"), Bytes("content"));
        List<int> waits = CountWaits();

        byte[] bytes;
        Assert.IsTrue(MemoryFiles.TryReadShared(In("note.alm"), out bytes));
        Assert.AreEqual("content", Text(bytes));
        Assert.AreEqual(0, waits.Count);
    }

    [Test]
    public void TryReadShared_CallsAFileMissing_OnlyAfterASecondLook()
    {
        List<int> waits = CountWaits();

        byte[] bytes;
        Assert.IsFalse(MemoryFiles.TryReadShared(In("gone.alm"), out bytes));
        Assert.IsNull(bytes);
        CollectionAssert.AreEqual(new[] { 30 }, waits, "one more look 30 ms later");

        Assert.IsFalse(MemoryFiles.TryReadShared(In("no-such-folder", "gone.alm"), out bytes), "a missing folder is a missing file");
        Assert.IsNull(bytes);
    }

    [Test]
    public void TryReadShared_FindsAFileThatIsBackAtTheSecondLook()
    {
        // A writer on another system may take the old file away a moment before the new one is in place.
        string path = In("index.alm");
        CountWaits(number => File.WriteAllBytes(path, Bytes("back again")));

        byte[] bytes;
        Assert.IsTrue(MemoryFiles.TryReadShared(path, out bytes));
        Assert.AreEqual("back again", Text(bytes));
    }

    [Test]
    public void OpenForRead_KeepsNobodyFromReadingWritingMovingOrDeletingTheFile()
    {
        // Readers take no lock. So the way a reader has a file open decides what everybody else can still do with it.
        string path = In("note.alm");
        File.WriteAllBytes(path, Bytes("content"));
        List<int> waits = CountWaits();

        using (FileStream reader = MemoryFiles.OpenForRead(path))
        {
            Assert.AreEqual("content", Text(MemoryFiles.ReadShared(path)), "a second reader gets in");

            using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
                writer.WriteByte((byte)'C');
            Assert.AreEqual("Content", Text(MemoryFiles.ReadShared(path)), "and so does a writer");

            string moved = MemoryFiles.MoveAside(path, In("trash"));
            Assert.AreEqual(In("trash", "note.alm"), moved, "the file can be set aside while it is being read");
            Assert.DoesNotThrow(() => File.Delete(moved), "and deleted");

            Assert.AreEqual((byte)'C', reader.ReadByte(), "all the while the reader goes on with what it opened");
        }

        Assert.AreEqual(0, waits.Count, "nobody had to wait for the reader");
        Assert.IsFalse(File.Exists(In("trash", "note.alm")));
    }

    [Test]
    public void WriteAtomic_WithoutWindowsOwnCall_UsesWhatDotNetOffers()
    {
        // On a system without MoveFileExW the file is put in place with .NET's own calls. Readers may then find the
        // file missing for a moment, which is why they look twice. The writer itself must work as before.
        string path = In("notes", "index.alm");
        MemoryFiles.MoveFileExMissing = true;
        try
        {
            MemoryFiles.WriteAtomic(path, Bytes("first"));
            Assert.AreEqual("first", Text(File.ReadAllBytes(path)), "a new file");
            MemoryFiles.WriteAtomic(path, Bytes("second, and longer"));
            MemoryFiles.WriteAtomic(path, Bytes("third"));
            Assert.AreEqual("third", Text(MemoryFiles.ReadShared(path)), "a file that was there is replaced");

            var blocker = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                List<int> waits = CountWaits(number => { if (number == 2) blocker.Dispose(); });
                MemoryFiles.WriteAtomic(path, Bytes("fourth"));
                AssertGrowingWaits(waits, 2);

                waits = CountWaits();
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    IOException inUse = Assert.Throws<IOException>(() => MemoryFiles.WriteAtomic(path, Bytes("fifth")));
                    StringAssert.Contains("Another program is using the file", inUse.Message);
                }
                AssertGrowingWaits(waits, 8);

                File.SetAttributes(path, FileAttributes.ReadOnly);
                waits = CountWaits();
                IOException readOnly = Assert.Throws<IOException>(() => MemoryFiles.WriteAtomic(path, Bytes("sixth")));
                StringAssert.Contains("read-only", readOnly.Message);
                Assert.AreEqual(0, waits.Count);
            }
            finally
            {
                blocker.Dispose();
                File.SetAttributes(path, FileAttributes.Normal);   // or the folder cannot be removed
            }

            Assert.AreEqual("fourth", Text(File.ReadAllBytes(path)), "what could not be replaced is unchanged");
            CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(In("notes")), "no temp file is left");
        }
        finally
        {
            MemoryFiles.MoveFileExMissing = false;
        }
    }

    [TestCase("C:\\Users\\name\\AppData\\Roaming\\AgenLink\\memory\\keyring.alk", true)]
    [TestCase("c:/memory/keyring.alk", true)]
    [TestCase("Z:\\", true)]
    [TestCase("\\\\server\\share\\memory\\keyring.alk", true)]
    [TestCase("//server/share/memory", true)]
    [TestCase("\\\\?\\C:\\memory\\keyring.alk", true)]
    [TestCase("keyring.alk", false)]
    [TestCase("memory\\keyring.alk", false)]
    [TestCase(".\\keyring.alk", false)]
    [TestCase("..\\memory\\keyring.alk", false)]
    [TestCase("C:keyring.alk", false)]
    [TestCase("C:memory\\keyring.alk", false)]
    [TestCase("C:", false)]
    [TestCase("\\memory\\keyring.alk", false)]
    [TestCase("/memory/keyring.alk", false)]
    [TestCase("1:\\memory", false)]
    [TestCase(" C:\\memory", false)]
    [TestCase("\\\\", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void IsFullPath_IsTrueOnlyForAPathThatDoesNotDependOnTheCurrentFolderOrDrive(string path, bool expected)
    {
        Assert.AreEqual(expected, MemoryFiles.IsFullPath(path));
    }

    [Test]
    public void ReadShared_RefusesAMissingPath()
    {
        byte[] bytes;
        Assert.Throws<ArgumentException>(() => MemoryFiles.ReadShared(null));
        Assert.Throws<ArgumentException>(() => MemoryFiles.ReadShared(""));
        Assert.Throws<ArgumentException>(() => MemoryFiles.TryReadShared(null, out bytes));
    }

    // ---- Lock --------------------------------------------------------------------------------------------------

    /// <summary>Asking for the lock has to fail as busy. A lock that is handed out by mistake is given back at once.</summary>
    private static MemoryBusyException AssertBusy(string lockPath, int timeoutMs, string why = null)
    {
        return Assert.Throws<MemoryBusyException>(() => { using (MemoryFiles.Lock(lockPath, timeoutMs)) { } }, why);
    }

    [Test]
    public void Lock_MakesTheLockFile_AlsoInAFolderThatIsNotThereYet()
    {
        string lockPath = In("memory", "store.lock");
        using (MemoryFiles.Lock(lockPath))
            Assert.IsTrue(File.Exists(lockPath));
    }

    [Test]
    public void Lock_HeldByAnotherThread_MakesTheNextOneWait_ThenGiveUp()
    {
        string lockPath = In("store.lock");
        Exception inHolder = null;
        using (var taken = new ManualResetEventSlim())
        using (var letGo = new ManualResetEventSlim())
        {
            var holder = new Thread(() =>
            {
                try
                {
                    using (MemoryFiles.Lock(lockPath))
                    {
                        taken.Set();
                        letGo.Wait(20000);
                    }
                }
                catch (Exception e) { inHolder = e; taken.Set(); }
            });
            holder.Start();
            try
            {
                Assert.IsTrue(taken.Wait(10000), "the other thread got the lock");
                Assert.IsNull(inHolder);

                var watch = System.Diagnostics.Stopwatch.StartNew();
                MemoryBusyException busy = AssertBusy(lockPath, 300);
                watch.Stop();

                Assert.AreEqual(BusyMessage, busy.Message);
                Assert.GreaterOrEqual(watch.ElapsedMilliseconds, 250, "it waited about as long as it was told to");
                Assert.Less(watch.ElapsedMilliseconds, 2500, "and not much longer");
            }
            finally
            {
                letGo.Set();
                holder.Join();
            }
        }
        Assert.IsNull(inHolder);
    }

    [Test]
    public void Lock_IsFreeAgainAfterDispose_AndTheLockFileStays()
    {
        string lockPath = In("store.lock");
        List<int> waits = CountWaits();

        IDisposable first = MemoryFiles.Lock(lockPath);
        first.Dispose();
        Assert.IsTrue(File.Exists(lockPath), "the lock file is never deleted");

        using (MemoryFiles.Lock(lockPath, 0))
        {
            Assert.AreEqual(0, waits.Count, "free at once");
            first.Dispose();   // a second Dispose does nothing: the next holder keeps the lock
            AssertBusy(lockPath, 0);
        }
        Assert.IsTrue(File.Exists(lockPath));
        Assert.AreEqual(0, new FileInfo(lockPath).Length, "nothing is ever written into it");

        using (MemoryFiles.Lock(lockPath, 0)) { }
    }

    [Test]
    public void Lock_GoesToTheOneWhoWaits_WhenTheHolderLetsGo()
    {
        string lockPath = In("store.lock");
        IDisposable holder = MemoryFiles.Lock(lockPath);
        List<int> waits = CountWaits(number => { if (number == 2) holder.Dispose(); });
        try
        {
            using (MemoryFiles.Lock(lockPath))
                Assert.AreEqual(2, waits.Count, "it waited twice, then got in");
        }
        finally
        {
            holder.Dispose();
        }
    }

    [Test]
    public void Lock_IsNotReEntrant()
    {
        string lockPath = In("store.lock");
        CountWaits();
        using (MemoryFiles.Lock(lockPath))
            AssertBusy(lockPath, 100, "the same thread asking again has to wait like anybody else");
    }

    [Test]
    public void Lock_WaitsInSmallRandomSteps_UntilTheTimeIsUp()
    {
        string lockPath = In("store.lock");
        List<int> waits = CountWaits();

        using (MemoryFiles.Lock(lockPath))
        {
            AssertBusy(lockPath, 1000);
            Assert.GreaterOrEqual(waits.Sum(), 1000, "it used up its time");
            Assert.Less(waits.Sum(), 1000 + 60, "and stopped when it was up");
            Assert.IsTrue(waits.All(w => w >= 15 && w <= 60), "every wait is 15 to 60 ms: " + string.Join(",", waits.Select(w => w.ToString()).ToArray()));
            Assert.Greater(waits.Distinct().Count(), 1, "the waits differ, so two waiting programs do not keep step");

            waits.Clear();
            AssertBusy(lockPath, 0);
            Assert.AreEqual(0, waits.Count, "no time means: try once");
        }
    }

    [Test]
    public void Lock_LetsOneThreadInAtATime()
    {
        // Four threads add one to a number in a file, 25 times each. Reading and writing it back are two steps; without
        // the lock two threads read the same number and one of the two additions is lost.
        string lockPath = In("store.lock"), counter = In("counter.bin");
        MemoryFiles.WriteAtomic(counter, BitConverter.GetBytes(0));
        var failures = new List<string>();

        ThreadStart add = () =>
        {
            try
            {
                for (int i = 0; i < 25; i++)
                {
                    using (MemoryFiles.Lock(lockPath, 60000))
                    {
                        int n = BitConverter.ToInt32(MemoryFiles.ReadShared(counter), 0);
                        Thread.Yield();
                        MemoryFiles.WriteAtomic(counter, BitConverter.GetBytes(n + 1));
                    }
                }
            }
            catch (Exception e)
            {
                lock (failures) failures.Add(e.GetType().Name);
            }
        };
        var threads = new[] { new Thread(add), new Thread(add), new Thread(add), new Thread(add) };
        foreach (Thread thread in threads) thread.Start();
        foreach (Thread thread in threads) thread.Join();

        Assert.AreEqual(0, failures.Count, string.Join(", ", failures.ToArray()));
        Assert.AreEqual(100, BitConverter.ToInt32(MemoryFiles.ReadShared(counter), 0), "no addition was lost");
    }

    // The two tests below are the only ones that start another program: Windows' own command shell (cmd.exe from the
    // system folder), with no window, for a moment. One lets it try to read the lock file ("type"), the other lets it
    // wait ("pause"). Nothing else can show what a second process sees. No script file is written, nothing is
    // downloaded, and no other program is started. They are marked "StartsAProcess" so that a run can leave them
    // out. Add no more tests of this kind: a virus scanner may take a hidden command shell for something else.
    private const string StartsAProcess = "StartsAProcess";

    private static System.Diagnostics.Process StartCommandShell(string command)
    {
        return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/d /c " + command,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        });
    }

    /// <summary>Lets Windows' own command shell try to read a file, in a process of its own. 0 means it could.</summary>
    private static int ReadInAnotherProcess(string path)
    {
        using (System.Diagnostics.Process shell = StartCommandShell("type \"" + path + "\""))
        {
            shell.StandardInput.Close();
            shell.StandardOutput.ReadToEnd();
            shell.StandardError.ReadToEnd();
            Assert.IsTrue(shell.WaitForExit(20000), "the other process ended");
            return shell.ExitCode;
        }
    }

    [Test]
    [Category(StartsAProcess)]
    public void Lock_KeepsASecondProcessOut()
    {
        string lockPath = In("store.lock");

        using (MemoryFiles.Lock(lockPath))
            Assert.AreNotEqual(0, ReadInAnotherProcess(lockPath), "while the lock is held, another process cannot even open the lock file to read it");

        Assert.AreEqual(0, ReadInAnotherProcess(lockPath), "after Dispose the same process gets in, so it was the lock that kept it out");
    }

    [Test]
    [Category(StartsAProcess)]
    public void Lock_IsNotKeptByAProgramThatWasStartedWhileItWasHeld()
    {
        // Agen-Link starts helper programs. If one of them took a copy of the lock along, the memory would stay
        // locked for as long as that program runs.
        string lockPath = In("store.lock");
        IDisposable held = MemoryFiles.Lock(lockPath);
        System.Diagnostics.Process child = null;
        try
        {
            child = StartCommandShell("pause");   // waits for a key press until its input is closed
            held.Dispose();

            Assert.IsFalse(child.HasExited, "the other program is still running");
            using (MemoryFiles.Lock(lockPath, 0)) { }
        }
        finally
        {
            held.Dispose();
            if (child != null)
            {
                try
                {
                    child.StandardInput.Close();
                    if (!child.WaitForExit(10000)) child.Kill();
                }
                catch (Exception) { /* it is gone already */ }
                child.Dispose();
            }
        }
    }

    [Test]
    public void Lock_RefusesAMissingPath()
    {
        Assert.Throws<ArgumentException>(() => MemoryFiles.Lock(null));
        Assert.Throws<ArgumentException>(() => MemoryFiles.Lock(""));
    }

    [Test]
    public void Lock_OnAFolder_FailsAtOnceWithAPlainMessage()
    {
        Directory.CreateDirectory(In("store.lock"));
        List<int> waits = CountWaits();

        IOException error = Assert.Throws<IOException>(() => MemoryFiles.Lock(In("store.lock")));

        AssertNamesOnlyTheFile(error.Message, "store.lock");
        Assert.AreEqual(0, waits.Count, "this is not somebody else holding the lock, so there is nothing to wait for");
    }

    // ---- MoveAside ---------------------------------------------------------------------------------------------

    [Test]
    public void MoveAside_PutsTheFileIntoTheFolder_UnderItsOwnName()
    {
        string source = In("notes", "k7m2q9x4bt.alm");
        MemoryFiles.WriteAtomic(source, Bytes("damaged"));

        string moved = MemoryFiles.MoveAside(source, In("quarantine"));

        Assert.AreEqual(In("quarantine", "k7m2q9x4bt.alm"), moved);
        Assert.AreEqual("damaged", Text(File.ReadAllBytes(moved)));
        Assert.IsFalse(File.Exists(source), "it was moved, not copied");
    }

    [Test]
    public void MoveAside_NeverOverwrites_AddsANumberInstead()
    {
        string folder = In("quarantine");
        var moved = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            string source = In("k7m2q9x4bt.alm");
            File.WriteAllBytes(source, Bytes("file " + i));
            if (i == 3) Directory.CreateDirectory(Path.Combine(folder, "k7m2q9x4bt.alm.3"));   // a folder in the way counts as taken too
            moved.Add(MemoryFiles.MoveAside(source, folder));
        }

        CollectionAssert.AreEqual(new[]
        {
            Path.Combine(folder, "k7m2q9x4bt.alm"),
            Path.Combine(folder, "k7m2q9x4bt.alm.1"),
            Path.Combine(folder, "k7m2q9x4bt.alm.2"),
            Path.Combine(folder, "k7m2q9x4bt.alm.4"),
        }, moved);
        for (int i = 0; i < 4; i++) Assert.AreEqual("file " + i, Text(File.ReadAllBytes(moved[i])), "every earlier file is still what it was");
    }

    [Test]
    public void MoveAside_OfAFileThatIsGone_GivesNull()
    {
        Assert.IsNull(MemoryFiles.MoveAside(In("gone.alm"), In("quarantine")));
        Assert.IsNull(MemoryFiles.MoveAside(In("no-such-folder", "gone.alm"), In("quarantine")));
        Assert.IsFalse(Directory.Exists(In("quarantine")), "nothing to move, so no folder is made");
    }

    [Test]
    public void MoveAside_WorksWhileAReaderHasTheFileOpen()
    {
        string source = In("k7m2q9x4bt.alm");
        File.WriteAllBytes(source, Bytes("content"));
        List<int> waits = CountWaits();

        using (MemoryFiles.OpenForRead(source))   // exactly as ReadShared has it open while it reads
        {
            string moved = MemoryFiles.MoveAside(source, In("trash"));
            Assert.AreEqual(In("trash", "k7m2q9x4bt.alm"), moved);
        }
        Assert.IsFalse(File.Exists(source));
        Assert.AreEqual(0, waits.Count);
    }

    [Test]
    public void MoveAside_WaitsForALockedFile_ThenGivesUpWithAPlainMessage()
    {
        string source = In("k7m2q9x4bt.alm");
        File.WriteAllBytes(source, Bytes("content"));

        var blocker = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            List<int> waits = CountWaits();
            IOException error = Assert.Throws<IOException>(() => MemoryFiles.MoveAside(source, In("trash")));
            AssertGrowingWaits(waits, 8);
            AssertNamesOnlyTheFile(error.Message, "k7m2q9x4bt.alm");
            Assert.IsTrue(File.Exists(source), "the file stays where it was");
            Assert.AreEqual(0, Directory.GetFiles(In("trash")).Length);

            waits = CountWaits(number => { if (number == 2) blocker.Dispose(); });
            Assert.AreEqual(In("trash", "k7m2q9x4bt.alm"), MemoryFiles.MoveAside(source, In("trash")));
            Assert.AreEqual(2, waits.Count);
        }
        finally
        {
            blocker.Dispose();
        }
    }

    [Test]
    public void MoveAside_OfAFileThatGoesAwayWhileItWaits_GivesNull()
    {
        string source = In("k7m2q9x4bt.alm");
        File.WriteAllBytes(source, Bytes("content"));
        var blocker = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            // Whoever had the file open has deleted it by the time of the second try.
            CountWaits(number => { blocker.Dispose(); File.Delete(source); });

            Assert.IsNull(MemoryFiles.MoveAside(source, In("trash")), "nothing is left to move, and that is not an error");
        }
        finally
        {
            blocker.Dispose();
        }
        Assert.AreEqual(0, Directory.GetFiles(In("trash")).Length);
    }

    [Test]
    public void MoveAside_RefusesMissingArguments()
    {
        Assert.Throws<ArgumentException>(() => MemoryFiles.MoveAside(null, In("trash")));
        Assert.Throws<ArgumentException>(() => MemoryFiles.MoveAside(In("a.alm"), null));
        Assert.Throws<ArgumentException>(() => MemoryFiles.MoveAside(In("a.alm"), ""));
    }

    // ---- DeleteStaleTemps --------------------------------------------------------------------------------------

    private string Make(string name, bool old)
    {
        string path = In(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, Bytes("x"));
        if (old) File.SetLastWriteTimeUtc(path, new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc));
        return path;
    }

    [Test]
    public void DeleteStaleTemps_RemovesOldTemps_KeepsFreshOnesAndEverythingElse()
    {
        string oldTemp = Make("index.alm.4242.0a1b2c3d.tmp", true);
        string oldTempUpperCase = Make("USAGE.ALM.4242.0A1B2C3D.TMP", true);
        string freshTemp = Make("index.alm.4243.99887766.tmp", false);
        string oldNote = Make("k7m2q9x4bt.alm", true);
        string oldAlmostTemp = Make("old.tmp.bak", true);
        string oldLongerEnding = Make("old.tmpx", true);
        string oldTempInASubfolder = Make(Path.Combine("notes", "k7m2q9x4bt.alm.1.00000000.tmp"), true);
        Directory.CreateDirectory(In("folder.tmp"));

        int deleted = MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.FromMinutes(10));

        Assert.AreEqual(2, deleted);
        Assert.IsFalse(File.Exists(oldTemp));
        Assert.IsFalse(File.Exists(oldTempUpperCase));
        Assert.IsTrue(File.Exists(freshTemp), "a temp file that young may belong to a write that is going on right now");
        Assert.IsTrue(File.Exists(oldNote));
        Assert.IsTrue(File.Exists(oldAlmostTemp));
        Assert.IsTrue(File.Exists(oldLongerEnding));
        Assert.IsTrue(File.Exists(oldTempInASubfolder), "only the folder itself is cleaned, not the ones inside");
        Assert.IsTrue(Directory.Exists(In("folder.tmp")));

        Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.FromMinutes(10)), "nothing left to do");
        Assert.AreEqual(1, MemoryFiles.DeleteStaleTemps(In("notes"), TimeSpan.FromMinutes(10)));
    }

    [Test]
    public void DeleteStaleTemps_NeverThrows()
    {
        Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps(In("no-such-folder"), TimeSpan.Zero));
        Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps(null, TimeSpan.Zero));
        Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps("", TimeSpan.Zero));
        Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps("a|b<c", TimeSpan.Zero));

        string inUse = Make("busy.alm.1.00000000.tmp", true);
        string free = Make("free.alm.1.00000000.tmp", true);
        using (new FileStream(inUse, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.AreEqual(1, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.FromMinutes(10)), "a temp file that is in use is left for the next time");
        Assert.IsTrue(File.Exists(inUse));
        Assert.IsFalse(File.Exists(free));
    }

    [Test]
    public void DeleteStaleTemps_OlderThanNothing_RemovesEveryTemp_AlsoOneWrittenThisVeryMoment()
    {
        // "Older than nothing" is what a writer asks for when it knows that every other writer is dead. The system
        // clock moves in steps, so a temp file written just now carries the very time the question is asked at,
        // and "older" in the strict sense would keep it.
        string note = Make("k7m2q9x4bt.alm", false);
        int kept = 0;
        for (int i = 0; i < 200; i++)
        {
            File.WriteAllBytes(In("index.alm.1." + i.ToString("x8") + ".tmp"), Bytes("x"));
            if (MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.Zero) != 1) kept++;
        }
        Assert.AreEqual(0, kept, "temp files that were written a moment before and were kept all the same");
        Assert.AreEqual(0, Temps().Length);

        // The same for several at once, and for one that was written before the clock was set back.
        for (int i = 0; i < 40; i++) File.WriteAllBytes(In("index.alm.1." + i.ToString("x8") + ".tmp"), Bytes("x"));
        File.SetLastWriteTimeUtc(Make("usage.alm.1.ffffffff.tmp", false), DateTime.UtcNow.AddHours(3));
        Assert.AreEqual(41, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.Zero));
        Assert.AreEqual(0, Temps().Length);
        Assert.IsTrue(File.Exists(note), "only temp files are deleted");

        // A time span below nothing asks for the same.
        Make("index.alm.1.00000000.tmp", false);
        Assert.AreEqual(1, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.FromSeconds(-5)));

        // Any real age still keeps a temp file that may belong to a write that is going on right now.
        string fresh = Make("index.alm.2.00000000.tmp", false);
        Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.FromSeconds(30)));
        Assert.IsTrue(File.Exists(fresh));

        // And "older than nothing" does not take a temp file out of the hands of a writer that still has it open.
        using (new FileStream(fresh, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.AreEqual(0, MemoryFiles.DeleteStaleTemps(_dir, TimeSpan.Zero), "a temp file that is in use is left for the next time");
        Assert.IsTrue(File.Exists(fresh));
    }

    // ---- IsInside ----------------------------------------------------------------------------------------------

    [TestCase("proj", "proj", true, "the folder itself")]
    [TestCase("proj/Assets/Scripts/Player.cs", "proj", true, "a file deep inside")]
    [TestCase("proj/Assets", "proj", true, "a child folder")]
    [TestCase("proj2", "proj", false, "a neighbour whose name starts the same")]
    [TestCase("proj2/Assets", "proj", false, "inside that neighbour")]
    [TestCase("pro", "proj", false, "a neighbour with a shorter name")]
    [TestCase("other/proj", "proj", false, "the same name somewhere else")]
    [TestCase("", "proj", false, "the folder above is not inside the one below")]
    [TestCase("proj", "proj/Assets", false, "a folder is not inside its own child")]
    [TestCase("PROJ/assets/A.CS", "proj", true, "other case in the path")]
    [TestCase("proj/Assets", "PROJ", true, "other case in the folder")]
    [TestCase("proj/Assets/", "proj", true, "a trailing slash on the path")]
    [TestCase("proj/Assets", "proj/", true, "a trailing slash on the folder")]
    [TestCase("proj\\", "proj///", true, "trailing slashes of both kinds")]
    [TestCase("proj\\Assets\\a.cs", "proj", true, "backslashes")]
    [TestCase("proj//Assets\\\\a.cs", "proj", true, "doubled separators")]
    [TestCase("proj/Assets/../Library/x", "proj", true, "up and down again, still inside")]
    [TestCase("proj/Assets/../../other/x", "proj", false, "climbing out")]
    [TestCase("proj/../proj2/x", "proj", false, "climbing out into the neighbour")]
    [TestCase("other/../proj/x", "proj", true, "coming in from outside")]
    [TestCase("proj/./Assets", "proj/.", true, "single dots")]
    public void IsInside_ComparesFullPaths(string path, string folder, bool expected, string why)
    {
        // Both are put under this test's folder with a forward slash, so the full paths mix both kinds of separator.
        Assert.AreEqual(expected, MemoryFiles.IsInside(_dir + "/" + path, _dir + "/" + folder), why);
    }

    [Test]
    public void IsInside_TakesRelativePathsFromTheCurrentFolder()
    {
        string here = Directory.GetCurrentDirectory();
        Assert.IsTrue(MemoryFiles.IsInside("some-folder/file.txt", here));
        Assert.IsTrue(MemoryFiles.IsInside(".", here));
        Assert.IsTrue(MemoryFiles.IsInside(Path.Combine(here, "x"), "."));
        Assert.IsFalse(MemoryFiles.IsInside("..", here), "the folder above is not inside");
        Assert.IsFalse(MemoryFiles.IsInside("../elsewhere/file.txt", here));
        Assert.IsTrue(MemoryFiles.IsInside("a/b", "a"));
        Assert.IsFalse(MemoryFiles.IsInside("ab", "a"));
    }

    [Test]
    public void IsInside_KnowsDriveRoots()
    {
        string root = Path.GetPathRoot(_dir);   // for example C:\
        Assert.IsTrue(MemoryFiles.IsInside(_dir, root), "everything on a drive is inside its root");
        Assert.IsTrue(MemoryFiles.IsInside(root, root));
        Assert.IsFalse(MemoryFiles.IsInside(root, _dir));
        Assert.IsFalse(MemoryFiles.IsInside("Q:\\proj\\a.cs", "R:\\proj"), "the same folder name on another drive");
        Assert.IsTrue(MemoryFiles.IsInside("Q:\\proj\\a.cs", "q:/PROJ/"));
    }

    [Test]
    public void IsInside_SaysNoToOddInput_AndNeverThrows()
    {
        Assert.IsFalse(MemoryFiles.IsInside(null, _dir));
        Assert.IsFalse(MemoryFiles.IsInside(_dir, null));
        Assert.IsFalse(MemoryFiles.IsInside(null, null));
        Assert.IsFalse(MemoryFiles.IsInside("", _dir));
        Assert.IsFalse(MemoryFiles.IsInside(_dir, ""));
        Assert.IsFalse(MemoryFiles.IsInside("", ""));
        Assert.IsFalse(MemoryFiles.IsInside("   ", _dir));
        Assert.IsFalse(MemoryFiles.IsInside(_dir, "   "));
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\a\0b", _dir), "a NUL inside");
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\a", _dir + "\0"));
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\a<b>|c", _dir), "characters no path may hold");
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\\"quoted\"\\a", _dir));
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\a", _dir + "\\\"quoted\""));
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\a\tb", _dir), "a tab inside");
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\" + new string('x', 40000), _dir + "\\" + new string('y', 40000)), "far too long");
        Assert.DoesNotThrow(() => MemoryFiles.IsInside(_dir + "\\" + new string('x', 40000), _dir), "far too long is still no reason to throw");
    }

    [Test]
    public void IsInside_KnowsTheOtherWaysWindowsWritesTheSameFolder()
    {
        // A check that keeps private notes out of a project folder must not be fooled by another spelling of its name.
        string proj = _dir + "\\proj";
        Assert.IsTrue(MemoryFiles.IsInside(_dir + "\\proj.\\Assets", proj), "Windows drops a dot at the end of a name");
        Assert.IsTrue(MemoryFiles.IsInside(_dir + "\\proj\\Assets", proj + "."), "also in the folder's own name");
        Assert.IsTrue(MemoryFiles.IsInside(_dir + "\\proj \\Assets", proj), "and a space");
        Assert.IsTrue(MemoryFiles.IsInside(_dir + "\\proj. .\\Assets. ", proj + " ."), "and several of them");
        Assert.IsTrue(MemoryFiles.IsInside(proj + "...", proj), "the folder itself, written with dots at the end");
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\proj.v2\\Assets", proj), "a dot inside a name is part of the name");
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\proj.2", proj));
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\proj .2\\x", proj));

        Assert.IsTrue(MemoryFiles.IsInside("\\\\?\\" + proj + "\\Assets", proj), "the long form of a path");
        Assert.IsTrue(MemoryFiles.IsInside(proj + "\\Assets", "\\\\?\\" + proj), "the long form of the folder");
        Assert.IsTrue(MemoryFiles.IsInside("\\\\.\\" + proj + "\\Assets", proj), "the device form of a path");
        Assert.IsFalse(MemoryFiles.IsInside("\\\\?\\" + proj + "2\\Assets", proj));

        // After a colon comes the name of a stream inside a file or folder. The folder's own listing is such a stream,
        // so this spelling opens the folder itself.
        string listing = "::$INDEX" + "_ALLOCATION";
        Assert.IsTrue(MemoryFiles.IsInside(proj + listing + "\\Assets", proj), "the folder, written as its own listing");
        Assert.IsTrue(MemoryFiles.IsInside(proj + "\\Assets", proj + listing), "also in the folder's name");
        Assert.IsTrue(MemoryFiles.IsInside(proj + "\\notes.txt:second", proj), "a second stream of a file inside");
        Assert.IsTrue(MemoryFiles.IsInside(proj + ":second", proj), "a second stream of the folder itself");
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\proj2" + listing + "\\Assets", proj));
        Assert.IsFalse(MemoryFiles.IsInside(_dir + "\\pro:j\\Assets", proj), "the name ends at the colon");
    }

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int GetShortPathName(string longPath, StringBuilder shortPath, int bufferLength);

    /// <summary>
    /// The path written with the short names that Windows keeps beside long ones ("PROGRA~1" for "Program Files").
    /// Null when the last name has no short form, as on a drive where short names are switched off.
    /// </summary>
    private static string ShortForm(string path)
    {
        var buffer = new StringBuilder(1024);
        int length = GetShortPathName(path, buffer, buffer.Capacity);
        if (length <= 0 || length >= buffer.Capacity) return null;
        string shortPath = buffer.ToString();
        return string.Equals(Path.GetFileName(shortPath), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase) ? null : shortPath;
    }

    [Test]
    public void IsInside_KnowsTheShortNamesWindowsKeepsBesideLongOnes()
    {
        // Windows opens a folder with a long name under a second, short name too, and hands out some folders in
        // that form by itself (the temp folder of an account with a long name). Both spellings are the same folder.
        string proj = In("a project with a long name");
        string neighbour = In("a project with a long name 2");
        Directory.CreateDirectory(Path.Combine(proj, "Assets"));
        Directory.CreateDirectory(neighbour);
        string shortProj = ShortForm(proj), shortNeighbour = ShortForm(neighbour);
        if (shortProj == null || shortNeighbour == null) Assert.Ignore("This drive keeps no short names.");
        Assert.IsTrue(Directory.Exists(shortProj + "\\Assets"), "Windows opens the folder under its short name");
        Assert.AreNotEqual(Path.GetFileName(shortProj).ToUpperInvariant(), Path.GetFileName(shortNeighbour).ToUpperInvariant());

        Assert.IsTrue(MemoryFiles.IsInside(shortProj + "\\Assets", proj), "a path written with short names");
        Assert.IsTrue(MemoryFiles.IsInside(proj + "\\Assets", shortProj), "a folder written with short names");
        Assert.IsTrue(MemoryFiles.IsInside(shortProj, proj), "the folder itself");
        Assert.IsTrue(MemoryFiles.IsInside(proj, shortProj));
        Assert.IsTrue(MemoryFiles.IsInside(shortProj.ToLowerInvariant().Replace('\\', '/') + "/assets/", proj), "in lower case, with the other slashes");
        Assert.IsTrue(MemoryFiles.IsInside(shortProj + "\\Assets\\not-there-yet\\k7m2q9x4bt.alm", proj), "a file that is not there yet, in a folder that is not there yet");
        Assert.IsTrue(MemoryFiles.IsInside(shortProj + "\\not-there-yet", shortProj + "\\"), "both written short");
        Assert.IsTrue(MemoryFiles.IsInside(shortProj + ". \\Assets", proj), "a short name with a dot and a space behind it");
        Assert.IsTrue(MemoryFiles.IsInside("\\\\?\\" + shortProj + "\\Assets", proj), "the long form of a path, with short names in it");

        Assert.IsFalse(MemoryFiles.IsInside(shortNeighbour, proj), "the neighbour's short name is another folder");
        Assert.IsFalse(MemoryFiles.IsInside(shortNeighbour + "\\Assets", proj));
        Assert.IsFalse(MemoryFiles.IsInside(neighbour, shortProj));
        Assert.IsFalse(MemoryFiles.IsInside(shortProj, proj + "\\Assets"), "a folder is still not inside its own child");
        Assert.IsFalse(MemoryFiles.IsInside(Path.GetDirectoryName(shortProj), proj), "and the folder above is not inside it");
    }

    [Test]
    public void IsInside_WithATildeInAnOrdinaryName_ComparesAsBefore()
    {
        // Short names hold a "~". So do some ordinary names, and so may the names of folders that are not there.
        Directory.CreateDirectory(In("backup~1", "Assets"));
        Assert.IsTrue(MemoryFiles.IsInside(In("backup~1", "Assets"), In("backup~1")));
        Assert.IsTrue(MemoryFiles.IsInside(In("BACKUP~1", "assets", "a.cs"), In("backup~1")));
        Assert.IsFalse(MemoryFiles.IsInside(In("backup~1", "Assets"), In("backup~2")));
        Assert.IsFalse(MemoryFiles.IsInside(In("backup~1"), In("backup~1", "Assets")));

        Assert.IsTrue(MemoryFiles.IsInside(In("gone~1", "x~1", "a.cs"), In("gone~1")), "nothing is there to ask about, so the text counts");
        Assert.IsFalse(MemoryFiles.IsInside(In("gone~1", "x"), In("gone~2")));
        Assert.IsFalse(MemoryFiles.IsInside(In("gone~10"), In("gone~1")));
        Assert.IsFalse(MemoryFiles.IsInside("Q:\\gone~1\\x", "R:\\gone~1"), "the same name on another drive, there or not");
        Assert.IsTrue(MemoryFiles.IsInside("~", "."), "a name that is only the sign");
        Assert.DoesNotThrow(() => MemoryFiles.IsInside(_dir + "\\" + new string('~', 300) + "\\x", _dir + "\\~"), "a name too long to be asked about");
        Assert.IsTrue(MemoryFiles.IsInside(_dir + "\\" + new string('~', 300) + "\\x", _dir));
    }

    [Test]
    public void IsInside_AsksNoServerAboutANetworkFolder()
    {
        // Looking up short names means asking the disk. For a network name that would mean waiting for a server
        // that may not be there, so network folders are compared as they are written.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.IsTrue(MemoryFiles.IsInside("\\\\agenlink-no-such-server\\share\\proj~1\\Assets", "\\\\agenlink-no-such-server\\share\\proj~1"));
        Assert.IsFalse(MemoryFiles.IsInside("\\\\agenlink-no-such-server\\share\\proj~1\\Assets", "\\\\agenlink-no-such-server\\share\\proj~2"));
        Assert.IsTrue(MemoryFiles.IsInside("\\\\?\\UNC\\agenlink-no-such-server\\share\\proj~1\\Assets", "\\\\agenlink-no-such-server\\share\\proj~1"));
        Assert.Less(watch.ElapsedMilliseconds, 1000, "nothing was looked up");
    }

    [Test]
    public void IsInside_WorksForNetworkFolders()
    {
        Assert.IsTrue(MemoryFiles.IsInside("\\\\server\\share\\proj\\Assets", "\\\\server\\share\\proj"));
        Assert.IsTrue(MemoryFiles.IsInside("\\\\server\\share\\proj\\Assets", "//SERVER/Share/proj/"), "other slashes and case");
        Assert.IsTrue(MemoryFiles.IsInside("\\\\server\\share\\proj", "\\\\server\\share\\proj"));
        Assert.IsFalse(MemoryFiles.IsInside("\\\\server\\share\\proj2", "\\\\server\\share\\proj"));
        Assert.IsFalse(MemoryFiles.IsInside("\\\\server\\other\\proj\\Assets", "\\\\server\\share\\proj"), "the same folder name on another share");
        Assert.IsFalse(MemoryFiles.IsInside("\\\\server\\share\\proj\\Assets", _dir));
        Assert.IsTrue(MemoryFiles.IsInside("\\\\?\\UNC\\server\\share\\proj\\Assets", "\\\\server\\share\\proj"), "the long form of a network path");
    }
}
