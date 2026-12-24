using System;
using System.Collections.Generic;
using System.Linq;
using AgenLink.UserMemory;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>The note as it is written into a file and read back. No file is touched.</summary>
public class NoteTests
{
    private static Note Sample()
    {
        return new Note
        {
            Id = "k7m2q9x4bt",
            Type = NoteTypes.Mistake,
            Title = "Qualify UnityEngine.Debug in files that import System.Diagnostics",
            Summary = "CS0104 after adding a using System.* line",
            Body = "Two namespaces define Debug.\nWrite UnityEngine.Debug or add an alias. \"Quotes\" and \\ survive — ünïcödé 日本語.",
            Tags = new List<string> { "scripting", "errors/compile" },
            Triggers = new List<string> { "CS0104" },
            Scope = new List<string> { "unity6" },
            Links = new List<string> { "abcdefghjk" },
            Status = NoteStatus.Candidate,
            Source = NoteSource.Agent,
            Pinned = true,
            Helped = 3,
            Wrong = 1,
            Recurrences = 2,
            Created = new DateTime(2026, 12, 24, 18, 30, 5, DateTimeKind.Utc),
            Updated = new DateTime(2026, 12, 25, 9, 0, 0, DateTimeKind.Utc),
            Confirmed = new DateTime(2026, 12, 26, 1, 2, 3, DateTimeKind.Utc),
            OriginProject = "0123456789abcdef",
            OriginLabel = "MyGame",
            OriginAi = "claude",
            OriginUnity = "6000.3.25f1",
            ConfirmSessions = new List<string> { "s1", "s2" },
            Rev = 7,
            Scrub = 1,
        };
    }

    [Test]
    public void Json_RoundTripsEveryField()
    {
        Note a = Sample();
        Note b = Note.FromJson(a.ToJson());
        Assert.AreEqual(a.Id, b.Id);
        Assert.AreEqual(a.Type, b.Type);
        Assert.AreEqual(a.Title, b.Title);
        Assert.AreEqual(a.Summary, b.Summary);
        Assert.AreEqual(a.Body, b.Body);
        CollectionAssert.AreEqual(a.Tags, b.Tags);
        CollectionAssert.AreEqual(a.Triggers, b.Triggers);
        CollectionAssert.AreEqual(a.Scope, b.Scope);
        CollectionAssert.AreEqual(a.Links, b.Links);
        Assert.AreEqual(a.Status, b.Status);
        Assert.AreEqual(a.Source, b.Source);
        Assert.AreEqual(a.Pinned, b.Pinned);
        Assert.AreEqual(a.Helped, b.Helped);
        Assert.AreEqual(a.Wrong, b.Wrong);
        Assert.AreEqual(a.Recurrences, b.Recurrences);
        Assert.AreEqual(a.Created, b.Created);
        Assert.AreEqual(DateTimeKind.Utc, b.Created.Kind);
        Assert.AreEqual(a.Updated, b.Updated);
        Assert.AreEqual(a.Confirmed, b.Confirmed);
        Assert.AreEqual(a.OriginProject, b.OriginProject);
        Assert.AreEqual(a.OriginLabel, b.OriginLabel);
        Assert.AreEqual(a.OriginAi, b.OriginAi);
        Assert.AreEqual(a.OriginUnity, b.OriginUnity);
        CollectionAssert.AreEqual(a.ConfirmSessions, b.ConfirmSessions);
        Assert.AreEqual(a.Rev, b.Rev);
        Assert.AreEqual(a.Scrub, b.Scrub);
        Assert.AreEqual(Note.CurrentSchema, b.Schema);
        Assert.IsNull(b.Extra);
        Assert.AreEqual(a.ToJson(), b.ToJson(), "writing it again gives the same text");
    }

    [Test]
    public void Json_KeepsTextThatLooksLikeADate()
    {
        Note a = Sample();
        a.Title = "2026-12-24T18:30:05Z";
        a.Body = "2026-12-24";
        a.Tags = new List<string> { "2026-12-24T18:30:05+05:30" };
        Note b = Note.FromJson(a.ToJson());
        Assert.AreEqual("2026-12-24T18:30:05Z", b.Title);
        Assert.AreEqual("2026-12-24", b.Body);
        Assert.AreEqual("2026-12-24T18:30:05+05:30", b.Tags[0]);
    }

    [Test]
    public void Json_NeverConfirmedStaysNull()
    {
        Note a = Sample();
        a.Confirmed = null;
        Assert.IsNull(Note.FromJson(a.ToJson()).Confirmed);
    }

    [Test]
    public void Json_KeepsFieldsFromANewerVersion()
    {
        JObject o = JObject.Parse(Sample().ToJson());
        o["schema"] = Note.CurrentSchema + 1;
        o["type"] = "playbook";            // a type this version does not know
        o["mood"] = "calm";                // new fields
        o["extra"] = new JObject { ["a"] = 1, ["when"] = "2027-01-01T00:00:00Z" };

        Note note = Note.FromJson(o.ToString());
        Assert.IsTrue(note.IsNewer);
        Assert.AreEqual("playbook", note.Type);

        JObject again = JObject.Parse(note.ToJson());
        Assert.AreEqual("calm", (string)again["mood"]);
        Assert.AreEqual(1, (int)again["extra"]["a"]);
        Assert.AreEqual(Note.CurrentSchema + 1, (int)again["schema"]);
        StringAssert.Contains("\"when\":\"2027-01-01T00:00:00Z\"", note.ToJson(), "a date inside an unknown field is kept as it was written");
    }

    [Test]
    public void Json_RefusesWhatItCannotTrust()
    {
        Assert.Throws<MemoryFormatException>(() => Note.FromJson("not json"));
        Assert.Throws<MemoryFormatException>(() => Note.FromJson("[]"));
        Assert.Throws<MemoryFormatException>(() => Note.FromJson(""));
        Assert.Throws<MemoryFormatException>(() => Note.FromJson(null));
        Assert.Throws<MemoryFormatException>(() => Note.FromJson("{}"), "no id");
        Assert.Throws<MemoryFormatException>(() => Note.FromJson("{\"id\":\"../../evil\"}"), "an id that is not ours");
        Assert.Throws<MemoryFormatException>(() => Note.FromJson(Sample().ToJson() + "{}"), "text after the note");
        Assert.Throws<MemoryFormatException>(() => Note.FromJson("{\"id\":\"k7m2q9x4bt\",\"rev\":" + new string('9', 30) + "}"), "a number with 30 digits");

        JObject badType = JObject.Parse(Sample().ToJson()); badType["type"] = "virus";
        Assert.Throws<MemoryFormatException>(() => Note.FromJson(badType.ToString()));
        JObject badStatus = JObject.Parse(Sample().ToJson()); badStatus["status"] = "everywhere";
        Assert.Throws<MemoryFormatException>(() => Note.FromJson(badStatus.ToString()));
    }

    [Test]
    public void Json_ErrorTextHoldsNoNoteText()
    {
        JObject o = JObject.Parse(Sample().ToJson());
        o["type"] = "PRIVATE-WORDS";
        StringAssert.DoesNotContain("PRIVATE", Assert.Throws<MemoryFormatException>(() => Note.FromJson(o.ToString())).Message);
    }

    [Test]
    public void Json_ToleratesMissingAndWrongKindsOfField()
    {
        Note note = Note.FromJson("{\"id\":\"k7m2q9x4bt\",\"title\":5,\"tags\":\"physics\",\"helped\":\"many\",\"pinned\":\"yes\",\"created\":\"yesterday\",\"origin\":7}");
        Assert.AreEqual("", note.Title);
        Assert.AreEqual(0, note.Tags.Count);
        Assert.AreEqual(0, note.Helped);
        Assert.IsFalse(note.Pinned);
        Assert.AreEqual(DateTime.MinValue, note.Created);
        Assert.AreEqual(NoteTypes.Plain, note.Type);
        Assert.AreEqual(NoteStatus.Active, note.Status);
        Assert.AreEqual("", note.OriginProject);
    }

    [Test]
    public void Clone_IsIndependent()
    {
        Note a = Sample();
        Note b = a.Clone();
        b.Tags.Add("other");
        b.Title = "changed";
        Assert.AreEqual(2, a.Tags.Count);
        Assert.AreNotEqual(a.Title, b.Title);
    }

    [Test]
    public void NewId_IsTenCharactersFromTheSafeAlphabet_AndDoesNotRepeat()
    {
        var seen = new HashSet<string>();
        for (int i = 0; i < 2000; i++)
        {
            string id = Note.NewId();
            Assert.IsTrue(Note.IsValidId(id), id);
            Assert.IsTrue(MemoryCrypto.IsValidRecordId(id), "an id must also be usable as a file's record id");
            Assert.IsTrue(seen.Add(id), "repeated: " + id);
        }
        // Every letter of the alphabet turns up: the choice is not skewed to a part of it.
        CollectionAssert.AreEquivalent(Note.IdAlphabet.ToCharArray(), string.Concat(seen).Distinct().ToArray());
    }

    [TestCase("k7m2q9x4bt", true)]
    [TestCase("k7m2q9x4b", false)]
    [TestCase("k7m2q9x4btt", false)]
    [TestCase("K7M2Q9X4BT", false)]
    [TestCase("k7m2q9x4b1", false)]
    [TestCase("k7m2q9x4bo", false)]
    [TestCase("../..\\abcd", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void IsValidId_AcceptsOnlyOurOwnIds(string id, bool expected)
    {
        Assert.AreEqual(expected, Note.IsValidId(id));
    }

    [Test]
    public void IndexEntry_RoundTrips_AndCarriesWhatASearchNeeds()
    {
        Note note = Sample();
        var terms = new Dictionary<string, int> { { "debug", 2 }, { "namespace", 1 } };
        IndexEntry a = IndexEntry.From(note, 512, 638700000000000000L, terms);
        IndexEntry b = IndexEntry.FromJson(MemoryJson.ParseObject(a.ToJson().ToString()));
        IndexEntry lenient = IndexEntry.FromJson(JObject.Parse(a.ToJson().ToString()));
        Assert.AreEqual(note.Created, lenient.Created, "also when a JSON reader has already turned the text into a date");
        Assert.AreEqual(note.Updated, lenient.Updated);

        Assert.AreEqual(note.Id, b.Id);
        Assert.AreEqual(note.Type, b.Type);
        Assert.AreEqual(note.Title, b.Title);
        Assert.AreEqual(note.Summary, b.Summary);
        Assert.AreEqual(note.Status, b.Status);
        Assert.AreEqual(note.Source, b.Source);
        Assert.AreEqual(note.OriginProject, b.OriginProject);
        Assert.AreEqual(note.Pinned, b.Pinned);
        CollectionAssert.AreEqual(note.Tags, b.Tags);
        CollectionAssert.AreEqual(note.Triggers, b.Triggers);
        CollectionAssert.AreEqual(note.Scope, b.Scope);
        CollectionAssert.AreEqual(note.Links, b.Links);
        Assert.AreEqual(note.Helped, b.Helped);
        Assert.AreEqual(note.Wrong, b.Wrong);
        Assert.AreEqual(note.Recurrences, b.Recurrences);
        Assert.AreEqual(note.Created, b.Created);
        Assert.AreEqual(note.Updated, b.Updated);
        Assert.AreEqual(note.Rev, b.Rev);
        Assert.AreEqual(512, b.FileLength);
        Assert.AreEqual(638700000000000000L, b.FileTicks);
        CollectionAssert.AreEquivalent(terms, b.BodyTerms);
        Assert.IsFalse(b.Newer);

        StringAssert.DoesNotContain("Two namespaces", a.ToJson().ToString(), "the body itself is not in the index");
        StringAssert.DoesNotContain("MyGame", a.ToJson().ToString(), "nor the project's name");
    }

    [Test]
    public void IndexEntry_FromJson_GivesNullForAnEntryItCannotUse()
    {
        Assert.IsNull(IndexEntry.FromJson(null));
        Assert.IsNull(IndexEntry.FromJson(new JObject()));
        Assert.IsNull(IndexEntry.FromJson(new JObject { ["id"] = "bad id" }));
        Assert.IsNull(IndexEntry.FromJson(new JObject { ["id"] = "k7m2q9x4bt" }), "no type and status");
    }
}
