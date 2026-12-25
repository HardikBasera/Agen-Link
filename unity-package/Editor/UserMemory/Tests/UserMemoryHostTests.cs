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
    private Func<DateTime> _savedClock;
    private Func<string, SharedInfo> _savedDetect;
    private Action<Action> _savedBackground;
    private string _savedPrefix, _savedCommandFolder;
    /// <summary>The time the host and its store see. A test moves it by hand.</summary>
    private DateTime _now;
    /// <summary>How often the host handed work to a background thread.</summary>
    private int _background;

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
        _savedClock = UserMemoryHost.Clock;
        _savedDetect = UserMemoryHost.DetectShared;
        _savedBackground = UserMemoryHost.RunInBackground;
        _savedPrefix = MemorySettings.KeyPrefix;
        _savedCommandFolder = CommandHandlers.ProjectFolder;

        _now = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
        _background = 0;
        UserMemoryHost.Clock = () => _now;
        UserMemoryHost.RunInBackground = work => { _background++; work(); };   // at once, so a test sees the result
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
        UserMemoryHost.OnBridgeStopped();
        UserMemoryHost.Forget();   // closes this test's store
        EditorPrefs.DeleteKey(MemorySettings.KeyPrefix + "Enabled");
        EditorPrefs.DeleteKey(MemorySettings.KeyPrefix + "Mode." + ProjectKey.Of(_project));
        SessionState.EraseString(MemorySettings.KeyPrefix + "LastAi");
        SessionState.EraseString(MemorySettings.KeyPrefix + "RecalledIds");
        SessionState.EraseBool(MemorySettings.KeyPrefix + "TrashEmptied");
        SessionState.EraseBool(MemorySettings.KeyPrefix + "OffFlagSeen");
        UserMemoryHost.Clock = _savedClock;
        UserMemoryHost.DetectShared = _savedDetect;
        UserMemoryHost.RunInBackground = _savedBackground;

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

    /// <summary>The token as the AI's tool server reads it: the first line of the file.</summary>
    private string Token()
    {
        return File.ReadAllText(_tokenFile).Split('\n')[0];
    }

    /// <summary>What a script reload does: the bridge stops, every static is forgotten, the bridge binds again.</summary>
    private void Reload()
    {
        UserMemoryHost.OnBridgeStopped();
        UserMemoryHost.Forget();
        UserMemoryHost.OnBridgeListening(Port);
    }

    private string ModeFile()
    {
        return Path.Combine(_root, "project-" + ProjectKey.Of(_project) + ".mode");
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
    public void Token_FileHoldsTheTokenAndThisEditorsProcessIdAndNothingElse()
    {
        string[] lines = File.ReadAllText(_tokenFile).Split('\n');
        Assert.AreEqual(2, lines.Length, "The file has exactly two lines");
        Assert.IsTrue(UserMemoryHost.LooksLikeToken(lines[0]), "Line 1 is the token: 43 base64url characters");
        string me = System.Diagnostics.Process.GetCurrentProcess().Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.AreEqual(me, lines[1], "Line 2 is this Editor's process id in digits");
        Assert.AreEqual(43 + 1 + me.Length, new FileInfo(_tokenFile).Length, "Nothing else is in the file");
    }

    [Test]
    public void Token_IsNewForEveryBindAndTheOldOneOpensNothing()
    {
        string first = Token();
        string id = Save("Group serialized fields under a header");
        var p = new JObject();
        p["ids"] = new JArray(id);

        UserMemoryHost.OnBridgeStopped();         // the bridge stops listening, as before every script reload
        Assert.IsFalse(File.Exists(_tokenFile), "The token file is gone as soon as the bridge stops listening");
        JObject stopped = Send(Line("memory_recall", p, _project, first));
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)stopped["error"], "While the bridge does not listen no token opens the memory");

        UserMemoryHost.Forget();                  // what the reload does to the statics
        UserMemoryHost.OnBridgeListening(Port);   // the bridge binds again
        string second = Token();
        Assert.IsTrue(UserMemoryHost.LooksLikeToken(second), "The new bind wrote a token");
        Assert.AreNotEqual(first, second, "Two binds give two different tokens");

        JObject old = Send(Line("memory_recall", p, _project, first));
        Assert.IsFalse((bool)old["ok"], "The token of the bind before is refused");
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)old["error"], "It is refused with the fixed sentence");
        Assert.IsNull(old["data"], "A refused request gets no notes");
        StringAssert.Contains("serialized fields", (string)Send(Line("memory_recall", p, _project, second))["data"]["text"],
            "The new token opens the memory");

        UserMemoryHost.OnBridgeListening(Port);   // a rebind without a stop in between (the bridge's health check)
        Assert.AreNotEqual(second, Token(), "Every bind makes its own token");
    }

    [Test]
    public void Token_IsKeptNowhereButInItsFile()
    {
        string key = MemorySettings.KeyPrefix + "BridgeToken";
        Assert.AreEqual("", SessionState.GetString(key, ""), "The Editor session's state does not hold the token");
        Assert.IsFalse(EditorPrefs.HasKey(key), "Nor do the Editor's settings");
        Reload();
        Assert.AreEqual("", SessionState.GetString(key, ""), "Also not after a script reload");
        Assert.AreEqual(1, Directory.GetFiles(_bridge).Length, "The token folder holds the one token file and nothing else");
    }

    [Test]
    public void Token_MovesWithThePortAndGoesOnQuit()
    {
        string next = Path.Combine(_bridge, "port-" + (Port + 1) + ".token");
        UserMemoryHost.OnBridgeListening(Port + 1);   // the port was changed in Settings and the bridge bound again
        Assert.IsFalse(File.Exists(_tokenFile), "The file of the old port is removed");
        Assert.IsTrue(UserMemoryHost.LooksLikeToken(File.ReadAllText(next).Split('\n')[0]), "A token is written for the new port");

        UserMemoryHost.Quit();
        Assert.IsFalse(File.Exists(next), "Quitting removes the token file");
    }

    [Test]
    public void Token_AFileOfAnotherEditorIsLeftAlone()
    {
        // Another Editor listens on the next port and wrote its own file there. This Editor never bound that port.
        string other = Path.Combine(_bridge, "port-" + (Port + 1) + ".token");
        File.WriteAllText(other, "written-by-another-editor\n1");

        UserMemoryHost.OnBridgeStopped();   // also what a failed bind calls
        Assert.IsFalse(File.Exists(_tokenFile), "This Editor's own file goes");
        Assert.IsTrue(File.Exists(other), "A file this Editor did not write is not touched");
        Assert.DoesNotThrow(() => UserMemoryHost.OnBridgeStopped(), "Stopping twice is harmless");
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

    /// <summary>The tab says "Memory (2)". A note waits as long as the user hasn't looked at it, so the number must outlive a script reload.</summary>
    [Test]
    public void WaitingNotes_AreKnownAgainRightAfterAScriptReload()
    {
        Save("Keep gameplay constants in one scriptable object");
        Save("Use additive scenes for menus");
        Assert.AreEqual(2, UserMemoryHost.WaitingForReview);
        Reload();
        UserMemoryHost.Load();
        Assert.AreEqual(2, UserMemoryHost.WaitingForReview);
    }

    [Test]
    public void WaitingNotes_WithoutAMemory_NothingIsOpenedOrMade()
    {
        Reload();
        UserMemoryHost.Load();
        Assert.IsNull(UserMemoryHost.ServiceIfStarted);
        Assert.AreEqual(0, UserMemoryHost.WaitingForReview);
        Assert.IsEmpty(Directory.Exists(_root) ? Directory.GetFiles(_root, "*.alm", SearchOption.AllDirectories) : new string[0]);
    }

    [Test]
    public void WaitingNotes_WhenTheMemoryIsOff_ItIsNotOpened()
    {
        Save("Serialized private fields");
        MemorySettings.Enabled = false;
        Reload();
        UserMemoryHost.Load();
        Assert.IsNull(UserMemoryHost.ServiceIfStarted);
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

    // ---- the switches hold across Editors: the shared files are read on every request ----

    [Test]
    public void Switch_TheOffFlagOfAnotherEditorStopsTheNextRequest()
    {
        string id = Save("Prefer composition over deep inheritance trees");
        string offFlag = Path.Combine(_root, "off.flag");
        int changes = 0;
        Action count = () => changes++;
        MemorySettings.Changed += count;
        try
        {
            File.WriteAllBytes(offFlag, new byte[0]);   // the user switched the memory off in another open Editor
            StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "The very next request is refused");
            JObject save = Ask("memory_remember", SaveRequest("Never saved while off"));
            Assert.IsFalse((bool)save["data"]["wrote"], "Nothing is saved either");
            Assert.AreEqual(0, changes, "This Editor's own switch never changed");
            Assert.AreEqual("learn", UserMemoryHost.Context.Mode, "Its snapshot still says on: the file alone decided");

            File.Delete(offFlag);                       // switched on again over there
            StringAssert.Contains("composition", (string)RecallById(id)["data"]["text"], "Without the flag requests work again");
        }
        finally
        {
            MemorySettings.Changed -= count;
        }
    }

    [Test]
    public void Switch_ThisEditorNeverRemovesTheOffFlagOfAnotherEditorByItself()
    {
        string id = Save("Prefer composition over deep inheritance trees");
        string offFlag = Path.Combine(_root, "off.flag");
        File.WriteAllBytes(offFlag, new byte[0]);   // switched off in another open Editor; this one still has "on" in its settings

        Reload();   // a script change in THIS Editor
        Assert.IsTrue(File.Exists(offFlag), "A script reload here does not switch the memory on again");
        StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "It is still off");
        MemorySettings.ProjectMode = "use";
        Assert.IsTrue(File.Exists(offFlag), "Nor does changing what this project may do");
        MemorySettings.ProjectMode = "learn";

        Assert.IsFalse(MemorySettings.Enabled, "The switch the user sees here says off, as the memory is");
        Assert.AreEqual("off", MemorySettings.EffectiveMode, "So does the mode");
        Assert.AreEqual("", MemorySettings.Instructions, "An AI started now is not told about a memory it cannot use");

        File.Delete(offFlag);   // switched on again over there
        StringAssert.Contains("composition", (string)RecallById(id)["data"]["text"], "It works here again at once, without a reload");

        File.WriteAllBytes(offFlag, new byte[0]);
        MemorySettings.Enabled = true;   // the user switches it on in THIS Editor
        Assert.IsFalse(File.Exists(offFlag), "The user's own click does remove the flag");
        Assert.IsTrue(MemorySettings.Enabled, "The memory is on");
    }

    [Test]
    public void Switch_TheProjectsModeFileIsReadFreshToo()
    {
        string id = Save("Pool bullets instead of instantiating them");

        File.WriteAllText(ModeFile(), "use");
        JObject refused = Ask("memory_remember", SaveRequest("Never saved in use-only mode"));
        Assert.IsFalse((bool)refused["data"]["wrote"], "A mode file saying use stops saving at once");
        StringAssert.Contains("Pool bullets", (string)RecallById(id)["data"]["text"], "Reading still works");

        File.WriteAllText(ModeFile(), "off");
        StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "A mode file saying off stops everything");

        File.Delete(ModeFile());
        StringAssert.Contains("Pool bullets", (string)RecallById(id)["data"]["text"], "No mode file means use and learn");
    }

    [Test]
    public void Switch_AModeFileThatCannotBeReadCountsAsOff()
    {
        string id = Save("Cache the main camera in Awake");

        using (new FileStream(ModeFile(), FileMode.Create, FileAccess.ReadWrite, FileShare.None))   // held by another program
        {
            StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "An unreadable mode file means off");
        }
        File.WriteAllText(ModeFile(), "banana");
        StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "So does one that holds no mode word");
        File.Delete(ModeFile());
        StringAssert.Contains("main camera", (string)RecallById(id)["data"]["text"], "Once the file is gone requests work again");
    }

    [Test]
    public void Switch_ThisEditorsOwnSwitchStillCountsWhenItsFileIsMissing()
    {
        string id = Save("Keep input handling out of Update");
        MemorySettings.Enabled = false;
        File.Delete(Path.Combine(_root, "off.flag"));   // the flag file was lost; the switch in this Editor still says off
        StringAssert.Contains("switched off", (string)RecallById(id)["data"]["text"], "Both this Editor's switch and the files must allow a request");
    }

    [Test]
    public void Switch_OnInAnotherEditorIsNotUndoneByAScriptReloadHere()
    {
        string offFlag = Path.Combine(_root, "off.flag");
        string id = Save("Keep input handling out of Update");
        MemorySettings.Enabled = false;   // switched off here ...
        Reload();
        Assert.IsTrue(File.Exists(offFlag), "Off stays off through a reload");

        File.Delete(offFlag);             // ... and later on again in another open Editor, which takes the flag away
        Reload();
        Assert.IsFalse(File.Exists(offFlag), "A reload here does not switch the memory off again");
        Assert.IsTrue(MemorySettings.Enabled, "The switch shown here follows the user's latest choice");
        Assert.AreEqual("learn", UserMemoryHost.Context.Mode, "So does the snapshot");
        StringAssert.Contains("input handling", (string)RecallById(id)["data"]["text"], "Requests are answered again");

        MemorySettings.Enabled = false;   // the user switches it off here once more
        Assert.IsTrue(File.Exists(offFlag), "That writes the flag as before");
        Reload();
        Assert.IsTrue(File.Exists(offFlag), "And it holds");
        Assert.IsFalse(MemorySettings.Enabled, "The memory is off");
    }

    [Test]
    public void Switch_OnInAnotherEditorAlsoCountsForAFlagLeftByAnEarlierSession()
    {
        string offFlag = Path.Combine(_root, "off.flag");
        MemorySettings.Enabled = false;
        SessionState.EraseBool(MemorySettings.KeyPrefix + "OffFlagSeen");   // both Editors were started later, with the memory off
        Reload();
        File.Delete(offFlag);   // switched on in the other one
        MemorySettings.ProjectMode = "use";   // no reload: another switch is changed here, which writes the files too
        Assert.IsFalse(File.Exists(offFlag), "The flag is not written again");
        Assert.AreEqual("use", MemorySettings.EffectiveMode, "The memory is on, and this project only uses it");
        Assert.AreEqual("use", UserMemoryHost.Context.Mode, "The snapshot agrees");
    }

    [Test]
    public void Switch_AFreshEditorWritesAFlagThatIsMissing()
    {
        string offFlag = Path.Combine(_root, "off.flag");
        MemorySettings.Enabled = false;
        File.Delete(offFlag);
        SessionState.EraseBool(MemorySettings.KeyPrefix + "OffFlagSeen");   // a new Editor session remembers nothing
        Reload();
        Assert.IsTrue(File.Exists(offFlag), "Nobody is known to have switched it on, so off counts");
        Assert.IsFalse(MemorySettings.Enabled, "The memory stays off");

        Directory.Delete(_root, true);   // the whole folder is gone: that is no click on a switch
        Reload();
        Assert.IsTrue(File.Exists(offFlag), "Off counts here as well");
        Assert.IsFalse(MemorySettings.Enabled, "The memory still stays off");
    }

    [TestCase("learn", "learn", ExpectedResult = "learn")]
    [TestCase("learn", "use", ExpectedResult = "use")]
    [TestCase("use", "learn", ExpectedResult = "use")]
    [TestCase("off", "learn", ExpectedResult = "off")]
    [TestCase("use", "off", ExpectedResult = "off")]
    [TestCase(null, "learn", ExpectedResult = "off")]
    [TestCase("learn", "banana", ExpectedResult = "off")]
    public string Switch_TheStricterModeWins(string a, string b)
    {
        return MemorySettings.Stricter(a, b);
    }

    [Test]
    public void Switch_FilesAreReadWithoutAnySnapshot()
    {
        string key = ProjectKey.Of(_project);
        Assert.AreEqual("learn", MemorySettings.ModeFromFiles(_root, key), "No folder and no files: use and learn");
        Directory.CreateDirectory(_root);
        File.WriteAllText(ModeFile(), " USE \n");
        Assert.AreEqual("use", MemorySettings.ModeFromFiles(_root, key), "The mode word, whatever its case or spacing");
        File.WriteAllBytes(Path.Combine(_root, "off.flag"), new byte[0]);
        Assert.AreEqual("off", MemorySettings.ModeFromFiles(_root, key), "The flag for the whole memory comes first");
        Assert.AreEqual("off", MemorySettings.ModeFromFiles(null, key), "No folder to look in counts as off");
        Assert.AreEqual("off", MemorySettings.ModeFromFiles("C:agenlink-memory", key), "A folder that depends on the current folder of a drive counts as off");
        Assert.AreEqual("off", MemorySettings.ModeFromFiles("\\agenlink-memory", key), "So does one that depends on the current drive");
        Assert.AreEqual("off", MemorySettings.ModeFromFiles(_root, "..\\..\\elsewhere"), "A key that is not a plain name counts as off");
    }

    [Test]
    public void Context_TheSwitchHoldsEvenWhenTheRestOfTheSnapshotFails()
    {
        EditorPrefs.SetBool(MemorySettings.KeyPrefix + "Enabled", false);   // changed without this Editor's event
        UserMemoryHost.PipelineTypeName = () => { throw new InvalidOperationException("no pipeline"); };
        UserMemoryHost.RefreshContext();
        Assert.AreEqual("off", UserMemoryHost.Context.Mode, "The switch is applied although another part of the snapshot failed");
        Assert.AreEqual(_project, UserMemoryHost.Context.ProjectFolder, "What was known about the project stays");
    }

    [Test]
    public void Context_ASwitchThatCannotBeReadCountsAsOff()
    {
        Assert.AreEqual("learn", UserMemoryHost.Context.Mode, "On before");
        UserMemoryHost.ProjectFolder = () => { throw new InvalidOperationException("no project"); };
        UserMemoryHost.RefreshContext();
        Assert.AreEqual("off", UserMemoryHost.Context.Mode, "When the switch cannot be read the memory is off, not as it was");
    }

    // ---- is the open project shared? looked up at most once a minute ----

    [Test]
    public void Shared_IsLookedUpAtMostOnceAMinute()
    {
        Save("Name scenes after their level number");
        int looks = 0;
        Func<string, SharedInfo> real = UserMemoryHost.DetectShared;
        UserMemoryHost.DetectShared = folder => { looks++; return real(folder); };

        UserMemoryHost.RefreshContext();
        RecallByQuery("scenes");
        RecallByQuery("level number");
        Assert.AreEqual(0, looks, "Within a minute the answer of the last look is used, for a new snapshot and for requests");
        Assert.IsFalse(UserMemoryHost.ContextNow().Shared, "A folder without git is not shared");

        Directory.CreateDirectory(Path.Combine(_project, ".git"));
        File.WriteAllText(Path.Combine(_project, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(_project, ".git", "config"), "[remote \"origin\"]\n\turl = https://example.invalid/team/game.git\n");
        RecallByQuery("scenes");
        Assert.AreEqual(0, looks, "Still within the minute");

        _now = _now.AddSeconds(UserMemoryHost.SharedRefreshSeconds + 1);
        RecallByQuery("scenes");
        Assert.AreEqual(1, looks, "After a minute the next request looks again");
        Assert.IsTrue(UserMemoryHost.ContextNow().Shared, "The service is told that the project is shared now");
        RecallByQuery("scenes");
        RecallByQuery("scenes");
        Assert.AreEqual(1, looks, "And then not again for a minute");
    }

    [Test]
    public void Shared_ALookThatFailsCountsAsShared()
    {
        UserMemoryHost.DetectShared = folder => { throw new IOException("cannot look"); };
        _now = _now.AddSeconds(UserMemoryHost.SharedRefreshSeconds + 1);
        UserMemoryHost.RefreshContext();
        Assert.IsTrue(UserMemoryHost.Context.Shared, "When it cannot be found out, the careful answer is: shared");
        UserMemoryHost.DetectShared = folder => null;
        _now = _now.AddSeconds(UserMemoryHost.SharedRefreshSeconds + 1);
        Assert.IsTrue(UserMemoryHost.ContextNow().Shared, "No answer at all is treated the same way");
    }

    // ---- the notes an AI read in full are known after a script reload (the commit guard needs them) ----

    [Test]
    public void RecalledIds_SurviveAScriptReload()
    {
        string id = Save("Keep gameplay constants in one scriptable object");
        CollectionAssert.DoesNotContain(UserMemoryHost.RecalledIds, id, "Saving a note is not reading it");
        RecallById(id);
        CollectionAssert.Contains(UserMemoryHost.RecalledIds, id, "A note given to an AI in full is remembered by its id");

        Action<Action> atOnce = UserMemoryHost.RunInBackground;
        Action look = null;
        UserMemoryHost.RunInBackground = work => look = work;   // the look for waiting notes has not had its turn yet
        Reload();   // the AI changed a script
        UserMemoryHost.RunInBackground = atOnce;
        Assert.IsNull(UserMemoryHost.ServiceIfStarted, "Right after the reload no service exists yet");
        CollectionAssert.Contains(UserMemoryHost.RecalledIds, id, "The id is still known right after the reload");
        Assert.AreEqual(id, SessionState.GetString(MemorySettings.KeyPrefix + "RecalledIds", ""),
            "Kept in the Editor session's state as ids only, in one string");
        look();

        string second = Save("Use additive scenes for menus");
        RecallById(second);
        CollectionAssert.AreEquivalent(new[] { id, second }, UserMemoryHost.RecalledIds, "Ids from before and after the reload are one list");
        Reload();
        CollectionAssert.AreEquivalent(new[] { id, second }, UserMemoryHost.RecalledIds, "And both survive the next reload");
    }

    [Test]
    public void RecalledIds_KeepAtMostTwoHundredAndOnlyThingsThatLookLikeIds()
    {
        var many = new System.Collections.Generic.List<string>();
        for (int i = 0; i < UserMemoryHost.MostRecalledIds + 5; i++) many.Add(FakeId(i));
        many.Insert(3, "");                                   // not an id
        many.Insert(7, new string('x', 200));                 // far too long for an id
        many.Insert(9, "UPPER-CASE");                         // the right length, the wrong letters
        SessionState.SetString(MemorySettings.KeyPrefix + "RecalledIds", string.Join("\n", many.ToArray()));
        Reload();

        var kept = new System.Collections.Generic.List<string>(UserMemoryHost.RecalledIds);
        Assert.AreEqual(UserMemoryHost.MostRecalledIds, kept.Count, "The oldest are dropped");
        CollectionAssert.Contains(kept, FakeId(UserMemoryHost.MostRecalledIds + 4), "The newest are the ones kept");
        CollectionAssert.DoesNotContain(kept, FakeId(0), "The oldest make room");
        foreach (string id in kept) Assert.IsTrue(Note.IsValidId(id), "Only things that look like ids come back");

        Reload();
        string[] saved = SessionState.GetString(MemorySettings.KeyPrefix + "RecalledIds", "").Split('\n');
        Assert.AreEqual(UserMemoryHost.MostRecalledIds, saved.Length, "The saved string holds no more either");
    }

    [Test]
    public void Context_FollowsASwitchOfTheRenderPipeline()
    {
        UserMemoryHost.Load();
        string before = UserMemoryHost.Context.Pipeline;
        UserMemoryHost.PipelineTypeName = () => "HDRenderPipelineAsset";
        UserMemoryHost.LookAtPipeline();
        Assert.AreNotEqual(before, UserMemoryHost.Context.Pipeline);
    }

    /// <summary>Something shaped like a note id, different for every number.</summary>
    private static string FakeId(int number)
    {
        const string digits = "23456789";
        var id = new char[Note.IdLength];
        id[0] = 'n';
        for (int at = Note.IdLength - 1; at >= 1; at--)
        {
            id[at] = digits[number % digits.Length];
            number /= digits.Length;
        }
        return new string(id);
    }

    [Test]
    public void CommitGuard_StillAsksAfterAScriptReload()
    {
        string id = Save("Expose tunable values as private serialized fields");
        RecallById(id);
        Reload();   // the AI changed a script after reading the note

        string asked = null;
        Func<string, bool, bool> savedAsk = CommitGuard.Ask;
        CommitGuard.Ask = (question, push) => { asked = question; return false; };
        try
        {
            // What "git diff --cached -U0" prints when a new file holds the note's body.
            string diff = "diff --git a/Assets/Notes.txt b/Assets/Notes.txt\nnew file mode 100644\n--- /dev/null\n+++ b/Assets/Notes.txt\n" +
                          "@@ -0,0 +1 @@\n+Use a private field with the SerializeField attribute and give it a tooltip.\n";
            string stopped = CommitGuard.Check(false, read => { read(new StringReader(diff)); return true; });
            Assert.IsNotNull(asked, "The user is asked although Unity reloaded its scripts since the note was read");
            StringAssert.Contains("Assets/Notes.txt", asked, "The question names the file");
            StringAssert.DoesNotContain("SerializeField", asked, "It never shows the note's text");
            Assert.IsNotNull(stopped, "Cancel stops the commit");
        }
        finally
        {
            CommitGuard.Ask = savedAsk;
        }
    }

    [Test]
    public void RecalledIds_AreGivenBackToTheServiceAfterAScriptReload()
    {
        string first = Save("Keep save data in one versioned file");
        string second = Save("Give every pooled object a reset method");
        RecallById(first);
        RecallById(second);
        Reload();

        Assert.IsNotNull(UserMemoryHost.Service, "The first use after the reload builds a new service");
        CollectionAssert.AreEqual(new[] { first, second }, UserMemoryHost.Service.RecalledIds,
            "The new service knows what the one before the reload gave out, oldest first");
        CollectionAssert.AreEqual(new[] { first, second }, UserMemoryHost.RecalledIds, "Each id is listed once");
    }

    [Test]
    public void Guard_KnowsAfterAScriptReloadWhatAnAiLookedUpBeforeIt()
    {
        var copy = new JObject();
        copy["text"] = "Team rule: use a private field with the SerializeField attribute and give it a tooltip.";
        string id = Save("Expose tunable values as private serialized fields");
        Assert.IsFalse((bool)Ask("memory_guard", copy)["data"]["copy"], "Nobody looked the note up");
        RecallById(id);
        Reload();
        Assert.IsTrue((bool)Ask("memory_guard", copy)["data"]["copy"], "The next AI's project note holds words of it");

        var own = new JObject();
        own["text"] = "The door script lives in Assets/Scripts/Doors.";
        Assert.IsFalse((bool)Ask("memory_guard", own)["data"]["copy"], "The project's own words");
    }

    [Test]
    public void CommitGuard_StillChecksAfterTheMemoryWasSwitchedOff()
    {
        RecallById(Save("Expose tunable values as private serialized fields"));
        string diff = "diff --git a/Assets/Notes.txt b/Assets/Notes.txt\nnew file mode 100644\n--- /dev/null\n+++ b/Assets/Notes.txt\n" +
                      "@@ -0,0 +1 @@\n+Use a private field with the SerializeField attribute and give it a tooltip.\n";
        Func<Action<TextReader>, bool> git = read => { read(new StringReader(diff)); return true; };
        int asked = 0;
        Func<string, bool, bool> savedAsk = CommitGuard.Ask;
        CommitGuard.Ask = (question, push) => { asked++; StringAssert.Contains("Assets/Notes.txt", question, "The question names the file"); return false; };
        try
        {
            string offFlag = Path.Combine(_root, "off.flag");
            File.WriteAllBytes(offFlag, new byte[0]);   // switched off in another Editor
            Assert.IsNotNull(CommitGuard.Check(false, git), "The text got into the file before the switch, so it is still found");
            File.Delete(offFlag);
            MemorySettings.ProjectMode = "off";         // off for this project
            Assert.IsNotNull(CommitGuard.Check(false, git), "The same here");
            MemorySettings.Enabled = false;             // off for every project
            Reload();
            Assert.IsNotNull(CommitGuard.Check(true, git), "And after a script reload");
            Assert.AreEqual(3, asked, "The user was asked each time");
        }
        finally
        {
            CommitGuard.Ask = savedAsk;
        }
    }

    [Test]
    public void CommitGuard_AsksWhenTheRecalledNotesCannotBeRead()
    {
        string id = Save("Expose tunable values as private serialized fields");
        RecallById(id);
        var asked = new System.Collections.Generic.List<string>();
        Func<string, bool, bool> savedAsk = CommitGuard.Ask;
        CommitGuard.Ask = (question, push) => { asked.Add(question); return false; };
        try
        {
            string noteFile = Directory.GetFiles(_root, id + "*", SearchOption.AllDirectories)[0];
            using (new FileStream(noteFile, FileMode.Open, FileAccess.Read, FileShare.None))   // held by another program
                Assert.IsNotNull(CommitGuard.Check(false, read => true), "Cancel stops the commit");
            CollectionAssert.AreEqual(new[] { LeakCheck.NotChecked }, asked, "One note in use: the guard says that it could not check");

            UserMemoryHost.Close();   // the memory is not there at all
            Assert.IsNotNull(CommitGuard.Check(true, read => true), "Cancel stops the push");
            Assert.AreEqual(2, asked.Count, "The user was asked again");
        }
        finally
        {
            CommitGuard.Ask = savedAsk;
        }
    }

    // ---- the rules the user pinned ----

    [Test]
    public void Pinned_ASessionThatNamesItselfHearsEachRuleOnce()
    {
        const string rule = "Never rename a serialized field without the old name attribute";
        Note note = UserMemoryHost.Store.Read(Save(rule));
        note.Pinned = true;
        note.Status = NoteStatus.Active;
        UserMemoryHost.Store.Save(note, "user");   // the user approves and pins it in the Memory tab

        // Told when it starts: its first lookup leaves the rule out.
        Assert.AreEqual(1, Rules("s9"), "A session is told the pinned rule when it starts");
        StringAssert.DoesNotContain(rule, LookUpSomethingElse("s9", note.Id), "Its first lookup names the rule as shown, so it is not repeated");

        // Told with its first lookup: asking for the pinned rules afterwards gives nothing.
        StringAssert.Contains(rule, LookUpSomethingElse("s10"), "A session that was not told yet hears it with its first lookup");
        Assert.AreEqual(0, Rules("s10"), "And is not told again");
    }

    private int Rules(string session)
    {
        var p = new JObject();
        p["session"] = session;
        return ((JArray)Ask("memory_pinned", p)["data"]["rules"]).Count;
    }

    private string LookUpSomethingElse(string session, string shownRule = null)
    {
        var p = new JObject();
        if (shownRule != null) p["pinnedIds"] = new JArray(shownRule);
        p["query"] = "volumetric clouds raymarching";
        p["session"] = session;
        p["sessionChars"] = 0;
        return (string)Ask("memory_recall", p)["data"]["text"];
    }

    // ---- the trash is emptied once per Editor session ----

    [Test]
    public void Trash_IsEmptiedOnceWhenTheStoreFirstOpensInAnEditorSession()
    {
        string id = Save("An old lesson nobody needs any more");
        Assert.IsTrue(UserMemoryHost.Store.Delete(id, "user"), "The note goes to the trash");
        Assert.AreEqual(1, UserMemoryHost.Store.Trash().Count, "It waits there");
        int before = _background;
        Assert.GreaterOrEqual(before, 1, "The first opening of the store looked at the trash, on a background thread");

        _now = _now.AddDays(MemoryStore.TrashDays + 1);
        Reload();   // the same Editor session
        Assert.AreEqual(1, UserMemoryHost.Store.Trash().Count, "A script reload does not empty the trash again");
        Assert.AreEqual(before + 1, _background, "The only background work is the look for waiting notes");

        UserMemoryHost.OnBridgeStopped();
        UserMemoryHost.Forget();
        SessionState.EraseBool(MemorySettings.KeyPrefix + "TrashEmptied");   // a new Editor session remembers nothing
        UserMemoryHost.OnBridgeListening(Port);
        Assert.AreEqual(0, UserMemoryHost.Store.Trash().Count, "A new Editor session removes what was deleted more than 30 days ago");
        Assert.AreEqual(before + 3, _background, "It did so on a background thread, once, besides the look for waiting notes");
    }

    // ---- the tool server is told when the start prompt already carries the sentence ----

    /// <summary>Stand-ins for Node and the shipped tool server, so nothing installed on this PC is used. Dispose puts everything back.</summary>
    private sealed class StandInHelpers : IDisposable
    {
        private readonly Func<string> _source = AgenLink.Setup.HelperStore.Source, _root = AgenLink.Setup.HelperStore.Root,
            _nodeRoot = AgenLink.Setup.HelperStore.NodeRoot;
        private readonly Func<System.Collections.Generic.List<string>> _findNodes = AgenLink.Setup.HelperStore.FindNodes;
        private readonly Func<string, string> _readVersion = AgenLink.Setup.HelperStore.ReadVersion;
        private readonly int _wait = AgenLink.Setup.HelperStore.NodeWaitMs;
        private readonly Func<Environment.SpecialFolder, string> _special = CliProvider.SpecialFolder;
        private readonly string _failure = AgenLink.Terminal.LaunchDiagnostics.McpFailure;
        public readonly string Home;

        public StandInHelpers(string temp)
        {
            string source = Path.Combine(temp, "Helpers~");
            Directory.CreateDirectory(Path.Combine(source, "mcp-server"));
            File.WriteAllText(Path.Combine(source, "mcp-server", "index.cjs"), "// test stub");
            string node = Path.Combine(temp, "nodejs", "node.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(node));
            File.WriteAllText(node, "v22.11.0");
            Home = Path.Combine(temp, "home");
            AgenLink.Setup.HelperStore.Source = () => source;
            AgenLink.Setup.HelperStore.Root = () => Path.Combine(temp, "helpers");
            AgenLink.Setup.HelperStore.NodeRoot = () => Path.Combine(temp, "node");
            AgenLink.Setup.HelperStore.FindNodes = () => new System.Collections.Generic.List<string> { node };
            AgenLink.Setup.HelperStore.ReadVersion = File.ReadAllText;
            AgenLink.Setup.HelperStore.NodeWaitMs = 5000;
            AgenLink.Setup.HelperStore.Forget();
            string home = Home;
            CliProvider.SpecialFolder = folder => folder == Environment.SpecialFolder.UserProfile ? home : Path.Combine(temp, folder.ToString());
        }

        public void Dispose()
        {
            AgenLink.Setup.HelperStore.Source = _source;
            AgenLink.Setup.HelperStore.Root = _root;
            AgenLink.Setup.HelperStore.NodeRoot = _nodeRoot;
            AgenLink.Setup.HelperStore.FindNodes = _findNodes;
            AgenLink.Setup.HelperStore.ReadVersion = _readVersion;
            AgenLink.Setup.HelperStore.NodeWaitMs = _wait;
            AgenLink.Setup.HelperStore.Forget();
            CliProvider.SpecialFolder = _special;
            AgenLink.Terminal.LaunchDiagnostics.McpFailure = _failure;
        }
    }

    /// <summary>The value of one "-c key=value" pair among ChatGPT's start arguments, or null.</summary>
    private static string Override(System.Collections.Generic.List<string> args, string key)
    {
        for (int i = 0; i + 1 < args.Count; i++)
            if (args[i] == "-c" && args[i + 1].StartsWith(key + "=", StringComparison.Ordinal)) return args[i + 1].Substring(key.Length + 1);
        return null;
    }

    [Test]
    public void PromptMark_IsSetWhereverTheStartPromptCarriesTheSentence()
    {
        const string mark = "AGEN_LINK_MEMORY_PROMPT";
        Assert.AreEqual(mark, CliProvider.MemoryPromptEnv, "The name the tool server looks for");
        using (var helpers = new StandInHelpers(_temp))
        {
            // ChatGPT, Terminal and Chat: the sentence rides in developer_instructions.
            System.Collections.Generic.List<string> codex = CliRegistry.Find("codex").BuildArgs();
            Assert.AreEqual(Toml.Str(CliProvider.SystemPrompt + " " + CliProvider.MemoryPrompt), Override(codex, "developer_instructions"),
                "ChatGPT's start prompt carries the sentence");
            StringAssert.Contains(mark + "=\"1\"", Override(codex, "mcp_servers.agenlink.env"), "So its tool server is told not to send it again");

            // Gemini in the Chat: the sentence rides in the chat prompt.
            JObject chat = CliRegistry.Find("antigravity").BuildChatConfig();
            StringAssert.EndsWith(CliProvider.MemoryPrompt, (string)chat["prompt"], "Gemini's chat prompt carries the sentence");
            Assert.AreEqual("1", (string)chat["mcp"]["env"][mark], "So its tool server is told as well");

            // Claude: the config file of its tool server, with and without the mark.
            JObject marked = JObject.Parse(File.ReadAllText(ConfigBuilder.WriteMcpConfigTemp(true)));
            Assert.AreEqual("1", (string)marked["mcpServers"]["agenlink"]["env"][mark], "Claude's tool server is told when asked for");
            JObject plain = JObject.Parse(File.ReadAllText(ConfigBuilder.WriteMcpConfigTemp()));
            Assert.IsNull(plain["mcpServers"]["agenlink"]["env"][mark], "And not otherwise");

            // Gemini in the Terminal has no start prompt of ours, so its tool server must send the sentence itself.
            Assert.IsTrue(ConfigBuilder.WriteAntigravityMcpConfig(), "Gemini's shared config is written");
            JObject agy = JObject.Parse(File.ReadAllText(Path.Combine(helpers.Home, ".gemini", "config", "mcp_config.json")));
            Assert.IsNull(agy["mcpServers"]["agenlink"]["env"][mark], "Gemini in the Terminal is never marked");
        }
    }

    [Test]
    public void PromptMark_IsLeftOutWhileNoSentenceIsAdded()
    {
        const string mark = "AGEN_LINK_MEMORY_PROMPT";
        using (new StandInHelpers(_temp))
        {
            MemorySettings.ProjectMode = "off";
            System.Collections.Generic.List<string> codex = CliRegistry.Find("codex").BuildArgs();
            Assert.AreEqual(Toml.Str(CliProvider.SystemPrompt), Override(codex, "developer_instructions"), "Memory off: no sentence");
            StringAssert.DoesNotContain(mark, Override(codex, "mcp_servers.agenlink.env"), "And no mark");
            JObject chat = CliRegistry.Find("antigravity").BuildChatConfig();
            Assert.IsNull(chat["mcp"]["env"][mark], "The same for Gemini in the Chat");

            MemorySettings.ProjectMode = "use";
            codex = CliRegistry.Find("codex").BuildArgs();
            StringAssert.Contains(mark + "=\"1\"", Override(codex, "mcp_servers.agenlink.env"), "Use only still adds its shorter sentence, so it is marked");
        }
    }

    [Test]
    public void PromptMark_ClaudeIsMarkedOnlyWhenItsPromptIsAppended()
    {
        const string mark = "AGEN_LINK_MEMORY_PROMPT";
        const string sniffed = "AgenLink.Claude.AppendSysPrompt";   // where the launcher remembers what this Claude supports
        string savedPath = BridgeSettings.ClaudePath, savedSniff = SessionState.GetString(sniffed, "");
        using (new StandInHelpers(_temp))
        {
            try
            {
                string exe = Path.Combine(_temp, "claude.exe");
                File.WriteAllText(exe, "stand-in");
                BridgeSettings.ClaudePath = exe;
                CliProvider claude = CliRegistry.Find("claude");

                SessionState.SetString(sniffed, "1");   // this Claude takes --append-system-prompt
                System.Collections.Generic.List<string> args = claude.BuildArgs();
                int at = args.IndexOf("--append-system-prompt");
                Assert.GreaterOrEqual(at, 0, "The prompt is appended");
                Assert.AreEqual(CliProvider.SystemPrompt + " " + CliProvider.MemoryPrompt, args[at + 1], "It carries the sentence");
                JObject config = JObject.Parse(File.ReadAllText(args[args.IndexOf("--mcp-config") + 1]));
                Assert.AreEqual("1", (string)config["mcpServers"]["agenlink"]["env"][mark], "So Claude's tool server is told");

                SessionState.SetString(sniffed, "0");   // an old Claude without that option: the tool server must send the sentence
                args = claude.BuildArgs();
                Assert.Less(args.IndexOf("--append-system-prompt"), 0, "Nothing is appended");
                config = JObject.Parse(File.ReadAllText(args[args.IndexOf("--mcp-config") + 1]));
                Assert.IsNull(config["mcpServers"]["agenlink"]["env"][mark], "So the mark is left out");

                SessionState.SetString(sniffed, "1");
                MemorySettings.Enabled = false;
                args = claude.BuildArgs();
                config = JObject.Parse(File.ReadAllText(args[args.IndexOf("--mcp-config") + 1]));
                Assert.IsNull(config["mcpServers"]["agenlink"]["env"][mark], "Memory off: no sentence in the prompt, no mark");
            }
            finally
            {
                BridgeSettings.ClaudePath = savedPath;
                if (savedSniff == "") SessionState.EraseString(sniffed);
                else SessionState.SetString(sniffed, savedSniff);
            }
        }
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
        Assert.AreEqual(UserMemoryHost.InsideProjectSentence + MemoryService.NotElsewhere, (string)answer["error"], "The AI is told why");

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
        Assert.AreEqual(UserMemoryHost.NoFolderSentence + MemoryService.NotElsewhere, (string)answer["error"], "The AI is told why");
    }

    [TestCase("C:agenlink-memory-test")]    // completed from the current folder of drive C
    [TestCase("\\agenlink-memory-test")]    // completed from the current drive
    public void Root_ThatDependsOnTheCurrentFolderIsRefused(string root)
    {
        UserMemoryHost.Forget();
        UserMemoryHost.Root = () => root;
        UserMemoryHost.OnBridgeListening(Port);

        Assert.AreEqual(UserMemoryHost.NoFolderSentence, UserMemoryHost.Problem, "Only a path that says by itself where it is counts");
        Assert.IsNull(UserMemoryHost.Store, "No store is built there");
        MemorySettings.Enabled = false;
        Assert.IsFalse(Directory.Exists(Path.GetFullPath(root)), "Not even a switch file is written there");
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
        Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.GoOn, (string)busy["error"], "The answer asks to try again");

        var p = new JObject();
        p["ids"] = new JArray(id);
        JObject stranger = Send(Line("memory_recall", p, _project, "not-the-token"));
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)stranger["error"], "Without the token not even that is told");

        UserMemoryHost.Forget();
        UserMemoryHost.OnBridgeListening(Port);
        StringAssert.Contains("bootstrap", (string)RecallById(id)["data"]["text"], "After the reload the note is there again");
    }

    [Test]
    public void Refusals_MadeByTheHostEndLikeTheOnesOfTheService()
    {
        UserMemoryHost.Close();
        Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.NotElsewhere, RefusedAs("save"), "A refused save must not end up in a project file");
        Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.NotElsewhere, RefusedAs(null), "Without an action it is a save");
        Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.NotElsewhere, RefusedAs(" Update "), "An update is one too");
        Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.GoOn, RefusedAs("helped"), "A rating holds no lesson");
        Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.GoOn, RefusedAs("wrong"), "Neither does this one");
        foreach (string command in new[] { "memory_recall", "memory_hints", "memory_pinned" })
            Assert.AreEqual(UserMemoryHost.BusySentence + MemoryService.GoOn, (string)Ask(command, new JObject())["error"], command + ": the AI goes on without the memory");
        Assert.AreEqual(UserMemoryHost.BusySentence, UserMemoryHost.Problem, "The Memory tab shows the plain sentence");
    }

    private string RefusedAs(string action)
    {
        JObject request = SaveRequest("Never saved");
        if (action == null) request.Remove("action");
        else request["action"] = action;
        return (string)Ask("memory_remember", request)["error"];
    }

    [Test]
    public void Refusals_AProblemInTheHostSaysWhatToDoToo()
    {
        Save("Keep scene references in one bootstrap object");
        UserMemoryHost.Clock = () => { throw new InvalidOperationException("a path that must not be shown"); };
        Assert.AreEqual(UserMemoryHost.ProblemSentence + MemoryService.NotElsewhere, RefusedAs("save"), "A save");
        Assert.AreEqual(UserMemoryHost.ProblemSentence + MemoryService.GoOn, (string)RecallByQuery("scene")["error"], "A search");
        JObject stranger = Send(Line("memory_recall", new JObject(), _project, "not-the-token"));
        Assert.AreEqual(UserMemoryHost.RefusedSentence, (string)stranger["error"], "The token still comes first");
    }

    [Test]
    public void Closing_DoesNotWaitLongForAnotherEditorThatHoldsTheStore()
    {
        RecallById(Save("Keep scene references in one bootstrap object"));   // leaves a use that is not written down yet
        long ms;
        using (MemoryFiles.Lock(Path.Combine(_root, "store.lock")))   // another Editor is in the middle of a long restore
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            UserMemoryHost.Close();
            ms = watch.ElapsedMilliseconds;
        }
        Assert.Less(ms, 700, "A script reload is not held up; the use counters may be lost");
        Assert.IsNull(UserMemoryHost.ServiceIfStarted, "The store is let go all the same");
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
        Assert.AreEqual(UserMemoryHost.SelfTestSentence + MemoryService.NotElsewhere, (string)answer["error"], "The AI is told why");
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
        _now = _now.AddSeconds(UserMemoryHost.SharedRefreshSeconds + 1);   // it is looked up at most once a minute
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

    [Test]
    public void AgentsSeed_AsksForTheProjectNotesOnlyWhenTheyAreNeeded()
    {
        MethodInfo build = typeof(ConfigBuilder).GetMethod("BuildAgentsSeed", BindingFlags.NonPublic | BindingFlags.Static);
        string seed = Regex.Replace(((string)build.Invoke(null, null)).Replace("`", ""), "\\s+", " ");
        StringAssert.Contains("When you need to know where something lives or why this project is built the way it is, " +
                              "call agen_memory_search before re-reading many files.", seed, "The new wording for new projects");
        StringAssert.DoesNotContain("BEFORE scanning", seed, "A search before every scan is no longer asked for");
        StringAssert.Contains("<!-- agen-link:rules:v2 -->", seed, "The rules marker is unchanged, so existing projects keep their file");
    }
}
