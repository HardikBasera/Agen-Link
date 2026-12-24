using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using AgenLink;
using AgenLink.Cli;
using AgenLink.UserMemory;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;

/// <summary>
/// The Unity side of the personal memory: the host that answers the bridge, the token, the switches and the sentence
/// the AIs are told. Every test works in its own temporary folders, with a stand-in key protector, its own settings
/// keys and the live host state set aside, so the real memory, the real token and the real settings on this PC are
/// neither read nor changed.
/// </summary>
public class UserMemoryHostTests
{
    private const int Port = 45731;

    private string _temp, _root, _bridge, _project, _tokenFile;
    private UserMemoryHost.HostState _savedState;
    private Func<string> _savedRoot, _savedBridge, _savedProject, _savedVersion, _savedPipeline, _savedTarget;
    private Func<bool> _savedNoWork;
    private Func<IKeyProtector> _savedProtector;
    private string _savedPrefix, _savedCommandFolder;

    /// <summary>Wraps a key in a way anyone can undo. Good enough to stand in for Windows in a test.</summary>
    private sealed class StandInProtector : IKeyProtector
    {
        public string Name { get { return "test"; } }
        public bool Available { get { return true; } }

        public byte[] Protect(byte[] key)
        {
            var wrapped = new byte[key.Length + 1];
            wrapped[0] = 0x5A;
            for (int i = 0; i < key.Length; i++) wrapped[i + 1] = (byte)(key[i] ^ 0x5A);
            return wrapped;
        }

        public byte[] Unprotect(byte[] wrapped)
        {
            var key = new byte[wrapped.Length - 1];
            for (int i = 0; i < key.Length; i++) key[i] = (byte)(wrapped[i + 1] ^ 0x5A);
            return key;
        }
    }

    /// <summary>Gives back a key that is not the one it was given.</summary>
    private sealed class ForgetfulProtector : IKeyProtector
    {
        public string Name { get { return "test"; } }
        public bool Available { get { return true; } }
        public byte[] Protect(byte[] key) { return (byte[])key.Clone(); }
        public byte[] Unprotect(byte[] wrapped) { return new byte[wrapped.Length]; }
    }

    private sealed class ThrowingProtector : IKeyProtector
    {
        public string Name { get { return "test"; } }
        public bool Available { get { return true; } }
        public byte[] Protect(byte[] key) { throw new InvalidOperationException("no"); }
        public byte[] Unprotect(byte[] wrapped) { throw new InvalidOperationException("no"); }
    }

    [SetUp]
    public void SetUp()
    {
        _temp = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_temp, "Roaming", "AgenLink", "memory");
        _bridge = Path.Combine(_temp, "Local", "AgenLink", "bridge");
        _project = Path.Combine(_temp, "Projects", "My Game");
        _tokenFile = Path.Combine(_bridge, "port-" + Port + ".token");
        Directory.CreateDirectory(_project);

        _savedState = UserMemoryHost.Detach();
        _savedRoot = UserMemoryHost.Root;
        _savedBridge = UserMemoryHost.BridgeFolder;
        _savedProject = UserMemoryHost.ProjectFolder;
        _savedVersion = UserMemoryHost.UnityVersion;
        _savedPipeline = UserMemoryHost.PipelineTypeName;
        _savedTarget = UserMemoryHost.BuildTargetName;
        _savedNoWork = UserMemoryHost.NoBackgroundWork;
        _savedProtector = KeyProtector.ForThisSystem;
        _savedPrefix = MemorySettings.KeyPrefix;
        _savedCommandFolder = CommandHandlers.ProjectFolder;

        MemorySettings.KeyPrefix = "AgenLink.Test.Memory." + Guid.NewGuid().ToString("N") + ".";
        UserMemoryHost.Root = () => _root;
        UserMemoryHost.BridgeFolder = () => _bridge;
        UserMemoryHost.ProjectFolder = () => _project;
        UserMemoryHost.UnityVersion = () => "6000.3.25f1";
        UserMemoryHost.PipelineTypeName = () => "UniversalRenderPipelineAsset";
        UserMemoryHost.BuildTargetName = () => "Android";
        UserMemoryHost.NoBackgroundWork = () => false;
        KeyProtector.ForThisSystem = () => new StandInProtector();
        CommandHandlers.ProjectFolder = _project;

        UserMemoryHost.OnBridgeListening(Port);   // what the bridge does when it starts listening
    }

    [TearDown]
    public void TearDown()
    {
        UserMemoryHost.Forget();   // closes this test's store
        EditorPrefs.DeleteKey(MemorySettings.KeyPrefix + "Enabled");
        EditorPrefs.DeleteKey(MemorySettings.KeyPrefix + "Mode." + ProjectKey.Of(_project));
        SessionState.EraseString(MemorySettings.KeyPrefix + "BridgeToken");
        SessionState.EraseString(MemorySettings.KeyPrefix + "LastAi");

        UserMemoryHost.Root = _savedRoot;
        UserMemoryHost.BridgeFolder = _savedBridge;
        UserMemoryHost.ProjectFolder = _savedProject;
        UserMemoryHost.UnityVersion = _savedVersion;
        UserMemoryHost.PipelineTypeName = _savedPipeline;
        UserMemoryHost.BuildTargetName = _savedTarget;
        UserMemoryHost.NoBackgroundWork = _savedNoWork;
        KeyProtector.ForThisSystem = _savedProtector;
        MemorySettings.KeyPrefix = _savedPrefix;
        CommandHandlers.ProjectFolder = _savedCommandFolder;
        UserMemoryHost.Attach(_savedState);

        try { Directory.Delete(_temp, true); } catch { /* a locked temp folder is harmless */ }
    }

    // ---- helpers ----

    private string Token()
    {
        return File.ReadAllText(_tokenFile);
    }

    private static string Line(string command, JObject parameters, string project, string token)
    {
        var request = new JObject();
        request["id"] = "t1";
        request["command"] = command;
        request["params"] = parameters ?? new JObject();
        if (project != null) request["project"] = project;
        if (token != null) request["token"] = token;
        return request.ToString(Newtonsoft.Json.Formatting.None);
    }

    private JObject Send(string line)
    {
        string response;
        Assert.IsTrue(UserMemoryHost.TryHandle((string)JObject.Parse(line)["command"], line, out response),
            "A memory command is answered here");
        Assert.IsNotNull(response, "There is an answer");
        Assert.IsFalse(response.Contains("\n"), "The answer is one line");
        JObject answer = JObject.Parse(response);
        Assert.AreEqual("t1", (string)answer["id"], "The answer carries the request's id");
        return answer;
    }

    private JObject Ask(string command, JObject parameters)
    {
        return Send(Line(command, parameters, _project, Token()));
    }

    private static JObject SaveRequest(string title)
    {
        var p = new JObject();
        p["action"] = "save";
        p["type"] = "style";
        p["title"] = title;
        p["summary"] = "Applies when a script shows a value in the Inspector.";
        p["body"] = "Use a private field with the SerializeField attribute and give it a tooltip.";
        p["source"] = "user";
        p["session"] = "s1";
        p["sessionWrites"] = 0;
        return p;
    }

    private string Save(string title)
    {
        JObject answer = Ask("memory_remember", SaveRequest(title));
        Assert.IsTrue((bool)answer["ok"], "The save is answered: " + (string)answer["error"]);
        Assert.IsTrue((bool)answer["data"]["wrote"], "The note is written: " + (string)answer["data"]["text"]);
        return (string)answer["data"]["ids"][0];
    }

    private JObject RecallById(string id)
    {
        var p = new JObject();
        p["ids"] = new JArray(id);
        p["session"] = "s2";
        p["sessionChars"] = 0;
        return Ask("memory_recall", p);
    }

    private JObject RecallByQuery(string query)
    {
        var p = new JObject();
        p["query"] = query;
        p["session"] = "s2";
        p["sessionChars"] = 0;
        return Ask("memory_recall", p);
    }

    // ---- answering the bridge ----

    [Test]
    public void TryHandle_SavesANoteAndFindsItAgain()
    {
        const string title = "Expose tunable values as private serialized fields";
        string id = Save(title);

        JObject byId = RecallById(id);
        Assert.IsTrue((bool)byId["ok"], "Recall by id is answered");
        StringAssert.Contains(title, (string)byId["data"]["text"], "The note comes back in full");
        StringAssert.Contains(MemoryService.Header, (string)byId["data"]["text"], "Every result starts with the privacy line");

        JObject byQuery = RecallByQuery("private serialized fields for tunable values");
        StringAssert.Contains(title, (string)byQuery["data"]["text"], "A search finds it");

        Assert.AreEqual(StoreState.Ready, UserMemoryHost.State, "The store is ready after the first save");
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_project).Length, "Nothing of the memory is written into the project");
    }

    [Test]
    public void TryHandle_LeavesOtherCommandsAlone()
    {
        string response;
        Assert.IsFalse(UserMemoryHost.TryHandle("ping", "{\"id\":\"p\",\"command\":\"ping\"}", out response), "Ping is not a memory command");
        Assert.IsNull(response, "No answer is made for another command");
        Assert.IsFalse(UserMemoryHost.TryHandle("get_project_info", "{\"id\":\"p\",\"command\":\"get_project_info\"}", out response),
            "Editor commands still go to the main thread");
        Assert.IsFalse(UserMemoryHost.TryHandle(null, "{}", out response), "A line without a command is not ours");
    }

    [Test]
    public void TryHandle_RefusesAWrongOrMissingToken()
    {
        Save("Name private fields with a leading underscore");
        var query = new JObject();
        query["query"] = "underscore";

        JObject wrong = Send(Line("memory_recall", query, _project, "not-the-token"));
        Assert.IsFalse((bool)wrong["ok"], "A wrong token is refused");
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)wrong["error"], "The refusal is the plain sentence");
        Assert.IsNull(wrong["data"], "A refused request gets no notes");

        JObject missing = Send(Line("memory_recall", query, _project, null));
        Assert.IsFalse((bool)missing["ok"], "A missing token is refused");
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)missing["error"], "The refusal is the plain sentence");
    }

    [Test]
    public void TryHandle_RefusesARequestForAnotherProject()
    {
        var query = new JObject();
        query["query"] = "anything";
        JObject answer = Send(Line("memory_recall", query, Path.Combine(_temp, "Projects", "Other Game"), Token()));
        Assert.IsFalse((bool)answer["ok"], "A request from another project's AI session is refused");
        StringAssert.Contains("another project", (string)answer["error"], "The refusal says why");
    }

    [Test]
    public void CommandHandlers_AnswersMemoryCommandsWithoutTheMainThread()
    {
        string id = Save("Keep one MonoBehaviour per file");
        var p = new JObject();
        p["ids"] = new JArray(id);
        string response;
        Assert.IsTrue(CommandHandlers.TryHandleOffMainThread(Line("memory_recall", p, _project, Token()), out response),
            "The bridge answers a memory command on its socket thread");
        StringAssert.Contains("one MonoBehaviour per file", (string)JObject.Parse(response)["data"]["text"], "It is the memory's answer");

        Assert.IsFalse(CommandHandlers.TryHandleOffMainThread("{\"id\":\"p2\",\"command\":\"get_project_info\"}", out response),
            "Editor commands still take the main-thread path");
    }

    [Test]
    public void TryHandle_NamesTheAiTheRequestCameFrom()
    {
        var request = JObject.Parse(Line("memory_remember", SaveRequest("Ask before saving a scene"), _project, Token()));
        request["cli"] = "codex";
        JObject answer = Send(request.ToString(Newtonsoft.Json.Formatting.None));
        Assert.IsTrue((bool)answer["data"]["wrote"], "The note is written: " + (string)answer["data"]["text"]);

        Note note = UserMemoryHost.Store.Read((string)answer["data"]["ids"][0]);
        Assert.IsNotNull(note, "The saved note can be read");
        Assert.AreEqual("ChatGPT", note.OriginAi, "The note says which AI saved it");
        Assert.IsNull(UserMemoryHost.Context.Ai, "The snapshot itself names no AI in this test");
    }

    // ---- the token ----

    [Test]
    public void Token_IsWrittenAloneAndKeptThroughAScriptReload()
    {
        string first = Token();
        Assert.IsTrue(UserMemoryHost.LooksLikeToken(first), "The token is 43 base64url characters");
        Assert.AreEqual(43, new FileInfo(_tokenFile).Length, "The file holds the token and nothing else");

        UserMemoryHost.Forget();                  // what a script reload does to the statics
        UserMemoryHost.OnBridgeListening(Port);   // the bridge binds again
        Assert.AreEqual(first, Token(), "An AI session that is already running keeps its token");

        var query = new JObject();
        query["query"] = "anything";
        Assert.IsTrue((bool)Send(Line("memory_recall", query, _project, first))["ok"], "The old token still opens the memory");
    }

    [Test]
    public void Token_IsNewForEveryEditorSession()
    {
        string first = Token();
        UserMemoryHost.Forget();
        SessionState.EraseString(MemorySettings.KeyPrefix + "BridgeToken");   // a new Editor session remembers nothing
        UserMemoryHost.OnBridgeListening(Port);
        Assert.AreNotEqual(first, Token(), "Another session gets another token");
    }

    [Test]
    public void Token_MovesWithThePortAndGoesOnQuit()
    {
        string first = Token();
        string next = Path.Combine(_bridge, "port-" + (Port + 1) + ".token");
        UserMemoryHost.OnBridgeListening(Port + 1);
        Assert.IsFalse(File.Exists(_tokenFile), "The file of the old port is removed");
        Assert.AreEqual(first, File.ReadAllText(next), "The same token is written for the new port");

        UserMemoryHost.Quit();
        Assert.IsFalse(File.Exists(next), "Quitting removes the token file");
    }

    [TestCase("", ExpectedResult = false)]
    [TestCase("short", ExpectedResult = false)]
    [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA+", ExpectedResult = false)]
    [TestCase("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA-_", ExpectedResult = true)]
    public bool Token_ShapeIsChecked(string token)
    {
        return UserMemoryHost.LooksLikeToken(token);
    }

    [Test]
    public void Token_IsBase64UrlOfThirtyTwoBytes()
    {
        var bytes = new byte[32];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = 0xFF;
        string text = UserMemoryHost.Base64Url(bytes);
        Assert.IsTrue(UserMemoryHost.LooksLikeToken(text), "32 bytes give 43 characters without padding, plus or slash");
    }

    // ---- the switches ----

    [Test]
    public void Settings_SwitchFilesFollowTheSwitches()
    {
        string offFlag = Path.Combine(_root, "off.flag");
        string modeFile = Path.Combine(_root, "project-" + ProjectKey.Of(_project) + ".mode");
        int changes = 0;
        Action count = () => changes++;
        MemorySettings.Changed += count;
        try
        {
            Assert.IsTrue(MemorySettings.Enabled, "The memory is on by default");
            Assert.AreEqual("learn", MemorySettings.ProjectMode, "A project uses and adds to the memory by default");
            Assert.IsFalse(Directory.Exists(_root), "The defaults need no file, so not even the folder is made");

            MemorySettings.Enabled = false;
            Assert.IsTrue(File.Exists(offFlag), "Switching the memory off leaves the flag the tool server looks for");
            Assert.AreEqual("off", MemorySettings.EffectiveMode, "Off for every project");
            MemorySettings.Enabled = true;
            Assert.IsFalse(File.Exists(offFlag), "Switching it on removes the flag");

            MemorySettings.ProjectMode = "use";
            Assert.AreEqual("use", File.ReadAllText(modeFile), "The project's mode file holds the mode word");
            MemorySettings.ProjectMode = "off";
            Assert.AreEqual("off", File.ReadAllText(modeFile), "The mode file follows the switch");
            MemorySettings.ProjectMode = "learn";
            Assert.IsFalse(File.Exists(modeFile), "The default mode needs no file");

            Assert.AreEqual(5, changes, "Every real change is announced once");
            MemorySettings.ProjectMode = "learn";
            Assert.AreEqual(5, changes, "Setting the same value again announces nothing");
        }
        finally
        {
            MemorySettings.Changed -= count;
        }
    }

    [Test]
    public void Settings_SwitchFilesAreWrittenAtLoad()
    {
        EditorPrefs.SetBool(MemorySettings.KeyPrefix + "Enabled", false);   // as left by an earlier Editor session
        UserMemoryHost.Forget();
        UserMemoryHost.Load();
        Assert.IsTrue(File.Exists(Path.Combine(_root, "off.flag")), "The flag is there again after a script load");
        Assert.AreEqual("off", UserMemoryHost.Context.Mode, "The snapshot knows the memory is off");
    }

    [TestCase("use", ExpectedResult = "use")]
    [TestCase(" OFF ", ExpectedResult = "off")]
    [TestCase("learn", ExpectedResult = "learn")]
    [TestCase("banana", ExpectedResult = "learn")]
    [TestCase(null, ExpectedResult = "learn")]
    public string Settings_OnlyThreeModeWordsExist(string value)
    {
        return MemorySettings.Word(value);
    }

    [Test]
    public void Mode_UseRefusesSavingAndOffAnswersSwitchedOff()
    {
        string id = Save("Prefer coroutines over async void in gameplay code");

        MemorySettings.ProjectMode = "use";
        JObject refused = Ask("memory_remember", SaveRequest("Cache component lookups in Awake"));
        Assert.IsFalse((bool)refused["data"]["wrote"], "A project that only uses the memory adds nothing");
        StringAssert.Contains("without adding", (string)refused["data"]["text"], "The answer says why");
        StringAssert.Contains("coroutines", (string)RecallById(id)["data"]["text"], "Reading still works in that mode");

        MemorySettings.ProjectMode = "off";
        StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "Off for this project answers the switched-off sentence");

        MemorySettings.ProjectMode = "learn";
        MemorySettings.Enabled = false;
        StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "The whole-memory switch does the same");
    }

    // ---- where the memory may live ----

    [Test]
    public void Root_InsideTheProjectIsRefused()
    {
        UserMemoryHost.Forget();
        string inside = Path.Combine(_project, "AgenLink~", "memory");
        UserMemoryHost.Root = () => inside;
        UserMemoryHost.OnBridgeListening(Port);

        Assert.AreEqual(StoreState.Unavailable, UserMemoryHost.State, "A memory folder inside the project is not used");
        Assert.AreEqual(UserMemoryHost.InsideProjectSentence, UserMemoryHost.Problem, "The reason is a plain sentence");
        Assert.IsNull(UserMemoryHost.Store, "No store is built there");

        JObject answer = Ask("memory_remember", SaveRequest("Never used"));
        Assert.IsFalse((bool)answer["ok"], "A request is refused");
        Assert.AreEqual(UserMemoryHost.InsideProjectSentence, (string)answer["error"], "The AI is told why");

        MemorySettings.Enabled = false;
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_project).Length, "Not even a switch file is written into a project");
    }

    [Test]
    public void Root_ThatIsNotAFullPathIsRefused()
    {
        UserMemoryHost.Forget();
        UserMemoryHost.Root = () => Path.Combine("AgenLink", "memory");   // what an empty profile path would give
        UserMemoryHost.OnBridgeListening(Port);

        Assert.AreEqual(StoreState.Unavailable, UserMemoryHost.State, "A folder taken from the working folder is not used");
        Assert.AreEqual(UserMemoryHost.NoFolderSentence, UserMemoryHost.Problem, "The reason is a plain sentence");
        JObject answer = Ask("memory_remember", SaveRequest("Never used"));
        Assert.AreEqual(UserMemoryHost.NoFolderSentence, (string)answer["error"], "The AI is told why");
    }

    [Test]
    public void Token_IsNotWrittenIntoARelativeFolder()
    {
        string relative = "agenlink-bridge-" + Guid.NewGuid().ToString("N");
        UserMemoryHost.Forget();
        UserMemoryHost.BridgeFolder = () => relative;
        Assert.DoesNotThrow(() => UserMemoryHost.OnBridgeListening(Port + 2), "A token file problem never stops the bridge");
        Assert.IsFalse(Directory.Exists(Path.GetFullPath(relative)), "Nothing is written into the working folder");
    }

    // ---- script reloads and quitting ----

    [Test]
    public void Closing_AnswersBusyUntilTheNextLoad()
    {
        string id = Save("Keep scene references in one bootstrap object");
        UserMemoryHost.Close();   // what happens right before a script reload

        JObject busy = RecallById(id);
        Assert.IsFalse((bool)busy["ok"], "No request is started while Unity reloads scripts");
        Assert.AreEqual(UserMemoryHost.BusySentence, (string)busy["error"], "The answer asks to try again");

        var p = new JObject();
        p["ids"] = new JArray(id);
        JObject stranger = Send(Line("memory_recall", p, _project, "not-the-token"));
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)stranger["error"], "Without the token not even that is told");

        UserMemoryHost.Forget();
        UserMemoryHost.OnBridgeListening(Port);
        StringAssert.Contains("bootstrap", (string)RecallById(id)["data"]["text"], "After the reload the note is there again");
    }

    // ---- the encryption check ----

    [Test]
    public void SelfTest_SaysPlainlyWhenTheProtectorIsMissingOrBroken()
    {
        Assert.IsNull(UserMemoryHost.SelfTest(new StandInProtector()), "A working protector passes");
        Assert.AreEqual(UserMemoryHost.NeedsWindowsSentence, UserMemoryHost.SelfTest(null), "No protector");
        Assert.AreEqual(UserMemoryHost.NeedsWindowsSentence, UserMemoryHost.SelfTest(new UnavailableKeyProtector()), "Not on Windows");
        Assert.AreEqual(UserMemoryHost.SelfTestSentence, UserMemoryHost.SelfTest(new ForgetfulProtector()), "A key that comes back changed");
        Assert.AreEqual(UserMemoryHost.SelfTestSentence, UserMemoryHost.SelfTest(new ThrowingProtector()), "A protector that fails");
    }

    [Test]
    public void SelfTest_FailureMakesTheMemoryUnavailable()
    {
        UserMemoryHost.Forget();
        KeyProtector.ForThisSystem = () => new ForgetfulProtector();
        UserMemoryHost.OnBridgeListening(Port);

        Assert.AreEqual(StoreState.Unavailable, UserMemoryHost.State, "Encryption that does not work means no memory");
        Assert.AreEqual(UserMemoryHost.SelfTestSentence, UserMemoryHost.Problem, "The reason is a plain sentence");
        JObject answer = Ask("memory_remember", SaveRequest("Never saved"));
        Assert.AreEqual(UserMemoryHost.SelfTestSentence, (string)answer["error"], "The AI is told why");
        Assert.IsFalse(Directory.Exists(_root), "Nothing is written");
    }

    [Test]
    public void RealProtector_KeepsNotesUnreadableOnDiskInsideTheEditor()
    {
        var real = new DpapiKeyProtector();
        if (!real.Available) Assert.Ignore("The Windows key protection is not available here.");
        Assert.IsNull(UserMemoryHost.SelfTest(real), "The encryption check passes with the real Windows protector");

        UserMemoryHost.Forget();
        KeyProtector.ForThisSystem = () => new DpapiKeyProtector();
        UserMemoryHost.OnBridgeListening(Port);

        const string title = "Qualify the Unity debug class in files that import diagnostics";
        string id = Save(title);
        StringAssert.Contains(title, (string)RecallById(id)["data"]["text"], "The note comes back through the real protector");
        Assert.AreEqual(StoreState.Ready, UserMemoryHost.State, "The store is ready");

        // A second host, as after a script reload, opens the same key again.
        UserMemoryHost.Forget();
        UserMemoryHost.OnBridgeListening(Port);
        StringAssert.Contains(title, (string)RecallById(id)["data"]["text"], "The key file opens again after a reload");

        foreach (string file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
        {
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Assert.IsFalse(text.Contains("Qualify the Unity debug"), "No file holds the note as plain text: " + Path.GetFileName(file));
        }
    }

    // ---- the project snapshot ----

    [Test]
    public void Context_SnapshotDescribesTheOpenProject()
    {
        MemoryContext context = UserMemoryHost.Context;
        Assert.IsNotNull(context, "A snapshot exists once the bridge listens");
        Assert.AreEqual(_project, context.ProjectFolder, "Project folder");
        Assert.AreEqual(ProjectKey.Of(_project), context.ProjectKey, "Project key");
        Assert.AreEqual("My Game", context.ProjectLabel, "The folder's name is the label");
        Assert.AreEqual("6000.3.25f1", context.UnityVersion, "Unity version");
        Assert.AreEqual("6000", context.UnityMajor, "Unity major version");
        Assert.AreEqual("urp", context.Pipeline, "Render pipeline");
        Assert.AreEqual("android", context.Platform, "Build target");
        Assert.AreEqual("learn", context.Mode, "Mode");
        Assert.IsNull(context.Ai, "No AI was started yet");

        Directory.CreateDirectory(Path.Combine(_project, ".git"));
        File.WriteAllText(Path.Combine(_project, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(_project, ".git", "config"), "[remote \"origin\"]\n\turl = https://example.invalid/team/game.git\n");
        UserMemoryHost.RefreshContext();
        Assert.IsTrue(UserMemoryHost.Context.Shared, "A git project with a remote counts as shared");
    }

    [Test]
    public void Context_FollowsTheSwitchesAndTheBuildTarget()
    {
        MemorySettings.ProjectMode = "use";
        Assert.AreEqual("use", UserMemoryHost.Context.Mode, "A changed switch reaches the snapshot at once");

        UserMemoryHost.BuildTargetName = () => "WebGL";
        new MemoryBuildTargetWatcher().OnActiveBuildTargetChanged(BuildTarget.Android, BuildTarget.WebGL);
        Assert.AreEqual("webgl", UserMemoryHost.Context.Platform, "A changed build target reaches the snapshot");
    }

    [Test]
    public void Context_RealUnityValuesFillTheSnapshot()
    {
        UserMemoryHost.UnityVersion = _savedVersion;
        UserMemoryHost.PipelineTypeName = _savedPipeline;
        UserMemoryHost.BuildTargetName = _savedTarget;
        UserMemoryHost.RefreshContext();

        MemoryContext context = UserMemoryHost.Context;
        Assert.AreEqual(UnityEngine.Application.unityVersion, context.UnityVersion, "The running Editor's version");
        Assert.IsTrue(Regex.IsMatch(context.UnityMajor, "^[0-9]{4}$"), "A four-digit major version: " + context.UnityMajor);
        CollectionAssert.Contains(new[] { "urp", "hdrp", "builtin", "" }, context.Pipeline, "A known pipeline word");
        CollectionAssert.Contains(new[] { "android", "ios", "webgl", "pc", "console" }, context.Platform, "A known platform word");
    }

    [TestCase(null, ExpectedResult = "builtin")]
    [TestCase("", ExpectedResult = "builtin")]
    [TestCase("UniversalRenderPipelineAsset", ExpectedResult = "urp")]
    [TestCase("LightweightRenderPipelineAsset", ExpectedResult = "urp")]
    [TestCase("HDRenderPipelineAsset", ExpectedResult = "hdrp")]
    [TestCase("MyStudioPipelineAsset", ExpectedResult = "")]
    public string Context_PipelineWord(string assetTypeName)
    {
        return UserMemoryHost.PipelineWord(assetTypeName);
    }

    [TestCase("Android", ExpectedResult = "android")]
    [TestCase("iOS", ExpectedResult = "ios")]
    [TestCase("tvOS", ExpectedResult = "ios")]
    [TestCase("WebGL", ExpectedResult = "webgl")]
    [TestCase("StandaloneWindows64", ExpectedResult = "pc")]
    [TestCase("StandaloneOSX", ExpectedResult = "pc")]
    [TestCase("PS5", ExpectedResult = "console")]
    [TestCase("GameCoreXboxSeries", ExpectedResult = "console")]
    [TestCase("Switch", ExpectedResult = "console")]
    [TestCase(null, ExpectedResult = "pc")]
    public string Context_PlatformWord(string buildTargetName)
    {
        return UserMemoryHost.PlatformWord(buildTargetName);
    }

    [TestCase("6000.3.25f1", ExpectedResult = "6000")]
    [TestCase("2022.3.16f1", ExpectedResult = "2022")]
    [TestCase("2021", ExpectedResult = "2021")]
    [TestCase("", ExpectedResult = "")]
    public string Context_MajorVersion(string unityVersion)
    {
        return UserMemoryHost.MajorOf(unityVersion);
    }

    [TestCase("claude", ExpectedResult = "Claude")]
    [TestCase("Codex", ExpectedResult = "ChatGPT")]
    [TestCase("antigravity", ExpectedResult = "Gemini")]
    [TestCase("something-else", ExpectedResult = null)]
    [TestCase(null, ExpectedResult = null)]
    public string Context_AiNames(string cliId)
    {
        return UserMemoryHost.AiName(cliId);
    }

    [TestCase("D:\\Games\\My Game\\", ExpectedResult = "My Game")]
    [TestCase("D:/Games/Platformer", ExpectedResult = "Platformer")]
    [TestCase("", ExpectedResult = "")]
    public string Context_LabelIsTheFolderName(string folder)
    {
        return UserMemoryHost.LabelOf(folder);
    }

    // ---- what the AIs are told ----

    [Test]
    public void Prompt_CarriesTheMemorySentenceOnlyWhileTheMemoryIsOn()
    {
        CliProvider claude = CliRegistry.Find("claude");
        Assert.AreEqual(CliProvider.SystemPrompt + " " + CliProvider.MemoryPrompt, claude.SystemPromptNow(), "On: the sentence is added");
        Assert.AreEqual(CliProvider.ChatPrompt + " " + CliProvider.MemoryPrompt, claude.ChatPromptNow(), "The chat prompt gets it too");

        MemorySettings.ProjectMode = "use";
        Assert.AreEqual(CliProvider.SystemPrompt + " " + CliProvider.MemoryPromptUseOnly, claude.SystemPromptNow(),
            "Use only: the sentence about saving is left out");

        MemorySettings.ProjectMode = "off";
        Assert.AreEqual(CliProvider.SystemPrompt, claude.SystemPromptNow(), "Off for this project: nothing is added");
        Assert.AreEqual(CliProvider.ChatPrompt, claude.ChatPromptNow(), "Nor to the chat prompt");

        MemorySettings.ProjectMode = "learn";
        MemorySettings.Enabled = false;
        Assert.AreEqual(CliProvider.SystemPrompt, claude.SystemPromptNow(), "Whole memory off: nothing is added");

        MemorySettings.Enabled = true;
        UserMemoryHost.NoBackgroundWork = () => true;
        Assert.AreEqual(CliProvider.SystemPrompt, claude.SystemPromptNow(), "Where no AI can reach the memory, nothing is added");
    }

    [Test]
    public void Prompt_SentencesAreShortPlainAndOneLine()
    {
        foreach (string sentence in new[] { CliProvider.MemoryPrompt, CliProvider.MemoryPromptUseOnly })
        {
            Assert.LessOrEqual(sentence.Length, 300, "At most 300 characters are spent on every session");
            foreach (char c in sentence)
                Assert.IsTrue(c >= ' ' && c <= '~' && c != '"' && c != '\\', "Plain one-line text survives every way it is passed to an AI");
            StringAssert.Contains("agen_recall", sentence, "It names the recall tool");
        }
        StringAssert.Contains("agen_remember", CliProvider.MemoryPrompt, "The full sentence names the saving tool");
        StringAssert.DoesNotContain("agen_remember", CliProvider.MemoryPromptUseOnly, "A project that only reads is not told to save");
    }

    [Test]
    public void Prompt_IsTheSentenceTheToolServerSends()
    {
        string source = Path.Combine(AgenLink.Setup.PackageFiles.Folder, "..", "mcp-server", "src", "userMemory.ts");
        if (!File.Exists(source)) Assert.Ignore("The tool server's source isn't here: " + source);
        string text = Regex.Replace(File.ReadAllText(source), "\"\\s*\\+\\s*\"", "");
        StringAssert.Contains("\"" + CliProvider.MemoryPrompt + "\"", text, "MemoryPrompt equals MEMORY_INSTRUCTIONS");
        StringAssert.Contains("\"" + CliProvider.MemoryPromptUseOnly + "\"", text, "MemoryPromptUseOnly equals MEMORY_INSTRUCTIONS_USE");
    }

    [Test]
    public void Prompt_TellsTheMemoryWhichAiIsStarting()
    {
        CliRegistry.Find("codex").SystemPromptNow();
        Assert.AreEqual("ChatGPT", UserMemoryHost.Context.Ai, "A note saved from now on can say who saved it");

        UserMemoryHost.Forget();
        UserMemoryHost.OnBridgeListening(Port);
        Assert.AreEqual("ChatGPT", UserMemoryHost.Context.Ai, "The name is kept through a script reload, like the AI session itself");
    }

    [Test]
    public void AgentsSeed_SendsPersonalLessonsToTheMemoryAndKeepsItsMarker()
    {
        MethodInfo build = typeof(ConfigBuilder).GetMethod("BuildAgentsSeed", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.IsNotNull(build, "The seed builder exists");
        string seed = (string)build.Invoke(null, null);
        StringAssert.Contains("agen_remember", seed, "A new project's AGENTS.md points personal lessons at the memory");
        StringAssert.Contains("<!-- agen-link:rules:v2 -->", seed, "The rules marker is unchanged, so existing files are left alone");
    }
}
