using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AgenLink.UserMemory;
using NUnit.Framework;

/// <summary>
/// Finding out whether a project lives in a git repository that other people can reach.
/// Every test builds real folders in its own temporary folder. The git program is never used.
/// </summary>
public class SharedProjectTests
{
    private const string LocalConfig =
        "[core]\n\trepositoryformatversion = 0\n\tbare = false\n[branch \"main\"]\n\tremote = origin\n\tmerge = refs/heads/main\n";
    private const string RemoteConfig =
        "[core]\n\trepositoryformatversion = 0\n[remote \"origin\"]\n\turl = ../elsewhere.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n";

    private string _root;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string Folder(params string[] parts)
    {
        string path = _root;
        foreach (string part in parts) path = Path.Combine(path, part);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    /// <summary>A folder with a .git folder inside that holds the given config.</summary>
    private string Repo(string name, string config)
    {
        string repo = Folder(name);
        Directory.CreateDirectory(Path.Combine(repo, ".git"));
        if (config != null) Write(Path.Combine(repo, ".git", "config"), config);
        return repo;
    }

    private static void AssertSameFolder(string expected, string actual)
    {
        Assert.IsNotNull(actual, "The folder must be given.");
        string a = Path.GetFullPath(expected).TrimEnd('\\', '/');
        string b = actual.TrimEnd('\\', '/');
        Assert.IsTrue(string.Equals(a, b, StringComparison.OrdinalIgnoreCase), "The git folder must be the folder that holds .git. Expected " + a + " but was " + b);
    }

    private static void AssertNotARepo(SharedInfo info)
    {
        Assert.IsNotNull(info, "There is always an answer.");
        Assert.IsFalse(info.IsGitRepo, "No .git was in reach.");
        Assert.IsFalse(info.HasRemote, "Without a repository there is no remote.");
        Assert.AreEqual("", info.GitFolder, "Without a repository there is no git folder.");
    }

    /// <summary>The real disk, but nothing outside one folder is there. So a test never depends on what lies above the temp folder.</summary>
    private sealed class Fenced : GitFiles
    {
        private readonly string _inside;
        public readonly List<string> Touched = new List<string>();
        public Fenced(string inside) { _inside = Path.GetFullPath(inside).TrimEnd('\\', '/') + "\\"; }
        private bool Inside(string path)
        {
            Touched.Add(path);
            return (path.TrimEnd('\\', '/') + "\\").StartsWith(_inside, StringComparison.OrdinalIgnoreCase);
        }
        public override bool FolderExists(string path) { return Inside(path) && base.FolderExists(path); }
        public override bool FileExists(string path) { return Inside(path) && base.FileExists(path); }
        public override bool HasEntries(string folder) { return Inside(folder) && base.HasEntries(folder); }
        public override bool IsLink(string path) { return Inside(path) && base.IsLink(path); }
        public override Stream OpenRead(string path)
        {
            if (!Inside(path)) throw new FileNotFoundException();
            return base.OpenRead(path);
        }
    }

    /// <summary>A disk that only exists in memory: a path and the text of the file there. No call ever reaches the real disk or a network.</summary>
    private sealed class Fake : GitFiles
    {
        public readonly Dictionary<string, string> FilesByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Touched = new List<string>();
        /// <summary>The entries that are links. What a link leads to is whatever FilesByPath holds below it.</summary>
        public readonly HashSet<string> Links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Every path of a call that goes where a link leads. Asking whether an entry is a link is not one of them.</summary>
        public readonly List<string> Followed = new List<string>();
        public bool Throws;
        private string Seen(string path)
        {
            Followed.Add(path);
            return Asked(path);
        }
        private string Asked(string path)
        {
            Touched.Add(path);
            if (Throws) throw new IOException("the disk is gone");
            return path.Replace('/', '\\').TrimEnd('\\');
        }
        public override bool IsLink(string path) { return Links.Contains(Asked(path)); }
        public override bool FileExists(string path) { return FilesByPath.ContainsKey(Seen(path)); }
        public override bool FolderExists(string path)
        {
            string prefix = Seen(path) + "\\";
            foreach (string file in FilesByPath.Keys)
                if (file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        public override bool HasEntries(string folder) { return FolderExists(folder); }
        public override Stream OpenRead(string path)
        {
            string text;
            if (!FilesByPath.TryGetValue(Seen(path), out text)) throw new FileNotFoundException();
            return new MemoryStream(Encoding.UTF8.GetBytes(text));
        }
    }

    private static void AssertCareful(SharedInfo info, string why)
    {
        Assert.IsTrue(info.IsGitRepo, why);
        Assert.IsTrue(info.HasRemote, why);
    }

    [Test]
    public void Detect_NoGitAnywhere()
    {
        var files = new Fenced(_root);
        AssertNotARepo(SharedProject.Detect(Folder("1", "2", "3", "4", "5", "6", "7"), files));
        Assert.IsTrue(files.Touched.Exists(p => Path.GetFullPath(p).Length < _root.Length), "The search must go on above the project, up to the top of the drive.");
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("D:\\bad|name<>\\project")]
    public void Detect_NothingUsableIsNotARepoAndDoesNotThrow(string folder)
    {
        Assert.DoesNotThrow(() => SharedProject.Detect(folder), "Bad input must never throw.");
        AssertNotARepo(SharedProject.Detect(folder, new Fenced(_root)));
    }

    // ---------------------------------------------------------------- never to another computer

    private const string Share = "\\\\localhost\\agenlink-test";
    private const string Local = "C:\\work\\Game";

    private static IEnumerable<string> PathsToAnotherComputer()
    {
        yield return "\\\\other-pc\\share\\repo.git";
        yield return "//other-pc/share/repo.git";
        yield return "\\/other-pc/share/repo.git";
        yield return "/\\other-pc\\share\\repo.git";
        yield return "\\\\?\\UNC\\other-pc\\share\\repo.git";
        yield return "\\\\.\\UNC\\other-pc\\share\\repo.git";
        yield return "//?/C:/elsewhere/repo.git";
        yield return "\\\\.\\C:\\elsewhere\\repo.git";
        yield return "\\??\\UNC\\other-pc\\share\\repo.git";
        yield return "\\\\\\other-pc\\share\\repo.git";
        yield return "\\\\other-pc";
        yield return "\\\\localhost\\another-share\\repo.git";
    }

    private static bool LeadsAway(string path)
    {
        string p = path.Replace('/', '\\');
        return p.StartsWith("\\\\", StringComparison.Ordinal) || p.Contains("other-pc") || p.Contains("elsewhere") || p.Contains("another-share");
    }

    [TestCaseSource("PathsToAnotherComputer")]
    public void Detect_GitFileThatPointsToAnotherComputerIsNotFollowed(string target)
    {
        var files = new Fake();
        files.FilesByPath[Local + "\\.git"] = "gitdir: " + target + "\n";
        SharedInfo info = SharedProject.Detect(Local, files);
        AssertCareful(info, "A .git file that points to another computer gives the careful answer.");
        AssertSameFolder(Local, info.GitFolder);
        Assert.IsFalse(files.Touched.Exists(LeadsAway), "No file call may be made on a path to another computer.");
    }

    [TestCaseSource("PathsToAnotherComputer")]
    public void Detect_CommonDirThatPointsToAnotherComputerIsNotFollowed(string target)
    {
        var files = new Fake();
        files.FilesByPath[Local + "\\.git"] = "gitdir: C:/work/store/wt\n";
        files.FilesByPath["C:\\work\\store\\wt\\commondir"] = target + "\n";
        files.FilesByPath["C:\\work\\store\\wt\\config"] = LocalConfig;
        AssertCareful(SharedProject.Detect(Local, files), "A commondir file that points to another computer gives the careful answer.");
        Assert.IsFalse(files.Touched.Exists(LeadsAway), "No file call may be made on a path to another computer.");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Detect_ProjectOnAShareMayUseItsOwnShare(bool relative)
    {
        var files = new Fake();
        string project = Share + "\\games\\Game";
        files.FilesByPath[project + "\\.git"] = "gitdir: " + (relative ? "../store/wt" : Share.Replace('\\', '/') + "/games/store/wt") + "\n";
        files.FilesByPath[Share + "\\games\\store\\wt\\commondir"] = relative ? "..\n" : Share + "\\games\\store\n";
        files.FilesByPath[Share + "\\games\\store\\config"] = LocalConfig;
        SharedInfo info = SharedProject.Detect(project, files);
        Assert.IsTrue(info.IsGitRepo);
        Assert.IsFalse(info.HasRemote, "A project that lives on a share may be read on that same share.");

        files.FilesByPath[project + "\\.git"] = "gitdir: \\\\localhost\\another-share\\wt\n";
        AssertCareful(SharedProject.Detect(project, files), "Another share of the same server is still another place.");
        Assert.IsFalse(files.Touched.Exists(p => p.Contains("another-share")), "No file call may be made on the other share.");
    }

    [Test]
    public void IsElsewhere_Table()
    {
        Assert.IsFalse(SharedProject.IsElsewhere("C:\\repo\\.git", Local), "A drive path is on this computer.");
        Assert.IsFalse(SharedProject.IsElsewhere("\\repo\\.git", Local), "One slash is the current drive.");
        Assert.IsFalse(SharedProject.IsElsewhere("../.git/modules/sub", Local), "A relative path stays where the project is.");
        Assert.IsTrue(SharedProject.IsElsewhere(Share + "\\x", Local), "A share is another computer for a project on a drive.");
        Assert.IsFalse(SharedProject.IsElsewhere("//LOCALHOST/AgenLink-Test/x", Share + "\\Game"), "The project's own share, in any spelling.");
        Assert.IsTrue(SharedProject.IsElsewhere("\\\\?\\UNC\\localhost\\agenlink-test\\x", Share + "\\Game"), "A device form is never followed.");
    }

    // ---------------------------------------------------------------- never through a link

    private const string Store = "C:\\work\\store";
    private const string MainGit = "C:\\work\\main\\.git";

    /// <summary>A project whose .git is a file, as a worktree has it: the git folder is in a store, the config in the main repository.</summary>
    private static Fake Worktree()
    {
        var files = new Fake();
        files.FilesByPath[Local + "\\.git"] = "gitdir: C:/work/store/wt\n";
        files.FilesByPath[Store + "\\wt\\commondir"] = "C:/work/main/.git\n";
        files.FilesByPath[MainGit + "\\config"] = LocalConfig;
        return files;
    }

    private static void AssertNotFollowed(Fake files, string link)
    {
        string start = link + "\\";
        Assert.IsFalse(files.Followed.Exists(p => (p.Replace('/', '\\').TrimEnd('\\') + "\\").StartsWith(start, StringComparison.OrdinalIgnoreCase)),
            "No file call may go to a link or through it: it may lead to another computer.");
    }

    [Test]
    public void Detect_ARepositoryWithoutLinksIsStillReadAsBefore()
    {
        SharedInfo info = SharedProject.Detect(Local, Worktree());
        Assert.IsTrue(info.IsGitRepo);
        Assert.IsFalse(info.HasRemote, "With no link anywhere the config is read and it names no remote.");

        var plain = new Fake();
        plain.FilesByPath[Local + "\\.git\\config"] = LocalConfig;
        info = SharedProject.Detect(Local, plain);
        Assert.IsTrue(info.IsGitRepo);
        Assert.IsFalse(info.HasRemote, "The same for a plain .git folder.");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Detect_ALinkAsTheGitFolderIsNotFollowed(bool gitIsAFile)
    {
        var files = new Fake();
        if (gitIsAFile) files.FilesByPath[Local + "\\.git"] = "gitdir: C:/work/store/wt\n";
        else files.FilesByPath[Local + "\\.git\\config"] = LocalConfig;   // what lies behind the link says "no remote"
        files.Links.Add(Local + "\\.git");
        SharedInfo info = SharedProject.Detect(Local, files);
        AssertCareful(info, "A .git that is a link may lead to another computer, so the project counts as shared.");
        AssertSameFolder(Local, info.GitFolder);
        AssertNotFollowed(files, Local + "\\.git");
    }

    [TestCase("config")]
    [TestCase("remotes")]
    [TestCase("branches")]
    public void Detect_ALinkInsideTheGitFolderIsNotFollowed(string name)
    {
        var files = new Fake();
        files.FilesByPath[Local + "\\.git\\HEAD"] = "ref: refs/heads/main\n";
        files.FilesByPath[Local + "\\.git\\config"] = LocalConfig;
        string link = Local + "\\.git\\" + name;
        files.Links.Add(link);
        SharedInfo info = SharedProject.Detect(Local, files);
        AssertCareful(info, "A link in the git folder is not followed, so the project counts as shared.");
        AssertSameFolder(Local, info.GitFolder);
        AssertNotFollowed(files, link);
    }

    [TestCase(Store)]                        // a folder on the way to the git folder
    [TestCase(Store + "\\wt")]               // the git folder that the .git file names
    [TestCase(Store + "\\wt\\commondir")]    // the file that names the common folder
    [TestCase("C:\\work\\main")]             // a folder on the way to the common folder
    [TestCase(MainGit)]                      // the common folder
    [TestCase(MainGit + "\\config")]         // the config file
    [TestCase(MainGit + "\\remotes")]
    [TestCase(MainGit + "\\branches")]
    public void Detect_ALinkOnTheWayToTheConfigIsNotFollowed(string link)
    {
        Fake files = Worktree();
        files.Links.Add(link);
        SharedInfo info = SharedProject.Detect(Local, files);
        AssertCareful(info, "A link on the way to the config is not followed, so the project counts as shared.");
        AssertSameFolder(Local, info.GitFolder);
        AssertNotFollowed(files, link);
    }

    [Test]
    public void Detect_ALinkInsideTheProjectIsNotFollowed()
    {
        var files = new Fake();
        files.FilesByPath[Local + "\\.git"] = "gitdir: tools/store/wt\n";
        files.FilesByPath[Local + "\\tools\\store\\wt\\config"] = LocalConfig;
        Assert.IsFalse(SharedProject.Detect(Local, files).HasRemote, "Without a link this git folder is read.");
        files.Followed.Clear();
        files.Links.Add(Local + "\\tools\\store");
        AssertCareful(SharedProject.Detect(Local, files), "A link below the project folder came with the project and is not followed.");
        AssertNotFollowed(files, Local + "\\tools\\store");
    }

    [TestCase("C:\\work")]
    [TestCase(Local)]
    public void Detect_AProjectThatSitsBehindALinkIsStillRead(string link)
    {
        Fake files = Worktree();
        files.FilesByPath[Store + "\\wt\\commondir"] = "..\n";
        files.FilesByPath[Store + "\\config"] = LocalConfig;
        files.Links.Add(link);   // a cloud folder, for one: the user opened the project there
        SharedInfo info = SharedProject.Detect(Local, files);
        Assert.IsTrue(info.IsGitRepo);
        Assert.IsFalse(info.HasRemote, "The folders that lead to the project itself may be links.");

        var plain = new Fake();
        plain.FilesByPath[Local + "\\.git\\config"] = LocalConfig;
        plain.Links.Add(link);
        Assert.IsFalse(SharedProject.Detect(Local, plain).HasRemote, "The same for a plain .git folder.");
    }

    [Test]
    public void Detect_AnEntryThatIsNotThereIsNoLink()
    {
        string missing = Path.Combine(_root, "nothing-here", "config");
        Assert.IsFalse(GitFiles.Real.IsLink(missing), "A file that is not there is no link.");
        Assert.IsFalse(GitFiles.Real.IsLink(Path.Combine(_root, "nothing")), "A folder that is not there is no link.");
        Assert.IsFalse(GitFiles.Real.IsLink(_root), "An ordinary folder is no link.");
        Write(Path.Combine(_root, "plain.txt"), "x");
        Assert.IsFalse(GitFiles.Real.IsLink(Path.Combine(_root, "plain.txt")), "An ordinary file is no link.");
    }

    // ---------------------------------------------------------------- the search goes to the top

    [Test]
    public void Detect_PlainRepoWithoutRemote()
    {
        string repo = Repo("game", LocalConfig);
        SharedInfo info = SharedProject.Detect(repo);
        Assert.IsTrue(info.IsGitRepo, "The folder holds a .git folder.");
        Assert.IsFalse(info.HasRemote, "A branch that names a remote is not a remote section.");
        AssertSameFolder(repo, info.GitFolder);
    }

    [Test]
    public void Detect_RepoWithRemote()
    {
        string repo = Repo("game", RemoteConfig);
        SharedInfo info = SharedProject.Detect(repo);
        Assert.IsTrue(info.IsGitRepo, "The folder holds a .git folder.");
        Assert.IsTrue(info.HasRemote, "The config has a remote section.");
        AssertSameFolder(repo, info.GitFolder);
    }

    [Test]
    public void Detect_GitThreeLevelsUp()
    {
        string repo = Repo("repo", RemoteConfig);
        string project = Folder("repo", "games", "mobile", "MyGame");
        SharedInfo info = SharedProject.Detect(project);
        Assert.IsTrue(info.IsGitRepo, "A .git three folders up counts.");
        Assert.IsTrue(info.HasRemote);
        AssertSameFolder(repo, info.GitFolder);
    }

    [Test]
    public void Detect_TheNearestGitWins()
    {
        Repo("outer", RemoteConfig);
        string inner = Folder("outer", "inner");
        Directory.CreateDirectory(Path.Combine(inner, ".git"));
        Write(Path.Combine(inner, ".git", "config"), LocalConfig);
        SharedInfo info = SharedProject.Detect(Folder("outer", "inner", "Assets"));
        Assert.IsFalse(info.HasRemote, "The repository closest to the project is the one that counts.");
        AssertSameFolder(inner, info.GitFolder);
    }

    [Test]
    public void Detect_GitSixLevelsUpIsFound()
    {
        string repo = Repo("repo", RemoteConfig);
        SharedInfo info = SharedProject.Detect(Folder("repo", "1", "2", "3", "4", "5", "6"));
        Assert.IsTrue(info.IsGitRepo, "Six parents are searched.");
        AssertSameFolder(repo, info.GitFolder);
    }

    [Test]
    public void Detect_GitSixLevelsUpIsFoundWithASlashAtTheEnd()
    {
        string repo = Repo("repo", RemoteConfig);
        string project = Folder("repo", "1", "2", "3", "4", "5", "6") + Path.DirectorySeparatorChar;
        SharedInfo info = SharedProject.Detect(project);
        Assert.IsTrue(info.IsGitRepo, "A slash at the end must not use up one of the six parents.");
        AssertSameFolder(repo, info.GitFolder);
    }

    [TestCase(7)]
    [TestCase(12)]
    public void Detect_GitManyLevelsUpIsFound(int levels)
    {
        string repo = Repo("repo", RemoteConfig);
        var parts = new List<string> { "repo" };
        for (int i = 1; i <= levels; i++) parts.Add("f" + i);
        SharedInfo info = SharedProject.Detect(Folder(parts.ToArray()));
        Assert.IsTrue(info.IsGitRepo, "The search goes up to the top of the drive, as git itself does.");
        Assert.IsTrue(info.HasRemote);
        AssertSameFolder(repo, info.GitFolder);
    }

    private static string Deep(int levels)
    {
        var sb = new StringBuilder("C:");
        for (int i = 0; i < levels; i++) sb.Append("\\a");
        return sb.ToString();
    }

    [Test]
    public void Detect_ASearchThatStopsBeforeTheTopGivesTheCarefulAnswer()
    {
        var files = new Fake();
        AssertNotARepo(SharedProject.Detect(Deep(SharedProject.MaxParents), files));
        Assert.AreEqual(2 * (SharedProject.MaxParents + 1), files.Followed.Count,"Every folder up to the top is looked at once.");

        SharedInfo info = SharedProject.Detect(Deep(SharedProject.MaxParents + 5), new Fake());
        AssertCareful(info, "When the search stops before the top of the drive, nothing is known, so the project counts as shared.");
        Assert.AreEqual("", info.GitFolder);
    }

    [Test]
    public void Detect_AnErrorDuringTheSearchGivesTheCarefulAnswer()
    {
        AssertCareful(SharedProject.Detect(Local, new Fake { Throws = true }), "A search that fails must not say that the project is private.");
    }

    [Test]
    public void Detect_ConfigWithOldMacLineEndsIsStillRead()
    {
        string repo = Repo("game", "[core]\r\tbare = false\r[remote \"origin\"]\r\turl = x\r");
        Assert.IsTrue(SharedProject.Detect(repo).HasRemote, "A remote section must not hide behind a line end of another kind.");
    }

    [Test]
    public void Detect_ProjectFolderThatDoesNotExistYet()
    {
        string repo = Repo("repo", RemoteConfig);
        SharedInfo info = SharedProject.Detect(Path.Combine(repo, "not", "made", "yet"));
        Assert.IsTrue(info.IsGitRepo, "The search goes by the path, so a missing folder is no problem.");
        AssertSameFolder(repo, info.GitFolder);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Detect_WorktreeFileFollowsCommonDir(bool mainHasRemote)
    {
        // main/.git is the real repository. worktree/.git is a file that points into it, as "git worktree add" makes it.
        string main = Repo("main", mainHasRemote ? RemoteConfig : LocalConfig);
        string gitDir = Path.Combine(main, ".git", "worktrees", "feature");
        Write(Path.Combine(gitDir, "commondir"), "../..\n");
        // A decoy: the config beside "commondir" says the opposite and must not be read.
        Write(Path.Combine(gitDir, "config"), mainHasRemote ? LocalConfig : RemoteConfig);
        string worktree = Folder("worktree");
        Write(Path.Combine(worktree, ".git"), "gitdir: " + gitDir.Replace('\\', '/') + "\n");

        SharedInfo info = SharedProject.Detect(Folder("worktree", "MyGame"));
        Assert.IsTrue(info.IsGitRepo, "A .git file counts as a repository.");
        Assert.AreEqual(mainHasRemote, info.HasRemote, "The config of the main repository decides.");
        AssertSameFolder(worktree, info.GitFolder);
    }

    [Test]
    public void Detect_CommonDirMayBeAFullPath()
    {
        string main = Repo("main", RemoteConfig);
        string gitDir = Folder("elsewhere", "feature");
        Write(Path.Combine(gitDir, "commondir"), Path.Combine(main, ".git") + "\r\n");
        string worktree = Folder("worktree");
        Write(Path.Combine(worktree, ".git"), "gitdir: " + gitDir + "\r\n");
        Assert.IsTrue(SharedProject.Detect(worktree).HasRemote, "A full path in commondir is followed.");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Detect_GitFileWithARelativePath(bool hasRemote)
    {
        // As a submodule has it: the path counts from the folder that holds the .git file, and there is no commondir.
        Write(Path.Combine(Folder("super", ".git", "modules", "sub"), "config"), hasRemote ? RemoteConfig : LocalConfig);
        string sub = Folder("super", "sub");
        Write(Path.Combine(sub, ".git"), "gitdir: ../.git/modules/sub\n");
        SharedInfo info = SharedProject.Detect(sub);
        Assert.IsTrue(info.IsGitRepo, "A .git file counts as a repository.");
        Assert.AreEqual(hasRemote, info.HasRemote, "The config in the folder the file points to decides.");
        AssertSameFolder(sub, info.GitFolder);
    }

    [Test]
    public void Detect_MissingConfigGivesTheCarefulAnswer()
    {
        string repo = Repo("game", null);
        SharedInfo info = SharedProject.Detect(repo);
        Assert.IsTrue(info.IsGitRepo, "The .git folder is there.");
        Assert.IsTrue(info.HasRemote, "When the config cannot be read, the project counts as shared.");
        AssertSameFolder(repo, info.GitFolder);
    }

    [Test]
    public void Detect_UnreadableConfigGivesTheCarefulAnswer()
    {
        string repo = Repo("game", LocalConfig);
        using (new FileStream(Path.Combine(repo, ".git", "config"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            SharedInfo info = SharedProject.Detect(repo);
            Assert.IsTrue(info.IsGitRepo, "The .git folder is there.");
            Assert.IsTrue(info.HasRemote, "When another program holds the config, the project counts as shared.");
        }
        Assert.IsFalse(SharedProject.Detect(repo).HasRemote, "Once the config can be read again, it decides.");
    }

    [TestCase("")]
    [TestCase("this is not a git file\n")]
    [TestCase("gitdir:\n")]
    [TestCase("gitdir: ../no/such/folder\n")]
    [TestCase("gitdir: bad|name<>\n")]
    public void Detect_BrokenGitFileGivesTheCarefulAnswer(string content)
    {
        string project = Folder("game");
        Write(Path.Combine(project, ".git"), content);
        SharedInfo info = SharedProject.Detect(project);
        Assert.IsTrue(info.IsGitRepo, "A .git file is there.");
        Assert.IsTrue(info.HasRemote, "When the config cannot be found, the project counts as shared.");
        AssertSameFolder(project, info.GitFolder);
    }

    [Test]
    public void Detect_EmptyCommonDirGivesTheCarefulAnswer()
    {
        string gitDir = Folder("elsewhere", "feature");
        Write(Path.Combine(gitDir, "commondir"), "\n");
        Write(Path.Combine(gitDir, "config"), LocalConfig);
        string worktree = Folder("worktree");
        Write(Path.Combine(worktree, ".git"), "gitdir: " + gitDir + "\n");
        Assert.IsTrue(SharedProject.Detect(worktree).HasRemote, "A commondir file that names nothing means the config cannot be found.");
    }

    [TestCase("[remote \"origin\"]")]
    [TestCase("[REMOTE \"Origin\"]")]
    [TestCase("[Remote \"upstream\"]")]
    [TestCase("   [ remote   \"origin\" ]")]
    [TestCase("\t[remote\t\"a b\"]")]
    [TestCase("[remote\"origin\"]")]
    [TestCase("[remote.origin]")]
    [TestCase("[remote \"origin\"] url = x")]
    [TestCase("[svn-remote \"svn\"]")]
    public void Detect_RemoteSectionInAnySpelling(string line)
    {
        string unix = Repo("unix", "[core]\n\tbare = false\n" + line + "\n\turl = x\n");
        Assert.IsTrue(SharedProject.Detect(unix).HasRemote, "This line starts a remote section.");
        string windows = Repo("windows", "\uFEFF" + line + "\r\n\turl = x\r\n[core]\r\n\tbare = false\r\n");
        Assert.IsTrue(SharedProject.Detect(windows).HasRemote, "Windows line ends and a byte order mark must not hide the section.");
    }

    [TestCase("# [remote \"origin\"]")]
    [TestCase("; [remote \"origin\"]")]
    [TestCase("[remotes \"origin\"]")]
    [TestCase("[remote]")]
    [TestCase("[branch \"remote\"]")]
    [TestCase("\tremote = origin")]
    [TestCase("[url \"remote\"]")]
    [TestCase("remote \"origin\"]")]
    public void Detect_LinesThatAreNotARemoteSection(string line)
    {
        string repo = Repo("game", "[core]\n\tbare = false\n" + line + "\n\tname = x\n");
        Assert.IsFalse(SharedProject.Detect(repo).HasRemote, "This line does not start a remote section.");
    }

    // Git also takes remotes from places other than a [remote ...] section. Each of them gives the careful answer.
    [TestCase("[include]\n\tpath = extra.cfg\n")]
    [TestCase("[INCLUDE]\n\tpath = extra.cfg\n")]
    [TestCase("[include] path = extra.cfg\n")]
    [TestCase("[includeIf \"gitdir:~/work/\"]\n\tpath = work.cfg\n")]
    [TestCase("[extensions]\n\tworktreeConfig = true\n")]
    [TestCase("[extensions]\n\tWorktreeConfig\n")]
    [TestCase("[branch \"main\"]\n\tremote = ../elsewhere.git\n\tmerge = refs/heads/main\n")]
    [TestCase("[branch \"main\"]\n\tremote = git@host.example:team/game.git\n")]
    [TestCase("[branch \"main\"] remote = \"C:\\\\Repos\\\\game.git\"\n")]
    [TestCase("[branch \"main\"]\n\tpushRemote = ssh://host.example/game.git\n")]
    [TestCase("[remote]\n\tpushDefault = ../else.git\n")]
    [TestCase("[remote]\n\tpushDefault = https://host.example/game.git\n")]
    [TestCase("[Remote] PUSHDEFAULT = \"C:\\\\Repos\\\\game.git\"\n")]
    public void Detect_RemoteKeptSomewhereElseGivesTheCarefulAnswer(string extra)
    {
        string repo = Repo("game", "[core]\n\tbare = false\n" + extra);
        SharedInfo info = SharedProject.Detect(repo);
        Assert.IsTrue(info.IsGitRepo, "The folder holds a .git folder.");
        Assert.IsTrue(info.HasRemote, "The remote may be kept where this code does not read, so the project counts as shared.");
    }

    [TestCase("remotes")]
    [TestCase("branches")]
    public void Detect_OldStyleRemoteFileGivesTheCarefulAnswer(string folder)
    {
        string repo = Repo("game", LocalConfig);
        Directory.CreateDirectory(Path.Combine(repo, ".git", folder));
        Assert.IsFalse(SharedProject.Detect(repo).HasRemote, "An empty folder names no remote.");
        Write(Path.Combine(repo, ".git", folder, "origin"), "URL: ../elsewhere.git\n");
        Assert.IsTrue(SharedProject.Detect(repo).HasRemote, "A file in this folder is a remote written the old way.");
    }

    [Test]
    public void Detect_OldStyleRemoteFileOfAWorktreeIsLookedForBesideTheSharedConfig()
    {
        string main = Repo("main", LocalConfig);
        string gitDir = Path.Combine(main, ".git", "worktrees", "feature");
        Write(Path.Combine(gitDir, "commondir"), "../..\n");
        string worktree = Folder("worktree");
        Write(Path.Combine(worktree, ".git"), "gitdir: " + gitDir.Replace('\\', '/') + "\n");
        Assert.IsFalse(SharedProject.Detect(worktree).HasRemote, "Neither the config nor a remote file names a remote.");
        Write(Path.Combine(main, ".git", "remotes", "origin"), "URL: ../elsewhere.git\n");
        Assert.IsTrue(SharedProject.Detect(worktree).HasRemote, "The remote file of the main repository counts for its worktrees.");
    }

    [TestCase("[branch \"main\"]\n\tremote = origin\n")]
    [TestCase("[branch \"main\"]\n\tremote = .\n")]
    [TestCase("[branch \"feature/remote\"]\n\tmerge = refs/heads/main\n")]
    [TestCase("[core]\n\tremote = ../elsewhere.git\n")]
    [TestCase("[remote]\n\tpushDefault = origin\n")]
    [TestCase("[core]\n\tpushDefault = ../elsewhere.git\n")]
    [TestCase("[extensions]\n\tworktreeConfig = false\n")]
    [TestCase("[alias]\n\tinclude = log --oneline\n")]
    [TestCase("# [include]\n; path = extra.cfg\n")]
    [TestCase("[core]\n\teditor = \"notepad [include]\"\n")]
    public void Detect_LinesThatNameNoOtherPlaceForARemote(string extra)
    {
        string repo = Repo("game", "[core]\n\tbare = false\n" + extra);
        Assert.IsFalse(SharedProject.Detect(repo).HasRemote, "Nothing here says that a remote is kept somewhere else.");
    }

    private static string Padding(int bytes)
    {
        const string line = "# a comment line that only fills the file up to the size the test needs\n";
        var sb = new StringBuilder(bytes + line.Length);
        while (sb.Length < bytes) sb.Append(line);
        return sb.ToString();
    }

    [Test]
    public void Detect_ReadsALargeConfigUpToTheLimit()
    {
        string nearLimit = Repo("near", LocalConfig + Padding(200 * 1024));
        Assert.IsFalse(SharedProject.Detect(nearLimit).HasRemote, "A config under 256 KB is read to the end.");

        string remoteLate = Repo("late", LocalConfig + Padding(200 * 1024) + "[remote \"origin\"]\n\turl = x\n");
        Assert.IsTrue(SharedProject.Detect(remoteLate).HasRemote, "A remote near the end of a config under 256 KB is found.");
    }

    [Test]
    public void Detect_ConfigOverTheLimitGivesTheCarefulAnswer()
    {
        string remoteFirst = Repo("first", RemoteConfig + Padding(300 * 1024));
        Assert.IsTrue(SharedProject.Detect(remoteFirst).HasRemote, "A remote in the part that is read is found.");

        string remoteBeyond = Repo("beyond", LocalConfig + Padding(300 * 1024) + "[remote \"origin\"]\n\turl = x\n");
        Assert.IsTrue(SharedProject.Detect(remoteBeyond).HasRemote, "A config that is too long to read in full counts as shared.");

        string noRemote = Repo("none", LocalConfig + Padding(300 * 1024));
        Assert.IsTrue(SharedProject.Detect(noRemote).HasRemote, "A config that is too long to read in full counts as shared, even with no remote.");
        Assert.AreEqual(256 * 1024, SharedProject.MaxConfigBytes, "At most 256 KB of a config is read.");
    }

    [Test]
    public void Detect_AnswersAreSeparateObjects()
    {
        string repo = Repo("game", RemoteConfig);
        SharedInfo first = SharedProject.Detect(repo);
        first.HasRemote = false;
        first.GitFolder = "changed";
        Assert.IsTrue(SharedProject.Detect(repo).HasRemote, "One caller must not change the answer another caller gets.");
    }
}
