using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AgenLink.Handover;
using NUnit.Framework;

public class JsonLinesTests
{
    private string _file;

    [SetUp]
    public void Name() => _file = Path.Combine(Path.GetTempPath(), "agenlink-lines-" + Guid.NewGuid().ToString("N") + ".jsonl");

    [TearDown]
    public void Remove() => File.Delete(_file);

    private string[] Backwards(long end = long.MaxValue) =>
        JsonLines.Backwards(_file, end).Select(l => Encoding.UTF8.GetString(l.Array, l.Offset, l.Count)).ToArray();

    [Test]
    public void Lines_ComeFromTheLastToTheFirst()
    {
        File.WriteAllText(_file, "one\ntwo\n\nthree\n");
        CollectionAssert.AreEqual(new[] { "three", "two", "one" }, Backwards());
    }

    [Test]
    public void ALineStillBeingWritten_IsLeftOut()
    {
        File.WriteAllText(_file, "one\ntwo\n{\"half\":");
        CollectionAssert.AreEqual(new[] { "two", "one" }, Backwards());
        File.WriteAllText(_file, "{\"half\":");
        Assert.AreEqual(0, Backwards().Length);
        File.WriteAllText(_file, "");
        Assert.AreEqual(0, Backwards().Length);
    }

    [Test]
    public void LinesLongerThanABlock_AreWhole()
    {
        // 1 MB is read at a time: lines that end, begin and lie exactly at the borders, and one over several blocks.
        var random = new Random(7);
        var lines = new List<string>();
        foreach (int length in new[] { 10, (1 << 20) - 1, 1 << 20, 3, 5 << 20, 1, (1 << 20) + 1, 77 })
            lines.Add(new string((char)('a' + random.Next(26)), length));
        File.WriteAllText(_file, string.Join("\n", lines) + "\n");
        string[] read = Backwards();
        Assert.AreEqual(lines.Count, read.Length);
        for (int i = 0; i < read.Length; i++) Assert.IsTrue(read[i] == lines[lines.Count - 1 - i], "line " + i);
    }

    [Test]
    public void UnicodeLineBreaksInsideAString_DoNotCut()
    {
        File.WriteAllText(_file, "{\"t\":\"a\u2028b\u2029c\u0085d\"}\n");
        Assert.AreEqual("a\u2028b\u2029c\u0085d", (string)JsonLines.Parse(JsonLines.Backwards(_file).Single())["t"]);
    }

    [Test]
    public void OnlyTheEndOfAHugeFileIsRead()
    {
        using (var stream = new FileStream(_file, FileMode.Create))
        {
            stream.SetLength(JsonLines.MaxBytes + 1000);
            stream.Seek(500, SeekOrigin.Begin);
            stream.WriteByte(10);
            stream.Seek(0, SeekOrigin.End);
            stream.Write(Encoding.UTF8.GetBytes("\nlast\n"), 0, 6);
        }
        CollectionAssert.AreEqual(new[] { "last" }, Backwards(), "The part that was not read completely is no line.");
    }

    [Test]
    public void ReadingUpToAPlace_LeavesOutWhatFollows()
    {
        File.WriteAllText(_file, "one\ntwo\nthree\n");
        CollectionAssert.AreEqual(new[] { "two", "one" }, Backwards(8));
    }

    [Test]
    public void DamagedLines_AreNull()
    {
        foreach (string line in new[] { "{", "[1]", "nothing", "{\"a\":1} x", "\0\0\0", "\"text\"" })
            Assert.IsNull(JsonLines.Parse(new ArraySegment<byte>(Encoding.UTF8.GetBytes(line))), line);
        Assert.AreEqual("2026-12-25T01:02:03.456Z", (string)JsonLines.Parse(new ArraySegment<byte>(Encoding.UTF8.GetBytes("{\"a\":\"2026-12-25T01:02:03.456Z\"}")))["a"]);
    }

    [Test]
    public void FirstLine_IsReadAlone()
    {
        File.WriteAllText(_file, "{\"a\":\"" + new string('x', 100000) + "\"}\n{\"a\":2}\n");
        Assert.AreEqual(100000, ((string)JsonLines.First(_file)["a"]).Length);
        File.WriteAllText(_file, "{\"a\":1}");
        Assert.IsNull(JsonLines.First(_file));
    }

    [Test]
    public void TheProgramCanWriteReplaceAndDelete_WhileItIsRead()
    {
        File.WriteAllText(_file, "one\ntwo\n");
        using (IEnumerator<ArraySegment<byte>> lines = JsonLines.Backwards(_file).GetEnumerator())
        {
            Assert.IsTrue(lines.MoveNext());
            File.AppendAllText(_file, "three\n");
            File.Move(_file, _file + ".moved");
            File.Move(_file + ".moved", _file);
            File.Delete(_file);
        }
    }

    [Test]
    public void ReadingForwards_LeavesTheFileToTheProgramToo()
    {
        File.WriteAllText(_file, "one\ntwo\n");
        using (IEnumerator<string> lines = JsonLines.Forwards(_file).GetEnumerator())
        {
            Assert.IsTrue(lines.MoveNext());
            using (new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.Read)) { }   // the way the programs open it
            File.Delete(_file);
            Assert.AreEqual("one", lines.Current);
            Assert.IsTrue(lines.MoveNext());
            Assert.AreEqual("two", lines.Current);
            Assert.IsFalse(lines.MoveNext());
        }
    }

    [Test]
    public void AWriterThatKeepsWriting_NeverFailsAndNeverGivesHalfALine()
    {
        File.WriteAllText(_file, "");
        Exception failed = null;
        bool stop = false;
        var writer = new Thread(() =>
        {
            try
            {
                for (int n = 0; !stop; n++)
                    using (var stream = new FileStream(_file, FileMode.Append, FileAccess.Write, FileShare.Read)) // the way Node and .NET append
                    {
                        byte[] line = Encoding.UTF8.GetBytes("{\"n\":" + n + ",\"x\":\"" + new string('y', n % 3000) + "\"}\n");
                        stream.Write(line, 0, line.Length / 2);
                        stream.Flush();
                        stream.Write(line, line.Length / 2, line.Length - line.Length / 2);
                    }
            }
            catch (Exception e)
            {
                failed = e;
            }
        });
        writer.Start();
        try
        {
            for (int round = 0; round < 300; round++)
            {
                int before = -1;
                foreach (ArraySegment<byte> line in JsonLines.Backwards(_file).Take(20))
                {
                    int n = (int)JsonLines.Parse(line)["n"];
                    if (before >= 0) Assert.AreEqual(before - 1, n);
                    before = n;
                }
            }
        }
        finally
        {
            stop = true;
            writer.Join();
        }
        Assert.IsNull(failed, "Reading kept the program from writing: " + failed);
    }
}
