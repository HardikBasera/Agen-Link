using System;
using System.Collections.Generic;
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

    private static void Gone(string text, params string[] secrets)
    {
        string clean = SecretScrubber.CleanWords(text);
        foreach (string secret in secrets) StringAssert.DoesNotContain(secret, clean);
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

    /// <summary>A second key does not end the first one, and a key without an end goes with everything behind it.</summary>
    [Test]
    public void AKeyWithoutItsEnd_IsNotEndedByTheNextOne()
    {
        string begin = "-----" + "BEGIN RSA " + "PRIVATE " + "KEY-----", end = "-----" + "END RSA " + "PRIVATE " + "KEY-----";
        Assert.AreEqual("one:\n[removed: key]", SecretScrubber.CleanWords("one:\n" + begin + "\n" + Mixed + "\ntwo:\n" + begin + "\nab/cd\nef+gh\n"));
        Assert.AreEqual("one:\n[removed: key]\nthe door", SecretScrubber.CleanWords("one:\n" + begin + "\nab/cd\ntwo:\n" + begin + "\nef+gh\n" + end + "\nthe door"));
        Assert.AreEqual("one:\n[removed: key]\ntwo:\n[removed: key]\nthe door", SecretScrubber.CleanWords("one:\n" + begin + "\nab/cd\n" + end + "\ntwo:\n" + begin + "\nef+gh\n" + end + "\nthe door"));
    }

    [Test]
    public void SettingsLines_LoseEverySecretValue()
    {
        string clean = SecretScrubber.CleanWords("I use these:\nJWT_SECRET=mysecret\nexport API_TOKEN=\"two words\"\nDB_PASSWORD=482913\nPLAYER_NAME=Hero\nDEBUG=true\nthat is all");
        Assert.AreEqual("I use these:\nJWT_SECRET=[removed: token]\nexport API_TOKEN=\"[removed: token]\"\nDB_PASSWORD=[removed: password]\nPLAYER_NAME=Hero\nDEBUG=true\nthat is all", clean);
        Assert.AreEqual(clean, SecretScrubber.CleanWords(clean));
        // As an AI lists them.
        Gone("- `JWT_SECRET=mysecret`\n- `PORT=80`\n- `DEBUG=true`", "mysecret");
        Gone("> JWT_SECRET = mysecret\n> PORT = 80\n> DEBUG = true", "mysecret");
        // Two lines are no settings yet.
        foreach (string text in new[] { "KEY=mysecret\nDEBUG=true", "MAX_TOKENS=4096\nTOKEN_COUNT=five\nSECRET_NAME=door\nA=1" }) Assert.AreEqual(text, SecretScrubber.CleanWords(text));
    }

    /// <summary>Everything that shows nothing: controls, zero width, direction marks, selectors, tags, halves of a pair.</summary>
    private static IEnumerable<string> Hidden()
    {
        int[] runs =
        {
            0x00, 0x08, 0x0E, 0x1F, 0x7F, 0x84, 0x86, 0x9F, 0xAD, 0xAD, 0x34F, 0x34F, 0x61C, 0x61C, 0x17B4, 0x17B5, 0x180B, 0x180F, 0x200B, 0x200F, 0x202A, 0x202E, 0x2060, 0x206F,
            0xFE00, 0xFE0F, 0xFEFF, 0xFEFF, 0xFFF0, 0xFFFB, 0x1BCA0, 0x1BCA3, 0x1D173, 0x1D17A, 0xE0000, 0xE0002, 0xE0020, 0xE007F, 0xE0100, 0xE0103, 0xE0FFF, 0xE0FFF,
        };
        for (int i = 0; i < runs.Length; i += 2) for (int code = runs[i]; code <= runs[i + 1]; code++) yield return char.ConvertFromUtf32(code);
        foreach (string more in new[] { "\ud83d", "\udc00", "\u200d\u200d", "\u200c\u200d\ufe0f\ufe0f", "\ufe0f\u200d\u200b\u200d" }) yield return more;
    }

    [Test]
    public void WhatNobodySees_HidesNoSecret()
    {
        const string plain = "use # there, the pass^word is hunt^er2x, AccountKey=+^+";
        Func<string, string> with = hidden => plain.Replace("#", Mixed.Substring(0, 9) + hidden + Mixed.Substring(9)).Replace("=+^+", "=" + Mixed.Substring(0, 13) + "+" + hidden + Mixed).Replace("^", hidden);
        const string clean = "use [removed: key] there, the password is [removed: password], AccountKey=[removed: key]";
        Assert.AreEqual(clean, SecretScrubber.CleanWords(with("")));
        foreach (string hidden in Hidden()) Assert.AreEqual(clean, SecretScrubber.CleanWords(with(hidden)), string.Join(" ", hidden.Select(c => ((int)c).ToString("x"))));
        // Behind an emoji a joiner may stay, but not in front of a key: there it would hide where the key starts.
        Gone("\ud83d\udd11\u200d\udb40\udc41AI" + "za" + Mixed + "abcde", "AI" + "za" + Mixed);
    }

    /// <summary>Scripts and emoji that need vowel signs, joiners or a selector keep them.</summary>
    [TestCase("\u0928\u092e\u0938\u094d\u0924\u0947 \u0915\u094d\u200d\u0937 \u0915\u094d\u200c\u0937")]                       // Hindi
    [TestCase("\u0627\u0644\u0633\u0651\u064e\u0644\u064e\u0627\u0645\u064f \u0645\u06cc\u200c\u062e\u0648\u0627\u0647\u0645")] // Arabic with vowel signs, Persian
    [TestCase("\u05e9\u05b8\u05c1\u05dc\u05d5\u05b9\u05dd")]                                                                     // Hebrew with points
    [TestCase("\ud55c\uad6d\uc5b4 \u1112\u1161\u11ab\u1100\u116e\u11a8")]                                                         // Korean, whole and in parts
    [TestCase("\u0dc1\u0dca\u200d\u0dbb\u0dd3 \u0e17\u0e35\u0e48 e\u0301")]                                                       // Sinhala, Thai, an accent
    [TestCase("\ud83d\udc69\u200d\ud83d\udc69\u200d\ud83d\udc67 \ud83d\udc69\ud83c\udffd\u200d\ud83d\ude80")]                     // a family, an astronaut with a skin colour
    [TestCase("\u2764\ufe0f\u200d\ud83d\udd25 \ud83c\udff3\ufe0f\u200d\ud83c\udf08 \ud83c\udff4\u200d\u2620\ufe0f \ud83c\uddee\ud83c\uddf3 \ud83e\udee0")] // heart on fire, rainbow flag, pirate flag, India, a new face
    public void ScriptsAndEmoji_StayAsTheyAre(string text)
    {
        Assert.AreEqual(text, SecretScrubber.CleanWords(text));
        Assert.AreEqual(text, AgenLink.Handover.HandoverText.Clean(text));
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

    /// <summary>Chinese, Japanese and Thai write a whole message without a space. A number in it does not make it a password.</summary>
    [TestCase("\u628a\u73a9\u5bb6\u901f\u5ea6\u6539\u62108")]
    [TestCase("\u6575\u30923\u4f53\u8ffd\u52a0\u3057\u3066")]
    [TestCase("\u0e17\u0e33\u0e43\u0e2b\u0e49\u0e40\u0e23\u0e47\u0e27\u0e02\u0e36\u0e49\u0e192\u0e40\u0e17\u0e48\u0e32")]
    public void SentencesWithoutSpaces_AreNoPasswords(string text) => Assert.AreEqual(text, SecretScrubber.CleanWords(text));

    /// <summary>One word of Latin letters alone may be one, also with Vietnamese accents.</summary>
    [TestCase("Sommer2026")]
    [TestCase("m\u1eadtkh\u1ea9u2026")]
    public void ALoneWordWithANumber_MayBeAPassword(string text) => StringAssert.DoesNotContain("2026", SecretScrubber.CleanWords(text));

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

    /// <summary>Google writes its backup codes as 1234 5678.</summary>
    [Test]
    public void BackupCodesInGroups_AreFound()
    {
        foreach (string text in new[] { "backup codes:\n#", "my backup codes are #", "Recovery codes\n#" })
            foreach (string codes in new[] { "4821 7093, 1175 6620", "ab12 ef34 uv56" }) Gone(text.Replace("#", codes) + "\nmake the door red", codes.Split(' ')[0], codes.Split(' ').Last());
        Gone("backup codes:\n1. 4821 7093\n2. 1175 6620\nmake the door red", "4821", "6620");
        Gone("backup codes:\nabcd efgh ijkl\nuvwx yzab cdef\nmake the door red", "abcd", "cdef");
        foreach (string text in new[] { "add a screen for the backup codes and make them big", "the backup codes are also shown here", "level 1234 5678 is too dark" }) Assert.AreEqual(text, SecretScrubber.CleanWords(text));
    }

    /// <summary>The secrets stand at every place of a long text, also across the place where it is cut. A label and its value are never parted.</summary>
    [Test]
    public void LongTexts_NoSecretIsMissed()
    {
        const string line = "the player walks to the next room and opens the big door there\n";
        string secrets = "the wifi password:\n\n\n- hunter2x\nPasswords:\n- wifi: Blue!House7\n- db: hunter3x\nuse " + Mixed + " there\n";
        for (int at = 100; at < 21000; at += 97)
        {
            string clean = SecretScrubber.CleanWords(string.Concat(Enumerable.Repeat(line, at / line.Length)) + new string('x', at % line.Length) + "\n" + secrets + string.Concat(Enumerable.Repeat(line, 200)));
            foreach (string secret in new[] { "hunter2x", "House7", "hunter3x", Mixed.Substring(0, 8), Mixed.Substring(20) }) StringAssert.DoesNotContain(secret, clean, "at " + at);
            Assert.AreEqual(at < 15000 ? at / line.Length : 200, Math.Min(at < 15000 ? at / line.Length : 200, clean.Split('\n').Count(l => l + "\n" == line)), "no ordinary line is lost");
        }
    }

    /// <summary>Under a very long log stands the question. No place where the end may begin parts a secret from its label.</summary>
    [Test]
    public void VeryLongTexts_KeepTheirEnd_AndNoSecretIsMissedThere()
    {
        const string line = "[14:03:35] KeyRing: key added to Player\n", words = "the player walks to the next room and opens the big door there\n", question = "whats wrong with the second key??";
        string log = string.Concat(Enumerable.Repeat(line, 700)), codes = "backup codes:\nabcd efgh ijkl mnop qrst\nuvwx yzab cdef ghij klmn\n";
        string secrets = "the wifi password:\n\n\n- hunter2x\nPasswords:\n- wifi: Blue!House7\n- db: hunter3x\nuse " + Mixed + " there\n" + codes +
            "pasword:\nhunter4x is what we use for the server\nPasswort:\nSommer2026 ist das neue wort hier bitte\n";
        // The end is shown from 2,000 characters before the last one on, and cleaned from 4,000 on.
        foreach (int after in Enumerable.Range(0, 150).Select(i => i * 20).Concat(Enumerable.Range(0, 260).Select(i => 3300 + i * 3)))
        {
            string clean = SecretScrubber.CleanWords(log + secrets + new string('x', after % words.Length) + "\n" + string.Concat(Enumerable.Repeat(words, after / words.Length)) + question);
            foreach (string secret in new[] { "hunter", "House7", Mixed.Substring(0, 8), Mixed.Substring(20), "ghij", "Sommer2026" }) StringAssert.DoesNotContain(secret, clean, "after " + after);
            Assert.IsTrue(clean.StartsWith(line) && clean.EndsWith("\n" + question), clean.Substring(clean.Length - 60));
            StringAssert.Contains("\n(the middle of a very long text left out)\n", clean);
            Assert.LessOrEqual(clean.Length, SecretScrubber.MaxLength + 100);
        }
        StringAssert.EndsWith("left out)\n" + line + "fix it", SecretScrubber.CleanWords(log + new string('x', 2500) + "\n" + line + "fix it\n\n"));
    }

    /// <summary>Settings are known by their number. A part of a long text can't show that, so the whole text is asked.</summary>
    [Test]
    public void VeryLongTexts_WithAFewSettingsHereAndThere_KeepNoneOfTheirSecrets()
    {
        string log = string.Concat(Enumerable.Repeat("[14:03:35] KeyRing: key added to Player\n", 700));
        string clean = SecretScrubber.CleanWords("JWT_SECRET=mysecret\n" + log + "DB_HOST=local\n" + log + "why does it not start?\nDB_PASSWORD=blue house seven");
        StringAssert.DoesNotContain("mysecret", clean);
        StringAssert.DoesNotContain("seven", clean);
        Assert.IsTrue(clean.StartsWith("JWT_SECRET=[removed: ") && clean.Contains("\nwhy does it not start?\nDB_PASSWORD=[removed: "), clean.Substring(clean.Length - 90));
    }

    [Test]
    public void VeryLongTexts_KeepTheirStart()
    {
        const string line = "I made the door 2 meters wide and gave it a sound.\n", middle = "(the middle of a very long text left out)\n";
        string start = "pw is hunter2x\n" + new string('a', 30000) + "\n";
        Assert.AreEqual("pw is [removed: password]\n(a very long line left out)\nthe end", SecretScrubber.CleanWords(start + "the end"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string clean = SecretScrubber.CleanWords(start + string.Concat(Enumerable.Repeat(line, 6000)));
        Console.WriteLine("336,000 characters: " + watch.ElapsedMilliseconds + " ms");
        Assert.IsTrue(clean.StartsWith("pw is [removed: password]\n(a very long line left out)\n" + line) && clean.EndsWith(line + middle + string.Concat(Enumerable.Repeat(line, 39)).TrimEnd()), clean.Substring(clean.Length - 2200));
        Assert.That(clean.Length, Is.InRange(SecretScrubber.MaxLength - 200, SecretScrubber.MaxLength + 100));
        Assert.Less(watch.ElapsedMilliseconds, 1000);
        // Without line breaks it is cut between two words, and only a single word without an end goes.
        string paragraph = string.Concat(Enumerable.Repeat(line.Replace('\n', ' '), 380)).TrimEnd();
        clean = SecretScrubber.CleanWords(paragraph + "\n" + paragraph);
        Assert.IsTrue(clean.StartsWith("I made the door") && clean.Contains(" \n" + middle) && clean.EndsWith("gave it a sound."), clean.Substring(clean.Length - 100));
        StringAssert.EndsWith("(the rest of a very long text left out)", SecretScrubber.CleanWords(paragraph + "\n" + new string('\u00e4', 9000)));
        Assert.AreEqual(paragraph, SecretScrubber.CleanWords(paragraph + new string('\n', 3000)));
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
            if (line.Trim().Length > 0) Assert.IsNotEmpty(clean);
        }
        Console.WriteLine("slowest shape of 100,000 characters: '" + shape + "' " + slowest.ToString("0") + " ms");
        Assert.Less(slowest, 1500);
    }
}
