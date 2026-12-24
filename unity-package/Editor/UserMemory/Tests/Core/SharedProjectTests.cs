using System;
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

    [Test]
    public void Detect_NoGitAnywhere()
    {
        // Seven folders deep, so the search never leaves this test's own folder.
        AssertNotARepo(SharedProject.Detect(Folder("1", "2", "3", "4", "5", "6", "7")));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("D:\\bad|name<>\\project")]
    public void Detect_NothingUsableIsNotARepoAndDoesNotThrow(string folder)
    {
        AssertNotARepo(SharedProject.Detect(folder));
    }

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

    [Test]
    public void Detect_GitSevenLevelsUpIsNotFound()
    {
        Repo("repo", RemoteConfig);
        AssertNotARepo(SharedProject.Detect(Folder("repo", "1", "2", "3", "4", "5", "6", "7")));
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
