using System;
using System.Linq;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// <see cref="SecretScrubber.CleanWords"/>: words of an old conversation lose their secrets and nothing else, and no text is refused.
/// Everything that looks like a secret is put together from pieces when the tests run.
/// </summary>
public class CleanWordsTests
{
    private const string Hex = "9f1d2c3b" + "4a596877" + "8695a4b3" + "c2d1e0f0";
    private static readonly string Mixed = "q7Zk2" + "Rw9Lm" + "4Xv8T" + "b3Nc6" + "Yj1Hs" + "5Gd0P";
    private Func<string> _machine, _home;

    [SetUp]
    public void UseAKnownPc()
    {
        _machine = SecretScrubber.MachineName; _home = SecretScrubber.HomePath;
        SecretScrubber.MachineName = () => "BUILDBOX7";
        SecretScrubber.HomePath = () => "C:\\Users\\devuser";
    }

    [TearDown]
    public void RestoreThePc() { SecretScrubber.MachineName = _machine; SecretScrubber.HomePath = _home; }

    private static void Gone(string text, string secret)
    {
        string clean = SecretScrubber.CleanWords(text);
        StringAssert.DoesNotContain(secret, clean);
        Assert.AreEqual(clean, SecretScrubber.CleanWords(clean), "cleaning again changes nothing");
    }

    [Test]
    public void ManySecrets_AreCutAndTheWordsStay()
    {
        string text = string.Join("\n", Enumerable.Range(0, 8).Select(i => "step " + i + ": the db password is hunter" + i + "x now"));
        string clean = SecretScrubber.CleanWords(text);
        for (int i = 0; i < 8; i++) StringAssert.Contains("step " + i + ": the db password is [removed: password] now", clean);
        Assert.AreEqual("[removed: password]", SecretScrubber.CleanWords("password: hunter2").Substring(10));
    }

    [Test]
    public void SettingsAndKeyFiles_AreCutNotRefused()
    {
        Gone("I use these:\nDB_PASSWORD=hunter2x\nAPI_KEY=" + Mixed + "\nDEBUG=true\nthat is all", Mixed);
        string key = "-----" + "BEGIN RSA " + "PRIVATE " + "KEY-----\n" + Mixed + "\n" + Mixed + "\n-----END RSA PRIVATE " + "KEY-----";
        Assert.AreEqual("here:\n[removed: key]\nuse it", SecretScrubber.CleanWords("here:\n" + key + "\nuse it"));
        Assert.AreEqual("here:\n[removed: key]", SecretScrubber.CleanWords("here:\n" + key.Substring(0, 60)));
        Gone("{ \"type\": \"service_account\", \"private_key_id\": \"" + Hex + "\", \"client_secret\": \"plainwordsecret\" }", "plainwordsecret");
    }

    [Test]
    public void CodeBlocks_AreLeftOut()
    {
        Assert.AreEqual("I added:\n(code left out)\nand (code left out)", SecretScrubber.CleanWords("I added:\n```csharp\nint a = 1;\n```\nand ```int b;"));
        Assert.AreEqual("use `Door.Open()` now", SecretScrubber.CleanWords("use `Door.Open()` now"));
    }

    [Test]
    public void OneWordWithADigit_IsLeftOut()
    {
        foreach (string word in new[] { Hex, Mixed, "482913", " Tr0ub4dor&3 " }) Assert.AreEqual("(one word left out, it could be a password)", SecretScrubber.CleanWords(word));
        foreach (string word in new[] { "yes", "ok", "Assets/Scripts/Door2.cs", "Door2.cs", "7", "go on" }) Assert.AreEqual(word, SecretScrubber.CleanWords(word));
    }

    [Test]
    public void LongCodes_GoWithoutAWordAboutThem()
    {
        Gone("ok use " + Mixed + " then", Mixed);
        Gone("see https://example.com/get/" + Mixed, Mixed);
        Gone("take " + Mixed.Substring(0, 12) + "/" + Mixed.Substring(12) + " for it", Mixed.Substring(12));
    }

    [Test]
    public void PasswordWordsOfOtherLanguages_AndTypingMistakes_Count()
    {
        foreach (string text in new[] { "passwort ist #", "la contrase\u00f1a es #", "mot de passe : #", "\u043f\u0430\u0440\u043e\u043b\u044c: #", "\u6211\u7684\u5bc6\u7801\u662f#", "\u30d1\u30b9\u30ef\u30fc\u30c9\u306f #", "has\u0142o: '#'", "the paswword is #", "passwrd = #" })
            Gone("hi, " + text.Replace("#", "Sommer2026") + " thanks", "Sommer2026");
        foreach (string text in new[] { "la clave es roja", "clave: ${DB_PASSWORD}", "make a parola door", "mot de passe oubli\u00e9 screen" }) Assert.AreEqual(text, SecretScrubber.CleanWords(text));
    }

    [Test]
    public void PersonalNames_GoAsInTheMemory()
    {
        Assert.AreEqual("it is in ~\\Desktop on <pc>, mail [removed: email]", SecretScrubber.CleanWords("it is in C:\\Users\\devuser\\Desktop on BUILDBOX7, mail someone@example.com"));
        Assert.AreEqual("in D:\\Users\\<user>\\x", SecretScrubber.CleanWords("in D:\\Users\\other\\x"));
    }

    [Test]
    public void GameWordsAndCode_StayAsTheyAre()
    {
        foreach (string text in new[]
        {
            "add a password door: the player types 4 digits and the door opens. the code is 7341", "the key item is under the rug, make it glow", "show the token count top right",
            "token shop: sword costs 250 tokens, secret skin 9999", "battle pass: 50 tiers, premium pass costs 950 gems", "string password = passwordInput.text;", "public KeyCode jumpKey = KeyCode.Space;",
            "guid: " + Hex, "  m_Script: {fileID: 11500000, guid: " + Hex + ", type: 3}", "const string newGUID = \"" + Hex + "\";", "https://example.com/game/commit/" + Hex,
            "Assets/Scripts/Door2.cs(12,5): error CS0103: The name 'password' does not exist in the current context", "Assets/Login.cs(7,9): error CS1061: 'Token' does not contain a definition for 'Secret' and no accessible extension method",
            "Assets/Key.cs(3,1): error CS0029: Cannot implicitly convert type 'string' to 'UnityEngine.KeyCode'", "the name Door_2b", "Level01Room02Door03Key04 is missing", "Assets/Level01/Room02/Door03/Key04.prefab", "PlayerPrefs.SetString(\"unlock_code\", \"WINTER-2026-FOX\");", "", "\n",
        }) Assert.AreEqual(text, SecretScrubber.CleanWords(text));
        Assert.AreEqual("", SecretScrubber.CleanWords(null));
    }

    /// <summary>Long texts are cleaned in pieces. The secret stands at every distance from the place where a piece ends.</summary>
    [Test]
    public void LongTexts_NoPieceCutsASecretInTwo()
    {
        const string line = "the player walks to the next room and opens the big door there\n";
        string filler = string.Concat(Enumerable.Repeat(line, 119));   // about 7,500 characters
        for (int extra = 0; extra < 900; extra += 13)
        {
            string text = filler + new string('x', extra) + "\nthe wifi password:\n- hunter2x\nPasswords:\n- wifi: Blue!House7\n- db: hunter3x\nuse " + Mixed + " there\n" + filler + filler;
            string clean = SecretScrubber.CleanWords(text);
            foreach (string secret in new[] { "hunter2x", "House7", "hunter3x", Mixed.Substring(0, 8), Mixed.Substring(20) }) StringAssert.DoesNotContain(secret, clean, "extra " + extra);
            Assert.AreEqual(119 * 3, clean.Split('\n').Count(l => l + "\n" == line), "no ordinary line is lost");
        }
    }

    [Test]
    public void VeryLongTexts_AreCleanedAndNotRefused()
    {
        string text = string.Concat(Enumerable.Repeat("I made the door 2 meters wide and gave it a sound.\n", 6000)) + "pw is hunter2x\n" + new string('a', 30000) + "\nthe end";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string clean = SecretScrubber.CleanWords(text);
        Console.WriteLine(text.Length + " characters: " + watch.ElapsedMilliseconds + " ms");
        Assert.IsTrue(clean.EndsWith("pw is [removed: password]\n(a very long line left out)\nthe end"), clean.Substring(clean.Length - 120));
        Assert.Less(watch.ElapsedMilliseconds, 3000);
    }

    /// <summary>Shapes without a place to end a piece, and shapes that make rules look twice. A chat must not wait for them.</summary>
    [Test]
    public void LongTextsOfAnyShape_TakeLittleTime()
    {
        double slowest = 0;
        string shape = "";
        foreach (string line in new[] { "- item: value 12\n", "    indented = 5;\n", "next:\n", "a password ", "password: ", "key = \"a\", ", "1234-5678 ", "clave mot de passe ", "\"client_secret\": \"", "[x](y) ", "Ab1/", "a@b.", "\n", "\u5bc6\u7801 " })
        {
            string text = string.Concat(Enumerable.Repeat(line, 100000 / line.Length));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string clean = SecretScrubber.CleanWords(text);
            double took = watch.Elapsed.TotalMilliseconds;
            if (took > slowest) { slowest = took; shape = line.Trim(); }
            Assert.IsNotEmpty(clean);
        }
        Console.WriteLine("slowest shape of 100,000 characters: '" + shape + "' " + slowest.ToString("0") + " ms");
        Assert.Less(slowest, 1500);
    }
}
