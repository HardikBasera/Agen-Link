using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// The secret scrubber: what it must cut out, what it must refuse and what it must leave alone. All test data that looks
/// like a secret is made up and is put together in <see cref="SecretCorpus"/> when the tests run.
/// </summary>
public class SecretScrubberTests
{
    private Func<string> _user, _machine, _home;

    [SetUp]
    public void UseAKnownPc()
    {
        _user = SecretScrubber.UserName; _machine = SecretScrubber.MachineName; _home = SecretScrubber.HomePath;
        SecretScrubber.UserName = () => "devuser";
        SecretScrubber.MachineName = () => "BUILDBOX7";
        SecretScrubber.HomePath = () => "C:\\Users\\devuser";
    }

    [TearDown]
    public void RestoreThePc()
    {
        SecretScrubber.UserName = _user; SecretScrubber.MachineName = _machine; SecretScrubber.HomePath = _home;
    }

    private static string Rules(ScrubResult r) { return string.Join(",", r.Findings.Select(f => f.Rule + "x" + f.Count).ToArray()); }

    /// <summary>
    /// True when no run of four characters of the secret is left in the text. The marker's own words do not count, and
    /// neither does a run that also stands in <paramref name="around"/>, the words around the secret ("word" in "Password").
    /// </summary>
    private static bool Gone(string secret, string cleaned, string around = "")
    {
        foreach (string kind in new[] { "password", "token", "key", "email", "address" }) cleaned = cleaned.Replace("[removed: " + kind + "]", "\n");
        int size = Math.Min(4, secret.Length);
        for (int i = 0; i + size <= secret.Length; i++)
        {
            string run = secret.Substring(i, size);
            if (around.IndexOf(run, StringComparison.Ordinal) < 0 && cleaned.IndexOf(run, StringComparison.Ordinal) >= 0) return false;
        }
        return true;
    }

    private static bool Caught(SecretCorpus.Sample s)
    {
        ScrubResult r = SecretScrubber.Scrub(s.Text);
        return r.Refuse || (r.Findings.Count > 0 && Gone(s.Secret, r.Text, s.Text.Replace(s.Secret, "\n")));
    }

    private const string Pad = "\nThis extra line only makes the text long enough that one removed part stays a small share of it.";
    private const string P = "[removed: password]";
    private const string S = "[removed: secret]";

    /// <summary>A key and a token are both fine for a machine-made value: the tests below look at WHAT was cut.</summary>
    private static string Norm(string text) { return text.Replace("[removed: key]", S).Replace("[removed: token]", S); }

    /// <summary>The text is cleaned to exactly <paramref name="expected"/>, and cleaning it again changes nothing.</summary>
    private static ScrubResult AssertCut(string text, string expected)
    {
        // Long enough that also a key of 90 characters stays under the share at which a text is refused.
        string pad = Pad;
        while (pad.Length < text.Length * 3) pad += Pad;
        ScrubResult r = SecretScrubber.Scrub(text + pad);
        Assert.IsFalse(r.Refuse, text + " => refused: " + r.RefuseReason);
        Assert.AreEqual(expected + pad, Norm(r.Text), text);
        Assert.IsTrue(r.Changed, text);
        ScrubResult again = SecretScrubber.Scrub(r.Text);
        Assert.IsFalse(again.Refuse, text + " => refused the second time: " + again.RefuseReason);
        Assert.AreEqual(r.Text, again.Text, text + " => changed again by a second scrub");
        Assert.AreEqual(0, again.Findings.Count, text + " => " + Rules(again));
        return r;
    }

    private static void AssertSame(string text)
    {
        ScrubResult r = SecretScrubber.Scrub(text);
        Assert.IsFalse(r.Refuse, text + " => refused: " + r.RefuseReason);
        Assert.AreEqual(text, r.Text);
        Assert.AreEqual(0, r.Findings.Count, text + " => " + Rules(r));
    }

    private static List<string> Missed(List<SecretCorpus.Sample> samples, string name)
    {
        List<string> missed = samples.Where(s => !Caught(s)).Select(s => s.Label).ToList();
        Console.WriteLine("scrubber corpus: " + name + " caught " + (samples.Count - missed.Count) + "/" + samples.Count);
        return missed;
    }

    private static List<string> Touched(IEnumerable<string> texts, string name)
    {
        var touched = new List<string>();
        int total = 0;
        foreach (string text in texts)
        {
            total++;
            ScrubResult r = SecretScrubber.Scrub(text);
            if (r.Refuse || r.Changed || r.Findings.Count > 0 || r.Text != text) touched.Add(text + " => " + (r.Refuse ? "REFUSED" : r.Text) + " [" + Rules(r) + "]");
        }
        Console.WriteLine("scrubber corpus: " + name + " untouched " + (total - touched.Count) + "/" + total);
        return touched;
    }

    // ---- the corpora ---------------------------------------------------------------------------------------------------

    [Test]
    public void Corpus_ResearchPositivesAreCaught_ExceptRandomTextWithNoSecretWord()
    {
        List<SecretCorpus.Sample> samples = SecretCorpus.ResearchPositives();
        Assert.AreEqual(56, samples.Count);
        List<string> missed = Missed(samples, "research positives");
        // The brief cuts a random-looking string only when a secret word stands in the same line.
        CollectionAssert.AreEquivalent(new[] { "entropy no secret word (by design not cut)", "entropy no secret word 2 (by design not cut)" }, missed);
    }

    [Test]
    public void Corpus_ProseSecretsAreCaught()
    {
        CollectionAssert.IsEmpty(Missed(SecretCorpus.ProsePositives(), "prose positives"), "these leaked through the first rule set");
    }

    [Test]
    public void Corpus_ResearchNegativesStayUntouched()
    {
        List<string> texts = SecretCorpus.ResearchNegatives();
        Assert.AreEqual(68, texts.Count, "every text of the report's list (its script counted 70 array items for these 68 texts)");
        CollectionAssert.IsEmpty(Touched(texts, "research negatives"));
    }

    [Test]
    public void Corpus_GameDevNegativesStayUntouched()
    {
        Assert.AreEqual(28, SecretCorpus.GameDevNegatives.Length);
        CollectionAssert.IsEmpty(Touched(SecretCorpus.GameDevNegatives, "game-dev negatives"));
    }

    [Test]
    public void Corpus_TheBriefsListStaysUntouched()
    {
        CollectionAssert.IsEmpty(Touched(SecretCorpus.MustStay, "brief must-stay list"));
    }

    [Test]
    public void Corpus_ScrubbingTwiceChangesNothingMore()
    {
        foreach (SecretCorpus.Sample s in SecretCorpus.ResearchPositives().Concat(SecretCorpus.ProsePositives()))
        {
            ScrubResult once = SecretScrubber.Scrub(s.Text);
            if (once.Refuse) continue;
            ScrubResult twice = SecretScrubber.Scrub(once.Text);
            Assert.IsFalse(twice.Refuse, s.Label + ": the cleaned text is refused the second time");
            Assert.AreEqual(once.Text, twice.Text, s.Label);
            Assert.IsFalse(twice.Changed, s.Label);
            Assert.AreEqual(0, twice.Findings.Count, s.Label + ": " + Rules(twice));
        }
    }

    // ---- cutting -------------------------------------------------------------------------------------------------------

    [Test]
    public void Scrub_CutsTheValueAndKeepsTheSentence()
    {
        ScrubResult r = SecretScrubber.Scrub("For the Android build the keystore password is hunter2, and the alias is release.");
        Assert.IsFalse(r.Refuse);
        Assert.IsTrue(r.Changed);
        Assert.AreEqual("For the Android build the keystore password is [removed: password], and the alias is release.", r.Text);
        Assert.AreEqual("passwordx1", Rules(r));
    }

    [Test]
    public void Scrub_NamesTheKindOfWhatItRemoved()
    {
        string token = "gh" + "p_" + new string('a', 30) + "123456";
        ScrubResult r = SecretScrubber.Scrub("The upload job in our long build notes pushes with " + token + " and then tags the release on the main branch.");
        StringAssert.Contains("pushes with [removed: token] and then", r.Text);
        Assert.AreEqual("github-tokenx1", Rules(r));

        r = SecretScrubber.Scrub("Mail the build to someone@studio.example when the nightly run on 203.0.113.5 has finished, and attach the log of the last step.");
        Assert.AreEqual("Mail the build to [removed: email] when the nightly run on [removed: address] has finished, and attach the log of the last step.", r.Text);
        Assert.AreEqual("emailx1,ip-addressx1", Rules(r));
    }

    [Test]
    public void Scrub_NullAndEmptyAreEmpty()
    {
        foreach (string text in new[] { null, "" })
        {
            ScrubResult r = SecretScrubber.Scrub(text);
            Assert.AreEqual("", r.Text);
            Assert.IsFalse(r.Refuse);
            Assert.IsFalse(r.Changed);
            Assert.AreEqual(0, r.Findings.Count);
        }
    }

    [Test]
    public void Scrub_RewritesTheHomeFolderTheUserNameAndThePcName()
    {
        ScrubResult r = SecretScrubber.Scrub("The cache is in C:\\Users\\devuser\\AppData\\Local\\Unity and C:/Users/devuser/Projects, built on BUILDBOX7 (not BUILDBOX77).");
        Assert.AreEqual("The cache is in ~\\AppData\\Local\\Unity and ~/Projects, built on <pc> (not BUILDBOX77).", r.Text);
        Assert.AreEqual("home-pathx2,machine-namex1", Rules(r));
        Assert.IsFalse(r.Refuse, "three rewrites are not three secrets");

        r = SecretScrubber.Scrub("Old logs: C:\\Users\\artist\\AppData and /home/artist/.config/unity3d and /Users/artist/Library.");
        Assert.AreEqual("Old logs: C:\\Users\\<user>\\AppData and /home/<user>/.config/unity3d and /Users/<user>/Library.", r.Text);
        Assert.AreEqual(r.Text, SecretScrubber.Scrub(r.Text).Text, "a rewritten path is left alone the second time");
    }

    // ---- refusing ------------------------------------------------------------------------------------------------------

    [Test]
    public void Scrub_RefusesAPrivateKeyAndACredentialsFile()
    {
        string dashes = new string('-', 5);
        foreach (string kind in new[] { "RSA ", "OPENSSH ", "EC ", "", "PGP " })
        {
            ScrubResult r = SecretScrubber.Scrub("my key:\n" + dashes + "BEGIN " + kind + "PRIVATE KEY" + (kind == "PGP " ? " BLOCK" : "") + dashes + "\n" + SecretCorpus.Rz(64, SecretCorpus.B64));
            Assert.IsTrue(r.Refuse, kind);
            Assert.AreEqual("", r.Text, "a refused text is never handed back");
            Assert.AreEqual("private-keyx1", Rules(r));
            StringAssert.Contains("private key", r.RefuseReason);
        }
        Assert.IsTrue(SecretScrubber.Scrub("{ \"type\": \"service_account\", \"project_id\": \"my-game\" }").Refuse);
        Assert.IsTrue(SecretScrubber.Scrub("{\"private_key\": \"...\"}").Refuse);
        Assert.IsTrue(SecretScrubber.Scrub("{\"client_secret\":\"" + SecretCorpus.Rz(24) + "\"}").Refuse);
        Assert.IsFalse(SecretScrubber.Scrub("Never commit the file that holds \"client_secret\": \"<your secret>\" for the Play Console.").Refuse);
    }

    [Test]
    public void Scrub_RefusesASettingsDumpThreeSecretsAndATextThatIsMostlySecret()
    {
        ScrubResult dump = SecretScrubber.Scrub("Our .env for the build server, with notes for the next person who sets it up:\nDB_HOST=db.example.com\nDB_USER=game\nDB_PASSWORD=hunter2");
        Assert.IsTrue(dump.Refuse);
        StringAssert.Contains("settings", dump.RefuseReason);
        Assert.IsFalse(SecretScrubber.Scrub("quality=high\nshadows=off\nmaxTokens=4096").Refuse, "settings without a secret are fine");
        Assert.IsFalse(SecretScrubber.Scrub("KEY_JUMP=Space\nKEY_FIRE=Mouse0\nKEY_CROUCH=LeftControl").Refuse, "key bindings are not secrets");

        string filler = " This long sentence only makes the text big enough that the cut parts stay a small share of it.";
        ScrubResult three = SecretScrubber.Scrub("wifi pw is Summer2026! and the keystore password is hunter2 and the admin password is Tr0ub4dor." + filler + filler);
        Assert.IsTrue(three.Refuse);
        Assert.AreEqual("passwordx3", Rules(three));
        StringAssert.Contains("3 or more", three.RefuseReason);
        Assert.IsFalse(SecretScrubber.Scrub("wifi pw is Summer2026! and the keystore password is hunter2." + filler).Refuse, "two are cut, not refused");

        ScrubResult mostly = SecretScrubber.Scrub("password: swordfish");
        Assert.IsTrue(mostly.Refuse);
        StringAssert.Contains("30%", mostly.RefuseReason);
    }

    [Test]
    public void Scrub_RefusesMoreThan20000Characters()
    {
        Assert.IsFalse(SecretScrubber.Scrub(new string('a', 20000)).Refuse);
        ScrubResult r = SecretScrubber.Scrub(new string('a', 20001));
        Assert.IsTrue(r.Refuse);
        Assert.AreEqual("", r.Text);
    }

    [Test]
    public void Scrub_RefusesWhenItCannotCheck()
    {
        SecretScrubber.HomePath = () => { throw new InvalidOperationException("no profile"); };
        ScrubResult r = null;
        Assert.DoesNotThrow(() => r = SecretScrubber.Scrub("a note about C:\\Temp"));
        Assert.IsTrue(r.Refuse, "an error inside must never let unchecked text through");
        Assert.AreEqual(SecretScrubber.CouldNotCheck, r.RefuseReason);
        Assert.AreEqual("", r.Text);

        Note note = LongNote();
        Assert.DoesNotThrow(() => r = SecretScrubber.ScrubNote(note));
        Assert.IsTrue(r.Refuse);
        Assert.AreEqual(0, note.Scrub);
        Assert.AreEqual(SecretScrubber.CouldNotCheck, SecretScrubber.Describe(new ScrubResult { Refuse = true }));
        Assert.AreEqual("The text could not be checked for secrets, so it was not saved.", SecretScrubber.CouldNotCheck);
    }

    // ---- speed ---------------------------------------------------------------------------------------------------------

    [Test]
    public void Scrub_StaysFastOnHostileInput()
    {
        SecretScrubber.Scrub("warm up: the password is hunter2 and " + "gh" + "p_" + new string('b', 36));
        var inputs = new Dictionary<string, string>
        {
            { "one letter", new string('a', 20000) },
            { "equals signs", new string('=', 20000) },
            { "base64 run", SecretCorpus.Rz(20000, SecretCorpus.B64) },
            { "sv= and a run", "https://x.example/a?sv=2024-11-04&sig=" + new string('b', 19900) },
            { "password repeated", string.Concat(Enumerable.Repeat("password ", 2222).ToArray()) },
            { "nested brackets", new string('[', 10000) + new string(']', 10000) },
            { "jwt starts", string.Concat(Enumerable.Repeat("eyJ-", 5000).ToArray()) },
            { "jwt starts with dots", string.Concat(Enumerable.Repeat("eyJab.", 3333).ToArray()) },
            { "markers", string.Concat(Enumerable.Repeat("[removed: password] ", 1000).ToArray()) },
            { "labels", string.Concat(Enumerable.Repeat("password:\n", 2000).ToArray()) },
            { "password pairs", string.Concat(Enumerable.Repeat("pw=a1;", 3333).ToArray()) },
            { "addresses on one line", string.Concat(Enumerable.Repeat("9.9.99.9 ", 2222).ToArray()) },
            { "open brackets", string.Concat(Enumerable.Repeat("pw=<a ", 3333).ToArray()) },
            { "open calls", string.Concat(Enumerable.Repeat("pw=abc( ", 2500).ToArray()) },
            { "licence shapes", string.Concat(Enumerable.Repeat("AB-12CD-34EF-56GH-78IJ-90KL ", 714).ToArray()) },
            { "plain words after is", string.Concat(Enumerable.Repeat("password is aa bb cc dd ", 833).ToArray()) },
            { "settings lines", string.Concat(Enumerable.Repeat("A=b@c.example\n", 1428).ToArray()) },
            { "backup code labels", string.Concat(Enumerable.Repeat("backup codes:\n4821-9937\n", 833).ToArray()) },
            { "token_ repeated", string.Concat(Enumerable.Repeat("token_", 3333).ToArray()) },
            { "mail signs", string.Concat(Enumerable.Repeat("a@b.co ", 2857).ToArray()) },
            { "dots and digits", string.Concat(Enumerable.Repeat("1.1.", 5000).ToArray()) },
            { "key=value pairs", string.Concat(Enumerable.Repeat("key=1&", 3333).ToArray()) },
            { "bearer repeated", string.Concat(Enumerable.Repeat("Bearer M", 2500).ToArray()) },
        };
        string slowest = "";
        long slowestMs = -1;
        foreach (KeyValuePair<string, string> input in inputs)
        {
            Stopwatch watch = Stopwatch.StartNew();
            ScrubResult r = SecretScrubber.Scrub(input.Value);
            watch.Stop();
            Assert.AreNotEqual(SecretScrubber.CouldNotCheck, r.RefuseReason, input.Key + ": a rule ran out of time");
            Assert.Less(watch.ElapsedMilliseconds, 500, input.Key);
            if (watch.ElapsedMilliseconds > slowestMs) { slowestMs = watch.ElapsedMilliseconds; slowest = input.Key; }
        }
        Console.WriteLine("scrubber speed: slowest hostile input '" + slowest + "' took " + slowestMs + " ms");
    }

    // ---- notes ---------------------------------------------------------------------------------------------------------

    private static Note LongNote()
    {
        return new Note
        {
            Id = "k7m2q9x4bt",
            Title = "Sign the Android build with the release keystore",
            Summary = "Gradle fails with 'keystore was tampered with' when the wrong store is used",
            Body = "The release keystore lives outside the project. Point Player Settings at it before a store build and check the alias. " +
                   "Never type the values into a script that is committed. The build machine reads them from its own settings.",
            Tags = new List<string> { "android", "build/signing" },
            Triggers = new List<string> { "keystore was tampered with" },
            Scope = new List<string> { "android", "mobile" },
        };
    }

    [Test]
    public void ScrubNote_CleansEveryField_DropsListItems_AndStampsTheVersion()
    {
        Note note = LongNote();
        note.Body += " The keystore password is hunter2.";
        note.Summary += " on BUILDBOX7";
        note.Tags.Add("pw=Summer2026!");
        note.Triggers.Add("someone@studio.example");

        ScrubResult r = SecretScrubber.ScrubNote(note);
        Assert.IsFalse(r.Refuse, r.RefuseReason);
        Assert.IsTrue(r.Changed);
        StringAssert.EndsWith("The keystore password is [removed: password].", note.Body);
        StringAssert.EndsWith("on <pc>", note.Summary);
        CollectionAssert.AreEqual(new[] { "android", "build/signing" }, note.Tags, "a tag with a finding is dropped, not rewritten");
        CollectionAssert.AreEqual(new[] { "keystore was tampered with" }, note.Triggers);
        Assert.AreEqual(SecretScrubber.Version, note.Scrub);
        Assert.AreEqual("machine-namex1,passwordx2,emailx1", Rules(r));
        Assert.AreEqual("Saved with 3 parts removed (password x2, email) and 1 part shortened (machine-name).", SecretScrubber.Describe(r));
    }

    [Test]
    public void ScrubNote_LeavesACleanNoteAsItIs()
    {
        Note note = LongNote();
        string before = note.ToJson();
        ScrubResult r = SecretScrubber.ScrubNote(note);
        Assert.IsFalse(r.Refuse);
        Assert.IsFalse(r.Changed);
        Assert.AreEqual("", SecretScrubber.Describe(r));
        note.Scrub = 0;
        Assert.AreEqual(before, note.ToJson());
        Assert.DoesNotThrow(() => SecretScrubber.ScrubNote(null));
        Assert.IsFalse(SecretScrubber.ScrubNote(new Note { Tags = null, Triggers = null, Scope = null, Title = null, Body = null, Summary = null }).Refuse);
    }

    [Test]
    public void ScrubNote_CountsSecretsOverTheWholeNote_AndLeavesARefusedNoteAlone()
    {
        Note note = LongNote();
        note.Title += " (pw is Summer2026!)";
        note.Summary += ", admin password is Tr0ub4dor";
        note.Body += " The keystore password is hunter2.";
        string before = note.ToJson();

        ScrubResult r = SecretScrubber.ScrubNote(note);
        Assert.IsTrue(r.Refuse, "one secret in each of three fields is three secrets");
        Assert.AreEqual(before, note.ToJson(), "a refused note is not changed");
        Assert.AreEqual(0, note.Scrub);
        Assert.AreEqual(r.RefuseReason, SecretScrubber.Describe(r));

        Note key = LongNote();
        key.Body += "\n" + new string('-', 5) + "BEGIN " + "PRIVATE KEY" + new string('-', 5);
        Assert.IsTrue(SecretScrubber.ScrubNote(key).Refuse);

        Note big = LongNote();
        big.Body = new string('a', 12000);
        big.Summary = new string('b', 8100);
        Assert.IsTrue(SecretScrubber.ScrubNote(big).Refuse, "the 20,000 limit is for the note as a whole");
    }

    [Test]
    public void Describe_NeverHoldsTheSecret()
    {
        foreach (SecretCorpus.Sample s in SecretCorpus.ResearchPositives().Concat(SecretCorpus.ProsePositives()))
        {
            ScrubResult r = SecretScrubber.Scrub(s.Text);
            string said = SecretScrubber.Describe(r) + "|" + r.RefuseReason + "|" + Rules(r);
            Assert.AreEqual(-1, said.IndexOf(s.Secret, StringComparison.Ordinal), s.Label);
            Assert.IsFalse(said.Any(char.IsControl), s.Label);
        }
        Assert.AreEqual("Saved with 1 part removed (password).", SecretScrubber.Describe(SecretScrubber.Scrub("Remember for the next store build that the keystore password is hunter2 and nothing else changed.")));
        Assert.AreEqual("", SecretScrubber.Describe(null));
    }

    [Test]
    public void Rules_AreLowerCaseKebabWords()
    {
        var names = new HashSet<string>();
        foreach (SecretCorpus.Sample s in SecretCorpus.ResearchPositives().Concat(SecretCorpus.ProsePositives()))
            foreach (ScrubFinding f in SecretScrubber.Scrub(s.Text).Findings) names.Add(f.Rule);
        Assert.Greater(names.Count, 25, "many different rules are in use");
        foreach (string name in names)
            Assert.IsTrue(name.Length > 0 && name.All(c => (c >= 'a' && c <= 'z') || c == '-') && name[0] != '-', name);
    }

    // ---- found by the review: each of these leaked, was cut in the wrong place, or was a false alarm --------------------

    [Test]
    public void Review_NotesThatWereChangedOrRefusedStayUntouched()
    {
        CollectionAssert.IsEmpty(Touched(SecretCorpus.MustStayReview, "review must-stay list"));
    }

    [Test]
    public void Names_WithASuffixANumberOrAPluralAreStillSecretNames()
    {
        SecretCorpus.Seed(2026);
        AssertCut("DB_PASSWORD_PROD=hunter2", "DB_PASSWORD_PROD=" + P);
        AssertCut("PASSWORD_1=hunter2", "PASSWORD_1=" + P);
        AssertCut("password2: hunter2", "password2: " + P);
        AssertCut("passwords: hunter2 and swordfish9", "passwords: " + P + " and " + P);
        AssertCut("SECRET_KEY_BASE=" + SecretCorpus.Rz(64, SecretCorpus.Hex), "SECRET_KEY_BASE=" + S);
        AssertCut("API_KEY_PROD=" + SecretCorpus.Rz(32), "API_KEY_PROD=" + S);
        AssertCut("STEAM_API_KEY_PARTNER=" + SecretCorpus.Rz(32, SecretCorpus.Hex), "STEAM_API_KEY_PARTNER=" + S);
        AssertCut("set JWT_TOKEN_STAGING to " + SecretCorpus.Rz(40) + " on the build server", "set JWT_TOKEN_STAGING to " + S + " on the build server");
        AssertCut("in config.yml set db_password_prod: hunter2", "in config.yml set db_password_prod: " + P);
    }

    [Test]
    public void Prose_ThePasswordIsFoundAfterWordsInBetween()
    {
        AssertCut("the password is: hunter2.", "the password is: " + P + ".");
        foreach (string between in new[] { "is now", "is still", "is definitely", "we use is", "you need is", "I set is", "should be", "that works is", "for the build box is" })
            AssertCut("the password " + between + " hunter2.", "the password " + between + " " + P + ".");
        AssertCut("the new password will be Summer2026!", "the new password will be " + P);
        AssertCut("password - hunter2 (the old one)", "password - " + P + " (the old one)");
    }

    [Test]
    public void Shapes_TheUsualWaysToWriteAPasswordAreCut_AndOrdinaryLinesStay()
    {
        AssertCut("keystore pass is hunter2", "keystore pass is " + P);
        AssertCut("the keystore pass: swordfish", "the keystore pass: " + P);
        AssertCut("user: admin pass: hunter2", "user: admin pass: " + P);
        AssertCut("my password: hunter2, my pin: 4821", "my password: " + P + ", my pin: " + P);
        AssertCut("the passwords are hunter2 and Tr0ub4dor", "the passwords are " + P + " and " + P);
        AssertCut("I changed the password to Winter2026 yesterday", "I changed the password to " + P + " yesterday");
        AssertCut("string password = \"hunter2\";", "string password = \"" + P + "\";");
        AssertCut("--password hunter2 --user admin", "--password " + P + " --user admin");
        AssertCut("| password | hunter2 |", "| password | " + P + " |");
        AssertCut("password -> hunter2", "password -> " + P);
        AssertCut("the password is purple monkey dishwasher", "the password is " + P);
        AssertCut("the password for the wifi is: correct horse battery staple", "the password for the wifi is: " + P);
        AssertCut("password: hunter2 # in-game shop login for the admin account", "password: " + P + " # in-game shop login for the admin account");
        foreach (string kept in new[]
        {
            "The password is case sensitive.", "the password is long enough now", "password: changed last week", "set the password to something long",
            "Never store the password in PlayerPrefs.", "The password is in the team vault.", "password: see the entry Build box in the vault", "Password1! is a bad password",
            "| user | password | notes |", "string password = GetPassword();", "var password = passwordField.value;", "password = \"\"", "Enter password: ",
            "The secret is to pool the bullets.", "the key is to keep the atlas under 4096", "token = Random.Range(1000, 9999)", "const TOKEN_EXPIRY_SECONDS = 3600",
            "the save key is player_progress_v2_slot1", "PlayerPrefs key: settings.audio.masterVolume", "Addressables key Assets/Prefabs/Enemies/Boss_Dragon_Phase2.prefab",
            "pin the dependency to 1.2.3", "The door code is 4821 (in-game puzzle)", "the token is refreshed by AuthManager.RefreshToken() every hour",
        })
            AssertSame(kept);
    }

    [Test]
    public void Markdown_MarksAroundALabelDoNotHideTheValue()
    {
        AssertCut("**Password:** hunter2", "**Password:** " + P);
        AssertCut("**Password**: hunter2", "**Password**: " + P);
        AssertCut("- **Keystore password:** hunter2 (release build)", "- **Keystore password:** " + P + " (release build)");
        AssertCut("`password`: hunter2", "`password`: " + P);
        AssertCut("`password:` hunter2", "`password:` " + P);
        AssertCut("**Password:** **hunter2**", "**Password:** **" + P + "**");
    }

    [Test]
    public void GameWords_DoNotSwitchThePasswordRuleOffForARealPassword()
    {
        AssertCut("For the Quest build the keystore password is hunter2.", "For the Quest build the keystore password is " + P + ".");
        AssertCut("The NPC dialogue database password is hunter2.", "The NPC dialogue database password is " + P + ".");
        AssertCut("cheat sheet for the build box: wifi password is Summer2026!", "cheat sheet for the build box: wifi password is " + P);
        AssertCut("the puzzle server login password is Tr0ub4dor", "the puzzle server login password is " + P);
    }

    [Test]
    public void Gradle_QuotedPlainWordsAfterAStoreNameAreCut()
    {
        AssertCut("storePassword 'swordfish'", "storePassword '" + P + "'");
        AssertCut("signingConfigs { release { storePassword \"swordfish\"; keyPassword \"swordfish\" } }",
            "signingConfigs { release { storePassword \"" + P + "\"; keyPassword \"" + P + "\" } }");
    }

    [Test]
    public void MachineMade_RandomValuesAreFoundAtAHighRate_AndNamesAreNot()
    {
        foreach (string name in SecretCorpus.Identifiers)
        {
            Assert.IsFalse(SecretScrubber.MachineMade(name), name + " is a name, not a key");
            AssertSame("the key for this is " + name);
        }

        SecretCorpus.Seed(2026);
        var alphabets = new Dictionary<string, string>
        {
            { "letters and digits", SecretCorpus.Alnum }, { "lower case and digits", SecretCorpus.LowerAlnum }, { "capitals and digits", SecretCorpus.Caps },
            { "base32", SecretCorpus.Base32 }, { "hex", SecretCorpus.Hex }, { "base64", SecretCorpus.B64 }, { "letters only", SecretCorpus.Letters },
        };
        foreach (KeyValuePair<string, string> alphabet in alphabets)
            foreach (int length in new[] { 16, 20, 24, 32, 40 })
            {
                int kept = 0;
                const int Total = 400;
                for (int i = 0; i < Total; i++)
                {
                    string value = SecretCorpus.Rz(length, alphabet.Value);
                    bool made = SecretScrubber.MachineMade(value);
                    if (!made) kept++;
                    if (i % 8 != 0) continue;
                    // One in eight goes the whole way through the scrubber: what was found is also cut out of a sentence.
                    ScrubResult r = SecretScrubber.Scrub("the upload token is " + value + Pad);
                    Assert.AreEqual(made, r.Refuse || Gone(value, r.Text), "found and cut must agree for a value of " + length + " characters (" + alphabet.Key + ")");
                }
                // 16 characters is the hardest case: 3 in 100 may slip through there, 1 in 100 from 20 characters on.
                int allowed = length == 16 ? Total * 3 / 100 : Total / 100;
                Assert.LessOrEqual(kept, allowed, kept + " of " + Total + " random values of " + length + " characters (" + alphabet.Key + ") were kept");
            }
    }

    [Test]
    public void RandomStrings_WithBase64PaddingAreCutWhole()
    {
        SecretCorpus.Seed(2026);
        AssertCut("the storage account key for gamesaves is " + SecretCorpus.Rz(86) + "==", "the storage account key for gamesaves is " + S);
        AssertCut("the signing secret for the build is " + SecretCorpus.Rz(43) + "=", "the signing secret for the build is " + S);
        AssertCut("we keep the api key in the vault; the old one was " + SecretCorpus.Rz(40) + "= and it is revoked", "we keep the api key in the vault; the old one was " + S + " and it is revoked");
        AssertCut("Authorization: " + SecretCorpus.Rz(40), "Authorization: " + S);
        AssertCut("POST body key=" + SecretCorpus.Rz(32, SecretCorpus.Hex) + "&steamid=1", "POST body key=" + S + "&steamid=1");
    }

    [Test]
    public void Placeholders_NeedTheirWholeShape()
    {
        AssertCut("the admin password is $ummer2026!", "the admin password is " + P);
        AssertCut("the wifi pw is %Tr0ub4dor", "the wifi pw is " + P);
        AssertCut("the db password is {Kq9!mZp7", "the db password is " + P);
        AssertCut("the db password is x7(Kq9!mZp", "the db password is " + P);
        AssertCut("password: Zx[81]qW!", "password: " + P);
        AssertCut("the admin password is Example2026!", "the admin password is " + P);
        AssertCut("password: /Summer2026!", "password: " + P);
        AssertCut("password: .hunter2", "password: " + P);
        AssertCut("password: [Tr0ub4dor]", "password: " + P);
        AssertCut("the wifi password is <Kq9mZp7x>", "the wifi password is " + P);
        AssertCut("password: {Summer!Rain}", "password: " + P);
        foreach (string kept in new[] { "password: {0}", "password: ${DB_PASSWORD_2}", "password: <set in CI>", "password: [see the vault]", "password: $(cat pw.txt)" })
            AssertSame(kept);
        foreach (string kept in new[] { "password: <YOUR_PASSWORD>", "password: ${DB_PASSWORD}", "password: $DB_PASSWORD", "password: %DB_PASSWORD%", "password: {{ vault.db }}",
                                        "password = os.environ[\"DB_PASSWORD\"]", "password = GetSecret(\"db\")", "password: your-password-here", "password: example", "password = config.Password" })
            AssertSame(kept);
    }

    [Test]
    public void Pairs_EverySecretInsideOneTokenIsCut()
    {
        AssertCut("{\"storePassword\":\"alpha1\",\"keyPassword\":\"bravo2\"}", "{\"storePassword\":\"" + P + "\",\"keyPassword\":\"" + P + "\"}");
        AssertCut("user=sa;password=alpha1;adminpassword=bravo22", "user=sa;password=" + P + ";adminpassword=" + P);
        AssertCut("https://example.com/reset?user=x&password=alpha1&newPassword=bravo2", "https://example.com/reset?user=x&password=" + P + "&newPassword=" + P);
    }

    [Test]
    public void SettingsDump_IsRefusedByItsNames_AlsoWhenTheValuesLookOrdinary()
    {
        string dump = "Our settings for the build server, for the next person:\nAPI_URL=https://api.example/v1\nJWT_SECRET=correct-horse-battery\nSESSION_SECRET=keyboardcat\nADMIN_TOKEN=letmein";
        ScrubResult r = SecretScrubber.Scrub(dump);
        Assert.IsTrue(r.Refuse, "three or more settings lines with a secret name are a dump");
        StringAssert.Contains("settings", r.RefuseReason);
        Assert.AreEqual("settings-dumpx1", Rules(r));
        Assert.IsTrue(SecretScrubber.Scrub(dump.Replace("\n", "\r\n")).Refuse, "also with Windows line ends");
        Assert.IsFalse(SecretScrubber.Scrub("MAX_TOKENS=4096\nTOKEN_URL=https://example.com/token\nPASSWORD_MIN_LENGTH=12\nKEY_JUMP=Space\nUSE_AUTH=true").Refuse, "names that only hold a secret word");
        Assert.IsFalse(SecretScrubber.Scrub("API_URL=https://api.example/v1\nJWT_SECRET=<set in CI>\nSESSION_SECRET=${SESSION_SECRET}\nADMIN_TOKEN=").Refuse, "placeholders are not secrets");
    }

    [Test]
    public void Cut_TakesTheWholeValue()
    {
        AssertCut("password: Tr0ub,4dor&3", "password: " + P);
        AssertCut("steamcmd +login builder Pa55+word!x +app_update 480", "steamcmd +login builder " + P + " +app_update 480");
        AssertCut("steamcmd +login builder \"my pass 12\" +app_update 480", "steamcmd +login builder \"" + P + "\" +app_update 480");
        AssertCut("password: correct horse battery staple", "password: " + P);
        AssertCut("passphrase: correct horse battery staple", "passphrase: " + P);
        AssertCut("app password=abcd efgh ijkl mnop", "app password=" + P);
        AssertCut("google app password abcd efgh ijkl mnop for the mail relay", "google app password " + P + " for the mail relay");
        AssertCut("backup codes 4821-9937 7710-2288 5503-1940 are in the safe", "backup codes " + P + " are in the safe");
        AssertCut("Server=db.example;User Id=sa;Password=Qw3rty!Zx;Encrypt=true", "Server=db.example;User Id=sa;Password=" + P + ";Encrypt=true");
        SecretCorpus.Seed(2026);
        string token = SecretCorpus.Rz(24), loose = SecretCorpus.Rz(44);
        AssertCut("the upload token is " + token + ".", "the upload token is " + S + ".");
        AssertCut("the api key was rotated; the old value " + loose + " is dead", "the api key was rotated; the old value " + S + " is dead");
        AssertCut("https://builduser:p@ss:w0rd@git.example.com/studio/game.git", "https://builduser:" + P + "@git.example.com/studio/game.git");
        AssertCut("https://builduser:ab@git.example.com/studio/game.git", "https://builduser:" + P + "@git.example.com/studio/game.git");
    }

    [Test]
    public void Markers_AreNeverTakenForAValue()
    {
        AssertCut("Set the admin password to Tr0ub4dor&3 on the build box.", "Set the admin password to " + P + " on the build box.");
        AssertCut("Reset the password for someone@studio.example before the next upload.", "Reset the password for [removed: email] before the next upload.");
        AssertCut("steamcmd +login builds@studio.example Wint3r#Coat", "steamcmd +login [removed: email] " + P);
        AssertCut("log in with builds@studio.example and Passw0rd!23", "log in with [removed: email] and " + P);
        foreach (string clean in new[] { "the password is " + P + " and the token is [removed: token].", "password=" + P, "steamcmd +login [removed: email] " + P,
                                         "PIN " + P + " opens the door", "C:\\Users\\<user>\\AppData and ~/Projects on <pc>" })
            AssertSame(clean);

        Note note = LongNote();
        note.Body += " Three accounts: the password for one@studio.example, the password for two@studio.example and the password for three@studio.example are in the vault.";
        ScrubResult first = SecretScrubber.ScrubNote(note);
        Assert.IsFalse(first.Refuse, first.RefuseReason);
        Assert.AreEqual("emailx3", Rules(first));
        string once = note.ToJson();
        ScrubResult second = SecretScrubber.ScrubNote(note);
        Assert.IsFalse(second.Refuse, "a cleaned note is not refused the second time: " + second.RefuseReason);
        Assert.IsFalse(second.Changed);
        Assert.AreEqual(once, note.ToJson());

        ScrubResult grown = SecretScrubber.Scrub(new string('a', 19990) + " pw: abc");
        Assert.IsTrue(grown.Refuse, "a text that would be longer than the limit after cleaning is refused, so a second check cannot fail on it");
    }

    [Test]
    public void Fuzz_RandomMixesAreNeverUncheckable_AndASecondScrubChangesNothing()
    {
        string[] words =
        {
            "the", "password", "pw:", "is", "to", "for", "token", "secret", "key", "api", "pass", "pin", "login", "user", "*", "#", ">", "[", "]", "-", ":", "=", "and", "with",
            "hunter2", "Tr0ub4dor&3", "swordfish", "4821", "someone@studio.example", "203.0.113.5", "C:\\Users\\artist\\x", "/home/artist/x", "+login", "steamcmd", "codes", "backup",
            P, "[removed: token]", "[removed: email]", "<user>", "<pc>", "~", "password=", "token:", "\"", "'", "(", ")", "**Password:**", "KEY=", "\n", "\n", "is:", "BUILDBOX7",
            "A1b2C3d4E5f6G7h8I9j0", "0f8fad5bd9cb469fa16570867728950e", "guid", "sha", "new", "url=https://u:pw12@host.example/x", "a=1;password=x9y8;b=2", "eyJ", "sig=", "?sv=2024-11-04",
            "$", "${", "%A%", "<x", "{{", "|", "/", "\\", "a(", "b[", "]:", ":=", "**", "`", "pw=", "pw=<", "pin:", "codes:", "`password`:", "x=", ";", ",", "&", "@", "a@", "@b.c",
            "1.2.3.4", "..", "password:**", "- ", "contrase\u00f1a:", "\u00e9", "PIN", "was", "we", "should", "be", "now", "passphrase:", "horse", "staple", "battery", "\r\n", "\t",
            "KEY_A=b", "TOKEN_B=cc", "SECRET_C=ddd", "/Users/", "/home/", "C:\\Users\\", "file:///", "@2x.png", "+login x", "\"quoted words\"", "'", "(in-game)", "cheat", "=\"\"",
        };
        SecretCorpus.Seed(2026);
        int refused = 0;
        for (int i = 0; i < 4000; i++)
        {
            var text = new StringBuilder();
            int count = 2 + SecretCorpus.Rz(1, "0123456789")[0] - '0';
            for (int w = 0; w < count; w++)
            {
                int pick = (SecretCorpus.Rz(1, SecretCorpus.Alnum)[0] * 31 + SecretCorpus.Rz(1, SecretCorpus.Alnum)[0]) % words.Length;
                text.Append(words[pick]).Append(words[pick] == "\n" ? "" : " ");
            }
            string mix = text.ToString();
            ScrubResult r = SecretScrubber.Scrub(mix);
            Assert.AreNotEqual(SecretScrubber.CouldNotCheck, r.RefuseReason, "could not check: " + mix.Replace("\n", "\\n"));
            if (r.Refuse) { refused++; continue; }
            ScrubResult again = SecretScrubber.Scrub(r.Text);
            Assert.IsFalse(again.Refuse, "refused the second time (" + again.RefuseReason + "): " + mix.Replace("\n", "\\n"));
            Assert.AreEqual(r.Text, again.Text, "changed again: " + mix.Replace("\n", "\\n"));
        }
        Assert.Less(refused, 4000, "some of the mixes are clean enough to be stored");
    }

    [Test]
    public void Labels_TheValueMayStandOnTheNextLine()
    {
        AssertCut("Backup codes:\n4821-9937\n7710-2288\n5503-1940\nKeep them offline.", "Backup codes:\n" + P + "\nKeep them offline.");
        AssertCut("Recovery codes:\n- 4821-9937\n- 7710-2288\nKeep them offline.", "Recovery codes:\n- " + P + "\nKeep them offline.");
        AssertCut("keystore password:\nhunter2\nThe alias is release.", "keystore password:\n" + P + "\nThe alias is release.");
        AssertCut("PIN code 4821 opens the console.", "PIN code " + P + " opens the console.");
        AssertCut("the PIN for the console is 4821.", "the PIN for the console is " + P + ".");
        AssertCut("pin number: 4821", "pin number: " + P);
        AssertCut("my card pin 4821 is on the note", "my card pin " + P + " is on the note");
        AssertCut("Passwords:\n- wifi: hunter2\n- admin: Tr0ub4dor&3\nKeep them out of the repo.", "Passwords:\n- wifi: " + P + "\n- admin: " + P + "\nKeep them out of the repo.");
        AssertCut("**Build passwords:**\nkeystore: swordfish\nalias: Summer2026!", "**Build passwords:**\nkeystore: " + P + "\nalias: " + P);
        AssertCut("<password>hunter2</password>", "<password>" + P + "</password>");
        AssertSame("<password>${env.DB_PASSWORD}</password>");
        AssertSame("Passwords:\n- wifi: unchanged\n- rules: below\nNothing else is written down.");
        AssertSame("keystore password:\nIt is kept in the team vault, ask the owner.");
        AssertSame("Backup codes:\nStore them in the safe, never in the project.");
    }

    [Test]
    public void PersonalData_IsNotASecret_AndNamesAreMatchedWithCare()
    {
        AssertCut("The project lives in C:\\Users\\devuser.", "The project lives in ~.");
        AssertCut("the profile C:\\Users\\artist is full", "the profile C:\\Users\\<user> is full");
        AssertCut("logs are under /home/artist", "logs are under /home/<user>");
        AssertCut("open /c/Users/artist/Projects or file:///C:/Users/artist/x or c:\\users\\artist\\y", "open /c/Users/<user>/Projects or file:///C:/Users/<user>/x or c:\\users\\<user>\\y");
        AssertCut("it was built on buildbox7 last night", "it was built on <pc> last night");

        ScrubResult address = SecretScrubber.Scrub("Build server is 203.0.113.5");
        Assert.IsFalse(address.Refuse, "an address is personal data, not a secret: " + address.RefuseReason);
        Assert.AreEqual("Build server is [removed: address]", address.Text);
        ScrubResult mail = SecretScrubber.Scrub("mail someone@studio.example");
        Assert.IsFalse(mail.Refuse, mail.RefuseReason);
        Assert.AreEqual("mail [removed: email]", mail.Text);
        AssertCut("the build server 11.22.33.44 is down", "the build server [removed: address] is down");
        AssertSame("the shader needs package 11.22.33.44 or newer");

        SecretScrubber.MachineName = () => "ATLAS";
        AssertSame("Pack the sprite atlas before the build; atlas size 4096");
        SecretScrubber.MachineName = () => "UNITY";
        AssertSame("Unity 6000.3 changed how Unity packages resolve");
        SecretScrubber.MachineName = () => "Forge";
        AssertCut("the cache on Forge and on FORGE is stale, forge a new one", "the cache on <pc> and on <pc> is stale, forge a new one");
    }

    [Test]
    public void Formats_EveryPrefixOfTheSecondKeyListIsCut()
    {
        List<SecretCorpus.Sample> samples = SecretCorpus.PrefixedKeys();
        Assert.AreEqual(11, samples.Count);
        foreach (SecretCorpus.Sample s in samples)
        {
            ScrubResult r = AssertCut(s.Text, "the job used " + S + " yesterday");
            Assert.AreEqual("api-keyx1", Rules(r), s.Label);
        }
    }

    [Test]
    public void Regexes_AllHaveTheTimeoutAndASlowRuleMeansRefuse()
    {
        var regexes = new List<System.Text.RegularExpressions.Regex>();
        foreach (System.Reflection.FieldInfo field in typeof(SecretScrubber).GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
        {
            object value = field.GetValue(null);
            if (value is System.Text.RegularExpressions.Regex) regexes.Add((System.Text.RegularExpressions.Regex)value);
            var list = value as Array;
            if (list == null) continue;
            foreach (object item in list)
            {
                if (item == null) continue;
                foreach (System.Reflection.FieldInfo inner in item.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public))
                    if (inner.GetValue(item) is System.Text.RegularExpressions.Regex) regexes.Add((System.Text.RegularExpressions.Regex)inner.GetValue(item));
            }
        }
        Assert.Greater(regexes.Count, 30, "the format rules and the helper patterns were found");
        foreach (System.Text.RegularExpressions.Regex regex in regexes)
        {
            Assert.AreEqual(TimeSpan.FromMilliseconds(250), regex.MatchTimeout, regex.ToString());
            Assert.IsTrue((regex.Options & System.Text.RegularExpressions.RegexOptions.CultureInvariant) != 0, regex.ToString());
            Assert.IsTrue((regex.Options & System.Text.RegularExpressions.RegexOptions.Compiled) == 0, regex.ToString());
        }

        SecretScrubber.MachineName = () => { throw new System.Text.RegularExpressions.RegexMatchTimeoutException("input", "pattern", TimeSpan.FromMilliseconds(250)); };
        ScrubResult r = SecretScrubber.Scrub("a rule that runs out of time must not let the text through");
        Assert.IsTrue(r.Refuse);
        Assert.AreEqual(SecretScrubber.CouldNotCheck, r.RefuseReason);
    }

    [Test]
    public void ScrubNote_ChecksScopeLinksAndUnknownFields()
    {
        Note note = LongNote();
        note.Scope.Add("pw=Summer2026!");
        note.Links = new List<string> { "k7m2q9x4bt", "the password is hunter2", "../../etc" };
        ScrubResult r = SecretScrubber.ScrubNote(note);
        Assert.IsFalse(r.Refuse, r.RefuseReason);
        Assert.IsTrue(r.Changed);
        CollectionAssert.AreEqual(new[] { "android", "mobile" }, note.Scope, "a scope item with a finding is dropped");
        CollectionAssert.AreEqual(new[] { "k7m2q9x4bt" }, note.Links, "a link is the id of a note and nothing else");

        Note extra = Note.FromJson(LongNote().ToJson().TrimEnd('}') + ",\"later\":{\"hint\":\"the keystore password is hunter2 and the rest of this long hint is only here to make the text big enough\"}}");
        Assert.IsNotNull(extra.Extra, "the test needs a note with a field this version does not know");
        ScrubResult e = SecretScrubber.ScrubNote(extra);
        Assert.IsFalse(e.Refuse, e.RefuseReason);
        Assert.IsFalse(extra.ToJson().Contains("hunter2"), "no field of a checked note may hold the password");
        Assert.AreEqual("passwordx1", Rules(e));
    }

    [Test]
    public void Corpus_MadeUpStringsHaveTheLengthAskedFor()
    {
        Assert.AreEqual(64, SecretCorpus.Rz(64).Length);
        Assert.AreNotEqual(SecretCorpus.Rz(32), SecretCorpus.Rz(32));
    }
}
