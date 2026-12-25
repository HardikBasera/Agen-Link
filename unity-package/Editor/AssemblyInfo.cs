using System.Runtime.CompilerServices;

// The EditMode test assembly lives in a separate DLL; expose internals to it so it
// can exercise TerminalProtocol / ScreenBuffer / VtParser directly.
[assembly: InternalsVisibleTo("AgenLink.Editor.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.History.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.GitHub.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Neuron.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Analysis.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Ops.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Cli.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Chat.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Setup.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.UserMemory.Tests")]
[assembly: InternalsVisibleTo("AgenLink.Editor.Handover.Tests")]
