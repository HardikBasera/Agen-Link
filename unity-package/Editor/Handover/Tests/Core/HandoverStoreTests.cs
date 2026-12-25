using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgenLink.Handover;
using AgenLink.UserMemory;
using NUnit.Framework;

public class HandoverStoreTests
{
    /// <summary>Not a protection: turns every byte around, so that a file is not plain text and damage shows.</summary>
    private sealed class TurnAround : IKeyProtector
    {
        public string Name => "test";
        public bool Available => true;
        public byte[] Protect(byte[] key) => key.Select(b => (byte)~b).ToArray();
        public byte[] Unprotect(byte[] wrapped) => wrapped.Select(b => (byte)~b).ToArray();
    }

    private string _root, _project;

    [SetUp]
    public void MakeFolders()
    {
        string top = Path.Combine(Path.GetTempPath(), "agenlink-handover-" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(top, "handover");
        _project = Path.Combine(top, "My Game");
        Directory.CreateDirectory(Path.Combine(_project, "Assets"));
    }

    [TearDown]
    public void RemoveFolders() => Directory.Delete(Path.GetDirectoryName(_root), true);

    private HandoverStore Store(string project = null) => new HandoverStore(_root, project ?? _project, new TurnAround());

    private static Work Example(string id = "abcdefgh1234") => new Work
    {
        Id = id, Ai = "claude", Scene = "Level1", Started = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc), Told = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc),
        LeftOutFrom = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc), LeftOutTo = new DateTime(2026, 12, 25, 8, 0, 0, DateTimeKind.Utc), Given = "earlier text", Notes = { "n-1" }, Unfinished = { "w-2/639000000000000000" },
        Turns =
        {
            new WorkTurn
            {
                At = new DateTime(2026, 12, 25, 9, 1, 0, DateTimeKind.Utc), Key = "7", Asked = "make the door open", Said = "It opens now.", End = TurnEnd.Limit, EndNote = "until 15:24", Undone = true,
                Refused = { "Delete Door" }, Failed = { "Compile: missing ;" }, Open = { "test it" },
                Changes = { new WorkChange { Verb = "created", Name = "Assets/Door.cs", FileTime = new DateTime(2026, 12, 25, 9, 2, 0, DateTimeKind.Utc), FileSize = 812 }, new WorkChange { Name = "Door", InScene = true } },
            },
        },
    };

    [Test]
    public void SavedAndLoaded_NothingIsLost()
    {
        Assert.IsTrue(Store().Save(Example()));
        Work loaded = Store().Load().Single();
        Assert.AreEqual(HandoverStore.ToJson(Example()).ToString(), HandoverStore.ToJson(loaded).ToString());
        Assert.AreEqual(DateTimeKind.Utc, loaded.Turns[0].At.Kind);
        Assert.AreEqual(812, loaded.Turns[0].Changes[0].FileSize);
        Assert.AreEqual("", loaded.Given, "other works' words, which go with those works");
    }

    [Test]
    public void TheWordsAreNotReadableInTheFile()
    {
        Store().Save(Example());
        string file = Directory.GetFiles(_root, "*.bin", SearchOption.AllDirectories).Single();
        StringAssert.DoesNotContain("door", File.ReadAllText(file).ToLowerInvariant());
    }

    [Test]
    public void Line_IsKept()
    {
        Assert.AreEqual(default(DateTime), Store().Line(DateTime.UtcNow));
        var at = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
        Assert.IsTrue(Store().DrawLine(at));
        Assert.AreEqual(at, Store().Line(DateTime.UtcNow));
        Assert.AreEqual(0, Store().Load().Count);
    }

    [Test]
    public void OtherProjects_AreNotMixed()
    {
        string other = Path.Combine(Path.GetDirectoryName(_project), "My_Game");
        Directory.CreateDirectory(Path.Combine(other, "Assets"));
        Store().Save(Example());
        Assert.AreEqual(0, Store(other).Load().Count);
    }

    [Test]
    public void AnotherProjectAtTheSamePath_SeesNothing()
    {
        Store().Save(Example());
        Directory.SetCreationTimeUtc(Path.Combine(_project, "Assets"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.AreEqual(0, Store().Load().Count);
    }

    [Test]
    public void DamagedAndStrangeFiles_AreIgnored()
    {
        Store().Save(Example());
        string folder = Directory.GetDirectories(_root).Single();
        File.WriteAllText(Path.Combine(folder, "damaged12345.bin"), "not ours");
        File.WriteAllText(Path.Combine(folder, "..strange name.bin"), "x");
        File.Copy(Path.Combine(folder, "abcdefgh1234.bin"), Path.Combine(folder, "copied123456.bin"));
        Assert.AreEqual("abcdefgh1234", Store().Load().Single().Id);
    }

    [Test]
    public void AFileInUse_ThrowsNothing()
    {
        Store().Save(Example());
        string file = Directory.GetFiles(_root, "*.bin", SearchOption.AllDirectories).Single();
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.IsFalse(Store().Save(Example()));
            Assert.AreEqual(0, Store().Load().Count);
        }
        Assert.AreEqual(1, Store().Load().Count);
    }

    [Test]
    public void IdsThatAreNoFileNames_AreRefused()
    {
        foreach (string id in new[] { "", "short", "..\\..\\evil1234", "with space 12", new string('a', 41), null }) Assert.IsFalse(Store().Save(Example(id)), id);
    }

    [Test]
    public void LongConversations_KeepTheFirstAndTheNewest()
    {
        Work work = Example();
        work.Turns.Clear();
        for (int i = 0; i < 260; i++) work.Turns.Add(new WorkTurn { At = work.Started.AddMinutes(i), Asked = i == 0 ? new string('x', 9000) : "" + i });
        Store().Save(work);
        List<WorkTurn> turns = Store().Load().Single().Turns;
        Assert.AreEqual(HandoverStore.MaxTurns, turns.Count);
        Assert.AreEqual(HandoverStore.MaxAsked, turns[0].Asked.Length);
        Assert.AreEqual("4", turns[4].Asked);
        Assert.AreEqual("65", turns[5].Asked);
        Assert.AreEqual("259", turns.Last().Asked);
    }

    [Test]
    public void LongWords_AreNeverCutInsideACharacter_AndMissingTextsAreNoFault()
    {
        const string family = "\ud83d\udc69\u200d\ud83d\udc69\u200d\ud83d\udc67";
        Work work = Example();
        work.Scene = null;
        work.Turns[0].Said = work.Turns[0].EndNote = null;
        for (int shift = 0; shift < 9; shift++)
        {
            work.Turns[0].Asked = new string('a', shift) + string.Concat(Enumerable.Repeat(family, 1000));
            Assert.IsTrue(Store().Save(work));
            WorkTurn loaded = Store().Load().Single().Turns[0];
            Assert.LessOrEqual(loaded.Asked.Length, HandoverStore.MaxAsked);
            Assert.AreEqual(" ... ", loaded.Asked.Substring(shift).Replace(family, ""));
            Assert.AreEqual("", loaded.Said + loaded.EndNote);
        }
    }

    /// <summary>Under a long log, and at the end of a long plan, stands the question.</summary>
    [Test]
    public void LongWords_KeepTheirStartAndEnd()
    {
        Work work = Example();
        work.Turns[0].Asked = "the log:\n" + string.Concat(Enumerable.Repeat("[14:03:35] KeyRing: key added\n", 300)) + "whats wrong with the second key??";
        work.Turns[0].Said = "My plan:\n" + string.Concat(Enumerable.Repeat("First the trigger, then the sound.\n", 300)) + "Shall I start with the hit detection?";
        Store().Save(work);
        WorkTurn loaded = Store().Load().Single().Turns[0];
        Assert.LessOrEqual(loaded.Asked.Length, HandoverStore.MaxAsked);
        Assert.LessOrEqual(loaded.Said.Length, HandoverStore.MaxSaid);
        StringAssert.StartsWith("the log:\n[14:03:35]", loaded.Asked);
        StringAssert.EndsWith("key added\nwhats wrong with the second key??", loaded.Asked);
        StringAssert.StartsWith("My plan:\nFirst", loaded.Said);
        StringAssert.EndsWith("the sound.\nShall I start with the hit detection?", loaded.Said);
    }

    /// <summary>Several threads and two Editors write and read the same works: every answer is a whole work or none.</summary>
    [Test]
    public void ManyAtOnce_NothingIsHalf()
    {
        HandoverStore one = Store(), two = Store();
        one.Save(Example());
        int wrong = 0;
        System.Threading.Tasks.Parallel.For(0, 200, i =>
        {
            Work work = Example();
            work.Scene = new string((char)('a' + i % 26), 3000);
            (i % 2 == 0 ? one : two).Save(work);
            Work read = (i % 3 == 0 ? one : two).Find(work.Id);
            if (read != null && (read.Turns.Count != 1 || (read.Scene != "Level1" && (read.Scene.Length != 3000 || read.Scene.Distinct().Count() != 1)))) System.Threading.Interlocked.Increment(ref wrong);
        });
        Assert.AreEqual(0, wrong);
        Assert.IsNotNull(Store().Find("abcdefgh1234"));
        Assert.AreEqual(1, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length, "no half files stay");
    }

    [Test]
    public void OldWorks_Go_AndTheLineGoesWithTheLastOne()
    {
        DateTime now = DateTime.UtcNow;
        Store().Save(Example("oldoldold1"));
        Store().Save(Example("newnewnew1"));
        Store().DrawLine(now);
        string folder = Directory.GetDirectories(_root).Single();
        File.SetLastWriteTimeUtc(Path.Combine(folder, "oldoldold1.bin"), now.AddDays(-31));
        File.SetLastWriteTimeUtc(Path.Combine(folder, "line.bin"), now.AddDays(-40));
        HandoverStore.DeleteOld(_root, now);
        Assert.AreEqual("newnewnew1", Store().Load().Single().Id);
        Assert.AreNotEqual(default(DateTime), Store().Line(DateTime.UtcNow));
        HandoverStore.DeleteOld(_root, now.AddDays(31));
        Assert.IsFalse(Directory.Exists(folder));
    }

    /// <summary>A backup or a virus scanner is reading it: nobody can delete it now.</summary>
    private static FileStream Reading(string file) => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

    [Test]
    public void AnOldFileInUse_KeepsTheLineAboveIt()
    {
        DateTime now = DateTime.UtcNow;
        Store().Save(Example());
        Store().DrawLine(now.AddDays(-40));
        string file = Path.Combine(Directory.GetDirectories(_root).Single(), "abcdefgh1234.bin");
        File.SetLastWriteTimeUtc(file, now.AddDays(-41));
        using (Reading(file)) HandoverStore.DeleteOld(_root, now);
        Assert.IsTrue(File.Exists(file));
        Assert.AreEqual(now.AddDays(-40), Store().Line(now), "else its words from before New chat would be told");
    }

    [Test]
    public void SwitchedOffWhileAFileIsInUse_ItGoesAtTheNextStart()
    {
        Store().Save(Example());
        string file = Path.Combine(Directory.GetDirectories(_root).Single(), "abcdefgh1234.bin");
        using (Reading(file)) HandoverStore.SetOff(_root, true, DateTime.UtcNow);
        Assert.IsTrue(File.Exists(file));
        HandoverStore.DeleteOld(_root, DateTime.UtcNow);
        Assert.IsFalse(File.Exists(file));
    }

    [Test]
    public void TooManyWorks_TheNewestStay()
    {
        DateTime now = DateTime.UtcNow;
        string folder = null;
        for (int i = 0; i < HandoverStore.KeepWorks + 3; i++)
        {
            string id = "work" + (1000 + i);
            Store().Save(Example(id));
            folder = folder ?? Directory.GetDirectories(_root).Single();
            File.SetLastWriteTimeUtc(Path.Combine(folder, id + ".bin"), now.AddMinutes(-i));
        }
        HandoverStore.DeleteOld(_root, now);
        List<Work> left = Store().Load();
        Assert.AreEqual(HandoverStore.KeepWorks, left.Count);
        Assert.IsTrue(left.Any(w => w.Id == "work1000"));
        Assert.IsFalse(left.Any(w => w.Id == "work" + (1000 + HandoverStore.KeepWorks)));
    }

    [Test]
    public void SwitchedOff_EveryRecordIsGone()
    {
        DateTime at = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc);
        Store().Save(Example());
        Assert.IsFalse(HandoverStore.IsOff(_root));
        HandoverStore.SetOff(_root, true, at);
        Assert.AreEqual(at, HandoverStore.SwitchedAt(_root));
        Assert.IsTrue(HandoverStore.IsOff(_root));
        Assert.AreEqual(0, Directory.GetFiles(_root, "*.bin", SearchOption.AllDirectories).Length);
        HandoverStore.SetOff(_root, false, at.AddHours(1));
        Assert.IsFalse(HandoverStore.IsOff(_root));
        Assert.AreEqual(at.AddHours(1), HandoverStore.SwitchedAt(_root), "the other open projects may look only now");
        Work later = Example();
        later.Started = at.AddHours(1);
        Store().Save(later);
        HandoverStore.SetOff(_root, false, at.AddHours(2));
        Assert.AreEqual(1, Store().Load().Count, "it was on: nothing goes");
    }

    [Test]
    public void DeleteTheRecord_KeepsTheLine()
    {
        Store().Save(Example());
        Store().DrawLine(DateTime.UtcNow);
        Assert.IsTrue(Store().DeleteProject(DateTime.UtcNow));
        Assert.AreEqual(0, Store().Load().Count);
        Assert.AreNotEqual(default(DateTime), Store().Line(DateTime.UtcNow));
    }

    [Test]
    public void LiveFile_SaysUntilWhenATerminalRan()
    {
        Assert.AreEqual(default(DateTime), Store().LiveUntil("abcdefgh1234"));
        Store().Save(Example());
        File.WriteAllText(Store().LiveFile("abcdefgh1234"), "");
        Assert.Less((DateTime.UtcNow - Store().LiveUntil("abcdefgh1234")).TotalSeconds, 60);
    }
}
