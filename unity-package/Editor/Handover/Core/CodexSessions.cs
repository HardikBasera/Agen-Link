using System;
using System.Collections.Generic;
namespace AgenLink.Handover { internal sealed class CodexSessions : SessionReader { public CodexSessions(string home) { } protected override IEnumerable<SessionFile> Files(string projectFolder, DateTime from, DateTime to) => new SessionFile[0]; } }
