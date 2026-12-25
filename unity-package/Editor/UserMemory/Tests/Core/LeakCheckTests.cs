using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// Finding text from the private memory in what a commit would add.
/// Nothing here runs git or touches a disk: every diff is a text. Some are written by hand; the ones called "Real" are
/// what git 2.54 printed for a small test repository, copied character for character.
/// </summary>
public class LeakCheckTests
{
    private const string CameraNote = "Cache Camera.main in Awake and never call it in Update because it searches the whole scene every time.";
    private const string TooltipNote = "Expose every tunable as a serialized private field with a tooltip";
    private const string PlanNote = "For a change over three files show a plan first and wait for a yes";
    private const string StickNote = "Mobile controls use an on-screen stick through the new Input System";
    private const string LightNote = "Baked lighting needs lightmap UVs on every static mesh in the scene";
    private const string PoolNote = "Pool bullets instead of instantiating them every single frame of the game";
    private const string SixWordNote = "Prefer object pooling over runtime instantiation";

    // ---- real output of: git diff --cached -U0 --no-color --src-prefix=a/ --dst-prefix=b/ (core.quotepath=false) --------
    // One commit that: adds two comment lines to a script, moves a file without changing it, adds a line with Windows
    // line ends, adds an empty file, deletes a file, changes a file in three places (two of the new lines look like file
    // name lines), renames a file and adds a line to it, adds and changes binary files, changes a file that has no line
    // break at its end, and adds a file with a space and other letters in its name.
    private const string RealStagedDiff =
        "diff --git a/Assets/Scripts/Player.cs b/Assets/Scripts/Player.cs\n" +
        "index 00dd410..1cb15f5 100644\n" +
        "--- a/Assets/Scripts/Player.cs\n" +
        "+++ b/Assets/Scripts/Player.cs\n" +
        "@@ -2,0 +3,2 @@ using UnityEngine;\n" +
        "+// Cache Camera.main in Awake and never call it in Update\n" +
        "+// because it searches the whole scene every time.\n" +
        "diff --git a/Assets/moved.txt b/Assets/Sub/moved.txt\n" +
        "similarity index 100%\n" +
        "rename from Assets/moved.txt\n" +
        "rename to Assets/Sub/moved.txt\n" +
        "diff --git a/Assets/crlf.txt b/Assets/crlf.txt\n" +
        "index dbfe610..4df77e8 100644\n" +
        "--- a/Assets/crlf.txt\n" +
        "+++ b/Assets/crlf.txt\n" +
        "@@ -2,0 +3 @@ windows two\n" +
        "+Prefer object pooling over runtime instantiation.\r\n" +
        "diff --git a/Assets/empty.txt b/Assets/empty.txt\n" +
        "new file mode 100644\n" +
        "index 0000000..e69de29\n" +
        "diff --git a/Assets/gone.txt b/Assets/gone.txt\n" +
        "deleted file mode 100644\n" +
        "index 948acfa..0000000\n" +
        "--- a/Assets/gone.txt\n" +
        "+++ /dev/null\n" +
        "@@ -1,2 +0,0 @@\n" +
        "-Mobile controls use an on-screen stick\n" +
        "-through the new Input System\n" +
        "diff --git a/Assets/keep.txt b/Assets/keep.txt\n" +
        "index b2f931a..21a439a 100644\n" +
        "--- a/Assets/keep.txt\n" +
        "+++ b/Assets/keep.txt\n" +
        "@@ -2 +2 @@ one\n" +
        "-two\n" +
        "+TWO\n" +
        "@@ -4 +3,0 @@ three\n" +
        "-four\n" +
        "@@ -5,0 +5,4 @@ five\n" +
        "+six\n" +
        "+++ b/Assets/wrong.txt\n" +
        "+-- a/Assets/wrong.txt\n" +
        "+Expose every tunable as a serialized private field with a tooltip.\n" +
        "diff --git a/Assets/old name.txt b/Assets/new name.txt\n" +
        "similarity index 74%\n" +
        "rename from Assets/old name.txt\n" +
        "rename to Assets/new name.txt\n" +
        "index 2962633..0c6dc32 100644\n" +
        "--- a/Assets/old name.txt\t\n" +
        "+++ b/Assets/new name.txt\t\n" +
        "@@ -4,0 +5 @@ the fourth unchanged line of a file that is renamed\n" +
        "+For a change over three files, show a plan first and wait for a yes.\n" +
        "diff --git a/Assets/new.bin b/Assets/new.bin\n" +
        "new file mode 100644\n" +
        "index 0000000..43ac43a\n" +
        "Binary files /dev/null and b/Assets/new.bin differ\n" +
        "diff --git a/Assets/no-newline.txt b/Assets/no-newline.txt\n" +
        "index 8d05ec2..abd8961 100644\n" +
        "--- a/Assets/no-newline.txt\n" +
        "+++ b/Assets/no-newline.txt\n" +
        "@@ -2 +2,2 @@ first\n" +
        "-last without newline\n" +
        "\\ No newline at end of file\n" +
        "+last without newline\n" +
        "+new last line without newline\n" +
        "\\ No newline at end of file\n" +
        "diff --git a/Assets/pic.bin b/Assets/pic.bin\n" +
        "index 04ed9eb..1c42884 100644\n" +
        "Binary files a/Assets/pic.bin and b/Assets/pic.bin differ\n" +
        "diff --git a/Assets/\u00dcbergang \u00e9.txt b/Assets/\u00dcbergang \u00e9.txt\n" +
        "new file mode 100644\n" +
        "index 0000000..800c3e5\n" +
        "--- /dev/null\n" +
        "+++ b/Assets/\u00dcbergang \u00e9.txt\t\n" +
        "@@ -0,0 +1 @@\n" +
        "+Baked lighting needs lightmap UVs on every static mesh in the scene.\n";

    // The same new file with git's default settings: letters outside a to z are written as numbers, in quotes.
    private const string RealQuotedPathDiff =
        "diff --git \"a/Assets/\\303\\234bergang \\303\\251.txt\" \"b/Assets/\\303\\234bergang \\303\\251.txt\"\n" +
        "new file mode 100644\n" +
        "index 0000000..800c3e5\n" +
        "--- /dev/null\n" +
        "+++ \"b/Assets/\\303\\234bergang \\303\\251.txt\"\t\n" +
        "@@ -0,0 +1 @@\n" +
        "+Baked lighting needs lightmap UVs on every static mesh in the scene.\n";

    // With --binary git writes the bytes of a binary file as lines of letters and signs.
    private const string RealBinaryPatch =
        "diff --git a/Assets/new.bin b/Assets/new.bin\n" +
        "new file mode 100644\n" +
        "index 0000000000000000000000000000000000000000..43ac43a55b18f8be85a39c279e44d3b4734825d3\n" +
        "GIT binary patch\n" +
        "literal 6\n" +
        "NcmZQzU|?io1^@sM00#g7\n" +
        "\n" +
        "literal 0\n" +
        "HcmV?d00001\n" +
        "\n";

    // The script's change once more, with the three unchanged lines around it that git shows by default.
    private const string RealContextDiff =
        "diff --git a/Assets/Scripts/Player.cs b/Assets/Scripts/Player.cs\n" +
        "index 00dd410..1cb15f5 100644\n" +
        "--- a/Assets/Scripts/Player.cs\n" +
        "+++ b/Assets/Scripts/Player.cs\n" +
        "@@ -1,5 +1,7 @@\n" +
        " using UnityEngine;\n" +
        " \n" +
        "+// Cache Camera.main in Awake and never call it in Update\n" +
        "+// because it searches the whole scene every time.\n" +
        " public class Player : MonoBehaviour\n" +
        " {\n" +
        "     void Update() { }\n";

    // real output of: git log -p -U0 --format= <branch> --not --remotes=origin, for a later commit. That commit takes the two
    // look-alike lines out again (so a REMOVED line reads "--- a/Assets/wrong.txt") and says the tooltip rule once more.
    // git puts the unchanged line before a change behind the second "@@": here that line is the note itself.
    private const string RealLaterCommit =
        "diff --git a/Assets/keep.txt b/Assets/keep.txt\n" +
        "index 21a439a..9168de3 100644\n" +
        "--- a/Assets/keep.txt\n" +
        "+++ b/Assets/keep.txt\n" +
        "@@ -6,2 +5,0 @@ six\n" +
        "-++ b/Assets/wrong.txt\n" +
        "--- a/Assets/wrong.txt\n" +
        "@@ -8,0 +7 @@ Expose every tunable as a serialized private field with a tooltip.\n" +
        "+Again: expose every tunable as a serialized private field with a tooltip.\n";

    /// <summary>What a push of both commits sends: git writes one commit after the other, the newest first, with nothing between.</summary>
    private const string RealPushLog = RealLaterCommit + RealStagedDiff;

    private static KeyValuePair<string, string> Note(string id, string text)
    {
        return new KeyValuePair<string, string>(id, text);
    }

    private static KeyValuePair<string, string>[] EveryNote()
    {
        return new[]
        {
            Note("camera", CameraNote), Note("tooltip", TooltipNote), Note("plan", PlanNote), Note("stick", StickNote),
            Note("light", LightNote), Note("pool", PoolNote), Note("six", SixWordNote),
            Note("ending", "last without newline, new last line without newline"),
            Note("marker", "new last line without newline no newline at end of file"),
        };
    }

    private static List<LeakHit> Find(string diff, params KeyValuePair<string, string>[] notes)
    {
        return LeakCheck.FindInDiff(diff, notes);
    }

    /// <summary>The hits as "note@file", in the order they were found.</summary>
    private static string Show(List<LeakHit> hits)
    {
        Assert.IsNotNull(hits, "There is always a list, even an empty one.");
        var parts = new List<string>();
        foreach (LeakHit hit in hits) parts.Add(hit.NoteId + "@" + hit.File);
        return string.Join("; ", parts.ToArray());
    }

    /// <summary>What git writes for a new file: every line of it is an added line.</summary>
    private static string NewFile(string path, params string[] lines)
    {
        var text = new StringBuilder();
        text.Append("diff --git a/").Append(path).Append(" b/").Append(path).Append('\n');
        text.Append("new file mode 100644\nindex 0000000..1111111\n--- /dev/null\n+++ b/").Append(path).Append('\n');
        text.Append("@@ -0,0 +1").Append(lines.Length == 1 ? "" : "," + lines.Length).Append(" @@\n");
        foreach (string line in lines) text.Append('+').Append(line).Append('\n');
        return text.ToString();
    }

    /// <summary>The start of a changed file's part, up to its first "@@" line.</summary>
    private static string Changed(string path)
    {
        return "diff --git a/" + path + " b/" + path + "\nindex 1111111..2222222 100644\n--- a/" + path + "\n+++ b/" + path + "\n";
    }

    private static LeakHit Hit(string note, string file)
    {
        return new LeakHit { NoteId = note, File = file };
    }

    // ---- shingles -----------------------------------------------------------------------------------------------------

    [Test]
    public void Shingles_AreTheSameNumbersInEveryRun()
    {
        // The numbers come from a second program written for this test (FNV-1a, 64 bit: over the letters of each word,
        // then over the words of the run). string.GetHashCode would give other numbers on the other Unity version.
        CollectionAssert.AreEquivalent(new[] { 0x8b86843d80ffe587UL }, LeakCheck.Shingles("one two three four five six seven eight"));
        CollectionAssert.AreEquivalent(
            new[] { 0xe285dba36a0bd124UL, 0x8625af4a62ec247dUL, 0x665a54684a80cd8dUL, 0x58806892d8a7ca15UL },
            LeakCheck.Shingles("Cache Camera.main in Awake and never call it in Update"), "eleven words are four runs of eight");
        CollectionAssert.AreEquivalent(new[] { 0x8bea8ac3294b1127UL }, LeakCheck.Shingles("always qualify UnityEngine Debug in files"), "six words are one run");
        CollectionAssert.AreEquivalent(new[] { 0xd3bcf709707fb3f3UL, 0x1e56cb415b19a5beUL },
            LeakCheck.Shingles("\u00dcbergang f\u00fcr die Kamera braucht immer eine weiche Kurve"), "letters outside a to z are letters too");
    }

    [Test]
    public void Shingles_CaseAndPunctuationAndLineBreaks_DoNotMatter()
    {
        HashSet<ulong> plain = LeakCheck.Shingles("cache camera main in awake and never call it in update");
        Assert.AreEqual(4, plain.Count);
        Assert.IsTrue(plain.SetEquals(LeakCheck.Shingles("Cache Camera.main in Awake, and NEVER call it in Update!")), "capitals and punctuation");
        Assert.IsTrue(plain.SetEquals(LeakCheck.Shingles("// Cache Camera.main in Awake\r\n//   and never call it\n\tin Update")), "comment marks, line breaks and tabs");
        Assert.IsTrue(plain.SetEquals(LeakCheck.Shingles("  cache   camera main in awake and never call it in update  ")), "runs of spaces");
    }

    [TestCase(null, 0)]
    [TestCase("", 0)]
    [TestCase("?! ... --", 0)]
    [TestCase("one two three four", 0)]
    [TestCase("one two three four five", 1)]
    [TestCase("one two three four five six seven", 1)]
    [TestCase("one two three four five six seven eight", 1)]
    [TestCase("one two three four five six seven eight nine", 2)]
    [TestCase("one two three four five six seven eight nine ten eleven twelve", 5)]
    [TestCase("URP 17 moved renderer features to Render Graph in Unity 6000.3", 5)]
    public void Shingles_OneForEveryRunOfEightWords_AndOneForATextOfFiveToSeven(string text, int expected)
    {
        Assert.AreEqual(expected, LeakCheck.Shingles(text).Count);
    }

    [Test]
    public void Shingles_TheOrderAndTheBordersOfWordsCount()
    {
        HashSet<ulong> eight = LeakCheck.Shingles("one two three four five six seven eight");
        Assert.IsFalse(eight.Overlaps(LeakCheck.Shingles("two one three four five six seven eight")), "the same words in another order are another text");
        Assert.IsFalse(eight.Overlaps(LeakCheck.Shingles("onetwo three four five six seven eight nine")), "two words written as one are another word");
        Assert.IsFalse(eight.Overlaps(LeakCheck.Shingles("one two three four five six seven")), "seven words are a run of their own");
        Assert.IsTrue(eight.Overlaps(LeakCheck.Shingles("zero one two three four five six seven eight nine")), "a longer text holds the run");
    }

    [Test]
    public void Shingles_MeetWhatFindInDiffFinds()
    {
        // For a note of eight words or more, "found in the diff" means: the note and the added text share a shingle.
        string[] texts =
        {
            "we cache camera main in awake and never forget", "we cache camera main in awake and never call",
            "it searches the whole scene every time", "because it searches the whole scene every time", "",
        };
        foreach (string text in texts)
        {
            bool share = LeakCheck.Shingles(CameraNote).Overlaps(LeakCheck.Shingles("filler words before " + text + " and filler words after it"));
            Assert.AreEqual(share, Find(NewFile("a.txt", "filler words before " + text + " and filler words after it"), Note("n", CameraNote)).Count == 1, "for: " + text);
        }
    }

    // ---- what counts as a copy ------------------------------------------------------------------------------------------

    [Test]
    public void FindInDiff_ANoteCopiedIntoAFile_IsFoundWithItsFile()
    {
        string diff = NewFile("Assets/Scripts/Player.cs", "using UnityEngine;", "// " + CameraNote, "public class Player { }");
        List<LeakHit> hits = Find(diff, Note("k7m2q9x4bt", CameraNote));
        Assert.AreEqual(1, hits.Count);
        Assert.AreEqual("k7m2q9x4bt", hits[0].NoteId);
        Assert.AreEqual("Assets/Scripts/Player.cs", hits[0].File);
    }

    [Test]
    public void FindInDiff_SevenWordsInARow_AreNoCopy_EightAre()
    {
        Assert.AreEqual("", Show(Find(NewFile("a.txt", "we cache camera main in awake and never forget"), Note("n", CameraNote))), "the first seven words");
        Assert.AreEqual("n@a.txt", Show(Find(NewFile("a.txt", "we cache camera main in awake and never call"), Note("n", CameraNote))), "the first eight words");
        Assert.AreEqual("", Show(Find(NewFile("a.txt", "then it searches the whole scene every time"), Note("n", CameraNote))), "the last seven words");
        Assert.AreEqual("n@a.txt", Show(Find(NewFile("a.txt", "then because it searches the whole scene every time"), Note("n", CameraNote))), "the last eight words");
        Assert.AreEqual("", Show(Find(NewFile("a.txt", "cache camera main in awake and never", "stop", "call it in update because it searches"), Note("n", CameraNote))),
            "seven words, another word, seven words");
    }

    [Test]
    public void FindInDiff_CaseAndPunctuationAndLineWrapping_DoNotHideACopy()
    {
        string diff = NewFile("Assets/Scripts/Player.cs",
            "    /// CACHE camera.MAIN in awake,",
            "    /// and never: call it",
            "    /// in \"Update\" (because it searches)",
            "    void Awake() { }");
        Assert.AreEqual("n@Assets/Scripts/Player.cs", Show(Find(diff, Note("n", CameraNote))));
    }

    [Test]
    public void FindInDiff_ANoteSpreadOverTwoPlacesOfOneFile_IsFound_OverTwoFilesItIsNot()
    {
        string oneFile = Changed("notes.md") +
            "@@ -3,0 +4 @@ a heading\n+Cache Camera.main in Awake and\n" +
            "@@ -9,0 +11 @@ another heading\n+never call it in Update\n";
        Assert.AreEqual("n@notes.md", Show(Find(oneFile, Note("n", CameraNote))), "the added lines of one file are read as one text");

        string twoFiles = NewFile("a.md", "Cache Camera.main in Awake and") + NewFile("b.md", "never call it in Update");
        Assert.AreEqual("", Show(Find(twoFiles, Note("n", CameraNote))), "two files are two texts");
    }

    [Test]
    public void FindInDiff_RemovedLinesAndUnchangedLines_NeverCount()
    {
        string diff = Changed("notes.md") +
            "@@ -1,4 +1,4 @@\n" +
            " " + TooltipNote + "\n" +
            "-" + CameraNote + "\n" +
            "+a new line that says nothing\n" +
            " " + PlanNote + "\n" +
            " \n";
        Assert.AreEqual("", Show(Find(diff, Note("camera", CameraNote), Note("tooltip", TooltipNote), Note("plan", PlanNote))));
    }

    [Test]
    public void FindInDiff_RealGitOutputWithUnchangedLinesAround_CountsOnlyTheAddedOnes()
    {
        // The unchanged lines after the change read: public class Player MonoBehaviour void Update. Six words.
        Assert.AreEqual("camera@Assets/Scripts/Player.cs",
            Show(Find(RealContextDiff, Note("camera", CameraNote), Note("unchanged", "public class Player MonoBehaviour void Update"))));
    }

    [Test]
    public void FindInDiff_TheLineThatNamesTheFile_IsNotAddedText()
    {
        // If the "+++" line counted as text, the file's own name would be a copy of the note.
        const string path = "cache camera main in awake and never call it in update.txt";
        string diff = "diff --git a/" + path + " b/" + path + "\nnew file mode 100644\nindex 0000000..1111111\n--- /dev/null\n+++ b/" + path + "\t\n@@ -0,0 +1 @@\n+nothing here\n";
        Assert.AreEqual("", Show(Find(diff, Note("n", CameraNote))));
    }

    [Test]
    public void FindInDiff_AnAddedLineThatLooksLikeAFileNameLine_IsTextAndDoesNotRenameTheFile()
    {
        // In the real output the file got the lines "++ b/Assets/wrong.txt" and "-- a/Assets/wrong.txt" before the note's text.
        Assert.AreEqual("tooltip@Assets/keep.txt", Show(Find(RealStagedDiff, Note("tooltip", TooltipNote))));

        string before = Changed("real.txt") + "@@ -1,0 +2,2 @@\n+++ b/other.txt\n+" + TooltipNote + "\n";
        Assert.AreEqual("tooltip@real.txt", Show(Find(before, Note("tooltip", TooltipNote))), "the file keeps its name");

        string itself = Changed("real.txt") + "@@ -1,0 +2 @@\n+++ " + TooltipNote + "\n";
        Assert.AreEqual("tooltip@real.txt", Show(Find(itself, Note("tooltip", TooltipNote))), "the look-alike line is itself the copy");
    }

    [Test]
    public void FindInDiff_TheWordsBehindTheSecondAtSigns_AreNotAddedText()
    {
        // git repeats the unchanged line before a change there. In the real output of the later commit that line is the note.
        string diff = Changed("Assets/keep.txt") + "@@ -8,0 +7 @@ " + TooltipNote + "\n+something else entirely\n";
        Assert.AreEqual("", Show(Find(diff, Note("tooltip", TooltipNote))));
    }

    // ---- real git output ------------------------------------------------------------------------------------------------

    [Test]
    public void FindInDiff_RealGitOutput_FindsEveryCopyAndNamesTheRightFiles()
    {
        // Not found, and rightly: "stick" is only in a deleted file, "pool" only in a file that was moved unchanged, and
        // "marker" would need the line "\ No newline at end of file" to count as text.
        Assert.AreEqual(
            "camera@Assets/Scripts/Player.cs; six@Assets/crlf.txt; tooltip@Assets/keep.txt; plan@Assets/new name.txt; " +
            "ending@Assets/no-newline.txt; light@Assets/\u00dcbergang \u00e9.txt",
            Show(Find(RealStagedDiff, EveryNote())));
    }

    [Test]
    public void FindInDiff_RealGitOutputWithAQuotedFileName_ReadsTheName()
    {
        Assert.AreEqual("light@Assets/\u00dcbergang \u00e9.txt", Show(Find(RealQuotedPathDiff, EveryNote())));
    }

    [Test]
    public void FindInDiff_BinaryParts_AreSteppedOver()
    {
        string diff = RealBinaryPatch + NewFile("after.md", TooltipNote) + RealBinaryPatch + NewFile("last.md", "nothing");
        Assert.AreEqual("tooltip@after.md", Show(Find(diff, EveryNote())));
    }

    [Test]
    public void FindInDiff_WhatAPushSends_OneHitForAFileThatComesUpInTwoCommits()
    {
        Assert.AreEqual(
            "tooltip@Assets/keep.txt; camera@Assets/Scripts/Player.cs; six@Assets/crlf.txt; plan@Assets/new name.txt; " +
            "ending@Assets/no-newline.txt; light@Assets/\u00dcbergang \u00e9.txt",
            Show(Find(RealPushLog, EveryNote())));
    }

    [Test]
    public void FindInDiff_SeveralFilesAndSeveralNotes_OneHitForEachNoteAndFile()
    {
        string diff =
            NewFile("a.cs", "// " + CameraNote) +
            NewFile("b.md", TooltipNote, "and once more: " + TooltipNote) +
            NewFile("c.txt", "nothing to see here") +
            NewFile("d.md", TooltipNote + " " + CameraNote);
        Assert.AreEqual("camera@a.cs; tooltip@b.md; tooltip@d.md; camera@d.md",
            Show(Find(diff, Note("camera", CameraNote), Note("tooltip", TooltipNote), Note("plan", PlanNote))));
    }

    [Test]
    public void FindInDiff_TheSameNoteGivenTwiceOrTwoNotesWithTheSameWords_EachIdOnce()
    {
        string diff = NewFile("a.md", TooltipNote);
        Assert.AreEqual("one@a.md", Show(Find(diff, Note("one", TooltipNote), Note("one", "A second text under the same id that is not in the file at all"))));
        Assert.AreEqual("one@a.md; two@a.md", Show(Find(diff, Note("one", TooltipNote), Note("two", "Remember: " + TooltipNote + "!"))), "two notes that share the sentence");
        Assert.AreEqual("@a.md", Show(Find(diff, Note(null, TooltipNote))), "a note without an id is still found");
    }

    [Test]
    public void TextsOf_HoldsARuleInTheOrderInWhichAnAiIsToldIt()
    {
        // An AI is told "- [id] title: body", without the summary that stands between the two in the note.
        var rule = new AgenLink.UserMemory.Note { Title = "C#: private fields", Summary = "When writing any new script.", Body = "Write _health and never m_health." };
        var texts = new List<KeyValuePair<string, string>>();
        foreach (string text in LeakCheck.TextsOf(rule)) texts.Add(Note("rule", text));

        Assert.AreEqual("rule@a.md", Show(Find(NewFile("a.md", "- C#: private fields: Write _health and never m_health."), texts.ToArray())));
        Assert.AreEqual("rule@a.md", Show(Find(NewFile("a.md", rule.Title, rule.Summary, rule.Body), texts.ToArray())), "the whole note, found once");
        Assert.AreEqual("", Show(Find(NewFile("a.md", "private fields", rule.Summary), texts.ToArray())), "a part of it that is too short is no copy");

        rule.Body = "";
        Assert.AreEqual(1, LeakCheck.TextsOf(rule).Count, "a title alone would be found by chance");
        rule.Body = "Write _health and never m_health.";
        rule.Summary = " ";
        Assert.AreEqual(1, LeakCheck.TextsOf(rule).Count, "the same order anyway");
    }

    // ---- short notes ----------------------------------------------------------------------------------------------------

    [TestCase("Use URP for mobile projects", "Use URP for mobile", "URP for mobile projects")]
    [TestCase("Prefer object pooling over runtime instantiation", "Prefer object pooling over runtime", "object pooling over runtime instantiation")]
    [TestCase("Keep one assembly definition per feature folder", "Keep one assembly definition per feature", "one assembly definition per feature folder")]
    public void FindInDiff_ANoteOfFiveToSevenWords_IsFoundOnlyAsAWhole(string note, string withoutLast, string withoutFirst)
    {
        Assert.AreEqual("n@a.md", Show(Find(NewFile("a.md", "As agreed: " + note + ", from now on."), Note("n", note))), "the whole note inside a longer line");
        Assert.AreEqual("n@a.md", Show(Find(NewFile("a.md", "// " + withoutLast, "// " + note.Substring(note.LastIndexOf(' ') + 1)), Note("n", note))), "the whole note over two lines");
        Assert.AreEqual("", Show(Find(NewFile("a.md", "As agreed: " + withoutLast + " something, from now on."), Note("n", note))), "all but the last word");
        Assert.AreEqual("", Show(Find(NewFile("a.md", "As agreed: other " + withoutFirst + ", from now on."), Note("n", note))), "all but the first word");
    }

    [TestCase("Use URP for mobile")]
    [TestCase("Qualify UnityEngine.Debug")]
    [TestCase("URP")]
    [TestCase("... !")]
    [TestCase("")]
    public void FindInDiff_ANoteUnderFiveWords_IsNeverFound(string note)
    {
        string diff = NewFile("a.md", note, "before " + note + " after", note + " " + note + " " + note);
        Assert.AreEqual("", Show(Find(diff, Note("n", note))));
    }

    [Test]
    public void FindInDiff_ShortAndLongNotesTogether_EachByItsOwnRule()
    {
        // The first six words of the long note are in the file. That is the length of the short note, but not its words.
        string diff = NewFile("a.md", "cache camera main in awake and", "so: " + SixWordNote);
        Assert.AreEqual("six@a.md", Show(Find(diff, Note("camera", CameraNote), Note("six", SixWordNote))));
    }

    // ---- reading the diff -----------------------------------------------------------------------------------------------

    [TestCase("+++ b/Assets/Player.cs", "Assets/Player.cs")]
    [TestCase("+++ b/Assets/My File.cs\t", "Assets/My File.cs")]
    [TestCase("+++ b/Assets/Player.cs\t2026-12-24 10:05:00.000000000 +0000", "Assets/Player.cs")]
    [TestCase("+++ Assets/Player.cs", "Assets/Player.cs")]
    [TestCase("+++ b/Assets/Player.cs\r", "Assets/Player.cs")]
    [TestCase("+++ \"b/Assets/caf\\303\\251 \\\"new\\\".cs\"", "Assets/caf\u00e9 \"new\".cs")]
    [TestCase("+++ \"b/Assets/back\\\\slash.cs\"\t", "Assets/back\\slash.cs")]
    [TestCase("+++ \"b/Assets/tab\\there\\001.cs\"", "Assets/tab?here?.cs")]
    [TestCase("+++ \"b/Assets/never closed", "Assets/never closed")]
    public void FindInDiff_TheFileNameIsReadInEveryFormGitWritesIt(string nameLine, string expected)
    {
        string diff = "diff --git a/x b/x\nindex 1111111..2222222 100644\n--- a/x\n" + nameLine + "\n@@ -1,0 +2 @@\n+" + TooltipNote + "\n";
        List<LeakHit> hits = Find(diff, Note("n", TooltipNote));
        Assert.AreEqual(1, hits.Count);
        Assert.AreEqual(expected, hits[0].File);
    }

    [Test]
    public void FindInDiff_WindowsLineEndsInTheDiffItself_AreRead()
    {
        string diff = RealStagedDiff.Replace("\r\n", "\n").Replace("\n", "\r\n");
        Assert.AreEqual(Show(Find(RealStagedDiff, EveryNote())), Show(Find(diff, EveryNote())));
    }

    [Test]
    public void FindInDiff_ADiffWithoutGitsOwnLines_StillKnowsWhereAFileEnds()
    {
        // Plain "diff -u" output has no "diff --git" line. Only the numbers in the "@@" line say that the first file is over.
        string diff =
            "--- a/first.txt\t2026-12-24 10:00:00\n+++ b/first.txt\t2026-12-24 10:05:00\n@@ -1 +1,2 @@\n one\n+two\n" +
            "--- a/second.txt\t2026-12-24 10:00:00\n+++ b/second.txt\t2026-12-24 10:05:00\n@@ -1,0 +2 @@\n+" + TooltipNote + "\n";
        Assert.AreEqual("n@second.txt", Show(Find(diff, Note("n", TooltipNote))));
    }

    [Test]
    public void FindInDiff_AnAtLineThatCannotBeRead_StillGivesItsAddedLines()
    {
        string diff =
            "diff --git a/a.md b/a.md\n--- a/a.md\n+++ b/a.md\n@@ strange @@\n+" + TooltipNote + "\n-" + CameraNote + "\n" +
            "diff --git a/b.md b/b.md\n--- a/b.md\n+++ b/b.md\n@@@ -1,2 -1,2 +1,3 @@@\n++" + PlanNote + "\n" +
            "diff --git a/c.md b/c.md\n--- a/c.md\n+++ b/c.md\n@@ -99999999999999999999,1 +1 @@\n+" + LightNote + "\n";
        Assert.AreEqual("tooltip@a.md; plan@b.md; light@c.md", Show(Find(diff, EveryNote())));
    }

    [Test]
    public void FindInDiff_AddedLinesBeforeAnyFileName_AreStillRead()
    {
        Assert.AreEqual("n@", Show(Find("@@ -0,0 +1 @@\n+" + TooltipNote + "\n", Note("n", TooltipNote))), "no name is known, the copy is");
    }

    // ---- vowel signs, and a plain text instead of a diff ----------------------------------------------------------------

    // The Hindi note of tools/test/user-memory.test.mjs with two facts about a project, which are no copy of it. The guard of
    // the project notes reads words the same way and saves both.
    private const string HindiNote = "\u092c\u0941\u0932\u0947\u091f \u092a\u0942\u0932 \u0939\u092e\u0947\u0936\u093e \u0917\u0947\u092e \u092e\u0948\u0928\u0947\u091c\u0930 \u0911\u092c\u094d\u091c\u0947\u0915\u094d\u091f \u092a\u0930 \u0930\u0916\u094b \u0914\u0930 \u0939\u0930 \u0932\u0947\u0935\u0932 \u0936\u0941\u0930\u0942 \u0939\u094b\u0928\u0947 \u0938\u0947 \u092a\u0939\u0932\u0947 \u091a\u094c\u0902\u0938\u0920 \u092c\u0941\u0932\u0947\u091f \u092a\u0939\u0932\u0947 \u0938\u0947 \u092c\u0928\u093e \u0932\u094b, \u0915\u094d\u092f\u094b\u0902\u0915\u093f \u0916\u0947\u0932 \u0915\u0947 \u092c\u0940\u091a \u092e\u0947\u0902 \u0928\u0908 \u092c\u0941\u0932\u0947\u091f \u092c\u0928\u093e\u0928\u0947 \u0938\u0947 \u092b\u094d\u0930\u0947\u092e \u0930\u0941\u0915 \u091c\u093e\u0924\u093e \u0939\u0948 \u0914\u0930 \u092e\u094b\u092c\u093e\u0907\u0932 \u092a\u0930 \u0917\u0947\u092e \u0905\u091f\u0915\u0924\u093e \u0939\u0948\u0964 \u092a\u0942\u0932 \u0916\u093e\u0932\u0940 \u0939\u094b \u091c\u093e\u090f \u0924\u094b \u0938\u092c\u0938\u0947 \u092a\u0941\u0930\u093e\u0928\u0940 \u092c\u0941\u0932\u0947\u091f \u0926\u094b\u092c\u093e\u0930\u093e \u0907\u0938\u094d\u0924\u0947\u092e\u093e\u0932 \u0915\u0930\u094b\u0964";
    private const string HindiPart = "\u0939\u0930 \u0932\u0947\u0935\u0932 \u0936\u0941\u0930\u0942 \u0939\u094b\u0928\u0947 \u0938\u0947 \u092a\u0939\u0932\u0947 \u091a\u094c\u0902\u0938\u0920 \u092c\u0941\u0932\u0947\u091f \u092a\u0939\u0932\u0947 \u0938\u0947 \u092c\u0928\u093e \u0932\u094b,";
    private static readonly string[] HindiFacts =
    {
        "\u0907\u0938 \u092a\u094d\u0930\u094b\u091c\u0947\u0915\u094d\u091f \u092e\u0947\u0902 \u092c\u0941\u0932\u0947\u091f \u092a\u0942\u0932 \u0938\u0940\u0928 \u0915\u0947 \u0917\u0947\u092e \u092e\u0948\u0928\u0947\u091c\u0930 \u0911\u092c\u094d\u091c\u0947\u0915\u094d\u091f \u092a\u0930 \u0939\u0948 \u0914\u0930 \u0909\u0938\u092e\u0947\u0902 \u091a\u094c\u0902\u0938\u0920 \u092c\u0941\u0932\u0947\u091f \u0939\u0948\u0902\u0964",
        "\u0926\u0941\u0936\u094d\u092e\u0928 \u0915\u093e \u0938\u094d\u092a\u0949\u0928\u0930 \u0939\u0930 \u0932\u0947\u0935\u0932 \u0915\u0947 \u0936\u0941\u0930\u0942 \u092e\u0947\u0902 \u0926\u0938 \u0926\u0941\u0936\u094d\u092e\u0928 \u092c\u0928\u093e\u0924\u093e \u0939\u0948 \u0914\u0930 \u092c\u0949\u0938 \u0906\u0928\u0947 \u092a\u0930 \u0930\u0941\u0915 \u091c\u093e\u0924\u093e \u0939\u0948\u0964",
    };

    [Test]
    public void Words_KeepTheirVowelSigns()
    {
        Assert.AreEqual(5, LeakCheck.Shingles(HindiPart).Count, "twelve words are five runs of eight, however many signs stand on their letters");
        foreach (string fact in HindiFacts) Assert.AreEqual("", Show(Find(NewFile("a.md", fact), Note("hindi", HindiNote))), "a fact about the project is no copy");
        Assert.AreEqual("hindi@a.md", Show(Find(NewFile("a.md", "// " + HindiPart), Note("hindi", HindiNote))), "twelve words in a row are one");
    }

    [Test]
    public void FindInText_IsTheRuleOfTheDiff()
    {
        var texts = new List<string> { HindiFacts[0], HindiFacts[1], HindiPart, "Team rule:\ncache Camera.main in Awake,\r\nand NEVER call it in Update!", "Cache Camera.main in Awake and never use Find" };
        foreach (KeyValuePair<string, string> note in EveryNote())
        {
            texts.Add(note.Value);
            texts.Add("Words before it. " + note.Value + "\nAnd words after it.");
            texts.Add(note.Value.Substring(note.Value.Length / 2));
        }
        var notes = new List<KeyValuePair<string, string>>(EveryNote()) { Note("hindi", HindiNote) };
        int copies = 0;
        foreach (string text in texts)
            foreach (KeyValuePair<string, string> note in notes)
            {
                bool copy = Find(NewFile("a.md", text.Split('\n')), note).Count > 0;
                Assert.AreEqual(copy, LeakCheck.FindInText(text, new[] { note }), note.Key + " in: " + text);
                if (copy) copies++;
            }
        Assert.GreaterOrEqual(copies, 2 * EveryNote().Length, "the texts do hold copies");

        Assert.IsTrue(LeakCheck.FindInText(texts[3], notes), "over line breaks, in capitals, one of many notes");
        Assert.IsFalse(LeakCheck.FindInText(texts[4], notes), "seven words in a row");
        Assert.IsFalse(LeakCheck.FindInText(null, notes));
        Assert.IsFalse(LeakCheck.FindInText("", notes));
        Assert.IsFalse(LeakCheck.FindInText(CameraNote, null));
        Assert.IsFalse(LeakCheck.FindInText(CameraNote, new[] { Note("n", null), Note("o", "too short") }));
    }

    [Test]
    public void FindInDiff_NothingToReadOrNothingToLookFor_FindsNothing()
    {
        var one = new[] { Note("n", CameraNote) };
        string diff = NewFile("a.md", CameraNote);
        Assert.AreEqual(1, LeakCheck.FindInDiff(diff, one).Count, "this diff does hold the note");

        Assert.AreEqual(0, LeakCheck.FindInDiff((string)null, one).Count, "no diff");
        Assert.AreEqual(0, LeakCheck.FindInDiff("", one).Count, "an empty diff");
        Assert.AreEqual(0, LeakCheck.FindInDiff("\n\n\r\n", one).Count, "empty lines");
        Assert.AreEqual(0, LeakCheck.FindInDiff((TextReader)null, one).Count, "no stream");
        Assert.AreEqual(0, LeakCheck.FindInDiff(new StringReader(""), one).Count, "an empty stream");
        Assert.AreEqual(0, LeakCheck.FindInDiff(diff, null).Count, "no notes");
        Assert.AreEqual(0, LeakCheck.FindInDiff(diff, new KeyValuePair<string, string>[0]).Count, "an empty list of notes");
        Assert.AreEqual(0, Find(diff, Note("n", null), Note("m", ""), Note("o", "too short")).Count, "notes without text");
    }

    /// <summary>Hands a text out in small pieces, as a pipe from another program does.</summary>
    private sealed class Dribble : TextReader
    {
        private readonly string _text;
        private readonly int _piece;
        private int _at;

        public Dribble(string text, int piece)
        {
            _text = text;
            _piece = piece;
        }

        public override int Read(char[] buffer, int index, int count)
        {
            int n = Math.Min(Math.Min(count, _piece), _text.Length - _at);
            _text.CopyTo(_at, buffer, index, n);
            _at += n;
            return n;
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(7)]
    [TestCase(64)]
    [TestCase(100000)]
    public void FindInDiff_FromAStream_IsTheSameHoweverThePiecesFall(int piece)
    {
        string[] diffs = { RealStagedDiff, RealQuotedPathDiff, RealPushLog, RealContextDiff, RealStagedDiff.Replace("\n", "\r\n") };
        foreach (string diff in diffs)
            Assert.AreEqual(Show(Find(diff, EveryNote())), Show(LeakCheck.FindInDiff(new Dribble(diff, piece), EveryNote())));

        // Eight words and then the diff is over: only the end of the text ends the last word.
        string noLineEnd = NewFile("a.md", "Never call Camera.main inside any Update loop").TrimEnd('\n');
        var eight = new[] { Note("eight", "never call camera main inside any update loop") };
        Assert.AreEqual("eight@a.md", Show(LeakCheck.FindInDiff(noLineEnd, eight)), "a last line without a line end counts");
        Assert.AreEqual("eight@a.md", Show(LeakCheck.FindInDiff(new Dribble(noLineEnd, piece), eight)), "and so it does from a stream");
    }

    private static uint Next(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    [Test]
    public void FindInDiff_AnyTextAtAll_NeverThrows()
    {
        KeyValuePair<string, string>[] notes = EveryNote();
        const string pieces = "+-@ \\\n\r\t\"ab/,.0123456789\0\u00e9";
        string[] words = { "diff --git ", "+++ ", "--- ", "@@ -", "@@ ", " +", ",", "\"b/", "\\303", "/dev/null", "\n+", "\n-", "\n ", "\n\\ No newline", "Binary files " };
        uint state = 20261224;
        for (int round = 0; round < 400; round++)
        {
            var text = new StringBuilder();
            int length = (int)(Next(ref state) % 300);
            for (int i = 0; i < length; i++)
            {
                if (Next(ref state) % 4 == 0) text.Append(words[(int)(Next(ref state) % (uint)words.Length)]);
                else text.Append(pieces[(int)(Next(ref state) % (uint)pieces.Length)]);
            }
            string diff = text.ToString();
            Assert.DoesNotThrow(() => LeakCheck.FindInDiff(diff, notes), "round " + round);
            Assert.DoesNotThrow(() => LeakCheck.FindInDiff(new Dribble(diff, 1 + round % 5), notes), "round " + round + ", as a stream");
        }
        // A real diff cut off anywhere.
        for (int cut = 0; cut <= RealStagedDiff.Length; cut += 3)
        {
            string diff = RealStagedDiff.Substring(0, cut);
            Assert.DoesNotThrow(() => LeakCheck.FindInDiff(diff, notes), "cut at " + cut);
        }
    }

    // ---- size -----------------------------------------------------------------------------------------------------------

    /// <summary>A diff of new files full of plausible lines, about the given size, with one line of our own at the very end.</summary>
    private static string BigDiff(int size, string lastLine)
    {
        string[] words =
        {
            "player", "enemy", "Update", "void", "private", "float", "speed", "transform.position", "if", "return", "the", "a", "of", "and",
            "GetComponent<Rigidbody>()", "Vector3.zero", "new", "int", "i", "for", "List<string>", "null", "!=", "==", "+=", "0.5f", "//", "TODO",
            "shader", "material", "prefab", "scene", "camera", "input", "jump", "ground", "check", "layer", "mask", "time", "delta", "m_Health",
            "  - {fileID:", "guid:", "type: 3}", "m_LocalPosition:", "{x: 0, y: 1.5, z: -3}", "\u00fcber", "caf\u00e9", "public", "class", "static",
        };
        uint state = 77;
        var text = new StringBuilder(size + 4096);
        int file = 0;
        while (text.Length < size)
        {
            var lines = new List<string>();
            int fileSize = 0;
            while (fileSize < size / 50)
            {
                var line = new StringBuilder("        ");
                int count = 4 + (int)(Next(ref state) % 10);
                for (int i = 0; i < count; i++) line.Append(words[(int)(Next(ref state) % (uint)words.Length)]).Append(Next(ref state) % 7 == 0 ? "; " : " ");
                lines.Add(line.ToString());
                fileSize += line.Length + 2;
            }
            text.Append(NewFile("Assets/Big/File" + file++ + ".txt", lines.ToArray()));
        }
        text.Append(NewFile("Assets/Big/Last.txt", "some words first", lastLine));
        return text.ToString();
    }

    [Test]
    public void FindInDiff_FiveMegabytesOfAddedLines_TakeUnderASecond()
    {
        string diff = BigDiff(5 * 1024 * 1024, "// " + CameraNote);
        // Notes of every length that is looked for, so that the slowest path is the one measured.
        var notes = new List<KeyValuePair<string, string>>(EveryNote());
        notes.Add(Note("five", "Use URP for mobile projects"));
        notes.Add(Note("seven", "Keep one assembly definition per feature folder"));
        for (int i = 0; i < 40; i++) notes.Add(Note("more" + i, "Note number " + i + " says that " + PlanNote + " and also that " + LightNote + " which makes it long"));

        LeakCheck.FindInDiff(NewFile("warm.txt", "one two three four five six seven eight nine ten"), notes); // the first call also pays for preparing the code

        double best = double.MaxValue;
        List<LeakHit> hits = null;
        for (int run = 0; run < 3; run++)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            hits = LeakCheck.FindInDiff(diff, notes);
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }

        Console.WriteLine("leak check: " + (diff.Length / 1048576.0).ToString("0.0") + " MB of added lines against " + notes.Count + " notes in " + best.ToString("0") + " ms");
        Assert.GreaterOrEqual(diff.Length, 5 * 1024 * 1024, "the diff is as large as promised");
        Assert.AreEqual("camera@Assets/Big/Last.txt", Show(hits), "the one copy, in the very last line, is found and nothing else is");
        Assert.Less(best, 1000, "milliseconds for 5 MB of added lines");
    }

    // ---- the words for the user -----------------------------------------------------------------------------------------

    [Test]
    public void Question_NamesTheFile()
    {
        var hits = new List<LeakHit> { Hit("k7m2q9x4bt", "Assets/Scripts/Player.cs") };
        Assert.AreEqual("A file to be committed holds text from your private memory: Assets/Scripts/Player.cs. Commit anyway?", LeakCheck.Question(hits, false));
        Assert.AreEqual("A file to be pushed holds text from your private memory: Assets/Scripts/Player.cs. Push anyway?", LeakCheck.Question(hits, true));
    }

    [Test]
    public void Question_SeveralFiles_AreCountedAndEachIsNamedOnce()
    {
        var hits = new List<LeakHit> { Hit("a", "one.cs"), Hit("b", "one.cs"), Hit("a", "two.md") };
        Assert.AreEqual("2 files to be committed hold text from your private memory: one.cs, two.md. Commit anyway?", LeakCheck.Question(hits, false));
        CollectionAssert.AreEqual(new[] { "one.cs", "two.md" }, LeakCheck.Files(hits));

        hits.Add(Hit("a", "three.md"));
        hits.Add(Hit("a", "four.md"));
        hits.Add(Hit("c", "five.md"));
        Assert.AreEqual("5 files to be pushed hold text from your private memory: one.cs, two.md, three.md and 2 more. Push anyway?", LeakCheck.Question(hits, true));
    }

    [Test]
    public void Question_NeverShowsANoteAndHasNoOddCharacters()
    {
        List<LeakHit> found = Find(NewFile("Assets/Scripts/Player.cs", "// " + CameraNote), Note("k7m2q9x4bt", CameraNote));
        foreach (string text in new[] { LeakCheck.Question(found, false), LeakCheck.Question(found, true), LeakCheck.Stopped(found, false), LeakCheck.Stopped(found, true) })
        {
            StringAssert.DoesNotContain("Camera.main", text, "nothing of the note's text");
            StringAssert.DoesNotContain("k7m2q9x4bt", text, "nor its id");
            StringAssert.Contains("Assets/Scripts/Player.cs", text);
        }

        var odd = new List<LeakHit> { Hit("a", "Assets/line\nbreak\t\0.cs"), Hit("a", null), Hit("a", "Assets/" + new string('x', 300) + "/End.cs") };
        string question = LeakCheck.Question(odd, false);
        foreach (char c in question) Assert.IsFalse(char.IsControl(c), "no control characters in a text for the user");
        StringAssert.Contains("Assets/line?break??.cs", question);
        StringAssert.Contains("a file without a name", question);
        StringAssert.Contains("/End.cs", question, "a long name keeps its end, where the file's own name is");
        Assert.Less(question.Length, 500, "a long name is cut");
    }

    [Test]
    public void Stopped_SaysWhatDidNotHappenAndWhereToLook()
    {
        var hits = new List<LeakHit> { Hit("a", "one.cs"), Hit("a", "two.md") };
        Assert.AreEqual("Cancelled. Nothing was committed. Text from your private memory is in: one.cs, two.md.", LeakCheck.Stopped(hits, false));
        Assert.AreEqual("Cancelled. Nothing was pushed. Text from your private memory is in: one.cs, two.md.", LeakCheck.Stopped(hits, true));
    }

    [Test]
    public void NotChecked_SaysPlainlyThatNothingWasCompared()
    {
        Assert.AreEqual("Agen-Link could not check these files for text from your private notes. Go on anyway?", LeakCheck.NotChecked);
        Assert.AreEqual("Cancelled. Nothing was committed. Agen-Link could not check these files for text from your private notes.", LeakCheck.StoppedUnchecked(false));
        Assert.AreEqual("Cancelled. Nothing was pushed. Agen-Link could not check these files for text from your private notes.", LeakCheck.StoppedUnchecked(true));
    }

    [Test]
    public void Question_WithoutHits_IsEmpty()
    {
        Assert.AreEqual("", LeakCheck.Question(null, false));
        Assert.AreEqual("", LeakCheck.Question(new List<LeakHit>(), true));
        Assert.AreEqual("", LeakCheck.Stopped(null, false));
        Assert.AreEqual(0, LeakCheck.Files(null).Count);
    }
}
