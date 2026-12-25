using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgenLink.Chat;
using AgenLink.Cli;
using AgenLink.Handover;
using AgenLink.Setup;
using AgenLink.Terminal;
using AgenLink.UserMemory;
using UnityEditor;

/// <summary>
/// A record, a tool server, a home folder and a clock of their own, so that a test neither reads nor changes what is real on this PC: the
/// kept conversations, the bridge's token, the AIs' settings, the line of a running Terminal. Dispose puts everything back.
/// </summary>
internal sealed class TerminalLab : IDisposable, IAiSessions
{
    /// <summary>What Agen-Link keeps in SessionState about the conversations on screen.</summary>
    private static readonly string[] Keys = { "AgenLink.Handover.chat", "AgenLink.Handover.terminal", "AgenLink.Handover.Switched", TerminalHandover.StartKey };
    private const int Port = 45733;

    private readonly string[] _keys = Keys.Select(k => SessionState.GetString(k, "")).ToArray();
    private readonly Func<string> _root = HandoverHost.Root, _home = HandoverHost.Home, _source = HelperStore.Source, _helpers = HelperStore.Root, _nodeRoot = HelperStore.NodeRoot, _bridge = UserMemoryHost.BridgeFolder;
    private readonly Func<string> _restore = ChatHostLauncher.RestoreRoot;
    private readonly Func<DateTime> _clock = HandoverHost.Clock;
    private readonly Func<IKeyProtector> _protector = HandoverHost.Protector;
    private readonly Func<string, IAiSessions> _sessions = HandoverHost.Sessions;
    private readonly Func<List<string>> _findNodes = HelperStore.FindNodes;
    private readonly Func<string, string> _readVersion = HelperStore.ReadVersion;
    private readonly int _wait = HelperStore.NodeWaitMs;
    private readonly Func<Environment.SpecialFolder, string> _special = CliProvider.SpecialFolder;
    private readonly Func<bool> _noMemory = UserMemoryHost.NoBackgroundWork;
    private readonly string _failure = LaunchDiagnostics.McpFailure;
    private readonly UserMemoryHost.HostState _memory;

    public readonly string Temp = Path.Combine(Path.GetTempPath(), "agenlink-handover-" + Guid.NewGuid().ToString("N"));
    public readonly string Node;
    public string Home => Path.Combine(Temp, "home");
    public DateTime Now = new DateTime(2026, 12, 25, 10, 0, 0, DateTimeKind.Utc);
    /// <summary>What the AIs' own programs wrote down: the user's messages in the Terminal.</summary>
    public readonly List<Work> Written = new List<Work>();
    /// <summary>Another program has those files open, so that nobody can read them.</summary>
    public bool InUse;
    /// <summary>How often somebody looked into them.</summary>
    public int Looks;

    private sealed class TurnAround : IKeyProtector
    {
        public string Name => "test";
        public bool Available => true;
        public byte[] Protect(byte[] key) => key.Select(b => (byte)~b).ToArray();
        public byte[] Unprotect(byte[] wrapped) => wrapped.Select(b => (byte)~b).ToArray();
    }

    public TerminalLab()
    {
        _memory = UserMemoryHost.Detach();
        UserMemoryHost.NoBackgroundWork = () => true;   // what the personal memory adds to a start is tested with the memory
        UserMemoryHost.BridgeFolder = () => Path.Combine(Temp, "bridge");

        ChatHostLauncher.RestoreRoot = () => Path.Combine(Temp, "chat");
        HandoverHost.Root = () => Path.Combine(Temp, "handover");
        HandoverHost.Home = () => Home;
        HandoverHost.Clock = () => Now;
        HandoverHost.Protector = () => new TurnAround();
        HandoverHost.Sessions = ai => this;
        foreach (string key in Keys) SessionState.EraseString(key);
        HandoverHost.Forget();

        string source = Path.Combine(Temp, "Helpers~");
        Directory.CreateDirectory(Path.Combine(source, "mcp-server"));
        File.WriteAllText(Path.Combine(source, "mcp-server", "index.cjs"), "// test stub");
        Node = Path.Combine(Temp, "nodejs", "node.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(Node));
        File.WriteAllText(Node, "v22.11.0");
        HelperStore.Source = () => source;
        HelperStore.Root = () => Path.Combine(Temp, "helpers");
        HelperStore.NodeRoot = () => Path.Combine(Temp, "node");
        HelperStore.FindNodes = () => new List<string> { Node };
        HelperStore.ReadVersion = File.ReadAllText;
        HelperStore.NodeWaitMs = 5000;
        HelperStore.Forget();
        CliProvider.SpecialFolder = folder => folder == Environment.SpecialFolder.UserProfile ? Home : Path.Combine(Temp, folder.ToString());
    }

    public void Dispose()
    {
        UserMemoryHost.OnBridgeStopped();
        UserMemoryHost.Forget();
        UserMemoryHost.BridgeFolder = _bridge;
        UserMemoryHost.NoBackgroundWork = _noMemory;
        UserMemoryHost.Attach(_memory);

        ChatHostLauncher.RestoreRoot = _restore;
        HandoverHost.Root = _root;
        HandoverHost.Home = _home;
        HandoverHost.Clock = _clock;
        HandoverHost.Protector = _protector;
        HandoverHost.Sessions = _sessions;
        HandoverHost.Forget();
        for (int i = 0; i < Keys.Length; i++)
            if (_keys[i].Length == 0) SessionState.EraseString(Keys[i]);
            else SessionState.SetString(Keys[i], _keys[i]);

        HelperStore.Source = _source;
        HelperStore.Root = _helpers;
        HelperStore.NodeRoot = _nodeRoot;
        HelperStore.FindNodes = _findNodes;
        HelperStore.ReadVersion = _readVersion;
        HelperStore.NodeWaitMs = _wait;
        HelperStore.Forget();
        CliProvider.SpecialFolder = _special;
        LaunchDiagnostics.McpFailure = _failure;
        try { Directory.Delete(Temp, true); } catch { /* a locked temp folder is harmless */ }
    }

    /// <summary>The user asked this AI something in the Chat, now.</summary>
    public Work Chat(string ai, string asked)
    {
        Work work = HandoverHost.Begin(ai, Work.Chat);
        work.Turns.Add(new WorkTurn { At = Later(), Key = "1", Asked = asked, Said = "Done.", End = TurnEnd.Answered });
        HandoverHost.Save(work);
        return work;
    }

    /// <summary>
    /// The user asked the AI that runs in the Terminal something, now. Its program writes that into a file of its own, and the terminal host
    /// keeps the time of ours current.
    /// </summary>
    public void InTerminal(string asked)
    {
        Typed(asked);
        File.SetLastWriteTimeUtc(HandoverHost.LiveFile(HandoverHost.Current(Work.Terminal)), Now);
    }

    /// <summary>The same while nothing is kept: only the AI's own program writes.</summary>
    public void Typed(string asked) =>
        Written.Add(new Work { Ai = HandoverHost.Current(Work.Terminal)?.Ai ?? "claude", View = Work.Terminal, Turns = { new WorkTurn { At = Later(), Asked = asked, Said = "Done." } } });

    /// <summary>A minute goes by.</summary>
    public DateTime Later() => Now = Now.AddMinutes(1);

    /// <summary>What a script reload does: the statics are gone, SessionState and the files stay.</summary>
    public void Recompile() => HandoverHost.Forget();

    /// <summary>The bridge starts. Returns the token as the AI's tool server reads it.</summary>
    public string Token()
    {
        UserMemoryHost.OnBridgeListening(Port);
        return File.ReadAllText(Path.Combine(Temp, "bridge", "port-" + Port + ".token")).Split('\n')[0];
    }

    public List<Work> Find(string projectFolder, DateTime from, DateTime to, out bool unreadable, IDictionary<string, SessionFile> read = null)
    {
        Looks++;
        unreadable = InUse;
        return InUse ? new List<Work>() : Written.Select(w => w.With(w.Turns.Where(t => t.At >= from && t.At <= to).ToList())).Where(w => w.Turns.Count > 0).ToList();
    }
}
