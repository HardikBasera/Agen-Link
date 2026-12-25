using UnityEditor;

namespace AgenLink.Handover
{
    /// <summary>The line over the terminal.</summary>
    internal sealed class TerminalLine
    {
        public string Text = "";
        /// <summary>Exactly what the AI got, for "See it". Empty while it has not asked yet: then the line offers "Restart without it".</summary>
        public string Given = "";
        /// <summary>The words above that text.</summary>
        public string Details = "";
    }

    /// <summary>
    /// The handover in the Terminal. A starting AI gets one sentence with the names of the AIs whose work waits for it, and looks the record up
    /// with the tool agen_handover. A line over the terminal says so. Main thread.
    /// </summary>
    internal static class TerminalHandover
    {
        /// <summary>For which work the line stands and which names this start was given. SessionState, because the terminal outlives a recompile.</summary>
        internal const string StartKey = "AgenLink.Handover.TerminalStart";

        /// <summary>A Terminal starts with this AI. Returns the AIs whose work waits for it ("Claude and Gemini"), or "".</summary>
        /// <param name="without">"Restart without it": this start is told nothing, and the tool says that too.</param>
        public static string Begin(string ai, bool without)
        {
            Work self = HandoverHost.Begin(ai, Work.Terminal);
            if (without) HandoverHost.LeaveOut(self, new HandoverMessage { ReadAt = HandoverHost.NextTime() });
            string from = without ? "" : HandoverHost.For(self).From;
            SessionState.SetString(StartKey, IdOf(self) + "\n" + from);
            return from;
        }

        /// <summary>What the line says now, or null for none. Ask when something changed, not while drawing.</summary>
        public static TerminalLine Line()
        {
            Work self = HandoverHost.Current(Work.Terminal);
            string[] start = SessionState.GetString(StartKey, "").Split('\n');
            if (self == null || start[0] != IdOf(self)) return null;
            string ai = HandoverHost.NameOf(self.Ai), from = start[1];
            if (self.Given.Length > 0)
                return new TerminalLine
                {
                    Text = ai + " has read what you did " + (from.Length > 0 ? "with " + from : "here before") + ".", Given = self.Given,
                    Details = "This is what " + ai + " got. It can look up more if it needs to. Passwords and keys that Agen-Link recognises are taken out; " +
                              "names, addresses and card numbers are not. Pictures aren't passed on.",
                };
            return from.Length == 0 ? null : new TerminalLine { Text = ai + " will look up what you did with " + from + ". " + HandoverHost.CompanyOf(self.Ai) + " gets a short summary." };
        }

        /// <summary>The user closed the line. It comes back with the next start.</summary>
        public static void Close() => SessionState.EraseString(StartKey);

        /// <summary>"Delete the record" moves a running conversation's start to now, and with it the line goes.</summary>
        private static string IdOf(Work work) => work.Id + " " + work.Started.Ticks;
    }
}
