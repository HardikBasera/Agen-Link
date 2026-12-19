using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using AgenLink.Setup;

public class VersionTests
{
    // ---- Judging how far behind a program is ----

    private static Age Judge(Program p, string installed, string version, string stable = null,
        string neededVersion = null)
    {
        var latest = new Latest { Version = version, Stable = stable, NeededVersion = neededVersion };
        return Versions.Judge(p, installed, latest);
    }

    [Test]
    public void Claude_OlderThanStable_IsClearlyBehind() =>
        Assert.AreEqual(Age.Clearly, Judge(Program.Claude, "2.1.344 (Claude Code)", "2.1.347", "2.1.345"));

    [Test]
    public void Claude_OnStableButNotLatest_IsSlightlyBehind() =>
        Assert.AreEqual(Age.Slightly, Judge(Program.Claude, "2.1.345 (Claude Code)", "2.1.347", "2.1.345"));

    [Test]
    public void Codex_OlderThanAListedModelNeeds_IsClearlyBehind() =>
        Assert.AreEqual(Age.Clearly, Judge(Program.Codex, "codex-cli 0.176.0", "0.177.4", neededVersion: "0.177.0"));

    [Test]
    public void Codex_OnePatchBehind_IsSlightlyBehind() =>
        Assert.AreEqual(Age.Slightly, Judge(Program.Codex, "codex-cli 0.177.3", "0.177.4"));

    [Test]
    public void Codex_FiveMinorVersionsBehind_WithNoModelList_IsClearlyBehind() =>
        Assert.AreEqual(Age.Clearly, Judge(Program.Codex, "codex-cli 0.172.0", "0.177.4"));

    [Test]
    public void Antigravity_OnePatchBehind_IsSlightlyBehind() =>
        Assert.AreEqual(Age.Slightly, Judge(Program.Antigravity, "1.5.30", "1.5.31"));

    [Test]
    public void Antigravity_TenPatchesBehind_IsClearlyBehind() =>
        Assert.AreEqual(Age.Clearly, Judge(Program.Antigravity, "1.5.21", "1.5.31"));

    [Test]
    public void Antigravity_AMinorVersionBehind_IsClearlyBehind() =>
        Assert.AreEqual(Age.Clearly, Judge(Program.Antigravity, "1.4.9", "1.5.0"));

    [Test]
    public void InstalledNewerThanLatest_IsCurrent()
    {
        Assert.AreEqual(Age.Current, Judge(Program.Claude, "2.1.350", "2.1.347", "2.1.345"));
        Assert.AreEqual(Age.Current, Judge(Program.Codex, "0.178.0", "0.177.4", neededVersion: "0.177.0"));
        Assert.AreEqual(Age.Current, Judge(Program.Antigravity, "1.6.0", "1.5.31"));
    }

    [Test]
    public void UnreadableText_IsUnknown()
    {
        Assert.AreEqual(Age.Unknown, Judge(Program.Claude, "command not found", "2.1.347", "2.1.345"));
        Assert.AreEqual(Age.Unknown, Judge(Program.Codex, "0.177.4", "<html>"));
        Assert.AreEqual(Age.Unknown, Versions.Judge(Program.Antigravity, "1.5.30", null));
    }

    [Test]
    public void Parse_TakesTheFirstVersionInTheText()
    {
        CollectionAssert.AreEqual(new[] { 0, 177, 4 }, Versions.Parse("codex-cli 0.177.4 (build 1.2.3)"));
        Assert.IsNull(Versions.Parse("version 12"));
        Assert.IsNull(Versions.Parse(null));
    }

    // ---- The daily check, with every address answered by a fake ----

    private const string TestPrefix = "AgenLink.VersionTests.";
    private static readonly DateTime Monday = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<string, string> _answers = new Dictionary<string, string>();
    private readonly Dictionary<string, string> _versionText = new Dictionary<string, string>();
    private readonly Dictionary<Program, string> _exes = new Dictionary<Program, string>();
    private int _requests;

    private Func<string, Task<string>> _savedFetch;
    private Func<string, string> _savedReadVersion;
    private Func<Program, string> _savedLocate;
    private string _savedPrefix;
    private TimeSpan _savedFileCheckInterval;
    private Func<bool> _savedNoBackgroundWork;

    [SetUp]
    public void UseFakes()
    {
        _savedFetch = VersionCheck.Fetch;
        _savedReadVersion = VersionCheck.ReadVersion;
        _savedLocate = VersionCheck.Locate;
        _savedPrefix = VersionCheck.KeyPrefix;
        _savedFileCheckInterval = VersionCheck.FileCheckInterval;
        _savedNoBackgroundWork = VersionCheck.NoBackgroundWork;

        // Our own keys, so the user's real cached answers are never read or changed.
        VersionCheck.KeyPrefix = TestPrefix;
        VersionCheck.ForgetAll();

        // NUnit keeps one instance of this class for all its tests.
        _requests = 0;
        lock (_answers) _answers.Clear();
        _versionText.Clear();
        _exes.Clear();

        foreach (Program p in new[] { Program.Claude, Program.Codex, Program.Antigravity })
            _exes[p] = Path.GetTempFileName();
        _versionText[_exes[Program.Claude]] = "2.1.345 (Claude Code)";
        _versionText[_exes[Program.Codex]] = "codex-cli 0.160.0";
        _versionText[_exes[Program.Antigravity]] = "1.5.21";

        VersionCheck.Locate = p => _exes.TryGetValue(p, out string exe) ? exe : null;
        VersionCheck.ReadVersion = exe => _versionText.TryGetValue(exe, out string text) ? text : null;
        VersionCheck.Fetch = url =>
        {
            Interlocked.Increment(ref _requests);
            lock (_answers)
            {
                return _answers.TryGetValue(url, out string body)
                    ? Task.FromResult(body)
                    : Task.FromException<string>(new System.Net.Http.HttpRequestException("No network"));
            }
        };
    }

    [TearDown]
    public void RestoreReal()
    {
        VersionCheck.ForgetAll();
        VersionCheck.KeyPrefix = _savedPrefix;
        VersionCheck.Fetch = _savedFetch;
        VersionCheck.ReadVersion = _savedReadVersion;
        VersionCheck.Locate = _savedLocate;
        VersionCheck.FileCheckInterval = _savedFileCheckInterval;
        VersionCheck.NoBackgroundWork = _savedNoBackgroundWork;
        foreach (string exe in _exes.Values) File.Delete(exe);
    }

    private void AnswerLikeTheRealAddresses()
    {
        lock (_answers)
        {
            _answers.Clear();
            _answers[VersionCheck.ClaudeLatestUrl] = "2.1.347\n";
            _answers[VersionCheck.ClaudeStableUrl] = "2.1.345\n";
            _answers[VersionCheck.CodexLatestUrl] = "{\"name\":\"@openai/codex\",\"version\":\"0.177.4\",\"bin\":{\"codex\":\"bin/codex.js\"}}";
            _answers[VersionCheck.CodexModelsUrl] = "{\"models\":[" +
                "{\"slug\":\"gpt-6.3-astra\",\"display_name\":\"GPT-6.3-Astra\",\"visibility\":\"list\",\"minimal_client_version\":\"0.177.0\",\"priority\":1}," +
                "{\"slug\":\"gpt-6.2-sol\",\"display_name\":\"GPT-6.2-Sol\",\"visibility\":\"list\",\"minimal_client_version\":\"0.166.0\",\"priority\":2}," +
                "{\"slug\":\"gpt-daybreak\",\"display_name\":\"Daybreak\",\"visibility\":\"hide\",\"minimal_client_version\":\"0.177.2\",\"priority\":12}," +
                "{\"slug\":\"gpt-7-preview\",\"visibility\":\"list\",\"minimal_client_version\":\"0.180.0\",\"priority\":0}]}";
            _answers[VersionCheck.AntigravityLatestUrl] = "{\"version\":\"1.5.31\",\"url\":\"https://example.invalid/agy.zip\",\"sha512\":\"ab\"}";
            _answers[VersionCheck.AgenLinkPackageUrl] = "{\"name\":\"com.hardikbasera.agenlink\",\"version\":\"99.0.0\"}";
            _answers[VersionCheck.AgenLinkChangelogUrl] =
                "# Changelog\n\n## [Unreleased]\n\n- **Not released yet.** Hidden.\n\n" +
                "## [99.0.0] - 2027-01-01\n\n### Added\n" +
                "- **Faster chat.** Replies start sooner.\n  More text on a second line.\n" +
                "  - **A nested point.** Not a top bullet.\n" +
                "- **Update notices.** Says when an AI is old.\n" +
                "- A point with no bold start.\n" +
                "- **Fourth point.** Past the first three.\n\n" +
                "## [98.0.0] - 2026-12-01\n\n- **Older news.** Not shown.\n";
        }
    }

    private void AnswerEverythingWith(string body)
    {
        lock (_answers)
        {
            foreach (string url in new[]
                     {
                         VersionCheck.ClaudeLatestUrl, VersionCheck.ClaudeStableUrl, VersionCheck.CodexLatestUrl,
                         VersionCheck.CodexModelsUrl, VersionCheck.AntigravityLatestUrl,
                         VersionCheck.AgenLinkPackageUrl, VersionCheck.AgenLinkChangelogUrl,
                     })
                _answers[url] = body;
        }
    }

    /// <summary>Runs one check to the end. The answer is stored on the main thread, so this yields frames.</summary>
    private static IEnumerator Finish(Task check)
    {
        DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
        while (!check.IsCompleted)
        {
            if (DateTime.UtcNow > giveUp) Assert.Fail("The check did not finish in 30 seconds.");
            yield return null;
        }
        Assert.IsFalse(check.IsFaulted, check.Exception?.ToString());
    }

    [UnityTest]
    public IEnumerator RealAnswersAreUnderstood()
    {
        AnswerLikeTheRealAddresses();
        yield return Finish(VersionCheck.StartIfDue(Monday));

        Assert.AreEqual(Age.Slightly, VersionCheck.For(Program.Claude, out string installed, out Latest latest));
        Assert.AreEqual("2.1.345", installed);
        Assert.AreEqual("2.1.347", latest.Version);
        Assert.AreEqual("2.1.345", latest.Stable);

        // The newest model this Codex is missing, among listed models a released Codex can use.
        Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Codex, out installed, out latest));
        Assert.AreEqual("0.160.0", installed);
        Assert.AreEqual("0.177.4", latest.Version);
        Assert.AreEqual("GPT-6.3-Astra", latest.NeededFor);
        Assert.AreEqual("0.177.0", latest.NeededVersion);
        Assert.IsTrue(latest.ModelsKnown);

        Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Antigravity, out installed, out latest));
        Assert.AreEqual("1.5.31", latest.Version);

        Assert.IsTrue(VersionCheck.AgenLinkUpdate(out string version, out string[] news));
        Assert.AreEqual("99.0.0", version);
        CollectionAssert.AreEqual(new[] { "Faster chat.", "Update notices." }, news);
    }

    [Test]
    public void ModelList_UsesTheSlugWhenAModelHasNoName()
    {
        var models = VersionCheck.ReadModels(
            "{\"models\":[{\"slug\":\"gpt-x\",\"visibility\":\"list\",\"minimal_client_version\":\"0.1.0\"}]}");
        Assert.AreEqual(1, models.Count);
        Assert.AreEqual("gpt-x", models[0].Name);
        Assert.AreEqual("0.1.0", models[0].Needs);
    }

    [UnityTest]
    public IEnumerator AWebPageInsteadOfDataIsIgnored()
    {
        // What a hotel or airport wifi sends back before you log in.
        AnswerEverythingWith("<!DOCTYPE html><html><body><h1>Welcome</h1><p>Portal version 9.9.9</p>" +
                             "<p>{\"version\":\"9.9.9\"}</p></body></html>");
        yield return Finish(VersionCheck.StartIfDue(Monday));

        Assert.Greater(_requests, 0, "the check should have asked");
        foreach (Program p in new[] { Program.Claude, Program.Codex, Program.Antigravity })
        {
            Assert.AreEqual(Age.Unknown, VersionCheck.For(p, out _, out Latest latest), p.ToString());
            Assert.IsNull(latest, p.ToString());
        }
        Assert.IsFalse(VersionCheck.AgenLinkUpdate(out _, out _));
        LogAssert.NoUnexpectedReceived();
    }

    [UnityTest]
    public IEnumerator OfflineKeepsTheLastAnswerAndStaysQuiet()
    {
        AnswerLikeTheRealAddresses();
        yield return Finish(VersionCheck.StartIfDue(Monday));

        lock (_answers) _answers.Clear();
        _requests = 0;
        yield return Finish(VersionCheck.StartIfDue(Monday.AddHours(25)));

        Assert.Greater(_requests, 0, "the check should have tried again after a day");
        Assert.AreEqual(Age.Slightly, VersionCheck.For(Program.Claude, out _, out Latest latest));
        Assert.AreEqual("2.1.347", latest.Version);
        Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Codex, out _, out latest));
        Assert.AreEqual("GPT-6.3-Astra", latest.NeededFor);
        Assert.IsTrue(VersionCheck.AgenLinkUpdate(out string version, out _));
        Assert.AreEqual("99.0.0", version);
        LogAssert.NoUnexpectedReceived();
    }

    [UnityTest]
    public IEnumerator NotDueMeansNoRequest()
    {
        AnswerLikeTheRealAddresses();
        yield return Finish(VersionCheck.StartIfDue(Monday));

        _requests = 0;
        yield return Finish(VersionCheck.StartIfDue(Monday.AddHours(23)));
        Assert.AreEqual(0, _requests, "less than a day later nothing is asked");

        yield return Finish(VersionCheck.StartIfDue(Monday.AddHours(24)));
        Assert.Greater(_requests, 0, "a day later it asks again");
    }

    [UnityTest]
    public IEnumerator RunIfDue_DoesNothingInBatchMode()
    {
        if (!Application.isBatchMode) Assert.Ignore("Only meaningful when the tests run in batch mode.");
        AnswerLikeTheRealAddresses();
        VersionCheck.RunIfDue();

        // The fakes answer at once, so a check that had started would have asked by now.
        DateTime until = DateTime.UtcNow.AddSeconds(1);
        while (DateTime.UtcNow < until) yield return null;
        Assert.AreEqual(0, _requests);
    }

    [UnityTest]
    public IEnumerator Codex_WithoutTheModelList_ModelsAreNotKnown()
    {
        AnswerLikeTheRealAddresses();
        lock (_answers) _answers.Remove(VersionCheck.CodexModelsUrl);
        yield return Finish(VersionCheck.StartIfDue(Monday));

        Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Codex, out _, out Latest latest));
        Assert.IsFalse(latest.ModelsKnown, "the card then says newer models may be missing");
        Assert.IsNull(latest.NeededFor);
    }

    [UnityTest]
    public IEnumerator TheAttemptCountsFromTheStart_SoACheckStoppedByARecompileStillCounts()
    {
        var gate = new TaskCompletionSource<bool>();
        VersionCheck.Fetch = url => gate.Task.ContinueWith<string>(_ => throw new System.Net.Http.HttpRequestException("No network"));
        Task check = VersionCheck.StartIfDue(Monday);

        // A recompile now would end the check before it stores anything; the day must still count.
        Assert.IsFalse(check.IsCompleted);
        Assert.AreEqual(Monday.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            UnityEditor.EditorPrefs.GetString(TestPrefix + "LastAttempt", ""));

        gate.SetResult(true);
        yield return Finish(check);
    }

    [UnityTest]
    public IEnumerator For_NoticesAnAnswerStoredByAnotherEditor()
    {
        AnswerLikeTheRealAddresses();
        yield return Finish(VersionCheck.StartIfDue(Monday));
        Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Codex, out string before, out _));

        // Another open Editor updated Codex and stored what it found. This Editor's copy in memory is older.
        string key = VersionCheck.KeyPrefix + Program.Codex + ".Installed";
        string stored = UnityEditor.EditorPrefs.GetString(key);
        StringAssert.Contains("\"" + before + "\"", stored);
        UnityEditor.EditorPrefs.SetString(key, stored.Replace("\"" + before + "\"", "\"0.177.4\""));

        VersionCheck.For(Program.Codex, out string soon, out _);
        Assert.AreEqual(before, soon, "the stored answers are looked at only every few seconds");

        VersionCheck.FileCheckInterval = TimeSpan.Zero;
        Assert.AreEqual(Age.Current, VersionCheck.For(Program.Codex, out string after, out _));
        Assert.AreEqual("0.177.4", after);
    }

    [UnityTest]
    public IEnumerator For_ReadsAChangedProgramAgain_AndAnUnchangedOneNot()
    {
        AnswerLikeTheRealAddresses();
        yield return Finish(VersionCheck.StartIfDue(Monday));

        VersionCheck.NoBackgroundWork = () => false;
        int reads = 0;
        Func<string, string> readVersion = VersionCheck.ReadVersion;
        VersionCheck.ReadVersion = exe => { Interlocked.Increment(ref reads); return readVersion(exe); };
        string codex = _exes[Program.Codex];

        for (int i = 0; i < 3; i++)
            Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Codex, out _, out _));
        yield return Frames(0.3);
        Assert.AreEqual(0, reads, "an unchanged program is not read again");

        // An update replaces the file. While drawing, the file is looked at only every few seconds.
        _versionText[codex] = "codex-cli 0.177.4";
        File.WriteAllText(codex, "a newer program");
        Assert.AreEqual(Age.Clearly, VersionCheck.For(Program.Codex, out _, out _));

        VersionCheck.FileCheckInterval = TimeSpan.Zero;
        Assert.AreEqual(Age.Unknown, VersionCheck.For(Program.Codex, out _, out _));
        DateTime giveUp = DateTime.UtcNow.AddSeconds(10);
        string installed = null;
        while (VersionCheck.For(Program.Codex, out installed, out _) != Age.Current)
        {
            if (DateTime.UtcNow > giveUp) Assert.Fail("The changed program was not read again.");
            yield return null;
        }
        Assert.AreEqual("0.177.4", installed);
        Assert.AreEqual(1, reads);
    }

    [UnityTest]
    public IEnumerator CheckNow_IgnoresTheDay()
    {
        AnswerLikeTheRealAddresses();
        yield return Finish(VersionCheck.StartIfDue(DateTime.UtcNow));
        VersionCheck.NoBackgroundWork = () => false;

        bool changed = false;
        Action onChanged = () => changed = true;
        VersionCheck.Changed += onChanged;
        try
        {
            _requests = 0;
            VersionCheck.CheckNow();
            DateTime giveUp = DateTime.UtcNow.AddSeconds(30);
            while (!changed)
            {
                if (DateTime.UtcNow > giveUp) Assert.Fail("The check did not finish in 30 seconds.");
                yield return null;
            }
            Assert.Greater(_requests, 0, "asked although the last check was minutes ago");
        }
        finally
        {
            VersionCheck.Changed -= onChanged;
        }
    }

    [UnityTest]
    public IEnumerator CheckNow_DoesNothingInBatchMode()
    {
        if (!Application.isBatchMode) Assert.Ignore("Only meaningful when the tests run in batch mode.");
        AnswerLikeTheRealAddresses();
        VersionCheck.CheckNow();
        yield return Frames(1);
        Assert.AreEqual(0, _requests);
    }

    private static IEnumerator Frames(double seconds)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) yield return null;
    }
}
