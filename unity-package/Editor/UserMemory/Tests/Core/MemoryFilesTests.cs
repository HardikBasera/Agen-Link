using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public void WriteAtomic_RefusesMissingArguments()
    {
        Assert.Throws<ArgumentNullException>(() => MemoryFiles.WriteAtomic(In("a.alm"), null));
        Assert.Throws<ArgumentException>(() => MemoryFiles.WriteAtomic(null, new byte[1]));
        Assert.Throws<ArgumentException>(() => MemoryFiles.WriteAtomic("", new byte[1]));
        Assert.AreEqual(0, Directory.GetFiles(_dir).Length);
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
        Assert.AreEqual("first", Text(File.ReadAllBytes(path)), "the file that was there is unchanged");
        CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(In("store")), "no temp file is left");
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
                            lock (refused) refused.Add(e.GetType().Name);
                        }
                    }));
                }
                foreach (Thread thread in threads) thread.Start();
                start.Set();
                foreach (Thread thread in threads) thread.Join();
            }

            Assert.AreEqual(1, made.Count, "exactly one writer made the file");
            Assert.AreEqual(writers - 1, refused.Count);
            Assert.IsTrue(refused.All(name => name == "IOException"), string.Join(", ", refused.ToArray()));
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
    public void Lock_KeepsASecondProcessOut()
    {
        string lockPath = In("store.lock");

        using (MemoryFiles.Lock(lockPath))
            Assert.AreNotEqual(0, ReadInAnotherProcess(lockPath), "while the lock is held, another process cannot even open the lock file to read it");

        Assert.AreEqual(0, ReadInAnotherProcess(lockPath), "after Dispose the same process gets in, so it was the lock that kept it out");
    }

    [Test]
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

        using (new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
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
