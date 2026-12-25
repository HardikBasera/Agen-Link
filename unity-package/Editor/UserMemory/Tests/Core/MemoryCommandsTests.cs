using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using AgenLink.UserMemory;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

/// <summary>
/// The memory's bridge commands: one request line in, one response line out. The lines here are the ones the Node
/// helper sends (mcp-server/src/userMemory.ts), with its parameter names. Each test has a real store in its own
/// temp folder.
/// </summary>
public class MemoryCommandsTests
{
    private const string Project = "D:/Games/SpaceMiner";
    // Not a real token and not shaped like one: the bridge's token is random and never in a source file.
    private static readonly string Token = string.Concat("bridge", "-test-", "value-", "0123456789");

    private sealed class StandIn : IKeyProtector
    {
        public string Name { get { return "test"; } }
        public bool Available { get { return true; } }
        public byte[] Protect(byte[] key) { return Turned(key); }
        public byte[] Unprotect(byte[] wrapped) { return Turned(wrapped); }

        private static byte[] Turned(byte[] bytes)
        {
            var copy = (byte[])bytes.Clone();
            Array.Reverse(copy);
            return copy;
        }
    }

    private string _folder;
    private DateTime _now;
    private MemoryStore _store;
    private MemoryContext _context;
    private MemoryService _service;
    private Func<string> _user, _machine, _home;

    [SetUp]
    public void SetUp()
    {
        _user = SecretScrubber.UserName; _machine = SecretScrubber.MachineName; _home = SecretScrubber.HomePath;
        SecretScrubber.UserName = () => "devuser";
        SecretScrubber.MachineName = () => "BUILDBOX7";
        SecretScrubber.HomePath = () => "C:\\Users\\devuser";

        _folder = Path.Combine(Path.GetTempPath(), "agenlink-memory-" + Guid.NewGuid().ToString("N"));
        _now = new DateTime(2026, 12, 24, 10, 0, 0, DateTimeKind.Utc);
        _store = new MemoryStore(_folder, new StandIn(), () => _now);
        _context = new MemoryContext { ProjectFolder = Project, ProjectKey = ProjectKey.Of(Project), ProjectLabel = "SpaceMiner", UnityVersion = "6000.3.25f1", UnityMajor = "6000", Ai = "Claude", Mode = "learn" };
        _service = new MemoryService(_store, () => _context, () => _now);
    }

    [TearDown]
    public void TearDown()
    {
        SecretScrubber.UserName = _user; SecretScrubber.MachineName = _machine; SecretScrubber.HomePath = _home;
        try
        {
            _store.Dispose();
        }
        catch (Exception)
        {
        }
        // A virus scanner may still be looking at a file: try a few times before giving up.
        for (int attempt = 0; Directory.Exists(_folder); attempt++)
        {
            try
            {
                Directory.Delete(_folder, true);
            }
            catch (Exception e) when (attempt < 8 && (e is IOException || e is UnauthorizedAccessException))
            {
                Thread.Sleep(50);
            }
        }
    }

    // ---- helpers ------------------------------------------------------------------------------------------------------

    private static List<string> L(params string[] items) { return new List<string>(items); }

    private Note Seed(string type, string title, string summary = "", string body = "", Action<Note> more = null)
    {
        var note = new Note { Type = type, Title = title, Summary = summary, Body = body, Status = NoteStatus.Active, Source = NoteSource.User, Scrub = SecretScrubber.Version };
        if (more != null) more(note);
        _now = _now.AddSeconds(1);
        return _store.Save(note, "test");
    }

    private Note SeedCs0104()
    {
        return Seed(NoteTypes.Mistake, "Qualify UnityEngine.Debug in files that import System.Diagnostics", "CS0104 after adding a using System line",
            "Two namespaces define Debug.\n\nWrite UnityEngine.Debug or add an alias.", n => n.Triggers = L("CS0104"));
    }

    /// <summary>A request line as the Node helper writes it: id, command, params, project, token, in that order.</summary>
    private static string Line(string command, JObject parameters = null)
    {
        return new JObject { ["id"] = "r1", ["command"] = command, ["params"] = parameters ?? new JObject(), ["project"] = Project, ["token"] = Token }.ToString(Formatting.None);
    }

    /// <summary>The same line with one top-level field changed, or taken out when the value is null.</summary>
    private static string LineWith(string command, string field, JToken value)
    {
        JObject o = JObject.Parse(Line(command));
        if (value == null) o.Remove(field);
        else o[field] = value;
        return o.ToString(Formatting.None);
    }

    private string Handle(string line)
    {
        string response = null;
        Assert.DoesNotThrow(() => response = MemoryCommands.Handle(line, _service, Token, Project));
        AssertOneLineOfJson(response);
        return response;
    }

    private JObject Data(string command, JObject parameters = null)
    {
        JObject answer = JObject.Parse(Handle(Line(command, parameters)));
        Assert.AreEqual("r1", (string)answer["id"]);
        Assert.IsTrue((bool)answer["ok"], "the answer: " + answer.ToString(Formatting.None));
        Assert.IsNull(answer["error"]);
        var data = answer["data"] as JObject;
        Assert.IsNotNull(data, "an answer has a data object");
        return data;
    }

    private static void AssertOneLineOfJson(string response)
    {
        Assert.IsNotNull(response);
        Assert.Less(response.IndexOf('\n'), 0, "no line feed inside a response");
        Assert.Less(response.IndexOf('\r'), 0, "no carriage return inside a response");
        JObject answer = null;
        Assert.DoesNotThrow(() => answer = JObject.Parse(response), "a response is one JSON object");
        Assert.AreEqual(JTokenType.Boolean, answer["ok"].Type);
        Assert.IsNotNull(answer.Property("id"), "the id is always there, even as null");
        if ((bool)answer["ok"]) Assert.AreEqual(JTokenType.Object, answer["data"].Type);
        else Assert.AreEqual(JTokenType.String, answer["error"].Type);
    }

    private static void AssertRefused(string response, string sentence)
    {
        AssertOneLineOfJson(response);
        JObject answer = JObject.Parse(response);
        Assert.IsFalse((bool)answer["ok"]);
        Assert.AreEqual(sentence, (string)answer["error"]);
        Assert.IsNull(answer["data"], "a refusal carries no data");
        StringAssert.DoesNotContain(Token, response, "the token never travels back");
    }

    private static List<string> Names(JObject o)
    {
        var names = new List<string>();
        foreach (JProperty p in o.Properties()) names.Add(p.Name);
        return names;
    }

    private static List<string> Strings(JToken array)
    {
        var list = new List<string>();
        foreach (JToken t in (JArray)array) list.Add((string)t);
        return list;
    }

    // ---- which commands -----------------------------------------------------------------------------------------------

    [TestCase("memory_recall", ExpectedResult = true)]
    [TestCase("memory_remember", ExpectedResult = true)]
    [TestCase("memory_hints", ExpectedResult = true)]
    [TestCase("memory_pinned", ExpectedResult = true)]
    [TestCase("memory_guard", ExpectedResult = true)]
    [TestCase("memory_search", ExpectedResult = false)]
    [TestCase("memory_append", ExpectedResult = false)]
    [TestCase("MEMORY_RECALL", ExpectedResult = false)]
    [TestCase("memory_recall ", ExpectedResult = false)]
    [TestCase("ping", ExpectedResult = false)]
    [TestCase("", ExpectedResult = false)]
    [TestCase(null, ExpectedResult = false)]
    public bool IsMemoryCommand_KnowsItsFiveCommands(string command)
    {
        return MemoryCommands.IsMemoryCommand(command);
    }

    // ---- token --------------------------------------------------------------------------------------------------------

    [Test]
    public void Handle_GoodTokenGetsAnAnswer()
    {
        SeedCs0104();
        string response = Handle(Line("memory_recall"));
        StringAssert.StartsWith("{\"id\":\"r1\",\"ok\":true,\"data\":{\"text\":\"1 note: 1 mistake.", response);
        StringAssert.DoesNotContain(Token, response);
    }

    [Test]
    public void Handle_WrongTokenIsRefused()
    {
        Note note = SeedCs0104();
        var wrong = new List<JToken>
        {
            "wrong", Token + "x", Token.Substring(0, Token.Length - 1), Token.Substring(0, Token.Length - 1) + "X", " " + Token, Token.ToUpperInvariant(),
            "", 12345, true, new JArray(Token), new JObject { ["token"] = Token },
        };
        foreach (JToken token in wrong)
        {
            foreach (string command in new[] { "memory_recall", "memory_remember", "memory_hints", "memory_pinned", "memory_guard" })
            {
                string response = Handle(LineWith(command, "token", token));
                Assert.AreEqual("{\"id\":\"r1\",\"ok\":false,\"error\":\"This request may not use the memory.\"}", response, "token " + token.ToString(Formatting.None));
            }
        }
        Assert.AreEqual(0, _service.RecalledIds.Count);
        Assert.AreEqual(1, _store.Entries().Count);
        Assert.IsNotNull(note);
    }

    [Test]
    public void Handle_MissingTokenIsRefused()
    {
        SeedCs0104();
        AssertRefused(Handle(LineWith("memory_recall", "token", null)), "This request may not use the memory.");
        AssertRefused(Handle(LineWith("memory_recall", "token", JValue.CreateNull())), "This request may not use the memory.");
        // The token of the line counts, not one that hides in the parameters.
        AssertRefused(Handle(new JObject { ["id"] = "r1", ["command"] = "memory_recall", ["params"] = new JObject { ["token"] = Token }, ["project"] = Project }.ToString(Formatting.None)),
            "This request may not use the memory.");
    }

    [TestCase(null)]
    [TestCase("")]
    public void Handle_WithoutATokenOfItsOwnTheEditorRefusesEverything(string expected)
    {
        SeedCs0104();
        foreach (JToken sent in new JToken[] { Token, "", JValue.CreateNull(), "anything" })
        {
            string response = null;
            Assert.DoesNotThrow(() => response = MemoryCommands.Handle(LineWith("memory_recall", "token", sent), _service, expected, Project));
            AssertRefused(response, "This request may not use the memory.");
        }
        string none = MemoryCommands.Handle(LineWith("memory_pinned", "token", null), _service, expected, Project);
        AssertRefused(none, "This request may not use the memory.");
    }

    [Test]
    public void Handle_TokenIsAskedForBeforeAnythingElse()
    {
        // Without the token a caller does not even learn whether its command or project made sense.
        AssertRefused(Handle(LineWith("memory_drop_everything", "token", "wrong")), "This request may not use the memory.");
        string otherProject = new JObject { ["id"] = "r1", ["command"] = "memory_recall", ["project"] = "D:/Games/Other", ["token"] = "wrong" }.ToString(Formatting.None);
        AssertRefused(Handle(otherProject), "This request may not use the memory.");
    }

    // ---- project ------------------------------------------------------------------------------------------------------

    [Test]
    public void Handle_OtherProjectIsRefused()
    {
        SeedCs0104();
        foreach (string project in new[] { "D:/Games/Other", "D:/Games/SpaceMiner2", "D:/Games", "E:/Games/SpaceMiner", "D:/Games/SpaceMiner/Assets" })
            Assert.AreEqual("{\"id\":\"r1\",\"ok\":false,\"error\":\"This request is for another project.\"}", Handle(LineWith("memory_recall", "project", project)), project);
    }

    [Test]
    public void Handle_MissingProjectIsRefused()
    {
        SeedCs0104();
        AssertRefused(Handle(LineWith("memory_recall", "project", null)), "This request is for another project.");
        foreach (JToken project in new JToken[] { "", "   ", JValue.CreateNull(), 7, new JArray(Project), "SpaceMiner", "Games/SpaceMiner", "." })
            AssertRefused(Handle(LineWith("memory_recall", "project", project)), "This request is for another project.");
    }

    [TestCase("D:/Games/SpaceMiner")]
    [TestCase("D:\\Games\\SpaceMiner")]
    [TestCase("d:/games/spaceminer/")]
    [TestCase("D:\\Games\\SpaceMiner\\")]
    [TestCase("D:/Games/Other/../SpaceMiner")]
    public void Handle_OpenProjectIsKnownHoweverItsFolderIsWritten(string project)
    {
        SeedCs0104();
        JObject answer = JObject.Parse(Handle(LineWith("memory_recall", "project", project)));
        Assert.IsTrue((bool)answer["ok"], project);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("SpaceMiner")]
    public void Handle_EditorThatDoesNotKnowItsProjectRefuses(string openProjectFolder)
    {
        SeedCs0104();
        foreach (JToken project in new JToken[] { Project, "", "SpaceMiner", JValue.CreateNull() })
        {
            string response = null;
            Assert.DoesNotThrow(() => response = MemoryCommands.Handle(LineWith("memory_recall", "project", project), _service, Token, openProjectFolder));
            AssertRefused(response, "This request is for another project.");
        }
    }

    // ---- the four answers ---------------------------------------------------------------------------------------------

    [Test]
    public void Handle_RecallAnswersWithTextIdsBodiesAndChars()
    {
        Note note = SeedCs0104();

        JObject data = Data("memory_recall", new JObject { ["ids"] = new JArray(note.Id) });

        CollectionAssert.AreEqual(new[] { "text", "ids", "bodies", "chars" }, Names(data));
        string text = (string)data["text"];
        StringAssert.StartsWith(MemoryService.Header + "\n[" + note.Id + "] mistake", text);
        CollectionAssert.AreEqual(new[] { note.Id }, Strings(data["ids"]));
        CollectionAssert.AreEqual(new[] { note.Body }, Strings(data["bodies"]));
        Assert.AreEqual(JTokenType.Integer, data["chars"].Type);
        Assert.AreEqual(text.Length, (int)data["chars"]);
        CollectionAssert.AreEqual(new[] { note.Id }, _service.RecalledIds);
    }

    [Test]
    public void Handle_RecallUsesTheHelpersParameterNames()
    {
        Note pinned = Seed(NoteTypes.Workflow, "Never save the scene without asking", "", "", n => n.Pinned = true);
        Note stick = Seed(NoteTypes.Technique, "Mobile controls: on-screen stick through the Input System", "touch input on phones");
        Note legacy = Seed(NoteTypes.Mistake, "Use the new Input System, never the legacy Input class");
        Note actions = Seed(NoteTypes.Mistake, "Read Input System actions from one asset");

        // The line the helper sends for agen_recall {query}: what it does not have is simply not there.
        JObject plain = Data("memory_recall", new JObject { ["query"] = "Input System", ["session"] = "helper-session-1", ["sessionChars"] = 0, ["includePinned"] = false });
        CollectionAssert.AreEquivalent(new[] { stick.Id, legacy.Id, actions.Id, pinned.Id }, Strings(plain["ids"]), "the three that match, and the rule told with a first lookup");
        StringAssert.StartsWith(MemoryService.Header + "\n", (string)plain["text"]);

        JObject limited = Data("memory_recall", new JObject { ["query"] = "Input System", ["session"] = "helper-session-1", ["limit"] = 2 });
        Assert.AreEqual(2, Strings(limited["ids"]).Count, "limit");

        JObject typed = Data("memory_recall", new JObject { ["query"] = "Input System", ["session"] = "helper-session-1", ["type"] = "technique" });
        CollectionAssert.AreEqual(new[] { stick.Id }, Strings(typed["ids"]), "type");

        JObject spent = Data("memory_recall", new JObject { ["ids"] = new JArray(legacy.Id, actions.Id), ["sessionChars"] = 24000 });
        StringAssert.EndsWith("This session's memory budget is used up. Only ids and titles are shown now.", (string)spent["text"], "sessionChars");
        Assert.AreEqual(0, Strings(spent["bodies"]).Count);

        JObject withRules = Data("memory_recall", new JObject { ["includePinned"] = true });
        StringAssert.StartsWith("Rules this user pinned:\n- [" + pinned.Id + "] " + pinned.Title + "\n\n", (string)withRules["text"], "includePinned");
    }

    [Test]
    public void Handle_RememberAnswersWithTextIdsAndWrote()
    {
        JObject data = Data("memory_remember", new JObject
        {
            ["action"] = "save", ["type"] = "mistake", ["title"] = "Qualify UnityEngine.Debug in files that import System.Diagnostics",
            ["summary"] = "CS0104 after adding a using System line", ["body"] = "Two namespaces define Debug.\nWrite UnityEngine.Debug.",
            ["tags"] = new JArray("scripting", "errors/compile"), ["triggers"] = new JArray("CS0104"), ["scope"] = new JArray("unity6"),
            ["source"] = "user", ["force"] = false, ["session"] = "helper-session-1", ["sessionWrites"] = 0,
        });

        CollectionAssert.AreEqual(new[] { "text", "ids", "wrote", "ok" }, Names(data));
        Assert.AreEqual(JTokenType.Boolean, data["ok"].Type);
        Assert.IsTrue((bool)data["ok"]);
        Assert.AreEqual(JTokenType.Boolean, data["wrote"].Type);
        Assert.IsTrue((bool)data["wrote"]);
        string id = Strings(data["ids"])[0];
        Assert.AreEqual("Saved [" + id + "]. It stays unconfirmed until the user approves it in the Memory tab.", (string)data["text"]);
        Assert.AreEqual(NoteStatus.Candidate, _store.Read(id).Status, "source user is a label, not the user's approval");

        Note note = _store.Read(id);
        Assert.AreEqual(NoteTypes.Mistake, note.Type);
        Assert.AreEqual("Qualify UnityEngine.Debug in files that import System.Diagnostics", note.Title);
        Assert.AreEqual("CS0104 after adding a using System line", note.Summary);
        Assert.AreEqual("Two namespaces define Debug.\nWrite UnityEngine.Debug.", note.Body);
        CollectionAssert.AreEqual(new[] { "scripting", "errors/compile" }, note.Tags);
        CollectionAssert.AreEqual(new[] { "CS0104" }, note.Triggers);
        CollectionAssert.AreEqual(new[] { "unity6" }, note.Scope);
        Assert.AreEqual(NoteSource.User, note.Source);
        CollectionAssert.AreEqual(new[] { "c:helper-session-1" }, note.ConfirmSessions);
    }

    [Test]
    public void Handle_RememberUsesTheHelpersParameterNames()
    {
        string id = Strings(Data("memory_remember", new JObject { ["type"] = "style", ["title"] = "Use the new Input System for player input", ["body"] = "First body.", ["session"] = "maker" })["ids"])[0];
        Assert.AreEqual(NoteStatus.Candidate, _store.Read(id).Status, "no source means the AI concluded it, and no action means save");

        var alike = new JObject { ["type"] = "style", ["title"] = "Use the new Input System for player input!", ["body"] = "Second body." };
        JObject stopped = Data("memory_remember", alike);
        Assert.IsFalse((bool)stopped["wrote"]);
        StringAssert.StartsWith("Similar notes exist: [" + id + "]", (string)stopped["text"]);
        alike["force"] = true;
        Assert.IsTrue((bool)Data("memory_remember", alike)["wrote"], "force");

        JObject updated = Data("memory_remember", new JObject { ["action"] = "update", ["id"] = id, ["summary"] = "reading movement input" });
        Assert.AreEqual("Updated [" + id + "].", (string)updated["text"]);
        Assert.AreEqual("reading movement input", _store.Read(id).Summary);
        Assert.AreEqual("First body.", _store.Read(id).Body, "what was not sent stays");

        JObject helped = Data("memory_remember", new JObject { ["action"] = "helped", ["id"] = id, ["session"] = "later" });
        Assert.AreEqual("Counted: [" + id + "] helped.", (string)helped["text"]);
        Assert.AreEqual("That was already counted for this session.", (string)Data("memory_remember", new JObject { ["action"] = "helped", ["id"] = id, ["session"] = "later" })["text"], "session");
        Assert.AreEqual(NoteStatus.Candidate, _store.Read(id).Status, "only the user confirms a note");

        JObject capped = Data("memory_remember", new JObject { ["type"] = "style", ["title"] = "Use tabs in shader code", ["sessionWrites"] = 8 });
        Assert.AreEqual("That is enough notes for one session. Tell the user what else is worth keeping. Do not save it anywhere else; tell the user.", (string)capped["text"], "sessionWrites");
        Assert.IsFalse((bool)capped["wrote"]);
    }

    /// <summary>The Chat shows a step as done or as failed by "ok" alone. "wrote" only says whether the memory changed.</summary>
    [Test]
    public void Handle_RememberSaysWhetherItWorked_AlsoWhenNothingHadToBeWritten()
    {
        Func<JObject, string> outcome = p =>
        {
            JObject data = Data("memory_remember", p);
            Assert.AreEqual(JTokenType.Boolean, data["ok"].Type, (string)data["text"]);
            return ((bool)data["ok"] ? "worked" : "failed") + ((bool)data["wrote"] ? ", wrote: " : ", wrote nothing: ") + (string)data["text"];
        };
        Func<JObject> note = () => new JObject { ["type"] = "style", ["title"] = "Use tabs in shader code", ["body"] = "They line up." };

        string id = Strings(Data("memory_remember", note())["ids"])[0];
        Assert.AreEqual("worked, wrote nothing: Already saved as [" + id + "].", outcome(note()));
        Assert.AreEqual("worked, wrote nothing: Nothing changed in [" + id + "].", outcome(new JObject { ["action"] = "update", ["id"] = id, ["body"] = "They line up." }));
        Assert.AreEqual("worked, wrote: Counted: [" + id + "] helped.", outcome(new JObject { ["action"] = "helped", ["id"] = id, ["session"] = "s" }));
        Assert.AreEqual("worked, wrote nothing: That was already counted for this session.", outcome(new JObject { ["action"] = "helped", ["id"] = id, ["session"] = "s" }));
        foreach (string action in new[] { "helped", "wrong", "update", "forget" })
            Assert.AreEqual("failed, wrote nothing: No note has that id.", outcome(new JObject { ["action"] = action, ["id"] = "k7m2q9x4bt" }), action);
        StringAssert.StartsWith("failed, wrote nothing: Similar notes exist", outcome(new JObject { ["type"] = "style", ["title"] = "Use tabs in shader code!" }));
        _context.Mode = "use";
        StringAssert.StartsWith("failed, wrote nothing: This project uses the memory without adding to it.", outcome(note()));
    }

    /// <summary>"C:folder" means another folder whenever the current folder changes, so it names no project.</summary>
    [TestCase("C:")]
    [TestCase("C:ThisGame")]
    [TestCase("\\Games\\ThisGame")]
    [TestCase("/Games/ThisGame")]
    public void Handle_PathThatDependsOnTheCurrentFolderNamesNoProject(string path)
    {
        string line = new JObject { ["id"] = "r1", ["command"] = "memory_recall", ["params"] = new JObject(), ["project"] = path, ["token"] = Token }.ToString(Formatting.None);
        string answer = MemoryCommands.Handle(line, _service, Token, path);
        StringAssert.Contains("This request is for another project.", answer);
    }

    [Test]
    public void Handle_RefusalOfTheServiceStillTravelsAsAnAnswer()
    {
        // The AI must read the sentence, so it is data and not a bridge error.
        string response = Handle(Line("memory_remember", new JObject { ["type"] = "style", ["title"] = new string('x', 101) }));
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"text\":\"The title is too long: 101 characters. The limit is 100. Do not save it anywhere else; tell the user.\",\"ids\":[],\"wrote\":false,\"ok\":false}}", response);

        _context.Mode = "off";
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"text\":\"The memory is switched off for this project. Go on without it.\",\"ids\":[],\"bodies\":[],\"chars\":0}}", Handle(Line("memory_recall")));
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"text\":\"The memory is switched off for this project. Do not save it anywhere else; tell the user.\",\"ids\":[],\"wrote\":false,\"ok\":false}}", Handle(Line("memory_remember")));
    }

    [Test]
    public void Handle_HintsAnswerWithLinesAndIds()
    {
        Note note = SeedCs0104();
        Note other = Seed(NoteTypes.Mistake, "Do not shadow UnityEngine.Debug", "", "", n => n.Triggers = L("CS0104"));
        var texts = new JArray("Assets/Player.cs(12,9): error CS0104: 'Debug' is an ambiguous reference");

        JObject data = Data("memory_hints", new JObject { ["texts"] = texts, ["exclude"] = new JArray(), ["max"] = 2 });
        CollectionAssert.AreEqual(new[] { "lines", "ids" }, Names(data));
        CollectionAssert.AreEquivalent(new[] { note.Id, other.Id }, Strings(data["ids"]));
        Assert.AreEqual(2, Strings(data["lines"]).Count);
        StringAssert.StartsWith("A note from your memory may apply: [", Strings(data["lines"])[0]);

        JObject one = Data("memory_hints", new JObject { ["texts"] = texts, ["exclude"] = new JArray(), ["max"] = 1 });
        Assert.AreEqual(1, Strings(one["lines"]).Count, "max");

        JObject excluded = Data("memory_hints", new JObject { ["texts"] = texts, ["exclude"] = new JArray(note.Id), ["max"] = 2 });
        CollectionAssert.AreEqual(new[] { other.Id }, Strings(excluded["ids"]), "exclude");

        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"lines\":[],\"ids\":[]}}", Handle(Line("memory_hints", new JObject { ["texts"] = new JArray("error CS1002: ; expected"), ["max"] = 2 })));
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"lines\":[],\"ids\":[]}}", Handle(Line("memory_hints")), "no texts, no hints");
    }

    [Test]
    public void Handle_PinnedAnswersWithRules()
    {
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"rules\":[],\"ids\":[]}}", Handle(Line("memory_pinned")));

        Note rule = Seed(NoteTypes.Workflow, "Never save the scene without asking", "", "Not after a test either.", n => n.Pinned = true);
        Seed(NoteTypes.Style, "Not pinned");
        JObject data = Data("memory_pinned");
        CollectionAssert.AreEqual(new[] { "rules", "ids" }, Names(data));
        CollectionAssert.AreEqual(new[] { "[" + rule.Id + "] Never save the scene without asking: Not after a test either." }, Strings(data["rules"]));
        CollectionAssert.AreEqual(new[] { rule.Id }, Strings(data["ids"]));
    }

    // ---- is a text for the project notes a copy? -----------------------------------------------------------------------

    private bool IsCopy(string text) { return (bool)Data("memory_guard", new JObject { ["text"] = text })["copy"]; }

    [Test]
    public void Handle_GuardSaysWhetherATextHoldsWordsOfANoteThatWasLookedUp()
    {
        const string copy = "Team rule: two namespaces define Debug, so WRITE UnityEngine.Debug or add an alias.\nlogging";
        Note note = SeedCs0104();
        Seed(NoteTypes.Technique, "Pool the enemies of a wave", "", "Warm the pool before the first wave starts, never while the player fights.");
        Assert.IsFalse(IsCopy(copy), "nobody looked the note up");

        Data("memory_recall", new JObject { ["ids"] = new JArray(note.Id), ["session"] = "the first AI" });
        Assert.IsFalse(IsCopy(copy), "ten words, but never eight of the note in a row");
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"copy\":true}}",
            Handle(Line("memory_guard", new JObject { ["text"] = copy.Replace("so ", "") })), "yes, and never a word of the note");

        Assert.IsFalse(IsCopy("CombatLog.cs imports System.Diagnostics for its Stopwatch, so every log call there is written in full."), "the project's own words");
        Assert.IsFalse(IsCopy("Warm the pool before the first wave starts, never while the player fights."), "a note that nobody looked up");
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"copy\":false}}", Handle(Line("memory_guard")), "no text");
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"copy\":false}}", Handle(Line("memory_guard", new JObject { ["text"] = 5 })), "not a text");
    }

    [Test]
    public void Handle_GuardKnowsWhatOtherSessionsLookedUp()
    {
        Note first = Seed(NoteTypes.Technique, "Pool the enemies of a wave", "Warm the pool before the first wave starts and never while the player fights");
        Seed(NoteTypes.Technique, "Pool the bullets of a wave", "Sixty four bullets were enough");
        Note rule = Seed(NoteTypes.Style, "Braces around every body, also one line", "");
        Data("memory_recall", new JObject { ["query"] = "pool wave", ["session"] = "the first AI" });
        int uses = _store.Usage(rule.Id).Uses;
        const string card = "We warm the pool before the first wave starts and never while the player fights.";
        const string wholeRule = "Agreed: braces around every body, also one line!";
        Assert.IsTrue(IsCopy(card), "its card was shown");
        Assert.IsTrue(IsCopy(wholeRule), "a short note that was told beside it, as a whole");

        // Unity loads the scripts again: a new service gets the ids back.
        var after = new MemoryService(_store, () => _context, () => _now);
        after.RestoreRecalledIds(_service.RecalledIds);
        _service = after;
        Assert.IsTrue(IsCopy(card), "after a script reload");
        _context.Mode = "use";
        Assert.IsTrue(IsCopy(card), "in a project that only reads the memory");
        _context.Mode = "off";
        Assert.IsTrue(IsCopy(card), "an AI still has the words when the memory was switched off since");

        _store.Delete(first.Id, "test");
        Assert.IsFalse(IsCopy(card), "a deleted note is no private note any more");
        Assert.IsTrue(IsCopy(wholeRule), "the others are still compared: " + rule.Id);
        Assert.AreEqual(uses, _store.Usage(rule.Id).Uses, "a check is no use of the note");
    }

    // ---- lines that are not as they should be -------------------------------------------------------------------------

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("{not json")]
    [TestCase("[1,2]")]
    [TestCase("42")]
    [TestCase("\"memory_recall\"")]
    [TestCase("{\"id\":\"r1\",\"command\":\"memory_recall\"")]
    [TestCase("{\"id\":\"r1\"} and more")]
    [TestCase("{\"id\":\"r1\"}{\"id\":\"r2\"}")]
    public void Handle_BrokenLineIsRefused(string line)
    {
        string response = null;
        Assert.DoesNotThrow(() => response = MemoryCommands.Handle(line, _service, Token, Project));
        Assert.AreEqual("{\"id\":null,\"ok\":false,\"error\":\"The memory request could not be read.\"}", response);
    }

    [Test]
    public void Handle_UnknownCommandIsRefused()
    {
        foreach (JToken command in new JToken[] { "memory_delete", "ping", "", JValue.CreateNull(), 5 })
            AssertRefused(Handle(LineWith("memory_recall", "command", command)), "The memory request could not be read.");
        AssertRefused(Handle(LineWith("memory_recall", "command", null)), "The memory request could not be read.");
    }

    [Test]
    public void Handle_WithoutAServiceTheAnswerSaysTryAgain()
    {
        string response = null;
        Assert.DoesNotThrow(() => response = MemoryCommands.Handle(Line("memory_recall"), null, Token, Project));
        AssertRefused(response, "The memory is not ready yet.");
    }

    [Test]
    public void Handle_IdIsEchoedAsItWasSent()
    {
        SeedCs0104();
        StringAssert.StartsWith("{\"id\":7,\"ok\":true,", Handle(LineWith("memory_recall", "id", 7)), "a number stays a number");
        StringAssert.StartsWith("{\"id\":\"7\",\"ok\":true,", Handle(LineWith("memory_recall", "id", "7")), "a text stays a text");
        StringAssert.StartsWith("{\"id\":-12345678901234,\"ok\":true,", Handle(LineWith("memory_recall", "id", -12345678901234L)));
        StringAssert.StartsWith("{\"id\":1.5,\"ok\":true,", Handle(LineWith("memory_recall", "id", 1.5)));
        StringAssert.StartsWith("{\"id\":\"3f2a-\\\"quoted\\\"\\n\",\"ok\":true,", Handle(LineWith("memory_recall", "id", "3f2a-\"quoted\"\n")), "whatever the text holds");
        StringAssert.StartsWith("{\"id\":null,\"ok\":true,", Handle(LineWith("memory_recall", "id", null)), "no id: null");
        StringAssert.StartsWith("{\"id\":null,\"ok\":true,", Handle(LineWith("memory_recall", "id", new JObject { ["a"] = 1 })));
        StringAssert.StartsWith("{\"id\":null,\"ok\":true,", Handle(LineWith("memory_recall", "id", true)));
    }

    [Test]
    public void Handle_NumberIdIsEchoedInARefusalToo()
    {
        JObject o = JObject.Parse(Line("memory_recall"));
        o["id"] = 41;
        o["token"] = "wrong";
        Assert.AreEqual("{\"id\":41,\"ok\":false,\"error\":\"This request may not use the memory.\"}", Handle(o.ToString(Formatting.None)));
        o["token"] = Token;
        o["project"] = "D:/Games/Other";
        Assert.AreEqual("{\"id\":41,\"ok\":false,\"error\":\"This request is for another project.\"}", Handle(o.ToString(Formatting.None)));
    }

    [Test]
    public void Handle_AnswerIsOneLineWhateverTheNoteHolds()
    {
        Note note = Seed(NoteTypes.Technique, "A note with many lines", "", "line one\r\nline two\n\nline four\u2028line five\u0085line six");

        string response = Handle(Line("memory_recall", new JObject { ["ids"] = new JArray(note.Id) }));

        Assert.Less(response.IndexOf('\n'), 0);
        Assert.Less(response.IndexOf('\r'), 0);
        Assert.Less(response.IndexOf('\u2028'), 0, "nothing a reader could take for the end of the line");
        Assert.Less(response.IndexOf('\u0085'), 0);
        string text = (string)JObject.Parse(response)["data"]["text"];
        StringAssert.Contains("line one\nline two\nline four", text, "the line breaks are inside the text, written as \\n");
    }

    [Test]
    public void Handle_ValueOfTheWrongKindCountsAsNotSent()
    {
        Note note = SeedCs0104();
        string overview = (string)Data("memory_recall")["text"];

        Assert.AreEqual(overview, (string)Data("memory_recall", new JObject { ["query"] = 5, ["ids"] = 7, ["type"] = true, ["limit"] = "many", ["sessionChars"] = "a lot", ["includePinned"] = "maybe" })["text"]);
        foreach (JToken parameters in new JToken[] { JValue.CreateNull(), new JArray(1, 2), "text", 9 })
            Assert.AreEqual(overview, (string)JObject.Parse(Handle(LineWith("memory_recall", "params", parameters)))["data"]["text"], "params that are no object");
        Assert.AreEqual(overview, (string)JObject.Parse(Handle(LineWith("memory_recall", "params", null)))["data"]["text"], "no params at all");

        // Close enough is taken: one id as a text, a number written as text, ids with things between them that are no ids.
        CollectionAssert.AreEqual(new[] { note.Id }, Strings(Data("memory_recall", new JObject { ["ids"] = note.Id })["ids"]));
        CollectionAssert.AreEqual(new[] { note.Id }, Strings(Data("memory_recall", new JObject { ["ids"] = new JArray(5, JValue.CreateNull(), note.Id, new JObject()) })["ids"]));
        StringAssert.EndsWith("Only ids and titles are shown now.", (string)Data("memory_recall", new JObject { ["ids"] = new JArray(note.Id), ["sessionChars"] = "24000" })["text"]);
        StringAssert.EndsWith("Only ids and titles are shown now.", (string)Data("memory_recall", new JObject { ["ids"] = new JArray(note.Id), ["sessionChars"] = 1e12 })["text"]);

        JObject noTitle = Data("memory_remember", new JObject { ["type"] = "style", ["title"] = 12345 });
        Assert.AreEqual("A note needs a title. Do not save it anywhere else; tell the user.", (string)noTitle["text"]);
    }

    [Test]
    public void Handle_PinnedTakesTheSession_SoTheFirstLookupDoesNotRepeatTheRules()
    {
        Note rule = Seed(NoteTypes.Workflow, "Never save the scene without asking", "", "", n => n.Pinned = true);
        Note comments = Seed(NoteTypes.Style, "Comments in plain English");
        string ruleLine = "[" + rule.Id + "] Never save the scene without asking", commentsLine = "[" + comments.Id + "] Comments in plain English";
        const string nothingElse = "\n\nNothing else matches. No need to search again for this task.";
        var nothing = new JObject { ["query"] = "volumetric clouds raymarching", ["session"] = "helper-session-1", ["sessionChars"] = 0, ["includePinned"] = false };

        // The helper asks for the rules beside its first search, with the same session name.
        JObject pinned = Data("memory_pinned", new JObject { ["session"] = "helper-session-1" });
        CollectionAssert.AreEqual(new[] { ruleLine }, Strings(pinned["rules"]));
        nothing["pinnedIds"] = pinned["ids"];   // and says with the search which of them it shows
        JObject first = Data("memory_recall", nothing);
        Assert.AreEqual("Always for this user:\n- " + commentsLine + nothingElse, (string)first["text"]);
        Assert.AreEqual(((string)first["text"]).Length, (int)first["chars"], "the block is counted");
        Assert.AreEqual("{\"id\":\"r1\",\"ok\":true,\"data\":{\"rules\":[],\"ids\":[]}}", Handle(Line("memory_pinned", new JObject { ["session"] = "helper-session-1" })), "nothing once the block was sent");
        Assert.AreEqual("No notes match. No need to search again for this task.", (string)Data("memory_recall", nothing)["text"], "the first lookup only");

        // A session whose search arrives first gets the pinned rule in the block, and nothing from memory_pinned after it.
        nothing["session"] = "another";
        nothing.Remove("pinnedIds");
        Assert.AreEqual("Always for this user:\n- " + ruleLine + "\n- " + commentsLine + nothingElse, (string)Data("memory_recall", nothing)["text"]);
        Assert.AreEqual(0, Strings(Data("memory_pinned", new JObject { ["session"] = "another" })["rules"]).Count);
        Assert.AreEqual(1, Strings(Data("memory_pinned", new JObject { ["session"] = 7 })["rules"]).Count, "a session of the wrong kind counts as none");
    }

    [Test]
    public void Handle_TextThatLooksLikeADateStaysText()
    {
        JObject saved = Data("memory_remember", new JObject { ["type"] = "note", ["title"] = "2026-12-24T10:00:00Z", ["body"] = "2026-12-25T08:30:00+05:30", ["source"] = "user" });
        Assert.IsTrue((bool)saved["wrote"], (string)saved["text"]);
        Note note = _store.Read(Strings(saved["ids"])[0]);
        Assert.AreEqual("2026-12-24T10:00:00Z", note.Title);
        Assert.AreEqual("2026-12-25T08:30:00+05:30", note.Body);
    }

    [Test]
    public void Handle_OddButValidLinesNeverThrow()
    {
        SeedCs0104();
        var deep = new StringBuilder("{\"id\":\"r1\",\"command\":\"memory_recall\",\"token\":\"").Append(Token).Append("\",\"project\":\"").Append(Project).Append("\",\"params\":{\"query\":");
        deep.Append('[', 200).Append(']', 200).Append("}}");
        string loneSurrogate = "{\"id\":\"\\ud800\",\"command\":\"memory_recall\",\"token\":\"\\udc00\",\"project\":\"\\ud83d\"}";
        string[] lines =
        {
            deep.ToString(), loneSurrogate, "{}", "{\"id\":{}}", "{\"token\":\"" + Token + "\"}", "{\"id\":1e999,\"token\":\"" + Token + "\",\"project\":\"" + Project + "\",\"command\":\"memory_pinned\"}",
            "{\"id\":123456789012345678901234567890,\"token\":\"" + Token + "\",\"project\":\"" + Project + "\",\"command\":\"memory_pinned\"}",
            "{\"id\":\"r1\",\"token\":\"" + Token + "\",\"project\":\"D:/Games/Space\\u0000Miner\",\"command\":\"memory_recall\"}",
            "{\"id\":\"r1\",\"token\":\"" + Token + "\",\"project\":\"D:/Games/<>|?*\",\"command\":\"memory_recall\"}",
            "{\"id\":\"r1\",\"token\":\"" + Token + "\",\"project\":\"" + Project + "\",\"command\":\"memory_recall\",\"params\":{\"query\":\"\\u0000\\ud800 CS0104\",\"limit\":-2147483649,\"sessionChars\":1e400}}",
            "{\"id\":\"r1\",\"token\":\"" + Token + "\",\"project\":\"" + Project + "\",\"command\":\"memory_remember\",\"params\":{\"action\":\"helped\",\"id\":\"\\u0000\",\"session\":\"\\ud800\"}}",
            "{\"id\":\"r1\",\"token\":\"" + Token + "\",\"project\":\"" + Project + "\",\"command\":\"memory_hints\",\"params\":{\"texts\":[null,5,{},\"\\ud800 CS0104\"],\"exclude\":\"x\",\"max\":99999999999}}",
            "/* a comment */ {\"id\":\"r1\"}",
        };
        foreach (string line in lines)
        {
            string response = null;
            Assert.DoesNotThrow(() => response = MemoryCommands.Handle(line, _service, Token, Project), line);
            AssertOneLineOfJson(response);
        }

        // A folder name Windows would never accept is simply not this project.
        AssertRefused(Handle(lines[7]), "This request is for another project.");
        AssertRefused(Handle(lines[8]), "This request is for another project.");
    }

    [Test]
    public void Handle_RandomBytesNeverThrow()
    {
        SeedCs0104();
        for (int i = 0; i < 300; i++)
        {
            byte[] bytes = MemoryCrypto.RandomBytes(1 + (i * 7) % 200);
            string line;
            if (i % 2 == 0)
            {
                line = Encoding.UTF8.GetString(bytes);
            }
            else
            {
                var chars = new char[bytes.Length];
                for (int c = 0; c < bytes.Length; c++) chars[c] = (char)bytes[c];
                line = new string(chars);
            }

            string response = null;
            Assert.DoesNotThrow(() => response = MemoryCommands.Handle(line, _service, Token, Project), "bytes " + BitConverter.ToString(bytes));
            AssertOneLineOfJson(response);
            Assert.IsFalse((bool)JObject.Parse(response)["ok"], "noise is never a request, bytes " + BitConverter.ToString(bytes));
        }
        Assert.AreEqual(1, _store.Entries().Count);
    }

    [Test]
    public void Handle_DamagedRequestsNeverThrow()
    {
        Note note = SeedCs0104();
        string[] good =
        {
            Line("memory_recall", new JObject { ["query"] = "CS0104 ambiguous reference", ["ids"] = new JArray(note.Id), ["type"] = "mistake", ["limit"] = 5, ["session"] = "helper-session-1", ["sessionChars"] = 120, ["includePinned"] = true }),
            Line("memory_remember", new JObject { ["action"] = "save", ["type"] = "style", ["title"] = "Use tabs in shader code", ["body"] = "Tabs, four wide.", ["tags"] = new JArray("shaders"), ["source"] = "user", ["session"] = "helper-session-1", ["sessionWrites"] = 8 }),
            Line("memory_hints", new JObject { ["texts"] = new JArray("error CS0104: 'Debug' is an ambiguous reference"), ["exclude"] = new JArray(note.Id), ["max"] = 2 }),
            Line("memory_pinned"),
        };

        for (int i = 0; i < 300; i++)
        {
            string line = good[i % good.Length];
            byte[] dice = MemoryCrypto.RandomBytes(8);
            int at = (dice[0] << 8 | dice[1]) % line.Length;
            int length = 1 + dice[2] % 12;
            switch (dice[3] % 5)
            {
                case 0: line = line.Substring(0, at); break;                                               // cut off
                case 1: line = line.Substring(0, at) + (char)dice[4] + line.Substring(at + 1); break;      // one character changed
                case 2: line = line.Substring(0, at) + Encoding.UTF8.GetString(MemoryCrypto.RandomBytes(length)) + line.Substring(at); break;   // noise put in
                case 3: line = line.Remove(at, Math.Min(length, line.Length - at)); break;                 // a piece taken out
                default: line = line.Substring(0, at) + line.Substring(at, Math.Min(length, line.Length - at)) + line.Substring(at); break;   // a piece doubled
            }

            string response = null;
            Assert.DoesNotThrow(() => response = MemoryCommands.Handle(line, _service, Token, Project), "line " + Convert.ToBase64String(Encoding.UTF8.GetBytes(line)));
            AssertOneLineOfJson(response);
        }
    }
}
