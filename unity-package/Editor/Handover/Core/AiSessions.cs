using System;
using System.Collections.Generic;

namespace AgenLink.Handover
{
    /// <summary>Reads conversations from an AI program's own session files. Read only, never blocks the program's own writing.</summary>
    internal interface IAiSessions
    {
        /// <summary>
        /// The conversations whose working folder is <paramref name="projectFolder"/> and in which the user wrote something between
        /// <paramref name="from"/> and <paramref name="to"/> (UTC), the one with the newest message first, each with the turns of that time only,
        /// already cleaned. <paramref name="conversation"/>: the AI's own id when known, looked at first; may be empty. Never throws.
        /// </summary>
        List<Work> Find(string projectFolder, DateTime from, DateTime to, string conversation);
    }

    internal static class AiSessions
    {
        /// <param name="home">The user's profile folder; another one in tests.</param>
        /// <returns>Null for an AI whose files cannot be read.</returns>
        public static IAiSessions For(string ai, string home) => throw new NotImplementedException();
    }
}
