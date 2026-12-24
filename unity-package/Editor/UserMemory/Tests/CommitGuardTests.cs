using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using AgenLink;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// The commit guard: what Agen-Link's own Commit and Push buttons do with the notes an AI was given. The guard's four
/// outside calls (the recalled ids, the notes' text, the question, the log) are replaced here, so no test reads the
/// real memory or shows a dialog. The last tests let a real git, in a throwaway folder, write what the guard reads.
/// </summary>
public class CommitGuardTests
{
    /// <summary>Twelve words: long enough to be looked for.</summary>
    private const string NoteText = "Always qualify the Unity debug class in files that import system diagnostics";
    private const string NoteId = "abcdefgh23";

    private Func<IEnumerable<string>> _savedIds;
    private Func<IList<string>, List<KeyValuePair<string, string>>> _savedRead;
    private Func<string, bool, bool> _savedAsk;
    private Action<string> _savedLog;

    private List<string> _ids, _log, _questions;
    private List<KeyValuePair<string, string>> _notes;
    private bool _answer;
    private int _gitCalls, _noteReads;
    private string _temp;

    [SetUp]
    public void SetUp()
    {
        _savedIds = CommitGuard.LiveIds;
        _savedRead = CommitGuard.ReadNotes;
        _savedAsk = CommitGuard.Ask;
        _savedLog = CommitGuard.Log;

        _ids = new List<string> { NoteId };
        _notes = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(NoteId, NoteText) };
        _log = new List<string>();
        _questions = new List<string>();
        _answer = false;
        _gitCalls = 0;
        _noteReads = 0;
        _temp = null;

        CommitGuard.LiveIds = () => _ids;
        CommitGuard.ReadNotes = ids => { _noteReads++; return _notes; };
        CommitGuard.Ask = (question, push) => { _questions.Add(question); return _answer; };
        CommitGuard.Log = line => _log.Add(line);
    }

    [TearDown]
    public void TearDown()
    {
        CommitGuard.LiveIds = _savedIds;
        CommitGuard.ReadNotes = _savedRead;
        CommitGuard.Ask = _savedAsk;
        CommitGuard.Log = _savedLog;
        if (_temp != null)
        {
            try
            {
                // git marks its own files read-only; they must be writable before the folder can go.
                foreach (string file in Directory.GetFiles(_temp, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(_temp, true);
            }
            catch (Exception) { /* a locked temp folder is harmless */ }
        }
    }

    /// <summary>What "git diff --cached -U0" prints for one added line in one file.</summary>
    private static string Diff(string file, string added)
    {
        return "diff --git a/" + file + " b/" + file + "\nindex 1111111..2222222 100644\n--- a/" + file + "\n+++ b/" + file +
               "\n@@ -1,0 +2 @@\n+" + added + "\n";
    }

    /// <summary>Stands in for the git call: hands the guard this text and counts the call.</summary>
    private Func<Action<TextReader>, bool> Git(string output)
    {
        return read =>
        {
            _gitCalls++;
            read(new StringReader(output));
            return true;
        };
    }

    // ---- when there is nothing to compare, nothing happens ----

    [Test]
    public void NoRecalledNote_MeansNoGitCallAndNoQuestion()
    {
        _ids.Clear();
        Assert.IsNull(CommitGuard.Check(false, Git(Diff("Assets/a.txt", NoteText))), "The commit goes on");
        Assert.AreEqual(0, _gitCalls, "git is not even asked");
        Assert.AreEqual(0, _noteReads, "No note is read");

        CommitGuard.LiveIds = () => null;   // no memory service was ever started
        Assert.IsNull(CommitGuard.Check(true, Git(Diff("Assets/a.txt", NoteText))), "The push goes on");
        Assert.AreEqual(0, _gitCalls, "Still no git call");
        Assert.AreEqual(0, _questions.Count, "Nobody is asked anything");
        Assert.AreEqual(0, _log.Count, "Nothing is logged");
    }

    [Test]
    public void NotesThatCannotBeRead_AskInsteadOfPassingSilently()
    {
        _notes = null;   // what the guard is told while the memory is locked, busy or not there
        string stopped = CommitGuard.Check(false, Git(Diff("Assets/a.txt", NoteText)));
        CollectionAssert.AreEqual(new[] { "Agen-Link could not check these files for text from your private notes. Go on anyway?" }, _questions, "The user is asked");
        Assert.AreEqual("Cancelled. Nothing was committed. Agen-Link could not check these files for text from your private notes.", stopped, "Cancel stops the commit");
        StringAssert.Contains("Nothing was pushed", CommitGuard.Check(true, Git("")), "Or the push");

        _answer = true;
        Assert.IsNull(CommitGuard.Check(false, Git("")), "The user's yes lets the commit go on");
        Assert.AreEqual(3, _questions.Count, "Asked once each time");
        Assert.AreEqual(0, _log.Count, "Nothing is logged: the user was told");
    }

    [Test]
    public void OneNoteThatCannotBeRead_AsksUnlessAnotherNoteIsFound()
    {
        _notes.Add(new KeyValuePair<string, string>("bcdefghj34", null));   // this one is held by another program
        Assert.IsNotNull(CommitGuard.Check(false, Git(Diff("Assets/a.txt", "Nothing private"))), "Cancel stops the commit");
        Assert.AreEqual(LeakCheck.NotChecked, _questions[0], "No copy of the readable note, but the other one could not be compared");

        CommitGuard.Check(false, Git(Diff("Assets/a.txt", NoteText)));
        Assert.AreEqual(2, _questions.Count, "A copy that was found is asked about, once");
        StringAssert.Contains("Assets/a.txt", _questions[1], "With the file's name");
    }

    [Test]
    public void NotesTooShortToLookFor_MeanNoGitCall()
    {
        _notes = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(NoteId, "Use tabs") };
        Assert.IsNull(CommitGuard.Check(false, Git(Diff("Assets/a.txt", "Use tabs"))), "The commit goes on");
        Assert.AreEqual(0, _gitCalls, "A note of two words cannot be told from chance, so git is not asked");
    }

    [Test]
    public void IdsThatDoNotLookLikeIds_AreNotLookedUp()
    {
        IList<string> asked = null;
        CommitGuard.ReadNotes = ids => { asked = ids; return _notes; };
        _ids = new List<string> { NoteId, "", null, NoteId, new string('x', 500), "two\nlines" };
        CommitGuard.Check(false, Git(""));
        CollectionAssert.AreEqual(new[] { NoteId }, asked, "Each real id is looked up once and nothing else is");
    }

    // ---- a hit ----

    [Test]
    public void Hit_AsksAndCancelStopsTheCommit()
    {
        string stopped = CommitGuard.Check(false, Git(Diff("Assets/Docs/Rules.md", "- " + NoteText + ".")));

        Assert.AreEqual(1, _questions.Count, "The user is asked once");
        StringAssert.Contains("Assets/Docs/Rules.md", _questions[0], "The question names the file");
        StringAssert.Contains("Commit anyway?", _questions[0], "It asks about the commit");
        StringAssert.DoesNotContain("qualify", _questions[0], "It never shows the note's text");
        StringAssert.DoesNotContain(NoteId, _questions[0], "Nor the note's id");

        Assert.IsNotNull(stopped, "Cancel stops the commit");
        StringAssert.Contains("Nothing was committed", stopped, "The sentence says so");
        StringAssert.Contains("Assets/Docs/Rules.md", stopped, "And names the file");
        StringAssert.DoesNotContain("qualify", stopped, "Without the note's text");
        Assert.AreEqual(0, _log.Count, "A cancelled commit is not a problem to log");
    }

    [Test]
    public void Hit_CommitAnywayGoesOn()
    {
        _answer = true;
        Assert.IsNull(CommitGuard.Check(false, Git(Diff("Assets/Rules.md", NoteText))), "The user's yes lets the commit go on");
        Assert.AreEqual(1, _questions.Count, "After being asked once");
    }

    [Test]
    public void Hit_BeforeAPushAsksAboutThePush()
    {
        string stopped = CommitGuard.Check(true, Git(Diff("Assets/Rules.md", NoteText)));
        StringAssert.Contains("Push anyway?", _questions[0], "The question is about the push");
        StringAssert.Contains("Nothing was pushed", stopped, "So is the sentence after Cancel");
    }

    [Test]
    public void NoHit_AsksNothing()
    {
        Assert.IsNull(CommitGuard.Check(false, Git(Diff("Assets/Rules.md", "Qualify the debug class where needed"))), "The commit goes on");
        Assert.AreEqual(1, _gitCalls, "git was asked once");
        Assert.AreEqual(0, _questions.Count, "Seven words in a row are not a copy");
        Assert.AreEqual(0, _log.Count, "Nothing is logged");
    }

    [Test]
    public void Hit_OnlyAddedLinesCount()
    {
        string removed = "diff --git a/A.md b/A.md\n--- a/A.md\n+++ b/A.md\n@@ -2 +1,0 @@\n-" + NoteText + "\n";
        Assert.IsNull(CommitGuard.Check(false, Git(removed)), "Taking the text OUT of a file is no reason to ask");
        Assert.AreEqual(0, _questions.Count, "Nobody is asked");
    }

    // ---- the guard's own trouble never blocks a commit ----

    [Test]
    public void GitTrouble_IsLoggedInOneNeutralLineAndTheCommitGoesOn()
    {
        Assert.IsNull(CommitGuard.Check(false, read => false), "The commit goes on when git cannot write the changes");
        Assert.AreEqual(1, _log.Count, "One line is logged");
        StringAssert.Contains("was not checked", _log[0], "It says the commit was not checked");
        StringAssert.DoesNotContain("qualify", _log[0], "Without any note text");
    }

    [Test]
    public void TroubleReadingTheNotes_AsksWithoutShowingTheError()
    {
        CommitGuard.ReadNotes = ids => { throw new IOException("D:\\secret\\path with the note text"); };
        string stopped = CommitGuard.Check(true, Git(Diff("A.md", NoteText)));
        CollectionAssert.AreEqual(new[] { LeakCheck.NotChecked }, _questions, "The user is asked, in the fixed words: the error could hold a path or a note");
        StringAssert.DoesNotContain("secret", stopped, "Nor does the sentence after Cancel show it");
        Assert.AreEqual(0, _log.Count, "Nothing is logged");
    }

    [Test]
    public void TroubleAsking_LetsTheCommitGoOnAndNamesTheFileInTheLog()
    {
        CommitGuard.Ask = (question, push) => { throw new InvalidOperationException("no window"); };
        Assert.IsNull(CommitGuard.Check(false, Git(Diff("Assets/Rules.md", NoteText))), "A question that cannot be shown does not block the commit");
        Assert.AreEqual(1, _log.Count, "One line is logged");
        StringAssert.Contains("Assets/Rules.md", _log[0], "It names the file, so the user can still look");
        StringAssert.DoesNotContain("qualify", _log[0], "Without the note's text");
    }

    // ---- a push works on a background thread ----

    [Test]
    public void FromABackgroundThread_TheQuestionIsAskedOnTheMainThread()
    {
        int asker = -1;
        CommitGuard.Ask = (question, push) =>
        {
            asker = Thread.CurrentThread.ManagedThreadId;
            _questions.Add(question);
            return false;
        };
        string stopped = null;
        Func<Action<TextReader>, bool> git = Git(Diff("Assets/Rules.md", NoteText));
        var worker = new Thread(() => stopped = CommitGuard.Check(true, git)) { IsBackground = true };
        worker.Start();

        // What the Editor's own loop does while a push is waiting for the answer.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (worker.IsAlive && watch.ElapsedMilliseconds < 10000)
        {
            MainThreadDispatcher.Pump();
            Thread.Sleep(1);
        }

        Assert.IsFalse(worker.IsAlive, "The push got its answer");
        Assert.AreEqual(Thread.CurrentThread.ManagedThreadId, asker, "The question was asked on Unity's main thread");
        Assert.IsNotNull(stopped, "And Cancel stopped the push");
    }

    // ---- with a real git ----

    /// <summary>A new git repository in a temporary folder, or the test is skipped where git is not installed.</summary>
    private string NewRepository()
    {
        _temp = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        if (!GitIntegration.RunGit(_temp, "--version").ok) Assert.Ignore("git is not installed here.");
        Assert.IsTrue(GitIntegration.RunGit(_temp, "init").ok, "git init works in a temporary folder");
        return _temp;
    }

    [Test]
    public void RealGit_AStagedCopyOfARecalledNoteIsFound()
    {
        string repo = NewRepository();
        Directory.CreateDirectory(Path.Combine(repo, "Assets", "My Docs"));
        // The note is wrapped over two lines and decorated, as an AI would write it into a Markdown file.
        File.WriteAllText(Path.Combine(repo, "Assets", "My Docs", "Team rules.md"),
            "# Rules\n\n- **Always** qualify the Unity `debug` class in files\n  that import system diagnostics.\n");
        File.WriteAllText(Path.Combine(repo, "Assets", "Other.txt"), "Nothing private in here at all, just eight or more plain words.\n");
        Assert.IsTrue(GitIntegration.RunGit(repo, "add", "-A").ok, "git add works");

        string stopped = GitIntegration.CheckStaged(repo, false);

        Assert.AreEqual(1, _questions.Count, "The user is asked once");
        StringAssert.Contains("Assets/My Docs/Team rules.md", _questions[0], "The question names the file, spaces and all");
        StringAssert.DoesNotContain("Other.txt", _questions[0], "And only that file");
        Assert.IsNotNull(stopped, "Cancel stops the commit");
        Assert.AreEqual(0, _log.Count, "The guard had no trouble reading what git wrote");
    }

    [Test]
    public void RealGit_NothingPrivateStagedMeansNoQuestion()
    {
        string repo = NewRepository();
        File.WriteAllText(Path.Combine(repo, "Readme.txt"), "A project file with ordinary words in it and nothing else.\n");
        Assert.IsTrue(GitIntegration.RunGit(repo, "add", "-A").ok, "git add works");

        Assert.IsNull(GitIntegration.CheckStaged(repo, false), "The commit goes on");
        Assert.AreEqual(0, _questions.Count, "Nobody is asked");
        Assert.AreEqual(0, _log.Count, "And nothing is logged");
    }

    [Test]
    public void RealGit_CommitsNotYetPushedAreCheckedBeforeAPush()
    {
        string repo = NewRepository();
        string[] identity = { "-c", "user.name=Agen-Link test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false" };
        File.WriteAllText(Path.Combine(repo, "Notes.md"), NoteText + "\n");
        Assert.IsTrue(GitIntegration.RunGit(repo, "add", "-A").ok, "git add works");
        var first = new List<string>(identity) { "commit", "-m", "first" };
        if (!GitIntegration.RunGit(repo, first.ToArray()).ok) Assert.Ignore("This git cannot commit in a temporary folder.");
        File.WriteAllText(Path.Combine(repo, "Later.txt"), "A later change with nothing private in it at all.\n");
        Assert.IsTrue(GitIntegration.RunGit(repo, "add", "-A").ok, "git add works again");
        var second = new List<string>(identity) { "commit", "-m", "second" };
        Assert.IsTrue(GitIntegration.RunGit(repo, second.ToArray()).ok, "The second commit is made");

        string stopped = GitIntegration.CheckOutgoing(repo, "HEAD", false);

        Assert.AreEqual(1, _questions.Count, "The user is asked once, although the copy is not in the newest commit");
        StringAssert.Contains("Notes.md", _questions[0], "The question names the file");
        StringAssert.Contains("Push anyway?", _questions[0], "It asks about the push");
        Assert.IsNotNull(stopped, "Cancel stops the push");
    }

    // ---- pushing to another repository than before: what the old one has says nothing about the new one ----

    private string _work, _old, _new;

    /// <summary>A project folder and two empty repositories to push to, all in one temporary folder.</summary>
    private void NewProjectWithTwoRemotes()
    {
        _temp = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        _work = Path.Combine(_temp, "work");
        _old = Path.Combine(_temp, "old.git");
        _new = Path.Combine(_temp, "new.git");
        Directory.CreateDirectory(_work);
        if (!GitIntegration.RunGit(_temp, "--version").ok) Assert.Ignore("git is not installed here.");
        MustRun(_temp, "init", "--bare", _old);
        MustRun(_temp, "init", "--bare", _new);
        MustRun(_work, "init");
        MustRun(_work, "symbolic-ref", "HEAD", "refs/heads/main");
    }

    private static string MustRun(string folder, params string[] args)
    {
        GitIntegration.Result r = GitIntegration.RunGit(folder, args);
        Assert.IsTrue(r.ok, "git " + args[0] + " works in a temporary folder: " + r.Message);
        return r.stdout.Trim();
    }

    private void CommitFile(string name, string text)
    {
        File.WriteAllText(Path.Combine(_work, name), text + "\n");
        MustRun(_work, "add", "-A");
        MustRun(_work, "-c", "user.name=Agen-Link test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false",
            "commit", "-m", "Add " + name);
    }

    [Test]
    public void RealGit_APushToAnotherRepositoryIsCheckedFromTheFirstCommitOn()
    {
        NewProjectWithTwoRemotes();
        CommitFile("Notes.md", NoteText);
        MustRun(_work, "remote", "add", "origin", _old);
        MustRun(_work, "push", "-u", "origin", "main");   // the AI pushed it by itself, so nobody was asked

        GitIntegration.Result push = GitIntegration.Push(_work, _new, "main");
        Assert.AreEqual(1, _questions.Count, "The new repository gets every commit, so the user is asked although the old one had them all");
        StringAssert.Contains("Notes.md", _questions[0], "The question names the file");
        Assert.IsTrue(push.cancelled, "Cancel stops the push");
        Assert.AreEqual("", MustRun(_new, "for-each-ref"), "Nothing arrived in the new repository");
        Assert.AreEqual(_old, MustRun(_work, "config", "--get", "remote.origin.url"), "A stopped push leaves the address as it was");

        GitIntegration.Push(_work, _new, "main");
        Assert.AreEqual(2, _questions.Count, "Trying again asks again");

        _answer = true;
        push = GitIntegration.Push(_work, _new, "main");
        Assert.IsTrue(push.ok, "The user's yes lets the push go on: " + push.Message);
        StringAssert.Contains("refs/heads/main", MustRun(_new, "for-each-ref"), "The branch is in the new repository");

        CommitFile("Later.txt", "A later change with nothing private in it at all.");
        Assert.IsTrue(GitIntegration.Push(_work, _new, "main").ok, "The next push to the same repository works");
        Assert.AreEqual(3, _questions.Count, "What that repository already has is not asked about once more");
    }

    [Test]
    public void RealGit_BranchesOfTheOldRepositoryAreForgottenWithItsAddress()
    {
        NewProjectWithTwoRemotes();
        CommitFile("Readme.txt", "A project file with ordinary words in it and nothing else.");
        MustRun(_work, "remote", "add", "origin", _old);
        MustRun(_work, "push", "-u", "origin", "main");
        MustRun(_work, "remote", "set-head", "origin", "main");   // what a clone has too: a name that points at a branch
        MustRun(_work, "checkout", "-b", "ai/feature");
        CommitFile("Notes.md", NoteText);
        MustRun(_work, "push", "-u", "origin", "ai/feature");     // the AI's own branch, in the old repository only
        MustRun(_work, "checkout", "main");

        Assert.IsTrue(GitIntegration.Push(_work, _new, "main").ok, "The branch without private text is pushed to the new repository");
        Assert.AreEqual(0, _questions.Count, "There is nothing to ask about it");
        Assert.AreEqual("refs/remotes/origin/main", MustRun(_work, "for-each-ref", "--format=%(refname)", "refs/remotes/origin/"),
            "Only what the new repository really has is remembered");

        MustRun(_work, "merge", "--ff-only", "ai/feature");
        Assert.IsTrue(GitIntegration.Push(_work, _new, "main").cancelled, "The second push would bring the AI's commit to the new repository");
        Assert.AreEqual(1, _questions.Count, "So the user is asked");
    }

    [Test]
    public void RealGit_LinkingAnotherRepositoryForgetsTheOldOnesBranchesEvenWhenItCannotBeReached()
    {
        NewProjectWithTwoRemotes();
        CommitFile("Notes.md", NoteText);
        MustRun(_work, "remote", "add", "origin", _old);
        MustRun(_work, "push", "-u", "origin", "main");

        string missing = Path.Combine(_temp, "nowhere.git");
        GitIntegration.Link(_work, missing, "main");
        Assert.AreEqual("", MustRun(_work, "for-each-ref", "refs/remotes/origin/"), "Nothing is known about a repository that could not be read");

        MustRun(_temp, "init", "--bare", missing);
        Assert.IsTrue(GitIntegration.Push(_work, missing, "main").cancelled, "The first push to the linked repository is stopped");
        Assert.AreEqual(1, _questions.Count, "Because the user was asked");
    }

    [Test]
    public void RealGit_LinkingTheSameRepositoryAgainKeepsWhatIsKnown()
    {
        NewProjectWithTwoRemotes();
        CommitFile("Notes.md", NoteText);
        _answer = true;
        Assert.IsTrue(GitIntegration.Push(_work, _old, "main").ok, "The first push");
        Assert.AreEqual(1, _questions.Count, "Asked once");

        Assert.AreEqual(GitIntegration.LinkOutcome.LinkedClean, GitIntegration.Link(_work, _old, "main"), "Both sides are equal");
        Assert.AreEqual("refs/remotes/origin/main", MustRun(_work, "for-each-ref", "--format=%(refname)", "refs/remotes/origin/"),
            "The branch is still known");
        Assert.IsTrue(GitIntegration.Push(_work, _old, "main").ok, "Nothing new to push");
        Assert.AreEqual(1, _questions.Count, "And nothing to ask");
    }

    [TestCase("https://github.com/Team/Game.git", "https://github.com/team/game", ExpectedResult = true)]
    [TestCase("https://github.com/team/game/", "https://github.com/team/game.git", ExpectedResult = true)]
    [TestCase("https://github.com/team/game.git", "https://github.com/team/game2.git", ExpectedResult = false)]
    [TestCase("https://github.com/team/game.git", "https://github.com/other/game.git", ExpectedResult = false)]
    [TestCase("", "https://github.com/team/game.git", ExpectedResult = false)]
    [TestCase(null, "https://github.com/team/game.git", ExpectedResult = false)]
    public bool SameAddress_IsTrueOnlyForTheSameRepository(string a, string b)
    {
        return GitIntegration.SameAddress(a, b);
    }

    // ---- linking an existing repository makes the first commit too ----

    [Test]
    public void Linking_SaysSoWhenTheUserStoppedTheFirstCommit()
    {
        string plain = GitIntegration.LinkMessage(GitIntegration.LinkOutcome.LinkedClean, null);
        StringAssert.StartsWith("Linked.", plain, "Without a stopped commit the message is the usual one");

        const string stopped = "Cancelled. Nothing was committed. Text from your private memory is in: Notes.md.";
        string told = GitIntegration.LinkMessage(GitIntegration.LinkOutcome.LinkedClean, stopped);
        StringAssert.StartsWith(plain, told, "The link itself still worked");
        StringAssert.EndsWith(stopped, told, "The user reads that the first commit was not made, and why");
    }
}
