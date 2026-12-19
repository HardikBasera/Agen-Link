using System;

namespace AgenLink.Setup
{
    /// <summary>
    /// Decides when the chat shows its quiet "out of date" card for an AI program, and what the card says. Only for a
    /// program that is clearly behind; slightly behind gets a small label instead. Looks nothing up: every fact comes in.
    /// </summary>
    internal static class UpdateCard
    {
        public sealed class Card
        {
            /// <summary>The one line the card shows.</summary>
            public string Text;

            /// <summary>The newest version, which "Not now" remembers.</summary>
            public string Version;

            /// <summary>Null when Agen-Link can run the update; else the command to copy and type in a terminal.</summary>
            public string Command;
        }

        /// <summary>The small label beside an AI that has a newer version; null when it is current or not known.</summary>
        public static string Label(Age age) => age == Age.Slightly || age == Age.Clearly ? "Update available" : null;

        /// <summary>
        /// The card for <paramref name="p"/>, or null when there is nothing to show: not clearly behind, hidden with
        /// "Not now" for this version, an open question from the AI on screen, or nothing useful to offer.
        /// </summary>
        /// <param name="canUpdate">Whether Agen-Link can run the update itself.</param>
        /// <param name="command">What to type in a terminal otherwise. Null when there is no such command.</param>
        /// <param name="notNowVersion">The version "Not now" was last pressed for.</param>
        /// <param name="openQuestion">Whether the AI is waiting for an answer; the card never covers that.</param>
        public static Card Build(Program p, Age age, string installed, Latest latest, bool canUpdate, string command,
            string notNowVersion, bool openQuestion)
        {
            if (age != Age.Clearly || latest == null || string.IsNullOrEmpty(latest.Version) || openQuestion) return null;
            if (latest.Version == notNowVersion) return null;
            if (!canUpdate && string.IsNullOrEmpty(command)) return null;

            string text = "Your " + Recipes.NameOf(p) + " is out of date: " + installed + " → " + latest.Version + ".";
            if (p == Program.Codex)
            {
                if (!string.IsNullOrEmpty(latest.NeededFor)) text += " You're missing newer models, including " + latest.NeededFor + ".";
                else if (!latest.ModelsKnown) text += " Newer models may be missing.";
            }
            return new Card { Text = text, Version = latest.Version, Command = canUpdate ? null : command };
        }
    }
}
