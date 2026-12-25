namespace AgenLink.Handover
{
    /// <summary>The words the user reads about the handover in the Chat, its menu, the Terminal and Settings. The company is named, because it gets the text.</summary>
    internal static class HandoverSays
    {
        public const string SeeIt = "See it", Hide = "Hide", TellAfterAll = "Tell it after all", Delete = "Delete the record", DeleteSure = "Click again to delete it", Deleted = "The record is deleted";
        public const string NotDeleted = "A file is in use. Click again in a moment";
        public const string GoOn = "Go on with this", GoOnWords = "Please go on with this.";
        public const string NewChat = "Starts fresh with every AI. No AI is told what you did before.";
        public const string SettingsToggle = "Tell the next AI what you were doing";
        public const string SettingsHint = "When you switch AI, the new one gets a short summary of your last work in that project. For this, Agen-Link keeps your messages and the AI's answers on this PC, encrypted, and deletes a chat 30 days after its last message. " +
            "Off: nothing is kept or passed on, and what was kept is deleted, for all projects.";

        /// <summary>The line above the message box while something waits. <paramref name="same"/>: all of it was done with this AI.</summary>
        public static string Waiting(string ai, string company, string from, bool same) =>
            ai + (same ? " will know what you did here last. " : " will know what you did with " + from + ". ") + company + " gets a short summary with your next message.";

        /// <summary>In a running chat the summary is left out of it; before the first message the chat starts without it.</summary>
        public static string LeaveOut(bool running) => running ? "Leave it out" : "Start without it";

        public static string LeftOut(string ai, string from, bool same) =>
            ai + (same ? " doesn't know what you did here last." : " doesn't know about your work with " + from + ".");

        /// <summary>The line after a message whose summary didn't arrive: the next message carries it.</summary>
        public static string Failed(string ai, string company) => ai + " didn't get the summary. " + company + " gets it with your next message.";

        /// <summary>The small line in the chat after the message. <paramref name="from"/> as it was sent: the AI's own name for its earlier work.</summary>
        public static string Got(string ai, string from) =>
            from == ai || from.Length == 0 ? ai + " got a short summary of what you did here last." : ai + " got a short summary of your work with " + from + ".";

        public static string Details(string ai, bool given) =>
            "This is what " + ai + (given ? " got." : " gets with your next message.") + " It can look up more if it needs to. Passwords and keys that Agen-Link recognises are taken out; " +
            "names, addresses and card numbers are not. Pictures aren't passed on.";

        public static string LastAsked(string ai, string words) => "Last you asked " + ai + ": \"" + words + "\"";

        public static string MenuHint(string ai) => "Your chat with " + ai + " is kept. The new AI gets a short summary of it.";

        /// <summary>The menu in an empty chat, while chats with other AIs are kept.</summary>
        public static string ComesBack(string ais, bool several) =>
            several ? "Your chats with " + ais + " come back when you switch to them." : "Your chat with " + ais + " comes back when you switch to it.";

        public static string GoOnWith(string ai) => "Go on with " + ai;
    }
}
